using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using QuestRange;
using StereoKit;

// The stereo path without a headset: camera math, shared eye pairs, and the live Dota copy.
static unsafe class EyeChecks
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static (Vec3 Forward, Vec3 Right, Vec3 Up) Axes(NativeEyeSlot eye)
    {
        // AngleVectors from the Source SDK.
        float p = eye.PitchDeg * MathF.PI / 180, y = eye.YawDeg * MathF.PI / 180, r = eye.RollDeg * MathF.PI / 180;
        float sp = MathF.Sin(p), cp = MathF.Cos(p), sy = MathF.Sin(y), cy = MathF.Cos(y), sr = MathF.Sin(r), cr = MathF.Cos(r);
        return (new Vec3(cp * cy, cp * sy, -sp),
            new Vec3(-sr * sp * cy + cr * sy, -sr * sp * sy - cr * cy, -sr * cp),
            new Vec3(cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp));
    }

    static void TestDisplayClock()
    {
        var clock = new WorldLayer.DisplayClock();
        long time = 10_000_000_000;
        clock.Predict(time);
        foreach (int hz in new[] { 90, 120, 72, 80 })
        {
            long period = 1_000_000_000 / hz;
            void ExpectLead(long interval, string scenario)
            {
                time += interval;
                long lead = clock.Predict(time) - time;
                Check(lead == 2 * period, $"{hz} Hz {scenario}: predicted {lead} ns ahead, expected {2 * period}");
            }

            clock.Predict(time += period);
            ExpectLead(period, "rate change after two intervals");
            ExpectLead(period, "steady");
            ExpectLead(period + 2_000_000, "2 ms late");
            ExpectLead(period - 2_000_000, "catch-up");
            ExpectLead(period, "recovered");
            ExpectLead(period, "steady");
            ExpectLead(2 * period, "one missed refresh");
            ExpectLead(period, "after miss");
            ExpectLead(3 * period, "two missed refreshes");
            ExpectLead(period, "after two misses");
            ExpectLead(2 * period, "alternating misses");
            ExpectLead(0, "duplicate timestamp");
            ExpectLead(1_000_000_000, "long pause");
            foreach (int stride in new[] { 2, 3, 4, 5 })
            {
                long worst = 0;
                for (int i = 0; i < 60; i++)
                {
                    time += stride * period + (i % 2 == 0 ? 50_000 : -50_000);
                    worst = Math.Max(worst, Math.Abs(clock.Predict(time) - time - 2 * period));
                }
                Check(worst == 0, $"{hz} Hz regular drops at {stride}T with jitter, worst error {worst} ns");
            }
        }

        foreach (int hz in new[] { 120, 80, 90, 72 })
        {
            long period = 1_000_000_000 / hz;
            long interval = (hz == 80 ? 3 : 2) * period;
            clock.Predict(time += interval);
            long lead = clock.Predict(time += interval) - time;
            Check(lead == 2 * period, $"transitions to {hz} Hz while skipping frames");
            clock.Predict(time += 25_000_000);
            lead = clock.Predict(time += 25_000_000) - time;
            Check(lead == 2 * period, $"ambiguous 25 ms preserves {hz} Hz");
        }
    }

    public static void Math3D()
    {
        TestDisplayClock();
        var look = new Look();
        var head = new Pose(new Vec3(.3f, 1.6f, -.2f), Quat.Identity);
        look.Enter(head, 0);
        var ahead = look.Camera(head);
        Check(Math.Abs(ahead.YawDeg - 90) < .01f && Math.Abs(ahead.PitchDeg) < .01f && Math.Abs(ahead.RollDeg) < .01f
            && Math.Abs(ahead.OffsetX) + Math.Abs(ahead.OffsetY) + Math.Abs(ahead.OffsetZ) < .01f, "level head looks north from the hero's eye");
        var right = look.Camera(new Pose(head.position + Vec3.Right * .032f, head.orientation));
        Check(Math.Abs(right.OffsetX - .032f * Look.UnitsPerMeter) < .01f && Math.Abs(right.OffsetY) < .01f, "right eye is half an eye distance to the east");
        Check(look.Camera(new Pose(head.position, Quat.FromAngles(-30, 0, 0))).PitchDeg is > 29.9f and < 30.1f, "looking down raises the pitch");
        var random = new Random(7);
        float worst = 0;
        float worstInv = 0;
        for (int i = 0; i < 500; i++)
        {
            float R(float span) => (random.NextSingle() - .5f) * span;
            var anchorHead = new Pose(new Vec3(R(2), 1.5f + R(.4f), R(2)), Quat.FromAngles(R(60), R(360), 0));
            look.Enter(anchorHead, R(720));
            var dotaPt = new Vec3(R(1600), R(1600), R(300));
            var roomPt = look.FromDota(dotaPt);
            var back = look.ToDota(roomPt - anchorHead.position) + new Vec3(0, 0, Look.Eye);
            worstInv = Math.Max(worstInv, (back - dotaPt).Magnitude);
            float pitch = i < 100 ? (i % 2 == 0 ? 90 : -90) : R(160);
            var pose = new Pose(Vec3.Zero, Quat.FromAngles(pitch, R(360), R(160)));
            var (f, rt, u) = Axes(look.Camera(pose));
            var leftEye = look.Camera(new Pose(-pose.Right * .032f, pose.orientation));
            var rightEye = look.Camera(new Pose(pose.Right * .032f, pose.orientation));
            var baseline = new Vec3(rightEye.OffsetX - leftEye.OffsetX, rightEye.OffsetY - leftEye.OffsetY,
                rightEye.OffsetZ - leftEye.OffsetZ);
            worst = Math.Max(worst, (baseline / (.064f * Look.UnitsPerMeter) - rt).Magnitude);
            foreach (var (got, want) in new[] { (f, pose.Forward), (rt, pose.Right), (u, pose.Up) })
                worst = Math.Max(worst, (got - look.ToDota(want) / Look.UnitsPerMeter).Magnitude);
        }
        Check(worst < .002f, $"head rotation and 64 mm eye baseline survive the Source 2 angles, worst error {worst:F4}");
        Check(worstInv < .05f, $"FromDota is the exact inverse of ToDota across all headings, worst error {worstInv:F4} units");
        var (x, y) = WorldLayer.Cover([(-.9f, .75f, .8f, -.95f), (-.75f, .9f, .8f, -.95f)]);
        Check(Math.Abs(x - MathF.Tan(.9f)) < 1e-4 && Math.Abs(y - MathF.Tan(.95f)) < 1e-4, "one frustum covers both eyes");
        Check(WorldLayer.Layout is [64, 40], "OpenXR view layouts: " + string.Join(" ", WorldLayer.Layout));
        Check(WorldLayer.Fit((1.25f, 1.15f), 1344, 1344) == (1.25f, 1.25f) && WorldLayer.Fit((1, 1), 1600, 800) == (2, 1),
            "the window shape decides the vertical field of view");
        using var bridge = new NativePoseBridge("_test");
        Check(!bridge.Hooked && bridge.Publish(ahead, right, 100, 1) == 1 && bridge.Publish(ahead, right, 100, 1) == 2, "poses are numbered from one");
        WorldShaderCheck();
    }

    static void WorldShaderCheck() => Offscreen(() =>
    {
        Renderer.EnableSky = false;
        Renderer.ClearColor = Color.Black;
        var look = new Look();
        var camPose = new Pose(new Vec3(1.2f, 1.6f, -.4f), Quat.Identity);
        look.Enter(camPose, 0);

        // Top half: empty sky (alpha = 0, dark void rgb), with a 1px dilated green tree border at py=31 (alpha=15).
        // Bottom-left: vivid red (alpha = 255). Bottom-right: vivid yellow (alpha = 255), with green canopy strip at py=32..36.
        var leftColors = new Color32[64 * 64];
        var rightColors = new Color32[64 * 64];
        for (int py = 0; py < 64; py++)
            for (int px = 0; px < 64; px++)
            {
                if (py < 31)
                    leftColors[py * 64 + px] = new Color32(10, 12, 18, 0);
                else if (py == 31)
                    leftColors[py * 64 + px] = new Color32(45, 195, 50, 15);
                else if (py < 37)
                    leftColors[py * 64 + px] = new Color32(45, 195, 50, 255);
                else
                    leftColors[py * 64 + px] = px < 32 ? new Color32(230, 20, 20, 255) : new Color32(230, 220, 20, 255);
                rightColors[py * 64 + px] = new Color32(20, 230, 20, 255);
            }
        var leftTex = Tex.FromColors(leftColors, 64, 64, true);
        var rightTex = Tex.FromColors(rightColors, 64, 64, true);
        leftTex.AddressMode = rightTex.AddressMode = TexAddress.Clamp;

        var mat = WorldLayer.CreateMaterial();
        WorldLayer.ApplyMaterial(mat, leftTex, rightTex, camPose, camPose, 1f, 1f, look, true);

        var fgMat = Material.Unlit.Copy();
        fgMat[MatParamName.ColorTint] = new Color(.1f, .2f, .95f);

        var rt = Tex.RenderTarget(64, 64, 1, TexFormat.Rgba32, TexFormat.Depth32);
        var pixels = new Color32[64 * 64];
        Renderer.SkyMaterial = mat;
        Renderer.EnableSky = true;
        for (int step = 0; step < 3; step++)
            SK.Step(() =>
            {
                // Foreground object at center, simulating hands/weapons in front of the single-layer world.
                Mesh.Cube.Draw(fgMat, Matrix.TS(camPose.position + camPose.Forward * 1.5f, .35f));
                if (step == 1) Renderer.RenderTo(rt, camPose.ToMatrix(), Matrix.Perspective(90f, 1f, .02f, 50f));
            });
        rt.GetColorData(ref pixels);
        var skyPx = pixels[8 * 64 + 32];     // upper center: sky replaced with bright blue sky dome
        var borderPx = pixels[30 * 64 + 8];  // just above dilated green tree border: stays blue sky, no green/dark halo
        var leafPx = pixels[34 * 64 + 8];    // green canopy strip: stays bright green with no dark bleed
        var worldL = pixels[56 * 64 + 8];    // lower left: red Dota world geometry (exact sRGB)
        var worldR = pixels[56 * 64 + 56];   // lower right: yellow Dota world geometry (proves X axis not mirrored)
        var handPx = pixels[32 * 64 + 32];   // dead center: blue foreground cube over world
        Check(skyPx.b > skyPx.r && skyPx.b > 110, $"single-layer shader replaces sky void with 3D sky ({skyPx.r},{skyPx.g},{skyPx.b})");
        Check(borderPx.b > borderPx.r && borderPx.b > 130 && borderPx.g < 225, $"dilated tree border produces clean sky with no dark or green halo ({borderPx.r},{borderPx.g},{borderPx.b})");
        Check(leafPx.g > 175 && leafPx.r < 90, $"tree foliage stays vivid and crisp near sky silhouette ({leafPx.r},{leafPx.g},{leafPx.b})");
        Check(worldL.r > 210 && worldL.g < 35 && worldL.b < 35, $"single-layer shader projects lower-left sRGB ({worldL.r},{worldL.g},{worldL.b})");
        Check(worldR.r > 210 && worldR.g > 200 && worldR.b < 35, $"single-layer shader projects lower-right unmirrored ({worldR.r},{worldR.g},{worldR.b})");
        Check(handPx.b > 180 && handPx.r < 90, $"foreground hands/weapons draw cleanly over world ({handPx.r},{handPx.g},{handPx.b})");
    });

    [StructLayout(LayoutKind.Sequential)]
    struct Desc { public uint Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public nint Data; public uint Row, Depth; }

    // Copies a rectangle of one eye to the CPU as RGBA.
    static byte[] Read(nint texture, int eye, int x, int y, int w, int h)
    {
        nint device = Backend.D3D11.D3DDevice, context = Capture.ImmediateContext();
        var desc = new Desc { Width = (uint)w, Height = (uint)h, Mips = 1, Array = 1, Format = 28, Samples = 1, Usage = 3, Cpu = 0x20000 };
        nint staging = 0;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, Desc*, nint, nint*, int>)(*(nint**)device)[5])(device, &desc, 0, &staging));
        try
        {
            int* box = stackalloc int[] { x, y, 0, x + w, y + h, 1 };
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, int*, void>)(*(nint**)context)[46])
                (context, staging, 0, 0, 0, 0, texture, (uint)eye, box);
            Mapped mapped;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Mapped*, int>)(*(nint**)context)[14])
                (context, staging, 0, 1, 0, &mapped));
            var pixels = new byte[w * h * 4];
            for (int row = 0; row < h; row++) Marshal.Copy(mapped.Data + row * (int)mapped.Row, pixels, row * w * 4, w * 4);
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)(*(nint**)context)[15])(context, staging, 0);
            return pixels;
        }
        finally
        {
            Marshal.Release(staging);
            Marshal.Release(context);
        }
    }

    static void Offscreen(Action action, LogLevel log = LogLevel.Warning)
    {
        Check(SK.Initialize(new SKSettings { appName = "Eye checks", mode = AppMode.Offscreen,
            noFlatscreenFallback = true, logFilter = log }), "D3D11");
        try { action(); }
        finally { SK.Shutdown(); }
    }

    // A stand-in process shares pairs whose color is their frame id, under GPU load.
    public static void Transport(string standIn) => Offscreen(() =>
    {
        using var bridge = new NativePoseBridge();
        using var pairs = new EyePairs(bridge, Backend.D3D11.D3DDevice);
        using var game = Process.Start(new ProcessStartInfo(Path.GetFullPath(standIn), "6") { RedirectStandardOutput = true, UseShellExecute = false })!;
        var clock = Stopwatch.StartNew();
        ulong last = 0, sent = 0;
        int taken = 0, wrong = 0;
        var delays = new List<double>();
        var sentAt = new Dictionary<ulong, double>();
        double next = 0;
        // Look for pairs all the time: a reader that ignores the fence then catches the GPU in the middle of a pair.
        while (clock.Elapsed.TotalSeconds < 4)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (now >= next)
            {
                sent = bridge.Publish(default, default, 100, 1);
                sentAt[sent] = now;
                next = now + 11;
            }
            if (!pairs.TryTake(last, out nint texture, out ulong id)) continue;
            taken++;
            delays.Add(clock.Elapsed.TotalMilliseconds - sentAt[id]);
            if (id <= last) wrong++;
            last = id;
            for (int eye = 0; eye < 2; eye++)
            {
                var pixel = Read(texture, eye, 320, 240, 1, 1);
                var sky = Read(texture, eye, 320, 10, 1, 1);
                var border = Read(texture, eye, 320, 63, 1, 1);
                if (pixel[0] != (byte)id || pixel[1] != (byte)(id >> 8) || pixel[2] != (eye == 1 ? 255 : 0) || pixel[3] != 255) wrong++;
                if (sky[3] != 0) wrong++;
                // Row 63 borders solid row 64: black sky void must be replaced by dilated solid RGB with sentinel alpha ~15.
                if (border[0] != (byte)id || border[1] != (byte)(id >> 8) || border[2] != (eye == 1 ? 255 : 0) || Math.Abs(border[3] - 15) > 1) wrong++;
            }
        }
        bridge.Idle();
        game.WaitForExit(5000);
        delays.Sort();
        Console.WriteLine($"     sent {sent}, taken {taken}, wrong {wrong}, pose to pair p50 {delays.ElementAtOrDefault(delays.Count / 2):F1} ms, game {game.StandardOutput.ReadToEnd().Trim()}");
        Check(bridge.Hooked && pairs.Width == 640 && pairs.Height == 480, "the game answers and shares its eye size");
        Check(taken > 100 && wrong == 0, "every pair shows the pose it is labelled with");
    });

    static void Save(string path, byte[] rgba, int width, int height)
    {
        using var file = new BinaryWriter(File.Create(path));
        file.Write("BM"u8);
        file.Write(54 + rgba.Length); file.Write(0); file.Write(54);
        file.Write(40); file.Write(width); file.Write(-height); file.Write((short)1); file.Write((short)32);
        file.Write(new byte[24]);
        for (int i = 0; i < rgba.Length; i += 4) file.Write((ReadOnlySpan<byte>)[rgba[i + 2], rgba[i + 1], rgba[i], 255]);
    }

    static float[] Gray(byte[] rgba) => Enumerable.Range(0, rgba.Length / 4).Select(i => rgba[i * 4] * .3f + rgba[i * 4 + 1] * .6f + rgba[i * 4 + 2] * .1f).ToArray();

    // Pixels that the center of a moved to in b, searched along one axis.
    static float Shift(float[] a, float[] b, int size, bool vertical, int reach)
    {
        int half = size / 6, middle = size / 2;
        var cost = new double[2 * reach + 1];
        for (int s = -reach; s <= reach; s++)
            for (int y = middle - half; y < middle + half; y += 2)
                for (int x = middle - half; x < middle + half; x += 2)
                    cost[s + reach] += Math.Abs(a[y * size + x] - b[(vertical ? y + s : y) * size + (vertical ? x : x + s)]);
        int best = Array.IndexOf(cost, cost.Min());
        if (best == 0 || best == 2 * reach) return best - reach;
        double l = cost[best - 1], c = cost[best], r = cost[best + 1];
        return (float)(best - reach + (l - r) / (2 * (l - 2 * c + r)));
    }

    // The isolated Dota copy must be on the map. Checks the field of view, the labels of the pairs, and the rate.
    // Then looks around for the given seconds: a resource that the game frees twice hangs it only after a while.
    public static void Live(string folder, int soak) => Offscreen(() =>
    {
        Directory.CreateDirectory(folder);
        using var link = new Workshop();
        var state = link.ConnectAddon();
        if (!state.Eye) link.Send("view");
        var wait = Stopwatch.StartNew();
        while (link.Poll() is not { Eye: true } && wait.Elapsed.TotalSeconds < 5) Thread.Sleep(50);
        Thread.Sleep(1000);
        using var bridge = new NativePoseBridge();
        using var pairs = new EyePairs(bridge, Backend.D3D11.D3DDevice);
        // Dota stops drawing behind other windows.
        using var screen = new Capture(Capture.GameWindow());
        screen.Focus();
        (float X, float Y) need = (1.25f, 1.15f);
        const float half = .032f * Look.UnitsPerMeter;
        ulong last = 0;

        ulong Send(float yaw, float pitch)
        {
            float a = yaw * MathF.PI / 180;
            var left = new NativeEyeSlot { OffsetX = -MathF.Sin(a) * half, OffsetY = MathF.Cos(a) * half, PitchDeg = pitch, YawDeg = yaw };
            var right = left with { OffsetX = -left.OffsetX, OffsetY = -left.OffsetY };
            return bridge.Publish(left, right, need.X, need.Y);
        }

        // Runs poses at 90 Hz and hands every new pair to the callback.
        void Run(double seconds, Func<ulong, (float Yaw, float Pitch)> pose, Action<ulong, nint> seen)
        {
            ulong first = 0;
            var clock = Stopwatch.StartNew();
            long next = 0;
            ulong n = last + 1;
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                while (clock.Elapsed.TotalMilliseconds < next * 1000.0 / 90) Thread.Sleep(0);
                next++;
                _ = link.Poll();
                n = Send(pose(n + 1).Yaw, pose(n + 1).Pitch);
                if (first == 0) first = n;
                if (pairs.TryTake(Math.Max(last, first - 1), out nint texture, out ulong id)) { last = id; seen(id, texture); }
            }
        }

        const int size = 480;
        float[] Center(nint texture, int eye) => Gray(Read(texture, eye, (pairs.Width - size) / 2, (pairs.Height - size) / 2, size, size));
        (float[] Left, float[] Right) Hold(float yaw, float pitch, string? name = null)
        {
            (float[], float[]) result = ([], []);
            Run(1, _ => (yaw, pitch), (_, texture) =>
            {
                result = (Center(texture, 0), Center(texture, 1));
                if (name == null) return;
                Save(Path.Combine(folder, name + "-left.bmp"), Read(texture, 0, 0, 0, pairs.Width, pairs.Height), pairs.Width, pairs.Height);
                Save(Path.Combine(folder, name + "-right.bmp"), Read(texture, 1, 0, 0, pairs.Width, pairs.Height), pairs.Width, pairs.Height);
                name = null;
            });
            Check(result.Item1.Length > 0, $"pairs arrive at yaw {yaw} pitch {pitch}");
            return result;
        }

        var still = Hold(45, 12, "world");
        Console.WriteLine($"     eye {pairs.Width}x{pairs.Height}");
        // Turning left moves the picture right. Looking down moves it up.
        float turned = Shift(still.Left, Hold(48, 12).Left, size, false, 90), tilted = Shift(still.Left, Hold(45, 15).Left, size, true, 90);
        var (tanX, tanY) = WorldLayer.Fit(need, pairs.Width, pairs.Height);
        float wantX = pairs.Width / 2f / tanX * MathF.Tan(3 * MathF.PI / 180), wantY = -pairs.Height / 2f / tanY * MathF.Tan(3 * MathF.PI / 180);
        Console.WriteLine($"     3 degrees of yaw: {turned:F1} px, expected {wantX:F1}. Pitch: {tilted:F1} px, expected {wantY:F1}");

        // Odd and even poses look in different directions. A pair with a neighbor's label shows the wrong one.
        var other = Hold(75, 12);
        int count = 0, wrong = 0;
        var gaps = new List<double>();
        var stamp = Stopwatch.StartNew();
        static double Distance(float[] a, float[] b) => a.Zip(b, (p, q) => Math.Abs(p - q)).Average();
        Run(5, n => (n % 2 == 0 ? 45 : 75, 12), (id, texture) =>
        {
            gaps.Add(stamp.Elapsed.TotalMilliseconds);
            stamp.Restart();
            var seen = Center(texture, 0);
            bool even = Distance(seen, still.Left) < Distance(seen, other.Left);
            count++;
            if (count > 5 && even != (id % 2 == 0)) wrong++;
        });
        gaps.Sort();
        var telemetry = bridge.Telemetry;
        Console.WriteLine($"     {count} pairs in 5 s, {wrong} mislabelled, gap p50 {gaps[gaps.Count / 2]:F1} ms p95 {gaps[gaps.Count * 95 / 100]:F1} ms, pose to present p50 {telemetry.P50PoseToPresentUs / 1000.0:F1} ms p95 {telemetry.P95PoseToPresentUs / 1000.0:F1} ms");
        int soaked = 0;
        double longest = 0;
        stamp.Restart();
        Run(soak, n => (45 + n % 1440 / 4f, 12 + 20 * MathF.Sin(n / 60f)), (_, _) =>
        {
            longest = Math.Max(longest, stamp.Elapsed.TotalMilliseconds);
            stamp.Restart();
            soaked++;
        });
        longest = Math.Max(longest, stamp.Elapsed.TotalMilliseconds);
        Console.WriteLine($"     {soaked} pairs in {soak} s, longest gap {longest:F0} ms");
        bridge.Idle();
        link.Send("view");
        Thread.Sleep(200);
        // Both results matter for one restart of the game, so fail only after all measurements.
        Check(soaked > soak * 40 && longest < 1000, "the game keeps rendering both eyes");
        Check(count > 100 && wrong == 0, "every live pair shows the pose it is labelled with");
        Check(Math.Abs(turned - wantX) < 1.5f && Math.Abs(tilted - wantY) < 1.5f, "the game renders the requested field of view");
    });
}
