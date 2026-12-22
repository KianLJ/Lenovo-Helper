using System.Text;
using Microsoft.Win32;

namespace LenovoHelper.Taskbar;

/// <summary>An app on the bar: one pinned to the Windows taskbar, or one pinned here. Both are shortcut files.</summary>
sealed class Pin(string shortcut, bool own = false)
{
    (string Target, string Arguments, string? AppId)? _link;

    public string Name { get; } = Path.GetFileNameWithoutExtension(shortcut);
    /// <summary>Pinned from this bar, so it can also be unpinned here. Windows doesn't let other programs change its own pins.</summary>
    public bool Own => own;

    static string OwnFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"LenovoHelper\Pins");

    public static List<Pin> Read()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
        var pins = Directory.Exists(folder) ? Order(Directory.GetFiles(folder, "*.lnk"), key?.GetValue("Favorites") as byte[] ?? []) : [];
        if (Directory.Exists(OwnFolder)) pins.AddRange(new DirectoryInfo(OwnFolder).GetFiles("*.lnk").OrderBy(f => f.CreationTimeUtc).Select(f => new Pin(f.FullName, own: true)));
        return pins;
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

    public bool Remove()
    {
        if (!Own) return false;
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
