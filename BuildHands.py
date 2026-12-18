# /// script
# requires-python = ">=3.13,<3.14"
# dependencies = ["bpy==5.3.1", "pillow"]
# ///
"""Prepare the three local Workshop reference ZIPs for the headset."""
from io import BytesIO
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile
import sys

import bpy
import bmesh
from mathutils import Vector
from PIL import Image

OUT = Path(__file__).resolve().parent / "out/Heroes"


def basis(forward: Vector, up: Vector) -> tuple[Vector, Vector, Vector]:
    up = up.normalized()
    right = forward.cross(up).normalized()
    return right, up, right.cross(up)


def build(source: Path, folder: Path, hero: str, prefix: str) -> None:
    data = source / f"{hero}.zip"
    if hero == "juggernaut":
        with ZipFile(data) as archive:
            data = BytesIO(archive.read("juggernaut.zip"))
    with ZipFile(data) as archive:
        path = archive.extract(f"{prefix}_econ.fbx", folder)
        for name in archive.namelist():
            if name.endswith(("_color.tga", "_color1.tga")):
                archive.extract(name, folder)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, use_anim=False, use_custom_props=False)
    bpy.ops.object.select_all(action="DESELECT")
    rig = bpy.data.objects["Armature"]

    def bone(name: str) -> Vector:
        return rig.matrix_world @ rig.data.bones[name].head_local

    def part(name: str, slot: str, origin: Vector, axes: tuple[Vector, Vector, Vector],
             scale: float, side: str = "") -> None:
        obj = bpy.data.objects[prefix + "_" + slot]
        mesh = obj.data
        points = [obj.matrix_world @ v.co for v in mesh.vertices]
        if side:
            groups = {g.index for g in obj.vertex_groups if g.name.lower().endswith("_" + side.lower())
                      and g.name.lower().startswith(("wrist", "elbow", "index", "thumb", "mid", "ring", "finger", "pad"))}
            if side == "R" and prefix == "windranger":
                groups.add(obj.vertex_groups["forearm_jnt"].index)
            keep = {v.index for v in mesh.vertices if sum(g.weight for g in v.groups if g.group in groups) > .35}
        else:
            keep = set(range(len(points)))
        faces = [f for f in mesh.polygons if all(i in keep for i in f.vertices)]
        indices = sorted({i for face in faces for i in face.vertices})
        remap = {old: i for i, old in enumerate(indices)}
        coords = [tuple((points[i] - origin).dot(axis) * scale for axis in axes) for i in indices]
        if slot == "quiver_arrow_a":
            coords = [(x * .48, y, z * .48) for x, y, z in coords]
        if prefix == "windranger" and slot == "weapon":
            # Reference mesh has swept tips at 44 cm, already past the full draw threshold.
            coords = [(x, y, z * .46) for x, y, z in coords]
        if not faces or max(abs(c) for p in coords for c in p) > 1.4:
            raise ValueError(f"Invalid geometry: {hero}/{name}")
        result = bpy.data.meshes.new(name)
        result.from_pydata(coords, [], [[remap[i] for i in f.vertices] for f in faces])
        uv = result.uv_layers.new()
        for face, original in zip(result.polygons, faces):
            face.use_smooth = True
            for dst, src in zip(face.loop_indices, original.loop_indices):
                uv.data[dst].uv = mesh.uv_layers.active.data[src].uv
        if side:
            # Close the cut at the elbow. Keep the original glove and cuff openings.
            bm = bmesh.new()
            bm.from_mesh(result)
            edges = [e for e in bm.edges if e.is_boundary and all(v.co.z > .14 for v in e.verts)]
            bmesh.ops.holes_fill(bm, edges=edges)
            bm.to_mesh(result)
            bm.free()
        key = slot.split("_")[0]
        material = bpy.data.materials.get("vr_" + key)
        if not material:
            image = (folder / "materials/windranger_weapon_color1.tga" if key == "arrow"
                     else next(folder.rglob(f"*{prefix}_{key}_color.tga")))
            png = image.with_suffix(".png")
            Image.open(image).convert("RGB").save(png)
            material = bpy.data.materials.new("vr_" + key)
            material.use_nodes = True
            nodes = material.node_tree.nodes
            tex = nodes.new("ShaderNodeTexImage")
            tex.image = bpy.data.images.load(str(png))
            shader = nodes.get("Principled BSDF")
            shader.inputs["Roughness"].default_value = .8
            material.node_tree.links.new(tex.outputs["Color"], shader.inputs["Base Color"])
        result.materials.append(material)
        piece = bpy.data.objects.new(name, result)
        bpy.context.collection.objects.link(piece)
        piece.select_set(True)
        print(hero, name, len(faces), flush=True)

    for side in ("L", "R"):
        wrist = bone("wrist_" + side)
        elbow = bone("elbow_" + side)
        inward = Vector((-1 if side == "L" else 1, 0, 0))
        # Bind-pose fingers point down. Put the thumb toward the controller's -Z.
        up = Vector((0, -1, 0))
        if prefix == "windranger" and side == "L":
            forward = Vector((0, 0, -1))
            grip = Vector((.374, -.012, .724))
        else:
            mid = bone("mid_0_" + side)
            forward = (mid - wrist).normalized()
            grip = mid + inward * (.046 if prefix == "juggernaut" else .026) + up * .014
        axes = basis((grip - elbow).normalized(), up - forward * up.dot(forward))
        scale = {"juggernaut": .78, "drow": 1.05, "windranger": 1.0}[prefix]
        part(side + "_Hand", "base_body" if prefix == "drow" else "base", grip, axes, scale, side)
        if prefix != "windranger":
            part(side + "_Guard", "arms", grip, axes, scale, side)

    # Weapon bones in these FBXs are unposed at the origin, with different local axes.
    if prefix == "juggernaut":
        part("Weapon", "weapon", Vector((-.019, -.010, -.048)),
             basis(Vector((-1, 0, 0)), Vector((.39, .17, .81))), .98)
    elif prefix == "drow":
        part("Weapon", "weapon", Vector((-.007, 0, .018)),
             basis(Vector((0, 0, -1)), Vector((0, 1, 0))), .89)
        part("Arrow", "quiver_arrow_a", Vector((-.188, .136, 1.506)),
             basis(Vector((0, 1, 0)), Vector((.273, .016, -.45))), 1.46)
    else:
        part("Weapon", "weapon", Vector((0, 0, -.01)),
             basis(Vector((0, -1, 0)), Vector((1, 0, .164))), .86)
        part("Arrow", "arrow", Vector((0, .10, -37.5)),
             basis(Vector((0, 1, 0)), Vector((0, 0, 1))), .011)
    bpy.ops.export_scene.gltf(filepath=str(OUT / f"{hero}.glb"), use_selection=True,
                              export_format="GLB", export_animations=False)


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    for hero, prefix in [("juggernaut", "juggernaut"), ("drow_ranger", "drow"), ("windrunner", "windranger")]:
        with TemporaryDirectory() as tmp:
            build(Path(sys.argv[1]), Path(tmp), hero, prefix)

