using System.Text;
using LenovoHelper.Hardware;

namespace LenovoHelper.Taskbar;

/// <summary>The words the bar can send to Lenovo Helper. Anything else is ignored.</summary>
static class BarWords
{
    public const string TurnOff = "off", Dashboard = "dashboard", Hidden = "hidden", Shown = "shown", Mode = "mode ";
    /// <summary>The mouse rests on a reading, followed by which one, or has left it.</summary>
    public const string More = "more ", Less = "less";
    public const string Cpu = "cpu", Gpu = "gpu", Battery = "battery";

    /// <summary>Splits what arrives into lines. A line that is too long is dropped, so a stray program can't fill the memory.</summary>
    public static async IAsyncEnumerable<string> Read(Stream stream)
    {
        var buffer = new byte[1024];
        int used = 0;
        while (await stream.ReadAsync(buffer.AsMemory(used)) is > 0 and var length)
        {
            used += length;
            for (int end; (end = Array.IndexOf(buffer, (byte)'\n', 0, used)) >= 0;)
            {
                var line = Encoding.UTF8.GetString(buffer, 0, end);
                used -= end + 1;
                Buffer.BlockCopy(buffer, end + 1, buffer, 0, used);
                yield return line;
            }
            if (used == buffer.Length) used = 0;
        }
    }
}

/// <summary>What the card above a reading shows.</summary>
sealed record Details(string Topic, string Title, string Big, string Note, (string Label, string Value)[] Facts)
{
    public string ToText() => string.Join('\t', [Topic, Title, Big, Note, .. Facts.SelectMany(f => new[] { f.Label, f.Value })]);

    public static Details? Parse(string? text) =>
        text?.Split('\t') is [var topic, var title, var big, var note, .. var facts] ? new(topic, title, big, note, [.. facts.Chunk(2).Where(f => f.Length == 2).Select(f => (f[0], f[1]))]) : null;
}

/// <summary>What Lenovo Helper tells the bar. Without readings only the power mode counts.</summary>
/// <param name="Details">Only filled while the mouse rests on a reading. Read it with <see cref="Taskbar.Details.Parse"/>.</param>
sealed record BarStatus(PowerMode? Mode, bool HasCustom, bool Readings = false, int? Cpu = null, GpuState Gpu = GpuState.Missing, int? GpuCelsius = null, int? Battery = null, bool Charging = false, bool Centred = false, string? Details = null)
{
    public string GpuText => Gpu switch
    {
        GpuState.Awake => GpuCelsius is { } celsius ? $"{celsius} °C" : "On",
        GpuState.Asleep => "Asleep",
        _ => "Off",
    };

    public string ToLine() => string.Join(',', (int?)Mode, HasCustom ? 1 : 0, Readings ? 1 : 0, Cpu, (int)Gpu, GpuCelsius, Battery, Charging ? 1 : 0, Centred ? 1 : 0, Details);

    public static BarStatus? Parse(string line)
    {
        var parts = line.Split(',', 10); // The details come last, because they can contain commas.
        if (parts.Length != 10) return null;
        int? At(int i) => int.TryParse(parts[i], out int value) ? value : null;
        return new(At(0) is { } mode && Enum.IsDefined((PowerMode)mode) ? (PowerMode)mode : null, At(1) == 1, At(2) == 1, At(3), (GpuState)(At(4) ?? 0), At(5), At(6), At(7) == 1, At(8) == 1, parts[9].Length > 0 ? parts[9] : null);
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
