using System.Runtime.InteropServices;

namespace LenovoHelper.Taskbar;

/// <summary>
/// Hides and shows the main screen's Windows taskbar. Nothing is stored: Windows keeps the space reserved while it is
/// hidden, and restarting Explorer always brings it back.
/// </summary>
static class WindowsTaskbar
{
    [StructLayout(LayoutKind.Sequential)]
    struct BarData { public int Size; public nint Window; public uint Message, Edge; public int Left, Top, Right, Bottom; public nint Param; }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string wndClass, string? title);
    [DllImport("user32")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("shell32")] static extern nuint SHAppBarMessage(uint message, ref BarData data);

    public static nint Window => FindWindowW("Shell_TrayWnd", null);
    public static bool IsVisible => Window is not 0 and var window && IsWindowVisible(window);

    /// <summary>The popup of hidden tray icons. Windows makes it once and then only shows and hides it.</summary>
    public static nint TrayPopup => FindWindowW("TopLevelWindowForOverflowXamlIsland", null);
    public static bool TrayPopupIsOpen => TrayPopup is not 0 and var window && IsWindowVisible(window);

    public static void Hide() => ShowWindow(Window, 0);

    public static void Show()
    {
        const int showWithoutFocus = 8;
        if (!IsVisible) ShowWindow(Window, showWithoutFocus);
    }

    /// <summary>Windows gives an auto-hiding taskbar no space of its own, so this bar would cover other windows.</summary>
    public static bool HidesItself
    {
        get
        {
            const uint getState = 4;
            var data = new BarData { Size = Marshal.SizeOf<BarData>() };
            return (SHAppBarMessage(getState, ref data) & 1) != 0;
        }
    }
}
