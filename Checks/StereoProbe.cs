using System;
using System.IO;
using System.Linq;
using QuestRange;
using StereoKit;

// A single simulation sample, two parallel views. Comparison with the current
// captured-image path isolates the missing world depth from headset tracking.
static class StereoProbe
{
    const int W = 1440, H = 900;
    const float Ipd = .064f;

    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!SK.Initialize(new SKSettings { appName = "Stereo probe", mode = AppMode.Offscreen,
            noFlatscreenFallback = true, logFilter = LogLevel.Warning })) throw new Exception("D3D11");
        try
        {
            Renderer.EnableSky = false;
            Renderer.SkyLight = SphericalHarmonics.FromLights([
                new SHLight { directionTo = new Vec3(-.4f, 1, .6f).Normalized, color = new Color(1.6f, 1.5f, 1.4f) },
                new SHLight { directionTo = new Vec3(.5f, -.3f, -.6f).Normalized, color = new Color(.35f, .45f, .6f) }
            ]);
            var scene = new RenderList();
            var screen = new RenderList();
            var left = Tex.RenderTarget(W, H, 1, TexFormat.Rgba32);
            var right = Tex.RenderTarget(W, H, 1, TexFormat.Rgba32);
            var mono = Tex.RenderTarget(W, H, 1, TexFormat.Rgba32);
            var markers = Material.Unlit.Copy();
            markers.FaceCull = Cull.None;
            var material = Material.Unlit.Copy();
            material.FaceCull = Cull.None;
            material[MatParamName.DiffuseTex] = mono;
            var look = new Look();
            var pose = new FramePose(1, 0, 0, .5f);
            screen.Add(Stage.Plane((float)W / H), material, look.Place(pose, Vec3.Zero, 3), Color.White);
            var clear = new Color(.02f, .03f, .06f);
            var projection = Matrix.Perspective(2 * MathF.Atan((float)H / W) * 180 / MathF.PI, (float)W / H, .02f, 50);
            var rig = new HeroRig(Path.Combine(AppContext.BaseDirectory, "Heroes", "juggernaut.glb"));
            Assets.BlockForPriority(int.MaxValue);
            void Pair(RenderList list)
            {
                // StereoKit 0.3.11 DrawNow on D3D11 consumes the view matrix (verified by signed disparity).
                list.DrawNow(left, Matrix.T(-Ipd / 2, 0, 0).Inverse, projection, clear);
                list.DrawNow(right, Matrix.T(Ipd / 2, 0, 0).Inverse, projection, clear);
            }
            bool rendered = false;
            SK.Step(() =>
            {
                RenderList.Push(scene);
                try
                {
                    var grip = new Pose(new Vec3(.34f, -.17f, -.55f), Quat.FromAngles(57, 0, 0));
                    rig.Sword(grip);
                    rig.Hands(new Pose(new Vec3(-.33f, -.17f, -.59f), Quat.FromAngles(60, 0, 0)),
                        grip, new Pose(Vec3.Zero, Quat.Identity));
                    void Marker(float x, float y, float z, float w, float h, Color c) =>
                        Mesh.Quad.Draw(markers, Matrix.TS(new Vec3(x*z, y*z, -z), new Vec3(w*z,h*z,1)), c);
                    Marker(-.24f, .25f, 1, .045f, .07f, new Color(1,0,0));
                    Marker(0, .25f, 3, .045f, .07f, new Color(0,1,0));
                    Marker(.24f, .25f, 10, .045f, .07f, new Color(0,0,1));
                    // Only the right eye can see the cyan strip past the near blocker.
                    Marker(.022f, -.1f, 3, .016f, .1f, new Color(0,1,1));
                    Marker(0, -.1f, 1, .044f, .16f, new Color(.55f,.24f,.06f));
                }
                finally { RenderList.Pop(); }
                Pair(scene);
                Verify("world", left, right, folder, true);
                scene.DrawNow(mono, Matrix.Identity, projection, clear);
                Pair(screen);
                Verify("plane", left, right, folder, false);
                rendered = true;
            });
            if (!rendered) throw new Exception("No GPU frame");
        }
        finally { SK.Shutdown(); }
    }

    static void Verify(string name, Tex left, Tex right, string folder, bool world)
    {
        // GPU readback is only for the offline assertion, never part of XR presentation.
        var l = left.GetColorData<Color32>();
        var r = right.GetColorData<Color32>();
        using var image = new System.Drawing.Bitmap(W*2, H);
        var bits = image.LockBits(new System.Drawing.Rectangle(0,0,W*2,H), System.Drawing.Imaging.ImageLockMode.WriteOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var row = new int[W*2];
        for(int y=0; y<H; y++)
        {
            for(int x=0; x<W*2; x++)
            {
                var p = (x<W ? l : r)[y*W+x%W];
                row[x] = (-1 << 24) | p.r << 16 | p.g << 8 | p.b;
            }
            System.Runtime.InteropServices.Marshal.Copy(row,0,bits.Scan0 + bits.Stride*y,row.Length);
        }
        image.UnlockBits(bits);
        image.Save(Path.Combine(folder,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        double Center(Color32[] pixels, int channel)
        {
            long sum = 0, count = 0;
            for (int y = H / 4; y < H / 3; y++)
            for (int x = W / 3; x < W * 2 / 3; x++)
            {
                var p = pixels[y * W + x];
                int mask = (p.r > 225 ? 1 : 0) + (p.g > 225 ? 2 : 0) + (p.b > 225 ? 4 : 0);
                if (mask != channel) continue;
                sum += x;
                count++;
            }
            if (count < 300) throw new Exception($"Missing {channel} marker in {name}: {count}");
            return (double)sum/count;
        }
        int i = 0;
        foreach (float z in new float[] { 1, 3, 10 })
        {
            int channel = 1 << i++;
            double disparity = Center(l, channel) - Center(r, channel);
            Console.WriteLine($"{name} {z}m: {disparity:F2}px {Center(l,channel)} {Center(r,channel)}");
            if (Math.Abs(disparity - W * .5 * Ipd / (world ? z : 3)) > 1.1)
                throw new Exception("Unexpected stereo disparity");
        }
        int Cyan(Color32[] pixels) => pixels.Count(p => p.r < 20 && p.g > 240 && p.b > 240);
        int a = Cyan(l), b = Cyan(r);
        Console.WriteLine($"{name} visible cyan pixels: {a}/{b}");
        if (world ? a > 10 || b < 200 : a < 100 || Math.Abs(a-b) > 100)
            throw new Exception("Occlusion mismatch");
    }
}
