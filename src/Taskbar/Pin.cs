using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace LenovoHelper.Taskbar;

/// <summary>An app pinned to the Windows taskbar.</summary>
sealed record Pin(string Name, string Shortcut)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoData
    {
        public nint Icon; public int Index; public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern nint SHGetFileInfoW(string path, uint attributes, ref FileInfoData info, int size, uint flags);
    [DllImport("comctl32")] static extern nint ImageList_GetIcon(nint list, int index, uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);

    public static List<Pin> Read()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        if (!Directory.Exists(folder)) return [];
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
        return Order(Directory.GetFiles(folder, "*.lnk"), key?.GetValue("Favorites") as byte[] ?? []);
    }

    /// <summary>Windows keeps the order in an undocumented list, where each shortcut's file name appears in turn. Unlisted ones go last.</summary>
    public static List<Pin> Order(string[] shortcuts, byte[] list) =>
    [
        .. shortcuts.Select(s => (Shortcut: s, At: list.AsSpan().IndexOf(Encoding.Unicode.GetBytes(Path.GetFileName(s) + "\0"))))
            .OrderBy(s => s.At < 0 ? int.MaxValue : s.At).ThenBy(s => s.Shortcut, StringComparer.OrdinalIgnoreCase)
            .Select(s => new Pin(Path.GetFileNameWithoutExtension(s.Shortcut), s.Shortcut)),
    ];

    public Bitmap? Icon()
    {
        // Taken from the shared image list, because asking for the icon itself adds a shortcut arrow.
        const uint systemIndex = 0x4000, largeIcon = 0;
        var info = new FileInfoData();
        nint list = SHGetFileInfoW(Shortcut, 0, ref info, Marshal.SizeOf<FileInfoData>(), systemIndex | largeIcon);
        nint icon = list == 0 ? 0 : ImageList_GetIcon(list, info.Index & 0xFFFFFF, 1);
        if (icon == 0) return null;
        try { using var copy = System.Drawing.Icon.FromHandle(icon); return copy.ToBitmap(); }
        finally { DestroyIcon(icon); }
    }

    public void Open()
    {
        try { using var _ = Process.Start(new ProcessStartInfo(Shortcut) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { }
    }
}
