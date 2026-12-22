using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace LenovoHelper.Taskbar;

/// <summary>Windows' own icons, shortcuts and app names.</summary>
static class Shell
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoData
    {
        public nint Icon; public int Index; public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey(Guid format, int id) { public Guid Format = format; public int Id = id; }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant { public ushort Type; readonly ushort _a, _b, _c; public nint Value; readonly nint _d; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(in PropertyKey key, out PropVariant value);
        void SetValue(in PropertyKey key, in PropVariant value);
        void Commit();
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, nint data, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink;

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern nint SHGetFileInfoW(nint list, uint attributes, ref FileInfoData info, int size, uint flags);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, nint context, out nint list, uint ask, out uint attributes);
    [DllImport("shell32")] static extern int SHGetPropertyStoreForWindow(nint window, in Guid type, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("comctl32")] static extern nint ImageList_GetIcon(nint list, int index, uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
    [DllImport("ole32")] static extern int PropVariantClear(ref PropVariant value);

    static readonly PropertyKey AppId = new(new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    static T? WithItem<T>(string name, Func<nint, T?> use) where T : class
    {
        if (SHParseDisplayName(name, 0, out nint list, 0, out _) != 0) return null;
        try { return use(list); }
        finally { Marshal.FreeCoTaskMem(list); }
    }

    /// <summary>The icon of a file, or of a Store app by its "shell:AppsFolder" name.</summary>
    public static Bitmap? Icon(string name) => WithItem(name, item =>
    {
        // Taken from the shared image list, because asking for the icon itself adds a shortcut arrow.
        const uint systemIndex = 0x4000, isItem = 8;
        var info = new FileInfoData();
        nint list = SHGetFileInfoW(item, 0, ref info, Marshal.SizeOf<FileInfoData>(), systemIndex | isItem);
        nint icon = list == 0 ? 0 : ImageList_GetIcon(list, info.Index & 0xFFFFFF, 1);
        if (icon == 0) return null;
        try { using var copy = System.Drawing.Icon.FromHandle(icon); return copy.ToBitmap(); }
        finally { DestroyIcon(icon); }
    });

    public static string? DisplayName(string name) => WithItem(name, item =>
    {
        const uint displayName = 0x200, isItem = 8;
        var info = new FileInfoData();
        return SHGetFileInfoW(item, 0, ref info, Marshal.SizeOf<FileInfoData>(), displayName | isItem) == 0 ? null : info.Name;
    });

    static string? ReadAppId(IPropertyStore store)
    {
        const ushort text = 31;
        store.GetValue(AppId, out var value);
        try { return value.Type == text ? Marshal.PtrToStringUni(value.Value) : null; }
        finally { PropVariantClear(ref value); }
    }

    /// <summary>The identity an app gives its window, if it gives one.</summary>
    public static string? AppIdOf(nint window)
    {
        try { return SHGetPropertyStoreForWindow(window, typeof(IPropertyStore).GUID, out var store) == 0 && store is not null ? ReadAppId(store) : null; }
        catch (COMException) { return null; }
    }

    public static (string Target, string Arguments, string? AppId) ReadShortcut(string file)
    {
        try
        {
            var link = new ShellLink();
            ((IPersistFile)link).Load(file, 0);
            StringBuilder target = new(1024), arguments = new(1024);
            ((IShellLink)link).GetPath(target, target.Capacity, 0, 0);
            ((IShellLink)link).GetArguments(arguments, arguments.Capacity);
            return (target.ToString(), arguments.ToString(), ReadAppId((IPropertyStore)link));
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { return ("", "", null); }
    }

    public static bool WriteShortcut(string file, string target) => WithItem(target, item =>
    {
        var link = new ShellLink();
        ((IShellLink)link).SetIDList(item);
        ((IPersistFile)link).Save(file, true);
        return file;
    }) is not null;

    public static void Open(string name)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(name) { UseShellExecute = true }); }
        // Also covers saying no to an admin prompt.
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { }
    }
}
