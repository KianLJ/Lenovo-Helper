using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace LenovoHelper;

/// <param name="Package">Windows can run Xbox games through its WindowsApps folder, where this name identifies them.</param>
sealed record InstalledGame(string Title, string Folder, string? Package = null)
{
    public bool Contains(string program) =>
        program.StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase)
        || Package is not null && program.Contains($"\\WindowsApps\\{Package}_", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads the game lists that launchers keep, so nothing has to search the disk.</summary>
static class InstalledGames
{
    const string Uninstall = @"Microsoft\Windows\CurrentVersion\Uninstall";

    // These publishers' launchers have no simple list, but each game has an entry in Windows' installed apps.
    static readonly Regex Publishers = new("Riot Games|Electronic Arts|Blizzard|Rockstar Games|Roblox|HoYo|miHoYo|Cognosphere|Wargaming|Bethesda", RegexOptions.IgnoreCase);
    static readonly Regex NotGames = new(@"Launcher|Client|SDK|Anti-?Cheat|Vanguard|EA app|Battle\.net|Social Club", RegexOptions.IgnoreCase);
    static readonly HashSet<string> NotSteamGames = ["Steamworks Common Redistributables", "Wallpaper Engine", "SteamVR"];

    public static List<InstalledGame> Find()
    {
        var found = new List<InstalledGame>();
        void Add(Func<IEnumerable<InstalledGame>> source)
        {
            // One launcher's damaged files must not hide the others' games.
            try { found.AddRange(source()); }
            catch (Exception e) when (IsUnreadable(e)) { }
        }

        Add(() => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) is string steam ? Steam(steam) : []);
        Add(() => Epic(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests")));
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            Add(() => Xbox(Path.Combine(drive.Name, "XboxGames")));
        Add(() => Entries(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games", k => string.IsNullOrEmpty(k("dependsOn")) ? (k("gameName"), k("path")) : default));
        Add(() => Entries(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs", k => (Path.GetFileName(k("InstallDir")?.TrimEnd('/', '\\')), k("InstallDir"))));
        foreach (var (hive, path) in new[] { (Registry.LocalMachine, @"SOFTWARE\"), (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\"), (Registry.CurrentUser, @"SOFTWARE\") })
            Add(() => Entries(hive, path + Uninstall, k => IsGame(k("DisplayName"), k("Publisher")) ? (k("DisplayName"), k("InstallLocation")) : default));

        return [.. found.Where(g => Directory.Exists(g.Folder)).OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).DistinctBy(g => g.Folder, StringComparer.OrdinalIgnoreCase)];
    }

    static bool IsUnreadable(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException or XmlException or ArgumentException or InvalidOperationException or KeyNotFoundException;

    public static bool IsGame(string? name, string? publisher) => name is not null && publisher is not null && Publishers.IsMatch(publisher) && !NotGames.IsMatch(name);

    /// <summary>Null unless both parts are usable. A whole drive is refused, as it would turn every program into a game.</summary>
    static InstalledGame? Make(string? title, string? folder, string? package = null)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return null;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return folder == Path.GetPathRoot(folder) ? null : new InstalledGame(title.Trim(), folder, package);
    }

    static IEnumerable<InstalledGame> Entries(RegistryKey hive, string path, Func<Func<string, string?>, (string? Title, string? Folder)> read)
    {
        using var root = hive.OpenSubKey(path);
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var key = root!.OpenSubKey(name);
            var (title, folder) = read(value => key?.GetValue(value) as string);
            if (Make(title, folder) is { } game) yield return game;
        }
    }

    /// <summary>Reads each file by itself, so a damaged one only hides its own game.</summary>
    static IEnumerable<InstalledGame> Files(IEnumerable<string> files, Func<string, InstalledGame?> read)
    {
        foreach (var file in files)
        {
            InstalledGame? game = null;
            try { game = read(file); }
            catch (Exception e) when (IsUnreadable(e)) { }
            if (game is not null) yield return game;
        }
    }

    public static IEnumerable<InstalledGame> Steam(string steam)
    {
        static IEnumerable<string> Values(string text, string key) =>
            Regex.Matches(text, $"\"{key}\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"));

        var libraries = Values(File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf")), "path");
        return libraries.Select(l => Path.Combine(l, "steamapps")).Where(Directory.Exists).SelectMany(library =>
            Files(Directory.EnumerateFiles(library, "appmanifest_*.acf"), file =>
            {
                var text = File.ReadAllText(file);
                const int fullyInstalled = 4;
                if (!int.TryParse(Values(text, "StateFlags").FirstOrDefault(), out int state) || (state & fullyInstalled) == 0) return null;
                if (Values(text, "name").FirstOrDefault() is not { } title || NotSteamGames.Contains(title)) return null;
                return Values(text, "installdir").FirstOrDefault() is { Length: > 0 } folder ? Make(title, Path.Combine(library, "common", folder)) : null;
            }));
    }

    public static IEnumerable<InstalledGame> Epic(string manifests) => !Directory.Exists(manifests) ? [] :
        Files(Directory.EnumerateFiles(manifests, "*.item"), file =>
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            // Leaves out Unreal Engine, which Epic lists the same way.
            return root.GetProperty("AppCategories").EnumerateArray().Any(c => c.GetString() == "games")
                ? Make(root.GetProperty("DisplayName").GetString(), root.GetProperty("InstallLocation").GetString()) : null;
        });

    public static IEnumerable<InstalledGame> Xbox(string library) => !Directory.Exists(library) ? [] :
        Files(Directory.EnumerateDirectories(library), folder =>
        {
            var file = Path.Combine(folder, "Content", "MicrosoftGame.config");
            if (!File.Exists(file)) return null;
            var parts = XDocument.Load(file).Descendants().ToList();
            string? Read(string element, string attribute) => (string?)parts.FirstOrDefault(p => p.Name.LocalName == element)?.Attribute(attribute);
            var title = Read("ShellVisuals", "DefaultDisplayName");
            return Make(title is null || title.StartsWith("ms-resource") ? Path.GetFileName(folder) : title, folder, Read("Identity", "Name"));
        });
}
