using Microsoft.Win32;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace QuestRange;

static class Setup
{
    const string SteamKey = @"HKEY_CURRENT_USER\Software\Valve\Steam";
    const string Link = "https://www.meta.com/quest/setup/";
    internal static readonly string[] Files =
    [
        @"game\dota_addons\quest_range\addoninfo.txt",
        @"game\dota_addons\quest_range\scripts\vscripts\addon_game_mode.lua",
        @"game\dota_addons\quest_range\scripts\vscripts\vr_modifiers.lua",
        @"content\dota_addons\quest_range\panorama\layout\custom_game\custom_ui_manifest.xml",
        @"content\dota_addons\quest_range\panorama\layout\custom_game\quest_range.xml",
        @"content\dota_addons\quest_range\panorama\scripts\custom_game\quest_range.js"
    ];

    static string Bin(string root, string name) => Path.Combine(root, "game", "bin", "win64", name);
    static string Marker(string root, string tree) => Path.Combine(root, tree, "dota_addons", "quest_range", ".quest-range");

    // Steam lists the default library and all other drives in the same VDF.
    internal static string? FindDota(string steam)
    {
        var libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        foreach (var line in File.ReadLines(libraries))
        {
            var field = Regex.Match(line, """^\s*"path"\s+"([^"]+)"\s*$""");
            if (!field.Success) continue;
            string library = field.Groups[1].Value.Replace(@"\\", @"\");
            var apps = Path.Combine(library, "steamapps");
            var manifest = Path.Combine(apps, "appmanifest_570.acf");
            if (!File.Exists(manifest)) continue;
            var folder = Regex.Match(File.ReadAllText(manifest), """(?m)^\s*"installdir"\s+"([^"]+)"\s*$""");
            string name = folder.Groups[1].Value;
            if (!folder.Success || Path.GetFileName(name) != name || name is "." or "..")
                throw new InvalidDataException($"Некорректный installdir в {manifest}");
            string root = Path.GetFullPath(Path.Combine(apps, "common", name));
            if (File.Exists(Bin(root, "dota2.exe"))) return root;
        }
        return null;
    }

    static Exception Missing(string message, string url, bool interactive)
    {
        if (interactive)
        {
            Console.WriteLine(message);
            Console.WriteLine("Enter — открыть страницу установки. Esc — выйти.");
            if (Console.ReadKey(true).Key == ConsoleKey.Enter)
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        return new InvalidOperationException(message + Environment.NewLine + url);
    }

    internal static string Locate(string? customPath, bool interactive)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            throw new PlatformNotSupportedException("Нужна Windows 11 x64, версия 22H2 или новее.");
        string root;
        if (customPath != null) root = Path.GetFullPath(customPath);
        else
        {
            if (Registry.GetValue(SteamKey, "SteamPath", null) is not string steam || !File.Exists(Path.Combine(steam, "steam.exe")))
                throw Missing("Установи Steam и войди в аккаунт.", "https://store.steampowered.com/about/", interactive);
            root = FindDota(steam) ?? throw Missing("Установи Dota 2 через Steam.", "steam://install/570", interactive);
        }
        Console.WriteLine($"Dota 2    {root}");
        if (!File.Exists(Bin(root, "dota2.exe"))) throw new FileNotFoundException("В этой папке нет Dota 2.");
        if (!File.Exists(Bin(root, "resourcecompiler.exe")) || !File.Exists(Bin(root, "dota2cfg.exe")))
            throw Missing("Steam → Dota 2 → Свойства → Доп. контент → Dota 2 Workshop Tools DLC. Дождись загрузки.",
                "steam://nav/games/details/570", interactive);
        Console.WriteLine("Workshop Tools    OK");
        return root;
    }

    internal static void RequireXR(bool interactive)
    {
        string? path = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Khronos\OpenXR\1", "ActiveRuntime", null) as string;
        if (!File.Exists(path))
            throw Missing("Нет активного OpenXR. Для Quest Link установи Meta Horizon Link и выбери Settings → General → OpenXR Runtime → Set Meta Horizon Link as active. Для Steam Link установи SteamVR и выбери в нём Settings → OpenXR → Set SteamVR as OpenXR Runtime. Подключи Quest.", Link, interactive);
        Console.WriteLine($"OpenXR    {path}");
    }

    static byte[] Source(string relative)
    {
        string name = "addon/" + Path.GetFileName(relative);
        using var data = typeof(Setup).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"В сборке нет {name}");
        using var bytes = new MemoryStream();
        data.CopyTo(bytes);
        return bytes.ToArray();
    }

    static string Compiled(string relative) =>
        Path.ChangeExtension(relative.Replace(@"content\", @"game\"), ".v" + Path.GetExtension(relative)[1..] + "_c");

    static void CheckPath(string root, string relative)
    {
        string path = root;
        foreach (var part in relative.Split('\\'))
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null)
                throw new IOException($"Ссылка в пути аддона. Установка остановлена — {path}");
        }
    }

    internal static bool PrepareAddon(string root)
    {
        var sources = Files.ToDictionary(p => p, Source);
        var panorama = Files.Where(p => p.StartsWith(@"content\")).ToArray();
        foreach (string tree in new[] { "game", "content" })
        {
            string marker = Marker(root, tree);
            if (Directory.Exists(Path.GetDirectoryName(marker)) && !File.Exists(marker))
                throw new IOException($"Уже есть чужая папка {tree}\\dota_addons\\quest_range. Ничего не изменено.");
        }
        foreach (var path in Files.Concat(panorama.Select(Compiled))) CheckPath(root, path);
        var changes = sources.Where(pair => {
            string path = Path.Combine(root, pair.Key);
            return !File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(pair.Value);
        }).ToArray();
        bool compile = changes.Length != 0 || panorama.Any(p =>
            File.GetLastWriteTimeUtc(Path.Combine(root, Compiled(p))) < File.GetLastWriteTimeUtc(Path.Combine(root, p)));
        if (!compile) return false;
        foreach (string tree in new[] { "game", "content" })
        {
            string marker = Marker(root, tree);
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            if (!File.Exists(marker)) using (File.Open(marker, FileMode.CreateNew)) { }
        }
        foreach (var (relative, data) in changes)
        {
            string file = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
        }
        return true;
    }

    internal static bool Install(string root)
    {
        if (!PrepareAddon(root)) return false;
        var panorama = Files.Where(p => p.StartsWith(@"content\")).ToArray();
        // Compile the manifest and its dependencies even when an old cache is newer.
        var compiler = new ProcessStartInfo(Bin(root, "resourcecompiler.exe")) {
            WorkingDirectory = Bin(root, ""), UseShellExecute = false,
            ArgumentList = { "-game", Path.Combine(root, "game", "dota"), "-f", "-i", Path.Combine(root, panorama[0]) }
        };
        using var task = Process.Start(compiler) ?? throw new IOException("Не удалось запустить компилятор Valve.");
        task.WaitForExit();
        if (task.ExitCode != 0 || panorama.Any(p => !File.Exists(Path.Combine(root, Compiled(p)))))
            throw new IOException("Workshop Tools не смогли собрать интерфейс quest_range.");
        return true;
    }

    internal static void Start(string root)
    {
        if (!File.Exists(Marker(root, "game"))) throw new IOException("Сначала установи quest_range.");
        if (Process.GetProcessesByName("steam").Length == 0) throw new IOException("Запусти Steam и войди в аккаунт.");
        Process.Start(new ProcessStartInfo(Bin(root, "dota2.exe")) {
            WorkingDirectory = Bin(root, ""), UseShellExecute = false,
            ArgumentList = { "-tools", "-addon", "quest_range", "+dota_launch_custom_game", "quest_range", "dota" }
        });
    }
}
