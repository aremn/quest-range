using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using QuestRange;
using StereoKit;

static class Checks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--stereo", var output]) { StereoProbe.Run(output); return; }
        if (args is ["--hands", var path]) { TestHands(path); return; }
        if (args is ["--stage2-live", var secondsArg]) { TestStage2Live(int.Parse(secondsArg)); return; }
        if (args is ["--stage3-live", var s3Sec]) { TestStage3Live(int.Parse(s3Sec), 0.064f); return; }
        if (args is ["--stage3-live", var s3Sec2, var s3Ipd]) { TestStage3Live(int.Parse(s3Sec2), float.Parse(s3Ipd, System.Globalization.CultureInfo.InvariantCulture)); return; }
        TestSetup();
        var b = new Bow();
        bool Draw(bool shoulder, float length, bool rapid = false)
        {
            b.Step(1, shoulder, shoulder ? .55f : .12f, rapid, !shoulder);
            b.Step(1, false, .12f, rapid, true);
            b.Step(1, false, length, rapid, false);
            return b.Step(0, false, length, rapid, false);
        }
        Check(Draw(false, .5f), "direct draw without quiver");
        Check(Bow.AtString(Vec3.Zero, Vec3.Forward, Vec3.Forward)
            && !Bow.AtString(Vec3.Zero, Vec3.Forward, Vec3.Right * .4f), "grab zone includes visible string");
        b.Step(1, false, .5f, false, false);
        Check(!b.Step(0, false, .5f, false, false), "no shot without touching string");
        Check(!Draw(true, .24f), "short draw rejected");
        Check(Draw(true, .50f), "full draw fires");
        Check(!b.Step(0, false, .52f, false, false), "no repeat");
        Check(Draw(false, .23f, true), "rapid short draw");
        b.Step(1, false, .25f, true, true);
        Check(!b.Step(0, false, .25f, true, true), "grabbing a braced string alone cannot fire");
        b.Step(1, true, .6f, false, false);
        b.Step(1, false, .1f, false, true);
        Check(!b.Primed, "bow not primed before draw threshold");
        b.Step(1, false, .5f, false, false);
        Check(b.Primed, "bow primed at full draw");
        b.Reset();
        Check(!b.Primed && !b.Step(0, false, .53f, false, false), "tracking loss cancels");
        var p = new QuestRange.Panel(new Vec3(0,0,-2), Vec3.Right, Vec3.Up, Vec3.Forward, 4, 2);
        Check(p.Intersect(Vec3.Zero, Vec3.Forward) is { x: .5f, y: .5f }, "center ray");
        Check(p.Intersect(Vec3.Zero, new Vec3(-2,1,-2)) is { x: 0, y: 0 }, "upper left");
        Check(p.Intersect(Vec3.Zero, -Vec3.Forward) == null && p.Intersect(Vec3.Zero, new Vec3(3,1,-2)) == null, "offscreen");
        var frame = Workshop.Frame("view", 0xd4);
        Check(Encoding.ASCII.GetString(frame, 0, 4) == "CMND" && BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(6)) == frame.Length
              && frame[5] == 0xd4 && Encoding.ASCII.GetString(frame,12,frame.Length-12) == "quest_range view\0", "VConsole packet");
        Check(Workshop.Parse("QUEST_RANGE 77 1 0 12 2 8 250 250 Free Attack 270", 77)
              is { Eye: true, Cooldown: 12, Kind: Kind.Blade, Hero: 8, Attack.WaitMs: 250, Yaw: 270 }
              && Workshop.Parse("QUEST_RANGE 77 0 3 0 1 6 0 0 Free Idle 0", 77) is { Eye: false, Rapid: 3, Kind: Kind.Bow, Hero: 6 }, "ping reply");
        Check(Workshop.Parse("QUEST_RANGE 76 1 0 12 2 8 0 0 Free Idle 0", 77) == null && Workshop.Parse("QUEST_RANGE 77 1 0 12", 77) == null
              && Workshop.Parse("QUEST_RANGE 77 2 0 0 0 0 0 0 Free Idle 0", 77) == null
              && Workshop.Parse("QUEST_RANGE 77 1 0 0 3 8 0 0 Free Idle 0", 77) == null
              && Workshop.Parse("QUEST_RANGE 77 1 0 0 2 8 100 0 Free Attack 0", 77) == null
              && Workshop.Parse("QUEST_RANGE 77 1 0 0 2 8 0 0 Free Idle", 77) == null
              && Workshop.Parse("QUEST_RANGE 77 1 0 0 2 8 0 0 Free Idle 360", 77) == null,
              "stale or malformed reply ignored");
        var attack = new Attack(1250, 1500, "Free", "Early", 1000);
        Check(attack.Label(1100) == "EARLY   1.15s" && attack.Remaining(2249) == 1
            && attack.Label(2250) == "READY", "attack timer advances and clears");
        Check((attack with { Lock = "Paused" }).Remaining(3000) == 1250
            && (attack with { Lock = "Disarmed" }).Label(3000) == "DISARMED"
            && (attack with { Result = "Miss" }).Label(3000) == "NO TARGET", "pause and rejected attacks");
        Check(Stage.Stick(new Controller { stick = new Vec2(.8f, .5f) }) is { x: -.8f, y: .5f }, "stick X mirrored, Y kept");
        TestLook();
        TestBlade();
        TestStamp();
        TestNativePoseBridge();
        if (args is ["--capture"]) TestCapture();
        if (args is ["--game"]) TestGame();
        if (args is ["--pose"]) TestPose();
        if (args is ["--shot", var png]) Shot(png);
        if (args is ["--view", var folder]) View(folder);
        if (args is ["--join"]) Join();
    }

    // Startup without a headset: wait for Dota and the forced hero, then bring the game window forward.
    static void TestHands(string folder)
    {
        Check(SK.Initialize(new SKSettings { appName = "Hero checks", mode = AppMode.Offscreen,
            noFlatscreenFallback = true, logFilter = LogLevel.Warning }), "D3D11");
        try
        {
            Renderer.EnableSky = false;
            Renderer.ClearColor = new Color(.09f, .12f, .16f);
            Renderer.SkyLight = SphericalHarmonics.FromLights([
                new SHLight { directionTo = new Vec3(-.4f, 1, .6f).Normalized, color = new Color(1.6f, 1.5f, 1.4f) },
                new SHLight { directionTo = new Vec3(.5f, -.3f, -.6f).Normalized, color = new Color(.35f, .45f, .6f) }
            ]);
            foreach (var hero in new[] { "juggernaut", "drow_ranger", "windrunner" })
            {
                var rig = new HeroRig(Path.Combine(folder, hero + ".glb"));
                Assets.BlockForPriority(int.MaxValue);
                bool sword = hero == "juggernaut";
                Check(sword ? rig.Tip.z < -.75f : rig.StringCenter.y > .1f, hero + " grip and endpoints");
                var l = new Pose(new Vec3(-.25f, -.08f, -.68f), Quat.FromAngles(73, 0, 0));
                var r = new Pose(new Vec3(.22f, -.12f, sword ? -.54f : -.35f), Quat.FromAngles(63, 18, 0));
                for (int i = 0; i < 8; i++)
                {
                    SK.Step(() =>
                    {
                        rig.Hands(l, r, new Pose(Vec3.Zero, Quat.Identity));
                        if (sword) rig.Sword(r);
                        else
                        {
                            rig.Bow(l, i is 0 or 7 ? null : r.position, false);
                            rig.Arrow(r.position, (l.position - r.position).Normalized);
                        }
                        if (i == 3) Renderer.Screenshot(Path.GetFullPath(Path.Combine(folder, "..", hero + ".png")),
                            new Vec3(0, .07f, .38f), new Vec3(0, .02f, -.6f), 900, 720, 84);
                    });
                }
            }
        }
        finally { SK.Shutdown(); }
    }

    static void Join()
    {
        string last = "";
        var timer = Stopwatch.StartNew();
        using var link = Workshop.Join(text =>
        {
            if (text != last) Console.WriteLine($"{timer.Elapsed.TotalSeconds,6:F1}s  {last = text}");
        });
        var state = link.Poll()!;
        Check(state.Hero == 8 && state.Kind == Kind.Blade, $"Juggernaut on the map after {timer.Elapsed.TotalSeconds:F0}s");
        Check(SK.Initialize(new SKSettings { appName = "Join check", mode = AppMode.Offscreen, noFlatscreenFallback = true }), "D3D11 init");
        try
        {
            using var capture = new Capture(Capture.GameWindow());
            capture.Focus();
            Thread.Sleep(300);
            Check(capture.Focused, "Dota window brought to the front");
        }
        finally { SK.Shutdown(); }
    }

    // Render what the headset shows, without a headset: first-person frames on their planes,
    // a sword in a synthetic right hand. Then turn the game camera 30 degrees left and look there.
    static void View(string folder)
    {
        using var link = new Workshop();
        var state = link.ConnectAddon();
        Check(SK.Initialize(new SKSettings { appName = "View check", mode = AppMode.Offscreen, noFlatscreenFallback = true }), "D3D11 init");
        bool entered = !state.Eye;
        try
        {
            using var capture = new Capture(Capture.GameWindow());
            var stage = new Stage(capture, link);
            var head = Input.Head;
            if (entered)
            {
                // The map view first, with the hero row under it.
                Run0(1.5, stage, link, capture);
                Run0(.1, stage, link, capture, () => Renderer.Screenshot(Path.Combine(folder, "view-map.png"),
                    head.position, head.position + head.Forward, 1280, 960, 100));
                link.Send("view");
            }
            var grip = new Pose(head.position + new Vec3(.22f, -.3f, -.3f), Quat.LookDir(new Vec3(-.25f, .55f, -1)));
            var bowLeft = new Controller { pose = new Pose(head.position + new Vec3(-.22f, -.12f, -.52f), Quat.LookDir(new Vec3(.05f, 1, -.08f))),
                aim = new Pose(head.position + new Vec3(-.22f, -.12f, -.52f), Quat.LookDir(Vec3.Forward)) };
            var bowRight = head.position + new Vec3(.12f, -.14f, -.22f);
            double updateMs = 0;
            int updateCalls = 0;
            void Run(double seconds, Action? extra = null)
            {
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed.TotalSeconds < seconds)
                {
                    SK.Step(() =>
                    {
                        var current = link.Poll()!;
                        var t0 = Stopwatch.GetTimestamp();
                        stage.Draw(current);
                        updateMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        updateCalls++;
                        if (!capture.Ready) return;
                        if (current.Eye) stage.DrawSword(grip, current.Attack);
                        extra?.Invoke();
                    });
                    Thread.Sleep(5);
                }
            }
            Run(2);
            Check(capture.Posed > 0, "first-person frames on screen");
            var ahead = head.position + head.Forward;
            Run(.02, () => Renderer.Screenshot(Path.Combine(folder, "view-ahead.png"), head.position, ahead, 1280, 960, 100));
            Run(.02, () =>
            {
                stage.DrawBow(bowLeft, bowRight);
                Renderer.Screenshot(Path.Combine(folder, "view-bow.png"), head.position, ahead, 1280, 960, 100);
            });
            var left = head.position + Quat.FromAngles(0, 30, 0) * head.Forward;
            float body = link.Poll()!.Yaw;
            link.Send(FormattableString.Invariant($"look {(body + 30) % 360:F1} 8.0"));
            Run(1, null);
            Run(.02, () => Renderer.Screenshot(Path.Combine(folder, "view-left30.png"), head.position, left, 1280, 960, 100));
            Run(.2);
            Console.WriteLine($"Saved views in {folder}, newest pose {capture.Frames().First().Pose}, body yaw {body}, Stage.Draw avg {updateMs / Math.Max(1, updateCalls):F2}ms");
        }
        finally
        {
            if (entered && link.Poll()?.Eye == true) link.Send("view");
            SK.Shutdown();
        }
    }

    static void Run0(double seconds, Stage stage, Workshop link, Capture capture, Action? extra = null)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < seconds)
        {
            SK.Step(() =>
            {
                var current = link.Poll()!;
                stage.Draw(current);
                if (!capture.Ready) return;
                extra?.Invoke();
            });
            Thread.Sleep(5);
        }
    }

    static bool Near(float a, float b, float eps = .01f) => Math.Abs(a - b) < eps;
    static bool Near(Vec3 a, Vec3 b, float eps = .01f) => Vec3.Distance(a, b) < eps;

    static void TestLook()
    {
        var ahead = Vec3.Forward;
        Check(Near(Look.Yaw(ahead, new Vec3(-1, 0, 0)), 90) && Near(Look.Yaw(ahead, new Vec3(1, -.3f, 0)), -90)
              && Near(Look.Yaw(ahead, new Vec3(0, .2f, -1)), 0), "head yaw: left positive like Dota");
        var down = new Vec3(0, -MathF.Sin(20 * MathF.PI / 180), -MathF.Cos(20 * MathF.PI / 180));
        Check(Near(Look.CameraPitch(Vec3.Forward), Look.Level) && Near(Look.CameraPitch(down), Look.Level + 20)
              && Look.CameraPitch(new Vec3(0, 1, 0)) == Look.Lowest && Look.CameraPitch(new Vec3(0, -1, 0)) == Look.Highest,
              "head pitch drives camera pitch within limits");

        var look = new Look();
        Check(!look.Reset(new Pose(Vec3.Zero, Quat.FromAngles(-90, 0, 0))), "no anchor when looking straight down");
        Check(look.Reset(new Pose(new Vec3(0, 1.6f, 0), Quat.Identity)), "anchor on head");
        var level = look.Map(2);
        Check(Near(level.Center, new Vec3(0, 1.48f, -1.8f)) && Near(level.Right, Vec3.Right) && Near(level.Up, Vec3.Up)
              && Near(level.Height, Look.Width / 2), "level screen ahead");

        // The hero faces east (Dota yaw 270). The head looks along the anchor, then 45 degrees left.
        Check(look.Enter(new Pose(new Vec3(0, 1.6f, 0), Quat.Identity), 270), "first person anchored on gaze");
        Check(look.Step(Vec3.Forward, 0) == "look 270.0 8.0", "first look along the hero");
        Check(look.Step(Vec3.Forward, 1) == null, "no command while still");
        Check(look.Step(new Vec3(-1, 0, -1), 1) == "look 315.0 8.0", "look left raises yaw");
        Check(look.Step(new Vec3(-1, 0, 0), 1.01) == null, "look rate limited");
        foreach (int hz in new[] { 72, 90, 120 })
        {
            var moving = new Look();
            int sends = 0;
            for (int tick = 0; tick < hz; tick++)
            {
                float angle = tick * MathF.PI / (2 * hz);
                if (moving.Step(new Vec3(-MathF.Sin(angle), 0, -MathF.Cos(angle)), (double)tick / hz) != null)
                    sends++;
            }
            Check(sends == 60, $"{hz} Hz headset: {sends} look samples in one second");
        }
        look.Turn(1);
        Check(look.Body == 240 && look.Step(new Vec3(-1, 0, -1), 1.01) == "look 285.0 8.0", "snap turn lowers yaw and sends immediately");
        look.Recenter(new Pose(new Vec3(0, 1.6f, 0), Quat.LookDir(new Vec3(-1, 0, -1))));
        Check(Near(look.Body, 285) && look.Step(new Vec3(-1, 0, -1), 3) == null, "recenter keeps the camera");

        // Frames land where Dota rendered them. Yaw 285 is straight along the new anchor.
        var anchor = look.Anchor;
        Check(Near(look.Direction(285, 0), anchor) && Near(look.Direction(285, 90), -Vec3.Up)
              && Near(look.Direction(375, 0), Vec3.Cross(Vec3.Up, anchor)), "Dota angles to headset directions");
        var angles = look.Angles(look.Direction(300, 20));
        Check(Near(angles.Yaw, 300) && Near(angles.Pitch, 20), "headset direction back to Dota angles");
        // Bow aimed from chest height at a point straight ahead on the 3 m plane removes hand-to-eye parallax.
        var eyePos = new Vec3(0, 1.6f, 0);
        var targetOnScreen = eyePos + anchor * 3;
        var chestHand = eyePos + anchor * .5f - Vec3.Up * .3f;
        var hit = look.AimPoint(new FramePose(1, 285, 0, .5f), chestHand, targetOnScreen - chestHand, eyePos, 3);
        var aimAngles = look.Angles(hit - eyePos);
        Check(Near(hit, targetOnScreen, .02f) && Near(aimAngles.Yaw, 285, .1f) && Near(aimAngles.Pitch, 0, .1f),
            "bow aim removes hand-to-eye parallax");
        var sphereHit = look.AimPoint(null, chestHand, targetOnScreen - chestHand, eyePos, 3);
        Check(Near(sphereHit, targetOnScreen, .02f), "bow aim sphere fallback");
        // Body yaw 285: Dota forward (-sin, cos). A meter ahead and a meter up.
        var dota = look.ToDota(anchor + Vec3.Up);
        float bRad = 285 * MathF.PI / 180;
        Check(Near(dota, new Vec3(-MathF.Sin(bRad), MathF.Cos(bRad), 1) * Look.UnitsPerMeter, .05f), "headset offset to Dota units");
        var place = look.Place(new FramePose(1, 285, 0, .5f), new Vec3(0, 1.6f, 0), 3);
        Check(Near(place.Transform(new Vec3(0, 0, -1)), new Vec3(0, 1.6f, 0) + anchor * 3)
              && Near(place.Transform(new Vec3(.5f, 0, -1)), new Vec3(0, 1.6f, 0) + anchor * 3 - Vec3.Cross(Vec3.Up, anchor) * 3),
              "frame plane: center ahead, right edge at the projection width");
    }

    static void TestBlade()
    {
        var blade = new Blade();
        float dt = 1 / 72f;
        var at = Vec3.Zero;
        bool Move(float speed) { at += Vec3.Right * speed * dt; return blade.Step(at, at + Vec3.Forward, dt, out _, out _); }
        Check(!Move(0) && !Move(1) && !Move(2), "slow motion ignored");
        Check(!Move(9) && !Move(.5f), "single tracking jump ignored");
        Check(!Move(5) && Move(5) && blade.Id == 1 && Move(5) && Move(2) && blade.Id == 1, "swing holds one id");
        Check(!Move(.5f) && !Move(.2f) && !Move(5) && Move(5) && blade.Id == 2, "rest starts a new swing");
        blade.Step(at, at, dt, out var lastHilt, out _);
        Check(Near(lastHilt, at), "previous blade reported for the sweep");
        blade.Reset();
        Check(!blade.Step(new Vec3(4, 0, 0), Vec3.Zero, dt, out _, out _) && !blade.Active, "reset needs a fresh start");
    }

    // Paint a stamp the way Panorama does and decode it.
    static Color32[] Stamp(int seq, float yaw, float pitch, float focal, int width)
    {
        var bits = new List<int>();
        void Put(int value, int count) { for (int i = 0; i < count; i++) bits.Add(value >> i & 1); }
        Put(seq, 8);
        Put((int)MathF.Round(yaw / 360 * 4096) & 4095, 12);
        Put((int)MathF.Round((pitch + 40) * 4), 9);
        Put((int)MathF.Round(focal * 1024), 10);
        var digits = new List<int> { 5, 2 };
        for (int i = 0; i < 39; i += 3) digits.Add(bits[i] | bits[i + 1] << 1 | bits[i + 2] << 2);
        digits.Add(digits.Skip(2).Sum() & 7);
        var row = new Color32[width * 17 / 100];
        for (int x = 0; x < row.Length; x++)
        {
            int d = digits[Math.Min(15, x * 100 / width)];
            // BGRA bytes as Color32 reads the capture: r holds blue, b holds red.
            row[x] = new Color32((byte)((d & 1) * 255), (byte)((d >> 1 & 1) * 255), (byte)((d >> 2 & 1) * 255), 255);
        }
        return row;
    }

    static void TestStamp()
    {
        var row = Stamp(201, 287.5f, 14.25f, .493f, 1900);
        Check(FramePose.Decode(row, 1900) is { Seq: 201 } pose && Near(pose.Yaw, 287.5f, .1f) && Near(pose.Pitch, 14.25f)
              && Near(pose.Focal, .493f, .001f), "pose stamp decoded");
        row[(2 * 7 + 1) * 1900 / 200] = new Color32(255, 0, 255, 255);
        Check(FramePose.Decode(row, 1900) == null, "checksum rejects a flipped digit");
        row = Stamp(1, 0, 8, .5f, 1900);
        row[(2 * 3 + 1) * 1900 / 200].g = 128;
        Check(FramePose.Decode(row, 1900) == null, "blended cell rejected");
        Check(FramePose.Decode(new Color32[400], 1900) == null, "plain frame has no pose");
    }

    static void TestSetup()
    {
        var temp = Directory.CreateTempSubdirectory("quest-range-");
        try
        {
            var steam = temp.FullName;
            var library = Path.Combine(steam, "Игры Steam");
            var apps = Path.Combine(library, "steamapps");
            string game = Path.Combine(apps, "common", "dota 2 beta");
            var bin = Directory.CreateDirectory(Path.Combine(game, "game", "bin", "win64"));
            string exe = Path.Combine(bin.FullName, "dota2.exe");
            File.WriteAllText(exe, "original");
            var main = Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
            string PathLine(string path) => "\"path\"\t\"" + path.Replace("\\", "\\\\") + "\"\r\n";
            File.WriteAllText(Path.Combine(main.FullName, "libraryfolders.vdf"), PathLine(steam) + PathLine(library));
            Check(Setup.FindDota(steam) == null, "no manifest, no installation");
            File.WriteAllText(Path.Combine(apps, "appmanifest_570.acf"), "\"installdir\" \"dota 2 beta\"\r\n");
            Check(Setup.FindDota(steam) == game, "secondary Steam library with spaces and Unicode");
            string other = Path.Combine(temp.FullName, "other");
            Directory.CreateDirectory(Path.Combine(other, "content", "dota_addons", "quest_range"));
            bool refused = false;
            try { Setup.PrepareAddon(other); }
            catch (IOException) { refused = true; }
            Check(refused && !Directory.Exists(Path.Combine(other, "game")), "unmanaged addon left untouched");
            Check(Setup.PrepareAddon(game), "clean install requires compilation");
            foreach (var path in Setup.Files)
                Check(new FileInfo(Path.Combine(game, path)).Length > 0, "embedded " + Path.GetFileName(path));
            Check(Setup.PrepareAddon(game), "missing compiled files require compilation");
            foreach (var output in new[] { @"layout\custom_game\custom_ui_manifest.vxml_c",
                @"layout\custom_game\quest_range.vxml_c", @"scripts\custom_game\quest_range.vjs_c" })
            {
                var file = Path.Combine(game, @"game\dota_addons\quest_range\panorama", output);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "fixture");
            }
            Check(!Setup.PrepareAddon(game), "repeat launch skips unchanged files");
            Check(File.ReadAllText(exe) == "original", "game executable unchanged");
        }
        finally { temp.Delete(true); }
    }

    // Luminance of a band across the lower middle of a frame, at half resolution.
    static float[] Band(Tex texture)
    {
        var pixels = texture.GetColorData<Color32>();
        int w = texture.Width, h = texture.Height;
        var band = new float[w / 2];
        for (int y = h * 55 / 100; y < h * 75 / 100; y += 4)
            for (int x = 0; x < band.Length; x++)
            {
                var c = pixels[y * w + 2 * x];
                band[x] += c.r + c.g + c.b;
            }
        return band;
    }

    // Horizontal shift in full-resolution pixels that best maps band a onto band b.
    static int Shift(float[] a, float[] b, int range)
    {
        int best = 0;
        double bestError = double.MaxValue;
        for (int d = -range; d <= range; d++)
        {
            double error = 0;
            int n = 0;
            for (int x = range; x < a.Length - range; x += 2)
            {
                error += Math.Abs(a[x] - b[x + d]);
                n++;
            }
            if (error / n < bestError) { bestError = error / n; best = d; }
        }
        return best * 2;
    }

    // Live check with a melee hero on the local map: the pose stamped on each frame must match
    // the view that Dota rendered. Step the camera yaw and compare the measured image shift
    // with the stamped yaw change, also against stamps one frame early or late.
    static void TestPose()
    {
        using var link = new Workshop();
        var state = link.ConnectAddon();
        Check(state.Kind == Kind.Blade, "melee hero selected");
        Check(SK.Initialize(new SKSettings { appName = "Pose check", mode = AppMode.Offscreen, noFlatscreenFallback = true }), "D3D11 init");
        bool entered = !state.Eye;
        try
        {
            using var capture = new Capture(Capture.GameWindow());
            if (entered) link.Send("view");
            var timer = Stopwatch.StartNew();
            while (link.Poll() is not { Eye: true } && timer.Elapsed.TotalSeconds < 3) { SK.Step(() => capture.Update()); Thread.Sleep(5); }
            float baseYaw = link.Poll()!.Yaw;
            var poses = new List<FramePose>();
            var bands = new List<float[]>();
            var times = new List<long>();
            int seen = 0;
            timer.Restart();
            double nextLook = 0;
            while (timer.Elapsed.TotalSeconds < 6)
            {
                double t = timer.Elapsed.TotalSeconds;
                if (t >= nextLook)
                {
                    // Hold each yaw for about a third of a second.
                    float yaw = baseYaw + ((int)(t * 3) % 2 == 0 ? 0 : 12);
                    link.Send(FormattableString.Invariant($"look {(yaw + 360) % 360:F1} 15.0"));
                    nextLook = t + .025;
                }
                SK.Step(() =>
                {
                    link.Poll();
                    capture.Update();
                    if (capture.Posed == seen) return;
                    seen = capture.Posed;
                    var frame = capture.Frames().First();
                    poses.Add(frame.Pose);
                    times.Add(frame.Time);
                    bands.Add(Band(frame.Texture));
                });
            }
            double seconds = (times[^1] - times[0]) / 1000.0;
            Console.WriteLine($"Posed frames read: {poses.Count} in {seconds:F1}s ({poses.Count / seconds:F0}/s), focal {poses[^1].Focal:F3}");
            Check(poses.Count > 60, "posed frames stream from first person");
            int width = capture.Texture.Width;
            double[] error = new double[3];
            int jumps = 0;
            for (int i = 2; i < poses.Count - 2; i++)
            {
                int measured = Shift(bands[i - 1], bands[i], 300);
                for (int k = -1; k <= 1; k++)
                {
                    float delta = Look.Delta(poses[i + k].Yaw, poses[i - 1 + k].Yaw) * MathF.PI / 180;
                    double predicted = width * poses[i].Focal * Math.Tan(delta);
                    error[k + 1] += Math.Abs(measured - predicted);
                }
                if (Math.Abs(Look.Delta(poses[i].Yaw, poses[i - 1].Yaw)) > 6) jumps++;
            }
            int pairs = poses.Count - 4;
            Console.WriteLine($"Yaw steps {jumps}. Mean shift error per pair: stamp one early {error[0] / pairs:F1}px, " +
                $"matched {error[1] / pairs:F1}px, one late {error[2] / pairs:F1}px");
            Check(jumps >= 6, "camera stepped while capturing");
            Check(error[1] < error[0] && error[1] < error[2] && error[1] / pairs < 12, "stamped pose matches the rendered view");
        }
        finally
        {
            if (entered && link.Poll()?.Eye == true) link.Send("view");
            SK.Shutdown();
        }
    }

    static void TestGame()
    {
        using var link = new Workshop();
        link.ConnectAddon();
        var window = Capture.GameWindow();
        Check(SK.Initialize(new SKSettings { appName = "Game check", mode = AppMode.Offscreen,
            noFlatscreenFallback = true }), "D3D11 init");
        try
        {
            using var capture = new Capture(window);
            int frames = 0;
            var timer = Stopwatch.StartNew();
            while (frames < 3 && timer.Elapsed.TotalSeconds < 5)
            {
                SK.Step(() => {
                    capture.Update();
                    link.Poll();
                    if (!capture.Ready) return;
                    var pixels = capture.Texture.GetColorData<Color32>();
                    int min = 255, max = 0;
                    for (int i = 0; i < pixels.Length; i += 503)
                    {
                        min = Math.Min(min, pixels[i].g);
                        max = Math.Max(max, pixels[i].g);
                    }
                    if (max - min > 60) frames++;
                });
                Thread.Sleep(30);
            }
            Check(frames == 3, $"Dota WGC {capture.Texture.Width} x {capture.Texture.Height}, nonblank readback");
        }
        finally { SK.Shutdown(); }
    }

    sealed class Pattern : Form
    {
        protected override bool ShowWithoutActivation => true;
        public int Exposure = -1;
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Exposure < 0) return;
            var row = Stamp(Exposure, 90, 10, .5f, Width);
            for (int x = 0; x < row.Length; x++)
            {
                var c = row[x];
                using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(c.b, c.g, c.r));
                e.Graphics.FillRectangle(brush, x, 0, 1, Math.Max(2, Height / 100));
            }
        }
    }

    // A test window with its own colour and a painted pose stamp goes through WGC into the frame history.
    static void TestCapture()
    {
        using var window = new Pattern { Width = 600, Height = 200, FormBorderStyle = FormBorderStyle.None,
            BackColor = System.Drawing.Color.FromArgb(15, 70, 228), ShowInTaskbar = false, Text = "Quest Range • WGC check" };
        window.Show();
        Application.DoEvents();
        Check(SK.Initialize(new SKSettings { appName = "Capture check", mode = AppMode.Offscreen,
            noFlatscreenFallback = true }), "D3D11 init");
        try
        {
            using var capture = new Capture(window.Handle);
            var timer = Stopwatch.StartNew();
            bool match = false;
            while (!match && timer.Elapsed.TotalSeconds < 4)
            {
                Application.DoEvents();
                SK.Step(() => {
                    capture.Update();
                    if (!capture.Ready) return;
                    var pixels = capture.Texture.GetColorData<Color32>();
                    var center = pixels[(capture.Texture.Height / 2) * capture.Texture.Width + capture.Texture.Width / 2];
                    match = Math.Abs(center.r - 228) < 4 && Math.Abs(center.g - 70) < 4 && Math.Abs(center.b - 15) < 4;
                });
                Thread.Sleep(16);
            }
            Check(match && capture.Posed == 0, "WGC to SK texture center pixel BGRA, no pose without a stamp");
            for (int i = 1; i < 40 && capture.Posed < 3; i++)
            {
                window.Exposure = i;
                window.Refresh();
                for (int j = 0; j < 4; j++)
                {
                    Application.DoEvents();
                    SK.Step(() => capture.Update());
                    Thread.Sleep(8);
                }
            }
            Check(capture.Posed >= 3 && capture.Frames().First().Pose is { Yaw: 90, Pitch: 10 }, "WGC frames carry the painted pose");
            var newest = capture.Frames().Take(2).ToArray();
            Check(newest[0].Pose.Seq != newest[1].Pose.Seq && newest[0].Texture != newest[1].Texture, "history keeps separate frames");
        }
        finally { SK.Shutdown(); }
    }

    // Save the current Dota viewport as PNG, for inspecting the camera without a headset.
    static void Shot(string png)
    {
        Check(SK.Initialize(new SKSettings { appName = "Shot", mode = AppMode.Offscreen, noFlatscreenFallback = true }), "D3D11 init");
        try
        {
            using var capture = new Capture(Capture.GameWindow());
            var timer = Stopwatch.StartNew();
            while (!capture.Ready && timer.Elapsed.TotalSeconds < 5) { SK.Step(() => capture.Update()); Thread.Sleep(10); }
            Check(capture.Ready, "frame captured");
            var tex = capture.Posed > 0 ? capture.Frames().First().Texture : capture.Texture;
            var pixels = tex.GetColorData<Color32>();
            using var bmp = new System.Drawing.Bitmap(tex.Width, tex.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, tex.Width, tex.Height),
                System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
            var bytes = new byte[pixels.Length * 4];
            for (int i = 0; i < pixels.Length; i++)
            {
                // Color32 holds the native BGRA order of the capture.
                bytes[i * 4] = pixels[i].r; bytes[i * 4 + 1] = pixels[i].g; bytes[i * 4 + 2] = pixels[i].b; bytes[i * 4 + 3] = 255;
            }
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            bmp.UnlockBits(data);
            bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine($"Saved {png} {tex.Width}x{tex.Height}" + (capture.Posed > 0 ? $" pose {capture.Frames().First().Pose}" : ""));
        }
        finally { SK.Shutdown(); }
    }

    static void TestNativePoseBridge()
    {
        var (p0, y0, r0) = NativePoseBridge.ToSource2Angles(0, 12, 0);
        var (p1, y1, _) = NativePoseBridge.ToSource2Angles(90, 25, 0);
        var (p2, y2, _) = NativePoseBridge.ToSource2Angles(270, 5, 0);
        Check(Math.Abs(p0 - 12) < 1e-4 && Math.Abs(y0 - 90) < 1e-4 && Math.Abs(r0) < 1e-4, "native bridge maps QR north(0) to Source2 yaw 90");
        Check(Math.Abs(p1 - 25) < 1e-4 && Math.Abs(y1 - 180) < 1e-4 && Math.Abs(p2 - 5) < 1e-4 && Math.Abs(y2) < 1e-4, "native bridge preserves CCW yaw convention");
        using var bridge = new NativePoseBridge(@"Local\QuestRangePoseRing_UnitTest");
        ulong fid = bridge.PublishMono(45, 15, 1.5f, 123456789, fovDeg: 95, active: true);
        Check(fid == 1, "native pose ring publishes monotonically");
        var (rx, ry, rz) = NativePoseBridge.Source2RightVector(0, 90, 0);
        Check(Math.Abs(rx - 1f) < 1e-4 && Math.Abs(ry) < 1e-4 && Math.Abs(rz) < 1e-4, "Source2 right vector at North(yaw=90) is +X East");
        ulong fid2 = bridge.PublishStereo(0, 12, 0, 123456790, ipdMeters: 0.064f, active: true);
        Check(fid2 == 2, "native stereo pose publishes monotonically");
        bridge.PublishMono(0, 0, 0, 0, active: false);
    }

    // Drives 90 Hz stereo poses (fixed steady angle so Left/Right BMPs can be pixel-diffed cleanly) into Local\QuestRangePoseRing_v1.
    static void TestStage3Live(int seconds, float ipdMeters)
    {
        using var link = new Workshop();
        var state = link.ConnectAddon();
        if (!state.Eye)
        {
            link.Send("view");
            var waitFp = Stopwatch.StartNew();
            while (waitFp.Elapsed.TotalSeconds < 5)
            {
                var s = link.Poll();
                if (s is { Eye: true }) { state = s; break; }
                Thread.Sleep(100);
            }
        }
        Check(state.Eye, "Stage 3 entered first-person eye anchor mode"); Thread.Sleep(800);

        using var bridge = new NativePoseBridge();
        var sw = Stopwatch.StartNew();
        int published = 0;
        long lastConsumed = 0;
        NativePoseTelemetry lastTel = default;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            bridge.PublishStereo(315f, 15f, 0f, Stopwatch.GetTimestamp(), ipdMeters: ipdMeters, active: true);
            published++;
            var tel = bridge.ReadTelemetry();
            if (tel.LastConsumedFrameId > (ulong)lastConsumed)
            {
                lastConsumed = (long)tel.LastConsumedFrameId;
                lastTel = tel;
            }
            Thread.Sleep(11);
        }
        bridge.PublishStereo(0, 0, 0, 0, active: false);
        Console.WriteLine($"STAGE3_LIVE ipd={ipdMeters:F3} published={published} consumedFrameId={lastTel.LastConsumedFrameId} activeMode={lastTel.ActiveMode} presents={lastTel.PresentCount} lastUs={lastTel.LastPoseToPresentUs} p50Us={lastTel.P50PoseToPresentUs} p95Us={lastTel.P95PoseToPresentUs}");
        Check(lastTel.ActiveMode == 3 && lastTel.LastConsumedFrameId > 0, "Dota consumed Stage 3 same-tick stereo poses");
    }

    // Drives 90 Hz head poses into Local\QuestRangePoseRing_v1 against a running isolated Dota copy and prints pose->Present latency.
    static void TestStage2Live(int seconds)
    {
        using var bridge = new NativePoseBridge();
        var sw = Stopwatch.StartNew();
        int published = 0;
        long lastConsumed = 0;
        NativePoseTelemetry lastTel = default;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            double t = sw.Elapsed.TotalSeconds;
            float yaw = (float)((90.0 + 45.0 * Math.Sin(t * 1.5)) % 360.0);
            float pitch = (float)(12.0 + 10.0 * Math.Sin(t * 2.1));
            float roll = (float)(3.0 * Math.Sin(t * 1.1));
            bridge.PublishMono(yaw, pitch, roll, Stopwatch.GetTimestamp(), active: true);
            published++;
            var tel = bridge.ReadTelemetry();
            if (tel.LastConsumedFrameId > (ulong)lastConsumed)
            {
                lastConsumed = (long)tel.LastConsumedFrameId;
                lastTel = tel;
            }
            Thread.Sleep(11); // ~90 Hz
        }
        bridge.PublishMono(0, 0, 0, 0, active: false);
        Console.WriteLine($"STAGE2_LIVE published={published} consumedFrameId={lastTel.LastConsumedFrameId} activeMode={lastTel.ActiveMode} presents={lastTel.PresentCount} lastUs={lastTel.LastPoseToPresentUs} p50Us={lastTel.P50PoseToPresentUs} p95Us={lastTel.P95PoseToPresentUs}");
        Check(lastTel.ActiveMode >= 2 && lastTel.LastConsumedFrameId > 0, "Dota consumed Stage 2 shared-memory poses");
    }
}
