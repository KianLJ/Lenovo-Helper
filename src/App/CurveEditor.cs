using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>Ten bars, one per temperature. Drag a bar, or pick one with left and right and move it with up and down.</summary>
sealed class CurveEditor : Control
{
    readonly Theme _theme;
    readonly FanPoints _fans;
    int _point;

    public int[] Steps { get; private set; }

    public CurveEditor(Theme theme, FanPoints fans, int[] steps)
    {
        (_theme, _fans, Steps) = (theme, fans, steps);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = theme.Back;
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
        Describe();
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    string Summary => $"CPU {_fans.CpuCelsius[_point]} °C or GPU {_fans.GpuCelsius[_point]} °C: CPU fan {Rpm(_fans.CpuRpm)}, GPU fan {Rpm(_fans.GpuRpm)}";
    string Rpm(int[] speeds) => speeds[Steps[_point] - 1] is > 0 and var rpm ? $"{rpm} rpm" : "off";

    void Describe() => AccessibleName = $"Fan curve. {Summary}";

    public void Set(int[] steps)
    {
        Steps = steps;
        Describe();
        Invalidate();
    }

    void Change(int point, int step)
    {
        _point = point;
        Set(_fans.With(Steps, point, step));
    }

    Rectangle Plot => new(0, S(28), Width, Height - S(28) - S(44));

    void MoveTo(Point mouse)
    {
        int point = Math.Clamp(mouse.X * FanPoints.Count / Math.Max(1, Width), 0, FanPoints.Count - 1);
        Change(point, (int)Math.Ceiling((Plot.Bottom - mouse.Y) * (double)FanPoints.Count / Plot.Height));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left) MoveTo(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.Left) return;
        // Stays on the bar where the drag began, so moving sideways by accident changes nothing else.
        Change(_point, (int)Math.Ceiling((Plot.Bottom - e.Y) * (double)FanPoints.Count / Plot.Height));
    }

    protected override bool IsInputKey(Keys keys) => keys is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keys);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Left or Keys.Right) { _point = Math.Clamp(_point + (e.KeyCode == Keys.Left ? -1 : 1), 0, FanPoints.Count - 1); Set(Steps); }
        if (e.KeyCode is Keys.Up or Keys.Down) Change(_point, Steps[_point] + (e.KeyCode == Keys.Up ? 1 : -1));
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Back);
        TextRenderer.DrawText(g, Summary, Style.Body, new Rectangle(0, 0, Width, S(24)), _theme.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        var plot = Plot;
        float width = Width / (float)FanPoints.Count;
        int gap = S(6);
        using var bar = new SolidBrush(Enabled ? _theme.Bar(PowerMode.Custom) : _theme.Muted);
        using var empty = new SolidBrush(_theme.Raised);
        using var floor = new Pen(_theme.Text, S(2));
        using var ring = new Pen(_theme.Text, S(2));
        for (int i = 0; i < FanPoints.Count; i++)
        {
            int x = (int)(i * width) + gap / 2, w = (int)width - gap, height = plot.Height * Steps[i] / FanPoints.Count, lowest = plot.Bottom - plot.Height * _fans.Minimum[i] / FanPoints.Count;
            g.FillRectangle(empty, x, plot.Top, w, plot.Height);
            g.FillRectangle(bar, x, plot.Bottom - height, w, height);
            g.DrawLine(floor, x, lowest, x + w, lowest);
            if (i == _point && Focused) g.DrawRectangle(ring, x - S(2), plot.Top - S(2), w + S(4), plot.Height + S(4));
            Label(_fans.CpuCelsius[i], plot.Bottom + S(6));
            Label(_fans.GpuCelsius[i], plot.Bottom + S(24));

            void Label(int celsius, int y) => TextRenderer.DrawText(g, $"{celsius}°", Style.Small, new Rectangle(x, y, w, S(18)), _theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }
    }
}
