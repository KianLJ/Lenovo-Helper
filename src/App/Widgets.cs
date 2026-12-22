using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>A row of buttons where one is selected. Tab and arrow keys move, Enter or Space selects.</summary>
sealed class Choice<T> : TableLayoutPanel where T : struct
{
    readonly Theme _theme;
    readonly List<(T Value, SoftButton Button)> _options = [];

    T? _selected;
    PowerMode? _mode;

    public event Action<T>? Picked;

    /// <param name="glyph">Puts an icon above each text.</param>
    public Choice(Theme theme, string name, (T Value, string Text)[] options, Func<T, string>? glyph = null)
    {
        _theme = theme;
        AccessibleName = name;
        AccessibleRole = AccessibleRole.Grouping;
        DoubleBuffered = true;
        ColumnCount = options.Length;
        RowCount = 1;
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Margin = Padding.Empty;
        Padding = new Padding(3 * DeviceDpi / 96);
        foreach (var (value, text) in options)
        {
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, text.Length + 8));
            var button = Style.Button(theme, text, glyph?.Invoke(value));
            button.IconAbove = glyph is not null;
            button.Quiet = true;
            button.AccessibleRole = AccessibleRole.RadioButton;
            button.Dock = DockStyle.Fill;
            button.Margin = Padding.Empty;
            button.Click += (_, _) => Picked?.Invoke(value);
            _options.Add((value, button));
            Controls.Add(button);
        }
        Recolor();
    }

    // The track has to stand out from what is behind it: a card, or the window itself.
    protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); Recolor(); }

    void Recolor()
    {
        BackColor = Parent?.BackColor.ToArgb() == _theme.Raised.ToArgb() ? _theme.Back : _theme.Raised;
        Select(_selected, _mode);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? _theme.Back);
        Look.Fill(e.Graphics, ClientRectangle, 8 * DeviceDpi / 96, BackColor);
    }

    public void Select(T? selected, PowerMode? mode)
    {
        (_selected, _mode) = (selected, mode);
        var (back, text) = _theme.Selected(mode);
        foreach (var (value, button) in _options)
        {
            bool on = value.Equals(selected);
            button.BackColor = on ? back : BackColor;
            button.ForeColor = on ? text : _theme.Text;
            button.AccessibleDescription = on ? "Selected" : "Not selected";
        }
    }
}

static class Style
{
    public static readonly Font Body = new("Segoe UI", 9.5f), Small = new("Segoe UI", 8.5f), Title = new("Segoe UI Semibold", 13f), Number = new("Segoe UI Semibold", 15f), Big = new("Segoe UI Semibold", 26f);

    public static SoftButton Button(Theme theme, string text, string? glyph = null) => new(theme) { Text = text, Glyph = glyph, Font = Body, BackColor = theme.Raised, ForeColor = theme.Text };

    public static string Glyph(PowerMode mode) => mode switch { PowerMode.Quiet => Glyphs.Slow, PowerMode.Balanced => Glyphs.Medium, PowerMode.Performance => Glyphs.Fast, _ => Glyphs.Sliders };
}

/// <summary>A flat, rounded button that lights up softly under the mouse.</summary>
[System.ComponentModel.DesignerCategory("")]
sealed class SoftButton : Button
{
    readonly Theme _theme;
    readonly Fade _hover;
    bool _pressed;

    public string? Glyph;
    public bool IconAbove;
    /// <summary>Only shows its shape when selected or under the mouse, for buttons that share a track.</summary>
    public bool Quiet;

    public SoftButton(Theme theme)
    {
        _theme = theme;
        _hover = new Fade(this);
        FlatStyle = FlatStyle.Flat;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(true); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(false); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var around = Parent?.BackColor ?? _theme.Back;
        bool hidden = BackColor.ToArgb() == around.ToArgb();
        var rest = hidden && !Quiet ? _theme.Hover : BackColor;
        float radius = 6 * DeviceDpi / 96f;
        g.Clear(around);
        Look.Fill(g, ClientRectangle, radius, Look.Mix(rest, _theme.Text, _pressed ? 0.04f : 0.1f * _hover.Value));

        var color = Enabled ? ForeColor : _theme.Muted;
        const TextFormatFlags plain = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine, centre = plain | TextFormatFlags.HorizontalCenter;
        if (Glyph is null) TextRenderer.DrawText(g, Text, Font, ClientRectangle, color, centre | TextFormatFlags.EndEllipsis);
        else if (IconAbove)
        {
            int half = Height / 2;
            TextRenderer.DrawText(g, Glyph, Glyphs.Large, new Rectangle(0, Height / 10, Width, half), color, centre);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, half + Height / 12, Width, half - Height / 6), color, centre);
        }
        else
        {
            int icon = 18 * DeviceDpi / 96, gap = 7 * DeviceDpi / 96, text = TextRenderer.MeasureText(g, Text, Font, Size, plain).Width, x = Math.Max(gap, (Width - icon - gap - text) / 2);
            TextRenderer.DrawText(g, Glyph, Glyphs.Small, new Rectangle(x, 0, icon, Height), color, centre);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x + icon + gap, 0, Width - x - icon - gap, Height), color, plain | TextFormatFlags.EndEllipsis);
        }
        if (Focused && ShowFocusCues) Look.Ring(g, new RectangleF(1.5f, 1.5f, Width - 4, Height - 4), radius, color, 2);
    }

    protected override void Dispose(bool disposing) { if (disposing) _hover.Stop(); base.Dispose(disposing); }
}

/// <summary>A check box that looks like a sliding switch.</summary>
[System.ComponentModel.DesignerCategory("")]
sealed class Switch : CheckBox
{
    readonly Theme _theme;
    readonly Fade _hover, _slide;
    // Labels start their text this far in, and the switches are lined up with them.
    const int LabelInset = 3;

    public Switch(Theme theme)
    {
        _theme = theme;
        (_hover, _slide) = (new Fade(this), new Fade(this));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(true); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(false); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); _slide.To(Checked); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var back = Parent?.BackColor ?? _theme.Back;
        g.Clear(back);
        float unit = DeviceDpi / 96f, width = 38 * unit, height = 20 * unit, x = Width - width - 1, y = (Height - height) / 2;
        var off = Look.Mix(back, _theme.Text, 0.16f + 0.06f * _hover.Value);
        var on = Look.Mix(_theme.Text, back, 0.12f * _hover.Value);
        Look.Fill(g, new RectangleF(x, y, width, height), height, Look.Mix(off, Enabled ? on : off, _slide.Value));
        float knob = 14 * unit;
        Look.Fill(g, new RectangleF(x + 3 * unit + (width - 6 * unit - knob) * _slide.Value, y + 3 * unit, knob, knob), knob, Look.Mix(_theme.Muted, back, _slide.Value));
        TextRenderer.DrawText(g, Text, Font, new Rectangle(LabelInset, 0, (int)x - 8 - LabelInset, Height), Enabled ? ForeColor : _theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues) Look.Ring(g, new RectangleF(x - 2, y - 2, width + 2, height + 3), height, _theme.Text, 1.5f);
    }

    protected override void Dispose(bool disposing) { if (disposing) { _hover.Stop(); _slide.Stop(); } base.Dispose(disposing); }
}

/// <summary>A rounded surface that groups what is on it.</summary>
sealed class Card : Panel
{
    public Card(Theme theme)
    {
        BackColor = theme.Raised;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? BackColor);
        Look.Fill(e.Graphics, ClientRectangle, 8 * DeviceDpi / 96, BackColor);
    }
}

/// <summary>One reading in the pop-up: an icon and name, a large value and a note.</summary>
sealed class Stat : Control
{
    readonly Theme _theme;
    readonly string _glyph, _name;
    string _value = "–", _note = "";

    public Stat(Theme theme, string glyph, string name)
    {
        (_theme, _glyph, _name) = (theme, glyph, name);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = name;
    }

    // Skips the repaint when nothing changed.
    public void Show(string value, string note)
    {
        if (value == _value && note == _note) return;
        (_value, _note) = (value, note);
        AccessibleName = $"{_name}: {value}, {note}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int S(int pixels) => pixels * DeviceDpi / 96;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? _theme.Back);
        Look.Fill(g, ClientRectangle, S(8), _theme.Raised);
        const TextFormatFlags cut = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        int left = S(12), width = Width - left * 2;
        TextRenderer.DrawText(g, _glyph, Glyphs.Small, new Rectangle(left, S(10), S(18), S(18)), _theme.Muted, cut);
        TextRenderer.DrawText(g, _name, Style.Small, new Rectangle(left + S(23), S(10), width - S(23), S(18)), _theme.Muted, cut);
        TextRenderer.DrawText(g, _value, Style.Number, new Rectangle(left, S(32), width, S(28)), _theme.Text, cut);
        TextRenderer.DrawText(g, _note, Style.Small, new Rectangle(left, S(61), width, S(17)), _theme.Muted, cut);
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
    int Pad => S(16);
    int Inner => Width - Pad * 2;

    protected override void OnPaint(PaintEventArgs e)
    {
        Paints++;
        var g = e.Graphics;
        g.Clear(theme.Back);
        Look.Fill(g, ClientRectangle, S(10), theme.Raised);
        using var line = new Pen(theme.Line);
        if (_content is not { } c) return;

        const TextFormatFlags plain = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding, cut = plain | TextFormatFlags.EndEllipsis;
        int y = S(12);
        TextRenderer.DrawText(g, c.Title, Style.Body, new Rectangle(Pad, y, Inner, S(20)), theme.Muted, cut);
        y += S(20);
        TextRenderer.DrawText(g, c.Big, Style.Big, new Point(Pad - S(2), y), theme.Text, plain);
        y += S(50);
        TextRenderer.DrawText(g, c.Note, Style.Body, new Rectangle(Pad, y, Inner, S(20)), theme.Text, cut);
        y += S(26);

        using var fill = new SolidBrush(_bar);
        using var dashed = new Pen(theme.Muted) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        y += graphic switch
        {
            Graphic.BatteryCells => Cells(g, c.Bars, y, fill, line, dashed),
            Graphic.Bar => Fill(g, c.Bars, y, line),
            _ => Columns(g, c, y, fill),
        } + S(12);

        int columns = Math.Max(1, Inner / S(150)), width = Inner / columns;
        for (int i = 0; i < c.Facts.Length; i++)
        {
            int left = Pad + i % columns * width, top = y + i / columns * S(44);
            TextRenderer.DrawText(g, c.Facts[i].Label, Style.Small, new Rectangle(left, top, width - S(8), S(18)), theme.Muted, cut);
            TextRenderer.DrawText(g, c.Facts[i].Value, Style.Body, new Rectangle(left, top + S(17), width - S(8), S(20)), theme.Text, cut);
        }
    }

    // Bars: charge and full capacity, both as a share of the design capacity.
    int Cells(Graphics g, float[] bars, int y, Brush fill, Pen empty, Pen worn)
    {
        const int cells = 40;
        int height = S(40), gap = S(2);
        float width = (Inner - gap * (cells - 1)) / (float)cells;
        int healthy = Math.Min((int)Math.Round(bars[1] * cells), bars[1] < 0.995f ? cells - 1 : cells), charged = Math.Min((int)Math.Round(bars[0] * cells), healthy);
        for (int i = 0; i < cells; i++)
        {
            float x = Pad + i * (width + gap);
            if (i < charged) g.FillRectangle(fill, x, y, width, height);
            else g.DrawRectangle(i >= healthy ? worn : empty, x, y, width - 1, height - 1);
        }
        return height;
    }

    int Fill(Graphics g, float[] bars, int y, Pen border)
    {
        int height = S(14);
        Look.Fill(g, new RectangleF(Pad, y, Inner, height), height, border.Color);
        Look.Fill(g, new RectangleF(Pad, y, Math.Max(height, Inner * Math.Clamp(bars[0], 0, 1)), height), height, _bar);
        return height;
    }

    int Columns(Graphics g, Content c, int y, Brush fill)
    {
        int height = S(60), gap = S(graphic == Graphic.History ? 1 : 3), split = c.Split > 0 ? S(10) : 0;
        if (c.Bars.Length == 0) return height;
        float width = (Inner - split - gap * (c.Bars.Length - 1)) / (float)c.Bars.Length;
        for (int i = 0; i < c.Bars.Length; i++)
        {
            if (float.IsNaN(c.Bars[i])) continue;
            float bar = Math.Max(S(2), height * Math.Clamp(c.Bars[i], 0, 1));
            g.FillRectangle(fill, Pad + i * (width + gap) + (c.Split > 0 && i >= c.Split ? split : 0), y + height - bar, width, bar);
        }
        return height;
    }
}
