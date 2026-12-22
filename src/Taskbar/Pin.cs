using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace LenovoHelper.Taskbar;

/// <summary>An app on the bar: one pinned to the Windows taskbar, or one pinned here. Both are shortcut files.</summary>
sealed class Pin(string shortcut, bool own = false)
{
    (string Target, string Arguments, string? AppId)? _link;

    public string Name { get; } = Path.GetFileNameWithoutExtension(shortcut);
    /// <summary>Pinned from this bar. The others come from Windows, which doesn't let other programs change its own pins.</summary>
    public bool Own => own;
    string Key => (own ? "own/" : "") + Path.GetFileName(shortcut);

    /// <summary>The order chosen on this bar, and the pins from Windows that were unpinned here.</summary>
    sealed record Layout(string[] Order, string[] Hidden);

    /// <summary>Tests use another folder, so they leave the real pins alone.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LenovoHelper");
    static string OwnFolder => Path.Combine(Folder, "Pins");
    static string LayoutFile => Path.Combine(Folder, "taskbar.json");

    static Layout Load()
    {
        try { if (JsonSerializer.Deserialize<Layout>(File.ReadAllText(LayoutFile)) is { Order: not null, Hidden: not null } layout) return layout; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new([], []);
    }

    static bool Save(Layout layout)
    {
        try { Directory.CreateDirectory(Folder); File.WriteAllText(LayoutFile, JsonSerializer.Serialize(layout)); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void SaveOrder(IEnumerable<Pin> pins) => Save(Load() with { Order = [.. pins.Select(p => p.Key)] });

    /// <summary>Puts pins in the saved order without the hidden ones. New ones go last.</summary>
    public static List<Pin> Arrange(List<Pin> pins, string[] order, string[] hidden) =>
        [.. pins.Where(p => !hidden.Contains(p.Key)).OrderBy(p => Array.IndexOf(order, p.Key) is var at && at < 0 ? int.MaxValue : at)];

    public static List<Pin> Read()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
        var pins = Directory.Exists(folder) ? Order(Directory.GetFiles(folder, "*.lnk"), key?.GetValue("Favorites") as byte[] ?? []) : [];
        if (Directory.Exists(OwnFolder)) pins.AddRange(new DirectoryInfo(OwnFolder).GetFiles("*.lnk").OrderBy(f => f.CreationTimeUtc).Select(f => new Pin(f.FullName, own: true)));
        var layout = Load();
        // Forgets one that was also unpinned in Windows, so that pinning it there again brings it back.
        var hidden = layout.Hidden.Where(key => pins.Any(p => p.Key == key)).ToArray();
        if (hidden.Length != layout.Hidden.Length) Save(layout with { Hidden = hidden });
        return Arrange(pins, layout.Order, hidden);
    }

    /// <summary>Windows keeps the order in an undocumented list, where each shortcut's file name appears in turn. Unlisted ones go last.</summary>
    public static List<Pin> Order(string[] shortcuts, byte[] list) =>
    [
        .. shortcuts.Select(s => (Shortcut: s, At: list.AsSpan().IndexOf(Encoding.Unicode.GetBytes(Path.GetFileName(s) + "\0"))))
            .OrderBy(s => s.At < 0 ? int.MaxValue : s.At).ThenBy(s => s.Shortcut, StringComparer.OrdinalIgnoreCase)
            .Select(s => new Pin(s.Shortcut)),
    ];

    /// <summary>Returns null when the app can't be pinned.</summary>
    public static Pin? Add(App app)
    {
        if (app.Launch is not { } launch) return null;
        var name = string.Concat(app.Name.Split(Path.GetInvalidFileNameChars())).Trim();
        var file = Path.Combine(OwnFolder, (name.Length > 0 ? name : "App") + ".lnk");
        try
        {
            Directory.CreateDirectory(OwnFolder);
            return Shell.WriteShortcut(file, launch) ? new Pin(file, own: true) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>Takes it off this bar. A pin from Windows stays on Windows' own taskbar.</summary>
    public bool Remove()
    {
        if (!Own)
        {
            var layout = Load();
            return Save(layout with { Hidden = [.. layout.Hidden, Key] });
        }
        try { File.Delete(shortcut); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public bool Owns(App app)
    {
        var (target, arguments, id) = _link ??= Shell.ReadShortcut(shortcut);
        return Matches(target, arguments, id, app);
    }

    public static bool Matches(string target, string arguments, string? id, App app)
    {
        // Two identities that differ are two apps, even in one program: a website installed as an app isn't the browser.
        if (id is not null && app.Id is not null) return id.Equals(app.Id, StringComparison.OrdinalIgnoreCase);
        if (app.Path is null) return false;
        if (id == "Microsoft.Windows.Explorer") return app.Path.Equals(App.Explorer, StringComparison.OrdinalIgnoreCase);
        if (target.Length == 0) return false;
        if (target.Equals(app.Path, StringComparison.OrdinalIgnoreCase)) return true;
        // Discord and similar apps pin a starter, which runs the newest version from a folder below it.
        return Path.GetDirectoryName(target) is { } folder && app.Path.StartsWith(folder + @"\", StringComparison.OrdinalIgnoreCase)
            && arguments.Contains(Path.GetFileName(app.Path), StringComparison.OrdinalIgnoreCase);
    }

    public Bitmap? Icon() => Shell.Icon(shortcut);

    public void Open() => Shell.Open(shortcut);
}
