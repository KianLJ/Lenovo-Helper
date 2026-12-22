using System.Drawing;
using Microsoft.Win32;

namespace LenovoHelper.Hardware;

/// <summary>
/// Keyboard brightness and colour through Windows' own Dynamic Lighting settings. Windows drives the keyboard,
/// so nothing here talks to it directly and the light costs this app nothing.
/// Only the built-in keyboard's own entry is changed, never the shared settings that other lights use.
/// </summary>
static class Lighting
{
    const string General = @"Software\Microsoft\Lighting", Devices = General + @"\Devices";
    const string Keyboard = "VID_048D", Enabled = "AmbientLightingEnabled";
    const int LowBrightness = 35, ReloadMs = 500;

    static RegistryKey? Open(bool writable)
    {
        using var devices = Registry.CurrentUser.OpenSubKey(Devices);
        var name = devices?.GetSubKeyNames().FirstOrDefault(n => n.Contains(Keyboard, StringComparison.OrdinalIgnoreCase));
        return name is null ? null : Registry.CurrentUser.OpenSubKey($@"{Devices}\{name}", writable);
    }

    public static KeyboardLight? Get()
    {
        using var key = Open(false);
        if (key?.GetValue("Brightness") is not int brightness) return null;
        return brightness switch { 0 => KeyboardLight.Off, <= LowBrightness + 15 => KeyboardLight.Low, _ => KeyboardLight.High };
    }

    public static void Set(KeyboardLight light) =>
        Change(key => key.SetValue("Brightness", light switch { KeyboardLight.Off => 0, KeyboardLight.Low => LowBrightness, _ => 100 }, RegistryValueKind.DWord));

    /// <summary>Windows stores it like its accent colour: red in the lowest byte, blue above green, and a full top byte.</summary>
    public static int Pack(Color color) => unchecked((int)(0xFF000000 | (uint)color.B << 16 | (uint)color.G << 8 | color.R));
    public static Color Unpack(int value) => Color.FromArgb(value & 0xFF, value >> 8 & 0xFF, value >> 16 & 0xFF);

    public static Color? GetColor()
    {
        using var key = Open(false);
        return key?.GetValue("Color") is int value ? Unpack(value) : null;
    }

    public static void SetColor(Color color) => Change(key =>
    {
        // An effect or the Windows accent colour would hide the chosen one.
        key.SetValue("EffectType", 0, RegistryValueKind.DWord);
        key.SetValue("UseSystemAccentColor", 0, RegistryValueKind.DWord);
        key.SetValue("Color", Pack(color), RegistryValueKind.DWord);
        if (key.GetValue("Brightness") is 0) key.SetValue("Brightness", 100, RegistryValueKind.DWord);
    });

    static void Change(Action<RegistryKey> change)
    {
        using var general = Registry.CurrentUser.OpenSubKey(General);
        if (general?.GetValue(Enabled) is not 1) throw new InvalidOperationException("turn on Dynamic Lighting in Windows Settings first.");
        using var key = Open(true) ?? throw new InvalidOperationException("Windows has no lighting entry for this keyboard.");
        // Windows reliably reloads a device's settings when its lighting is switched off and on.
        key.SetValue(Enabled, 0, RegistryValueKind.DWord);
        try
        {
            change(key);
            Thread.Sleep(ReloadMs);
        }
        finally { key.SetValue(Enabled, 1, RegistryValueKind.DWord); }
    }
}
