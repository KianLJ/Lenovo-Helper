using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>A row of buttons where one is selected. Tab and arrow keys move, Enter or Space selects.</summary>
sealed class Choice<T> : TableLayoutPanel where T : struct
{
    readonly Theme _theme;
    readonly List<(T Value, Button Button)> _options = [];

    public event Action<T>? Picked;

    public Choice(Theme theme, string name, params (T Value, string Text)[] options)
    {
        _theme = theme;
        AccessibleName = name;
        AccessibleRole = AccessibleRole.Grouping;
        ColumnCount = options.Length;
        RowCount = 1;
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Margin = Padding.Empty;
        BackColor = theme.Raised;
        foreach (var (value, text) in options)
        {
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, text.Length + 8));
            var button = Style.Button(theme, text);
            button.AccessibleRole = AccessibleRole.RadioButton;
            button.Dock = DockStyle.Fill;
            button.Margin = Padding.Empty;
            button.FlatAppearance.BorderSize = 0;
            button.Click += (_, _) => Picked?.Invoke(value);
            _options.Add((value, button));
            Controls.Add(button);
        }
    }

    public void Select(T? selected, PowerMode? mode)
    {
        var (back, text) = _theme.Selected(mode);
        foreach (var (value, button) in _options)
        {
            bool on = value.Equals(selected);
            button.BackColor = on ? back : _theme.Raised;
            button.ForeColor = on ? text : _theme.Text;
            button.AccessibleDescription = on ? "Selected" : "Not selected";
        }
    }
}

static class Style
{
    public static readonly Font Body = new("Segoe UI", 9.5f), Small = new("Segoe UI", 8.5f), Title = new("Segoe UI Semibold", 13f), Big = new("Segoe UI Semibold", 26f);

    public static Button Button(Theme theme, string text)
    {
        var button = new FocusButton { Text = text, Font = Body, BackColor = theme.Raised, ForeColor = theme.Text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderColor = theme.Line;
        return button;
    }

    /// <summary>Draws a clear two-tone focus ring, which flat buttons lack.</summary>
    sealed class FocusButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!Focused || !ShowFocusCues) return;
            using var pen = new Pen(ForeColor, 2);
            e.Graphics.DrawRectangle(pen, 4, 4, Width - 9, Height - 9);
        }
    }
}

enum Graphic { BatteryCells, Threads, Bar, History }

/// <summary>One dashboard section, drawn with plain GDI. Repaints only when something it shows has changed.</summary>
sealed class Section(Theme theme, Graphic graphic) : Control
{
    public sealed record Content(string Title, string Big, string Note, (string Label, string Value)[] Facts, float[] Bars, int Split = -1);

    Content? _content;
    Color _bar;
    string _key = "";

    public int Paints { get; private set; }

    public void Show(Content content, PowerMode? mode)
    {
        var bar = theme.Bar(mode);
        var facts = string.Join(", ", content.Facts.Select(f => $"{f.Label} {f.Value}"));
        var text = $"{content.Title}, {content.Big}, {content.Note}. {facts}";
        var key = $"{text}|{bar.ToArgb()}|{content.Split}|{string.Join(' ', content.Bars.Select(b => b.ToString("0.00")))}";
        if (key == _key) return;
        _key = key;
        _content = content;
        _bar = bar;
        AccessibleName = text;
        DoubleBuffered = true;
        Invalidate();
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    protected override void OnPaint(PaintEventArgs e)
    {
        Paints++;
        var g = e.Graphics;
        g.Clear(theme.Back);
        using var line = new Pen(theme.Line);
        g.DrawLine(line, 0, 0, Width, 0);
        if (_content is not { } c) return;

        const TextFormatFlags plain = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding, cut = plain | TextFormatFlags.EndEllipsis;
        int y = S(12);
        TextRenderer.DrawText(g, c.Title, Style.Body, new Rectangle(0, y, Width, S(20)), theme.Muted, cut);
        y += S(20);
        TextRenderer.DrawText(g, c.Big, Style.Big, new Point(-S(2), y), theme.Text, plain);
        y += S(50);
        TextRenderer.DrawText(g, c.Note, Style.Body, new Rectangle(0, y, Width, S(20)), theme.Text, cut);
        y += S(26);

        using var fill = new SolidBrush(_bar);
        using var dashed = new Pen(theme.Muted) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        y += graphic switch
        {
            Graphic.BatteryCells => Cells(g, c.Bars, y, fill, line, dashed),
            Graphic.Bar => Fill(g, c.Bars, y, fill, line),
            _ => Columns(g, c, y, fill),
        } + S(12);

        int columns = Math.Max(1, Width / S(170)), width = Width / columns;
        for (int i = 0; i < c.Facts.Length; i++)
        {
            int left = i % columns * width, top = y + i / columns * S(44);
            TextRenderer.DrawText(g, c.Facts[i].Label, Style.Small, new Rectangle(left, top, width - S(8), S(18)), theme.Muted, cut);
            TextRenderer.DrawText(g, c.Facts[i].Value, Style.Body, new Rectangle(left, top + S(17), width - S(8), S(20)), theme.Text, cut);
        }
    }

    // Bars: charge and full capacity, both as a share of the design capacity.
    int Cells(Graphics g, float[] bars, int y, Brush fill, Pen empty, Pen worn)
    {
        const int cells = 40;
        int height = S(40), gap = S(2);
        float width = (Width - gap * (cells - 1)) / (float)cells;
        int healthy = Math.Min((int)Math.Round(bars[1] * cells), bars[1] < 0.995f ? cells - 1 : cells), charged = Math.Min((int)Math.Round(bars[0] * cells), healthy);
        for (int i = 0; i < cells; i++)
        {
            float x = i * (width + gap);
            if (i < charged) g.FillRectangle(fill, x, y, width, height);
            else g.DrawRectangle(i >= healthy ? worn : empty, x, y, width - 1, height - 1);
        }
        return height;
    }

    int Fill(Graphics g, float[] bars, int y, Brush fill, Pen border)
    {
        int height = S(18);
        g.DrawRectangle(border, 0, y, Width - 1, height - 1);
        g.FillRectangle(fill, 1, y + 1, (Width - 2) * Math.Clamp(bars[0], 0, 1), height - 2);
        return height;
    }

    int Columns(Graphics g, Content c, int y, Brush fill)
    {
        int height = S(60), gap = S(graphic == Graphic.History ? 1 : 3), split = c.Split > 0 ? S(10) : 0;
        if (c.Bars.Length == 0) return height;
        float width = (Width - split - gap * (c.Bars.Length - 1)) / (float)c.Bars.Length;
        for (int i = 0; i < c.Bars.Length; i++)
        {
            if (float.IsNaN(c.Bars[i])) continue;
            float bar = Math.Max(S(2), height * Math.Clamp(c.Bars[i], 0, 1));
            g.FillRectangle(fill, i * (width + gap) + (c.Split > 0 && i >= c.Split ? split : 0), y + height - bar, width, bar);
        }
        return height;
    }
}
