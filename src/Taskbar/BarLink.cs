using System.Text;
using LenovoHelper.Hardware;

namespace LenovoHelper.Taskbar;

/// <summary>The words the bar can send to Lenovo Helper. Anything else is ignored.</summary>
static class BarWords
{
    public const string TurnOff = "off", Dashboard = "dashboard", Hidden = "hidden", Shown = "shown", Mode = "mode ";

    /// <summary>Splits what arrives into lines. A line that is too long is dropped, so a stray program can't fill the memory.</summary>
    public static async IAsyncEnumerable<string> Read(Stream stream)
    {
        var buffer = new byte[64];
        int used = 0;
        while (await stream.ReadAsync(buffer.AsMemory(used)) is > 0 and var length)
        {
            used += length;
            for (int end; (end = Array.IndexOf(buffer, (byte)'\n', 0, used)) >= 0;)
            {
                var line = Encoding.ASCII.GetString(buffer, 0, end);
                used -= end + 1;
                Buffer.BlockCopy(buffer, end + 1, buffer, 0, used);
                yield return line;
            }
            if (used == buffer.Length) used = 0;
        }
    }
}

/// <summary>What Lenovo Helper tells the bar. Without readings only the power mode counts.</summary>
sealed record BarStatus(PowerMode? Mode, bool HasCustom, bool Readings = false, int? Cpu = null, GpuState Gpu = GpuState.Missing, int? GpuCelsius = null, int? Battery = null, bool Charging = false, bool Centred = false)
{
    public string GpuText => Gpu switch
    {
        GpuState.Awake => GpuCelsius is { } celsius ? $"{celsius} °C" : "On",
        GpuState.Asleep => "Asleep",
        _ => "Off",
    };

    public string ToLine() => string.Join(',', (int?)Mode, HasCustom ? 1 : 0, Readings ? 1 : 0, Cpu, (int)Gpu, GpuCelsius, Battery, Charging ? 1 : 0, Centred ? 1 : 0);

    public static BarStatus? Parse(string line)
    {
        var parts = line.Split(',');
        if (parts.Length != 9) return null;
        int? At(int i) => int.TryParse(parts[i], out int value) ? value : null;
        return new(At(0) is { } mode && Enum.IsDefined((PowerMode)mode) ? (PowerMode)mode : null, At(1) == 1, At(2) == 1, At(3), (GpuState)(At(4) ?? 0), At(5), At(6), At(7) == 1, At(8) == 1);
    }
}

/// <summary>One, two or three filled bars for quiet, balanced and performance, so the shape tells you the mode.</summary>
static class ModeBars
{
    public static void Draw(Graphics g, Rectangle box, Theme theme, PowerMode? mode)
    {
        int unit = box.Width / 16;
        using var fill = new SolidBrush(theme.Bar(mode));
        using var outline = new Pen(theme.Bar(mode), unit);
        for (int i = 0; i < 3; i++)
        {
            int height = (6 + i * 4) * unit;
            var bar = new Rectangle(box.X + (1 + i * 5) * unit, box.Y + 15 * unit - height, 4 * unit, height);
            if (i < (int)(mode ?? 0)) g.FillRectangle(fill, bar);
            else g.DrawRectangle(outline, bar.X + unit / 2, bar.Y + unit / 2, bar.Width - unit, bar.Height - unit);
        }
    }
}
