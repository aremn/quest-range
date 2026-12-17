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
        var p = new QuestRange.Panel(new Vec3(0,0,-2), Vec3.Right, Vec3.Forward, 4, 2);
        Check(p.Intersect(Vec3.Zero, Vec3.Forward) is { x: .5f, y: .5f }, "center ray");
        Check(p.Intersect(Vec3.Zero, new Vec3(-2,1,-2)) is { x: 0, y: 0 }, "upper left");
        Check(p.Intersect(Vec3.Zero, -Vec3.Forward) == null && p.Intersect(Vec3.Zero, new Vec3(3,1,-2)) == null, "offscreen");
        var frame = Workshop.Frame("view", 0xd4);
        Check(Encoding.ASCII.GetString(frame, 0, 4) == "CMND" && BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(6)) == frame.Length
              && frame[5] == 0xd4 && Encoding.ASCII.GetString(frame,12,frame.Length-12) == "quest_range view\0", "VConsole packet");
        if (args is ["--capture"]) TestCapture();
        if (args is ["--game"]) TestGame();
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
