using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LenovoHelper;

/// <summary>Icons from Windows' own symbol font.</summary>
static class Glyphs
{
    public const string Slow = "\uEC48", Medium = "\uEC49", Fast = "\uEC4A", Sliders = "\uE9E9", Chip = "\uE950", Card = "\uF211", Battery = "\uEBAA",
        Charging = "\uE83E", Saver = "\uE863", Screen = "\uE7F4", Keyboard = "\uE765", Palette = "\uE790", Pulse = "\uE9D9", Keys = "\uEDA7", Gear = "\uE713",
        Shield = "\uEA18", Close = "\uE8BB", Tick = "\uE73E";

    public static readonly Font Tiny = new("Segoe Fluent Icons", 7.5f), Small = new("Segoe Fluent Icons", 11f), Large = new("Segoe Fluent Icons", 17f);
}

/// <summary>Shared drawing for the app and the taskbar.</summary>
static class Look
{
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    public static Color Mix(Color from, Color to, float share) =>
        Color.FromArgb((int)(from.R + (to.R - from.R) * share), (int)(from.G + (to.G - from.G) * share), (int)(from.B + (to.B - from.B) * share));

    static GraphicsPath Shape(RectangleF box, float radius)
    {
        float size = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
        var path = new GraphicsPath();
        path.AddArc(box.X, box.Y, size, size, 180, 90);
        path.AddArc(box.Right - size, box.Y, size, size, 270, 90);
        path.AddArc(box.Right - size, box.Bottom - size, size, size, 0, 90);
        path.AddArc(box.X, box.Bottom - size, size, size, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Fill(Graphics g, RectangleF box, float radius, Color color)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // Without the half pixel the right and bottom edges come out blurred.
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var path = Shape(box, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Default;
    }

    public static void Ring(Graphics g, RectangleF box, float radius, Color color, float width)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Shape(box, radius);
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
        g.SmoothingMode = SmoothingMode.None;
    }

    static int Native(Color c) => c.R | c.G << 8 | c.B << 16;

    /// <summary>Rounded corners for a window without a frame.</summary>
    public static void RoundWindow(nint window, Theme theme)
    {
        const int corners = 33, border = 34, round = 2;
        DwmSetWindowAttribute(window, corners, round, sizeof(int));
        DwmSetWindowAttribute(window, border, Native(theme.Line), sizeof(int));
    }

    static readonly Lazy<Icon> AppIcon = new(() => new Icon(typeof(Look).Assembly.GetManifestResourceStream("icon.ico")!));

    /// <summary>Gives the title bar the app's icon and the window's own colour. Older Windows versions ignore the colour.</summary>
    public static void MatchTitleBar(Form form, Theme theme)
    {
        form.Icon = AppIcon.Value;
        form.HandleCreated += (_, _) =>
        {
            const int caption = 35, text = 36;
            DwmSetWindowAttribute(form.Handle, caption, Native(theme.Back), sizeof(int));
            DwmSetWindowAttribute(form.Handle, text, Native(theme.Text), sizeof(int));
        };
    }
}

/// <summary>Moves between 0 and 1 in about a tenth of a second. Its timer only runs during that time.</summary>
sealed class Fade(Control owner, bool on = false)
{
    const float Step = 0.17f;
    System.Windows.Forms.Timer? _timer;
    float _goal = on ? 1 : 0;

    public float Value { get; private set; } = on ? 1 : 0;

    public void To(bool on)
    {
        _goal = on ? 1 : 0;
        // Follows the Windows setting that turns animations off.
        if (!SystemInformation.UIEffectsEnabled || !owner.IsHandleCreated || !owner.Visible) { Stop(); Value = _goal; owner.Invalidate(); return; }
        if (_timer is not null || Value == _goal) return;
        _timer = new System.Windows.Forms.Timer { Interval = 15 };
        _timer.Tick += (_, _) =>
        {
            Value = _goal > Value ? Math.Min(_goal, Value + Step) : Math.Max(_goal, Value - Step);
            if (Value == _goal) Stop();
            owner.Invalidate();
        };
        _timer.Start();
    }

    public void Stop() { _timer?.Dispose(); _timer = null; }
}

/// <summary>Menus in the app's own colours, with rounded corners.</summary>
sealed class MenuLook : ToolStripProfessionalRenderer
{
    readonly Theme _theme;

    MenuLook(Theme theme) => _theme = theme;

    public static void Apply(ContextMenuStrip menu, Theme theme)
    {
        menu.Renderer = new MenuLook(theme);
        menu.BackColor = theme.Raised;
        menu.ForeColor = theme.Text;
        menu.Font = new Font("Segoe UI", 9.5f);
        int pad = 5 * menu.DeviceDpi / 96;
        menu.Padding = new Padding(pad / 2, pad, pad / 2, pad);
        foreach (var item in menu.Items.OfType<ToolStripMenuItem>()) item.Padding = new Padding(0, pad, 0, pad);
        if (menu.IsHandleCreated) Look.RoundWindow(menu.Handle, theme);
        else menu.HandleCreated += (_, _) => Look.RoundWindow(menu.Handle, theme);
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(_theme.Raised);
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Selected) Look.Fill(e.Graphics, new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2), 5, _theme.Hover);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(_theme.Line);
        e.Graphics.DrawLine(pen, 10, e.Item.Height / 2, e.Item.Width - 10, e.Item.Height / 2);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) =>
        TextRenderer.DrawText(e.Graphics, Glyphs.Tick, Glyphs.Small, e.ImageRectangle, _theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _theme.Text : _theme.Muted;
        base.OnRenderItemText(e);
    }
}
