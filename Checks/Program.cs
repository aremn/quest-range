using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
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
        TestSetup();
        var b = new Bow();
        bool Draw(bool shoulder, float length, bool rapid = false)
        {
            b.Step(1, shoulder, shoulder ? .55f : .12f, rapid);
            b.Step(1, false, .12f, rapid);
            b.Step(1, false, length, rapid);
            return b.Step(0, false, length, rapid);
        }
        Check(!Draw(false, .5f), "no arrow without quiver");
        Check(!Draw(true, .24f), "short draw rejected");
        Check(Draw(true, .50f), "full draw fires");
        Check(!b.Step(0, false, .52f, false), "no repeat");
        Check(Draw(false, .23f, true), "rapid short draw");
        b.Step(1, true, .6f, false);
        b.Step(1, false, .1f, false);
        b.Step(1, false, .5f, false);
        b.Reset();
        Check(!b.Step(0, false, .53f, false), "tracking loss cancels");
        var p = new QuestRange.Panel(new Vec3(0,0,-2), Vec3.Right, Vec3.Up, Vec3.Forward, 4, 2);
        Check(p.Intersect(Vec3.Zero, Vec3.Forward) is { x: .5f, y: .5f }, "center ray");
        Check(p.Intersect(Vec3.Zero, new Vec3(-2,1,-2)) is { x: 0, y: 0 }, "upper left");
        Check(p.Intersect(Vec3.Zero, -Vec3.Forward) == null && p.Intersect(Vec3.Zero, new Vec3(3,1,-2)) == null, "offscreen");
        var frame = Workshop.Frame("view", 0xd4);
        Check(Encoding.ASCII.GetString(frame, 0, 4) == "CMND" && BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(6)) == frame.Length
              && frame[5] == 0xd4 && Encoding.ASCII.GetString(frame,12,frame.Length-12) == "quest_range view\0", "VConsole packet");
        Check(Workshop.Parse("QUEST_RANGE 77 1 0 12 2 8", 77) == new State(true, 0, 12, Kind.Blade, 8)
              && Workshop.Parse("QUEST_RANGE 77 0 3 0 1 6", 77) is { Eye: false, Rapid: 3, Kind: Kind.Bow, Hero: 6 }, "ping reply");
        Check(Workshop.Parse("QUEST_RANGE 76 1 0 12 2 8", 77) == null && Workshop.Parse("QUEST_RANGE 77 1 0 12", 77) == null
              && Workshop.Parse("QUEST_RANGE 77 2 0 0 0 0", 77) == null && Workshop.Parse("QUEST_RANGE 77 1 0 0 3 8", 77) == null,
              "stale or malformed reply ignored");
        Check(Stage.Stick(new Controller { stick = new Vec2(.8f, .5f) }) is { x: -.8f, y: .5f }, "stick X mirrored, Y kept");
        TestLook();
        TestSwing();
        if (args is ["--capture"]) TestCapture();
        if (args is ["--game"]) TestGame();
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
        var level = look.Place(0, Look.Level, 2);
        Check(Near(level.Center, new Vec3(0, 1.48f, -1.8f)) && Near(level.Right, Vec3.Right) && Near(level.Up, Vec3.Up)
              && Near(level.Height, Look.Width / 2), "level screen ahead");
        var left = look.Place(90, Look.Level, 2);
        Check(Near(left.Center, new Vec3(-1.8f, 1.48f, 0)) && Near(left.Forward, new Vec3(-1, 0, 0)), "screen follows yaw left");
        var low = look.Place(0, Look.Level + 30, 2);
        Check(low.Center.y < 1.6f - .8f && Near(Vec3.Dot(low.Forward, low.Up), 0) && low.Intersect(new Vec3(0, 1.6f, 0), low.Forward) is { x: .5f },
              "screen tilts with pitch");

        Check(look.Step(Vec3.Forward, 0) == null, "no command while still");
        Check(look.Step(new Vec3(-1, 0, -1), 1) == "look 45.0 8.0", "look command");
        Check(look.Step(new Vec3(-1, 0, 0), 1.01) == null, "look rate limited");
        Check(Near(look.Follow(1.05, 2).Center, level.Center), "screen waits for the frame");
        Check(Near(look.Follow(1 + Look.Lag + .01, 2).Center, look.Place(45, Look.Level, 2).Center), "screen catches up after lag");
    }

    static void TestSwing()
    {
        var swing = new Swing(Swing.Blade);
        float dt = 1 / 72f;
        var at = Vec3.Zero;
        bool Move(float speed) { at += Vec3.Right * speed * dt; return swing.Step(at, dt); }
        Check(!Move(0) && !Move(1) && !Move(2), "slow motion ignored");
        Check(!Move(9) && !Move(.5f), "single tracking jump ignored");
        Check(!Move(5) && Move(5) && !Move(5) && !Move(5), "fast swing strikes once");
        Check(!Move(.2f) && !Move(5) && Move(5), "rest re-arms");
        swing.Reset();
        Check(!swing.Step(new Vec3(4, 0, 0), dt) && !swing.Step(Vec3.Zero, dt) && swing.Speed > Swing.Blade, "reset needs two fast frames");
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

    static void TestCapture()
    {
        using var window = new Form { Width = 224, Height = 128, FormBorderStyle = FormBorderStyle.None,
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
            Check(match, "WGC to SK texture center pixel BGRA");
        }
        finally { SK.Shutdown(); }
    }
}
