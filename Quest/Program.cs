using StereoKit;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;

namespace QuestRange;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool interactive = args.Length == 0 && !Console.IsInputRedirected && !Console.IsOutputRedirected;
        try
        {
            Console.WriteLine("QUEST RANGE   /   Dota 2 + Quest Link or Steam Link");
            if (args is ["--install" or "--start", ..] && args.Length <= 2)
            {
                if (Process.GetProcessesByName("dota2").Length > 0) throw new IOException("Сначала закрой Dota 2.");
                var path = Setup.Locate(args.ElementAtOrDefault(1), false);
                if (args[0] == "--start") Setup.Start(path);
                else Console.WriteLine(Setup.Install(path) ? "Quest Range installed." : "Quest Range up to date.");
                return 0;
            }
            // A desktop shortcut for the isolated copy must never start the Steam installation.
            if (args is ["--attach-copy", var copyRoot])
            {
                var rootPath = Path.GetFullPath(copyRoot);
                var exe = Path.Combine(rootPath, "game", "bin", "win64", "dota2.exe");
                if (rootPath.Contains("steamapps", StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(Path.Combine(rootPath, ".qr_isolated_copy"))
                    || Process.GetProcessesByName("dota2") is not [var game]
                    || !string.Equals(game.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Изолированная копия Dota 2 не запущена.");
                Setup.RequireXR(false);
                return RunVR(args);
            }
            if (args.Length == 0 || args is ["--check"])
            {
                // Resolve StereoKitC via the .NET bundle before SK.Initialize calls LoadLibraryW.
                Console.WriteLine($".NET    {Environment.Version}    StereoKit    {SK.VersionName}");
                if (args is ["--check"])
                {
                    if (!SK.Initialize(new SKSettings { appName = "Quest Range check", mode = AppMode.Offscreen,
                        noFlatscreenFallback = true, logFilter = LogLevel.Warning }))
                        throw new IOException("Не удалось запустить рендер StereoKit.");
                    try
                    {
                        Console.WriteLine("StereoKit D3D11    OK");
                        var heroes = Stage.LoadHeroes();
                        Assets.BlockForPriority(int.MaxValue);
                        Console.WriteLine($"VR models    {heroes.Count} loaded");
                    }
                    finally { SK.Shutdown(); }
                }
                string root = Setup.Locate(null, interactive);
                Setup.RequireXR(interactive);
                if (args is ["--check"]) return 0;
                if (Process.GetProcessesByName("dota2").Length == 0)
                {
                    Console.WriteLine("Проверяю файлы аддона...");
                    if (Setup.Install(root)) Console.WriteLine("Аддон установлен.");
                    Setup.Start(root);
                    Console.WriteLine("Запускаю Dota 2 с Juggernaut. Надевай шлем: картинка появится, когда герой выйдет на карту.");
                }
                else Console.WriteLine("Dota 2 уже запущена. Подключаюсь к quest_range.");
            }
            else if (args is not ["--probe"]) throw new ArgumentException("Unknown argument.");
            return RunVR(args);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            if (interactive)
            {
                Console.WriteLine("Нажми Enter для выхода.");
                Console.ReadLine();
            }
            return 1;
        }
    }

    static int RunVR(string[] args)
    {
        if (args is ["--probe"])
        {
            try
            {
                using var probe = new Workshop();
                probe.ConnectAddon();
                Console.WriteLine($"Quest Range responded, Dota window {Capture.GameWindow()}.");
                return 0;
            }
            catch (System.Net.Sockets.SocketException e)
            {
                throw new IOException("Нет соединения с Workshop Tools. Закрой обычную Доту и VConsole2, затем запусти Quest Range снова.", e);
            }
        }
        var settings = new SKSettings {
            appName = "Quest Range", mode = AppMode.XR, noFlatscreenFallback = true,
            disableDesktopInputWindow = true, blendPreference = DisplayBlend.Opaque
        };
        // The world layer has no depth. Keep the compositor from receiving depth for hands alone.
        Backend.OpenXR.ExcludeExt("XR_KHR_composition_layer_depth");
        if (!SK.Initialize(settings)) throw new IOException("OpenXR unavailable. Connect Quest Link or Steam Link first.");
        // The headset shows progress while Dota loads, so the player can put it on right away.
        string waiting = "LOADING DOTA";
        var join = Task.Run(() => Workshop.Join(text => waiting = text));
        Workshop? link = null;
        Capture? screen = null;
        Stage? stage = null;
        Exception? failure = null;
        // Dota raises its own windows while the hero spawns. Keep pulling the game forward for a few seconds.
        double focusUntil = 0, focusAt = 0;
        try
        {
            while (SK.Step(() =>
            {
                try
                {
                    if (stage == null)
                    {
                        if (!join.IsCompleted)
                        {
                            Say(waiting);
                            return;
                        }
                        link = join.GetAwaiter().GetResult();
                        screen = new Capture(Capture.GameWindow());
                        stage = new Stage(screen, link);
                        focusUntil = Time.Total + 10;
                        Console.WriteLine("VR включён.");
                    }
                    if (Time.Total < focusUntil && Time.Total >= focusAt && !screen!.Focused)
                    {
                        screen.Focus();
                        focusAt = Time.Total + .5;
                    }
                    var state = link!.Poll();
                    if (state != null) stage.Draw(state);
                }
                catch (Exception e)
                {
                    failure = e;
                    SK.Quit();
                }
            }) && failure == null) { }
        }
        finally
        {
            stage?.Dispose();
            screen?.Dispose();
            link?.Dispose();
            SK.Shutdown();
        }
        if (failure != null) ExceptionDispatchInfo.Throw(failure);
        return 0;
    }

    static void Say(string text)
    {
        var head = Input.Head;
        Text.Add(text, Matrix.TRS(head.position + head.Forward, Quat.LookAt(Vec3.Zero, -head.Forward, head.Up), 1));
    }
}
