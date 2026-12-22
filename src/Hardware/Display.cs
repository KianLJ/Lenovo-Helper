using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace LenovoHelper.Hardware;

/// <summary>Refresh rate of the built-in screen only; external monitors are never touched.</summary>
static class Display
{
    // Byte offsets inside DEVMODEW.
    const int ModeSize = 220, SizeAt = 68, FieldsAt = 72, BitsAt = 168, WidthAt = 172, HeightAt = 176, RateAt = 184;
    const int PathSize = 72, ModeInfoSize = 64, TechnologyAt = 36;
    const int CurrentMode = -1;

    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint flags, out int paths, out int modes);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint flags, ref int paths, byte[] pathData, ref int modes, byte[] modeData, nint topology);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(byte[] request);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int index, byte[] mode);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsExW(string device, byte[] mode, nint window, uint flags, nint param);

    static string? BuiltInScreen()
    {
        const uint activeOnly = 2;
        if (GetDisplayConfigBufferSizes(activeOnly, out int paths, out int modes) != 0) return null;
        var data = new byte[paths * PathSize];
        if (QueryDisplayConfig(activeOnly, ref paths, data, ref modes, new byte[modes * ModeInfoSize], 0) != 0) return null;
        for (int i = 0; i < paths; i++)
        {
            var path = data.AsSpan(i * PathSize, PathSize);
            // LVDS, embedded DisplayPort, embedded UDI, internal.
            if (BitConverter.ToUInt32(path[TechnologyAt..]) is not (6 or 11 or 13 or 0x80000000)) continue;
            var request = new byte[84];
            BitConverter.TryWriteBytes(request, 1);
            BitConverter.TryWriteBytes(request.AsSpan(4), request.Length);
            path[..12].CopyTo(request.AsSpan(8));
            if (DisplayConfigGetDeviceInfo(request) != 0) continue;
            return Encoding.Unicode.GetString(request, 20, 64).Split('\0')[0];
        }
        return null;
    }

    static byte[]? Mode(string screen, int index)
    {
        var mode = new byte[ModeSize];
        BitConverter.TryWriteBytes(mode.AsSpan(SizeAt), (ushort)ModeSize);
        return EnumDisplaySettingsW(screen, index, mode) ? mode : null;
    }

    static int Int(byte[] mode, int at) => BitConverter.ToInt32(mode, at);

    public static int? Current() => BuiltInScreen() is { } screen && Mode(screen, CurrentMode) is { } mode ? Int(mode, RateAt) : null;

    public static int[] Rates()
    {
        if (BuiltInScreen() is not { } screen || Mode(screen, CurrentMode) is not { } now) return [];
        var rates = new SortedSet<int>();
        for (int i = 0; Mode(screen, i) is { } mode; i++)
            if (Int(mode, WidthAt) == Int(now, WidthAt) && Int(mode, HeightAt) == Int(now, HeightAt) && Int(mode, BitsAt) == Int(now, BitsAt) && Int(mode, RateAt) >= 60)
                rates.Add(Int(mode, RateAt));
        return rates.Count > 1 ? [rates.Min, rates.Max] : [.. rates];
    }

    public static void Set(int hz)
    {
        if (!Rates().Contains(hz)) throw new InvalidOperationException($"The built-in screen doesn't offer {hz} Hz.");
        var screen = BuiltInScreen()!;
        var mode = Mode(screen, CurrentMode)!;
        BitConverter.TryWriteBytes(mode.AsSpan(RateAt), hz);
        BitConverter.TryWriteBytes(mode.AsSpan(FieldsAt), 0x400000);
        const uint test = 2, save = 1;
        int result = ChangeDisplaySettingsExW(screen, mode, 0, test, 0);
        if (result == 0) result = ChangeDisplaySettingsExW(screen, mode, 0, save, 0);
        if (result != 0) throw new InvalidOperationException($"Windows refused {hz} Hz (code {result}).");
    }
}
