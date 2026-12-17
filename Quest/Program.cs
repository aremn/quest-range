using StereoKit;
using System.Diagnostics;
using System.Text;

namespace QuestRange;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool interactive = args.Length == 0 && !Console.IsInputRedirected;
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
            if (args.Length == 0 || args is ["--check"])
            {
                // Resolve StereoKitC via the .NET bundle before SK.Initialize calls LoadLibraryW.
                Console.WriteLine($".NET    {Environment.Version}    StereoKit    {SK.VersionName}");
                if (args is ["--check"])
                {
                    if (!SK.Initialize(new SKSettings { appName = "Quest Range check", mode = AppMode.Offscreen,
                        noFlatscreenFallback = true, logFilter = LogLevel.Warning }))
                        throw new IOException("Не удалось запустить рендер StereoKit.");
                    try { Stage.StereoMaterial(); Console.WriteLine("StereoKit D3D11 + stereo shader    OK"); }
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
                    Console.WriteLine("Выбери Drow Ranger, Windranger или Juggernaut в Dota 2 и дождись появления на карте.");
                    Console.WriteLine("Затем нажми Enter в этом окне, чтобы включить VR.");
                    Console.ReadLine();
                }
                else Console.WriteLine("Dota 2 уже запущена. Проверяю подключение к quest_range.");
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
        try
        {
            using var link = new Workshop();
            link.ConnectAddon();
            nint window = Capture.GameWindow();
            if (args is ["--probe"])
            {
                Console.WriteLine($"Quest Range responded, Dota window {window}.");
                return 0;
            }
            var settings = new SKSettings {
                appName = "Quest Range", mode = AppMode.XR, noFlatscreenFallback = true,
                disableDesktopInputWindow = true, blendPreference = DisplayBlend.Opaque
            };
            if (!SK.Initialize(settings)) throw new IOException("OpenXR unavailable. Connect Quest Link or Steam Link first.");
            try
            {
                using var screen = new Capture(window);
                var stage = new Stage(screen, link);
                while (SK.Step(() =>
                {
                    var state = link.Poll();
                    screen.Update(state?.Eye == true);
                    if (screen.Ready && state != null) stage.Draw(state);
                })) { }
            }
            finally { SK.Shutdown(); }
            return 0;
        }
        catch (System.Net.Sockets.SocketException e)
        {
            throw new IOException("Нет соединения с Workshop Tools. Закрой обычную Доту и VConsole2, затем запусти Quest Range снова.", e);
        }
    }
}
