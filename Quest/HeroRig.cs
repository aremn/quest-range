using StereoKit;

namespace QuestRange;

// BuildHands bakes vertices into grip space in metres. Both rendering and hit tests use that same space.
sealed class HeroRig
{
    sealed class Part(Mesh mesh, Material surface)
    {
        public readonly Mesh Mesh = mesh;
        public readonly Material Surface = surface;
        readonly Vertex[] bind = mesh.GetVerts();
        readonly Vertex[] posed = mesh.GetVerts();

        public void Arm(Matrix transform, Quat bend)
        {
            // Blend across the wrist, leaving fingers locked to the controller grip.
            var pivot = Vec3.Up * .08f;
            for (int i = 0; i < bind.Length; i++)
            {
                var v = bind[i];
                if (v.pos.y <= .055f) continue;
                float weight = Math.Min(1, (v.pos.y - .055f) / .07f);
                var p = v.pos - pivot;
                posed[i].pos = v.pos + (bend * p - p) * weight;
                posed[i].norm = v.norm + (bend * v.norm - v.norm) * weight;
            }
            Mesh.SetVerts(posed);
            Mesh.Draw(Surface, transform);
        }
    }
    readonly Part[] left, right;
    readonly Part weapon;
    readonly Part? arrow;
    readonly Vertex[] rest, bent;
    readonly Vec3 top, bottom;
    float lastPull;
    public Vec3 Tip => top;
    public Vec3 StringCenter => (top + bottom) * .5f;

    public HeroRig(string file)
    {
        var model = Model.FromFile(Path.GetFullPath(file)) ?? throw new InvalidDataException(file);
        var parts = model.Visuals.ToDictionary(n => n.Name, n => new Part(n.Mesh, n.Material));
        Part[] Arm(string side)
        {
            if (!parts.ContainsKey(side + "_Hand")) throw new InvalidDataException($"{file}: missing {side} hand");
            return parts.Where(p => p.Key.StartsWith(side + "_")).Select(p => p.Value).ToArray();
        }
        left = Arm("L");
        right = Arm("R");
        weapon = parts["Weapon"];
        arrow = parts.GetValueOrDefault("Arrow");
        rest = weapon.Mesh.GetVerts();
        bent = (Vertex[])rest.Clone();
        top = rest.MinBy(v => v.pos.z).pos;
        bottom = rest.MaxBy(v => v.pos.z).pos;
        if (top.z > -.35f || bottom.z < .1f) throw new InvalidDataException($"{file}: weapon scale");
    }

    public void Hands(Pose l, Pose r, Pose head)
    {
        void Draw(Part[] arm, Pose grip, float side)
        {
            var elbow = head.position + head.Right * (side * .33f) - Vec3.Up * .51f + head.Forward * .08f;
            var matrix = grip.ToMatrix();
            var delta = matrix.Inverse.Transform(elbow) - Vec3.Up * .08f;
            var bend = delta.Magnitude < .01f ? Quat.Identity : Quat.Delta(Vec3.Up, delta.Normalized);
            foreach (var p in arm) p.Arm(matrix, bend);
        }
        Draw(left, l, -1);
        Draw(right, r, 1);
    }

    public void Sword(Pose grip) => weapon.Mesh.Draw(weapon.Surface, grip.ToMatrix());

    public void Arrow(Vec3 nock, Vec3 direction)
    {
        if (arrow == null) throw new InvalidDataException("Missing arrow in bow model");
        arrow.Mesh.Draw(arrow.Surface, Matrix.TRS(nock, Quat.LookDir(direction), Vec3.One));
    }

    public void Bow(Pose grip, Vec3? hand, bool near)
    {
        float pull = hand is Vec3 h ? Math.Clamp((h - grip.position).Magnitude - StringCenter.Magnitude, 0, .55f) : 0;
        Vec3 Flex(Vec3 v)
        {
            float s = v.z / (v.z < 0 ? top.z : bottom.z);
            return v - new Vec3(0, -.26f, v.z * .19f) * (s * s * pull);
        }
        if (pull != lastPull)
        {
            for (int i = 0; i < rest.Length; i++) bent[i].pos = Flex(rest[i].pos);
            weapon.Mesh.SetVerts(bent);
            lastPull = pull;
        }
        var matrix = grip.ToMatrix();
        weapon.Mesh.Draw(weapon.Surface, matrix);
        var middle = hand ?? matrix.Transform(StringCenter);
        var stringColor = new Color32(230, 230, 220, 255);
        Lines.Add(matrix.Transform(Flex(top)), middle, stringColor, .0025f);
        Lines.Add(middle, matrix.Transform(Flex(bottom)), stringColor, .0025f);
        Lines.Add(middle - grip.Forward * .027f, middle + grip.Forward * .027f,
            near ? new Color32(255, 190, 77, 255) : new Color32(66, 243, 222, 255), .011f);
    }
}
