namespace LenovoHelper;

/// <summary>A row of colours to pick from. The last one opens Windows' colour picker.</summary>
sealed class ColorDots : FlowLayoutPanel
{
    static readonly (string Name, Color Color)[] Presets =
    [
        ("White", Color.White), ("Red", Color.FromArgb(255, 0, 0)), ("Orange", Color.FromArgb(255, 90, 0)), ("Green", Color.FromArgb(0, 255, 60)),
        ("Cyan", Color.FromArgb(0, 200, 255)), ("Blue", Color.FromArgb(0, 60, 255)), ("Purple", Color.FromArgb(150, 0, 255)),
    ];

    readonly List<Dot> _dots = [];
    Color? _current;

    public event Action<Color>? Picked;
    /// <summary>True while Windows' picker is open, which takes the focus from this window.</summary>
    public bool Picking { get; private set; }

    public ColorDots(Theme theme)
    {
        AccessibleName = "Keyboard colour";
        AccessibleRole = AccessibleRole.Grouping;
        WrapContents = false;
        FlowDirection = FlowDirection.LeftToRight;
        int size = 28 * DeviceDpi / 96;
        var tips = new ToolTip();
        Disposed += (_, _) => tips.Dispose();
        foreach (var (name, color) in Presets) Add(name, color).Click += (_, _) => Picked?.Invoke(color);
        Add("Another colour", null).Click += (_, _) => PickOther();
        Size = new Size(size * _dots.Count, size);

        Dot Add(string name, Color? color)
        {
            var dot = new Dot(theme, color) { Size = new Size(size, size), Margin = Padding.Empty, AccessibleName = name, AccessibleRole = AccessibleRole.RadioButton };
            tips.SetToolTip(dot, name);
            _dots.Add(dot);
            Controls.Add(dot);
            return dot;
        }
    }

    public void Select(Color? color)
    {
        _current = color;
        bool known = false;
        foreach (var dot in _dots)
        {
            bool on = dot.Color is { } c ? c.ToArgb() == color?.ToArgb() : color is not null && !known;
            known |= on;
            dot.Mark(on, color);
        }
    }

    void PickOther()
    {
        using var dialog = new ColorDialog { FullOpen = true, Color = _current ?? Color.White };
        Picking = true;
        try { if (dialog.ShowDialog(FindForm()) == DialogResult.OK) Picked?.Invoke(Color.FromArgb(dialog.Color.R, dialog.Color.G, dialog.Color.B)); }
        finally { Picking = false; }
    }

    sealed class Dot : Button
    {
        readonly Theme _theme;
        readonly Fade _hover;
        bool _on;
        Color _shown;

        public Color? Color { get; }

        public Dot(Theme theme, Color? color)
        {
            (_theme, Color, _shown) = (theme, color, color ?? theme.Hover);
            _hover = new Fade(this);
            // Otherwise dark mode draws its own button instead.
            FlatStyle = FlatStyle.Flat;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void Mark(bool on, Color? current)
        {
            _on = on;
            // The last dot takes on a colour that isn't one of the others.
            if (Color is null) _shown = on && current is { } c ? c : _theme.Hover;
            AccessibleDescription = on ? "Selected" : "Not selected";
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(true); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(false); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? _theme.Back);
            float full = Width, size = full * (0.6f + 0.1f * _hover.Value), at = (full - size) / 2;
            Look.Fill(g, new RectangleF(at, at, size, size), size, _shown);
            // Keeps white visible on white, and black on black.
            Look.Ring(g, new RectangleF(at, at, size - 1, size - 1), size, _theme.Line, 1);
            if (Color is null)
                TextRenderer.DrawText(g, Glyphs.Palette, Glyphs.Tiny, ClientRectangle, _on && _shown.GetBrightness() > 0.5f ? System.Drawing.Color.Black : _on ? System.Drawing.Color.White : _theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (_on || Focused && ShowFocusCues) Look.Ring(g, new RectangleF(1.5f, 1.5f, full - 4, full - 4), full, _theme.Text, _on ? 1.6f : 1);
        }

        protected override void Dispose(bool disposing) { if (disposing) _hover.Stop(); base.Dispose(disposing); }
    }
}
