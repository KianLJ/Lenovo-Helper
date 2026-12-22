using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LenovoHelper.Taskbar;

/// <summary>What a window belongs to: its program, and the identity the app gave it, if any.</summary>
sealed record App(string? Path, string? Id)
{
    public static readonly string Explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>What opens another copy. Only Store apps have a "!" in their identity, and they can't be started by their program.</summary>
    public string? Launch => Id?.Contains('!') == true ? @"shell:AppsFolder\" + Id : Path;

    public string Name
    {
        get
        {
            try
            {
                if (Launch == Path && Path is not null && FileVersionInfo.GetVersionInfo(Path).FileDescription is { Length: > 0 } text) return text;
            }
            catch (FileNotFoundException) { }
            return (Launch is null ? null : Shell.DisplayName(Launch)) ?? "App";
        }
    }
}

/// <summary>The windows a taskbar shows, and what it can do with them.</summary>
static class OpenWindows
{
    delegate bool EnumProc(nint window, nint extra);

    [DllImport("user32")] static extern bool EnumWindows(EnumProc callback, nint extra);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] static extern bool IsIconic(nint window);
    [DllImport("user32")] static extern nint GetWindow(nint window, uint command);
    [DllImport("user32")] static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32")] static extern nint GetLastActivePopup(nint window);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] static extern void SwitchToThisWindow(nint window, bool altTab);
    [DllImport("user32")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32")] static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint window, char[] text, int size);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("kernel32")] static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint process, uint flags, char[] path, ref int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(nint process, ref int size, char[] id);

    /// <summary>Front to back.</summary>
    public static List<nint> All()
    {
        List<nint> found = [];
        EnumWindows((window, _) => { if (BelongsOnBar(window)) found.Add(window); return true; }, 0);
        return found;
    }

    static bool BelongsOnBar(nint window)
    {
        const uint owner = 4;
        const int extendedStyle = -20, cloaked = 14;
        if (!IsWindowVisible(window) || !HasButton(GetWindowLongPtr(window, extendedStyle), GetWindow(window, owner) != 0)) return false;
        // Cloaked means on another virtual desktop, or a suspended Store app.
        if (DwmGetWindowAttribute(window, cloaked, out int hidden, sizeof(int)) == 0 && hidden != 0) return false;
        return Title(window).Length > 0;
    }

    /// <summary>Windows' own rule for which windows get a taskbar button.</summary>
    public static bool HasButton(nint extendedStyle, bool owned)
    {
        const nint appWindow = 0x40000, toolWindow = 0x80, noActivate = 0x08000000;
        return (extendedStyle & appWindow) != 0 || !owned && (extendedStyle & (toolWindow | noActivate)) == 0;
    }

    public static string Title(nint window)
    {
        var text = new char[256];
        return new string(text, 0, GetWindowTextW(window, text, text.Length)).Trim();
    }

    public static App AppOf(nint window)
    {
        const uint limitedQuery = 0x1000;
        string? id = Shell.AppIdOf(window), path = null;
        GetWindowThreadProcessId(window, out uint process);
        nint handle = OpenProcess(limitedQuery, false, process);
        if (handle == 0) return new(null, id);
        try
        {
            var text = new char[1024];
            int size = text.Length;
            if (QueryFullProcessImageNameW(handle, 0, text, ref size)) path = new string(text, 0, size);
            size = text.Length;
            // The size includes the closing zero.
            if (id is null && GetApplicationUserModelId(handle, ref size, text) == 0) id = new string(text, 0, size - 1);
        }
        finally { CloseHandle(handle); }
        return new(path, id);
    }

    /// <summary>True also while one of its dialogs is in front.</summary>
    public static bool IsInFront(nint window)
    {
        const uint rootOwner = 3;
        nint front = GetForegroundWindow();
        return front != 0 && (front == window || GetAncestor(front, rootOwner) == window);
    }

    public static void SwitchOrMinimise(nint window)
    {
        const int minimise = 6;
        // The "Async" calls don't wait, so an app that hangs can't take the bar with it.
        if (!IsIconic(window) && IsInFront(window)) ShowWindowAsync(window, minimise);
        else Switch(window);
    }

    public static bool IsMinimised(nint window) => IsIconic(window);

    public static void Switch(nint window)
    {
        const int restore = 9;
        if (IsIconic(window)) ShowWindowAsync(window, restore);
        nint front = GetLastActivePopup(window);
        if (!SetForegroundWindow(front)) SwitchToThisWindow(front, true);
    }

    public static void Close(nint window)
    {
        const uint systemCommand = 0x112;
        const nint close = 0xF060;
        PostMessageW(window, systemCommand, close, 0);
    }
}
