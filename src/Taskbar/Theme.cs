using LenovoHelper.Hardware;
using Microsoft.Win32;

namespace LenovoHelper;

/// <summary>Blue is quiet, neutral is balanced, red is performance, matching the laptop's own power light. Purple is custom.</summary>
sealed record Theme(Color Back, Color Raised, Color Hover, Color Text, Color Muted, Color Line, bool Dark)
{
    static readonly Theme DarkTheme = new(Color.FromArgb(27, 28, 31), Color.FromArgb(39, 40, 45), Color.FromArgb(54, 56, 62), Color.FromArgb(242, 242, 244), Color.FromArgb(168, 171, 178), Color.FromArgb(66, 68, 75), true);
    static readonly Theme LightTheme = new(Color.FromArgb(243, 244, 247), Color.White, Color.FromArgb(228, 230, 235), Color.FromArgb(25, 26, 29), Color.FromArgb(88, 91, 99), Color.FromArgb(208, 211, 218), false);

    public static Theme Of(bool dark) => dark ? DarkTheme : LightTheme;

    /// <summary>Windows has separate light and dark settings for apps and for the taskbar.</summary>
    public static bool DarkTaskbar()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is not 1;
    }

    public static Theme Current()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return Of(key?.GetValue("AppsUseLightTheme") is 0);
    }

    public Color Bar(PowerMode? mode) => mode switch
    {
        PowerMode.Quiet => Color.FromArgb(55, 138, 221),
        PowerMode.Performance => Color.FromArgb(226, 75, 74),
        PowerMode.Custom => Color.FromArgb(150, 110, 220),
        _ => Text,
    };

    public (Color Back, Color Text) Selected(PowerMode? mode) => mode switch
    {
        PowerMode.Quiet => (Color.FromArgb(24, 95, 165), Color.White),
        PowerMode.Performance => (Color.FromArgb(163, 45, 45), Color.White),
        PowerMode.Custom => (Color.FromArgb(102, 66, 166), Color.White),
        _ => (Text, Back),
    };
}
