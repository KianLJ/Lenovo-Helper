using System.Runtime.InteropServices;

namespace LenovoHelper.Taskbar;

/// <summary>
/// A live picture of one window, with a cross to close it. Windows draws the picture itself, so nothing is copied here,
/// and it only exists while it is on screen.
/// </summary>
sealed class Preview : Form
{
    [StructLayout(LayoutKind.Sequential)] struct Edges { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Options { public uint Used; public Edges Target, Source; public byte Opacity; public int Visible, ClientOnly; }

    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(nint target, nint source, out nint picture);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(nint picture);
    [DllImport("dwmapi")] static extern int DwmQueryThumbnailSourceSize(nint picture, out Size size);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(nint picture, in Options options);
    [DllImport("user32")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    const int PictureWidth = 256, PictureHeight = 160, Head = 36, Edge = 10;

    readonly Theme _theme;
    readonly Fade _cross;
    nint _picture;
    Image? _icon;
    bool _overCross;

    public nint Window { get; private set; }
    public event Action<nint>? Chosen, CloseAsked;

    public Preview(Theme theme)
    {
        _theme = theme;
        _cross = new Fade(this);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = theme.Raised;
        ForeColor = theme.Text;
        Font = new Font("Segoe UI", 9f);
        AccessibleName = "Window preview";
        DoubleBuffered = true;
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    public Rectangle Cross => new(Width - S(34), S(5), S(28), S(26));

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int noActivate = 0x08000000, toolWindow = 0x80;
            var p = base.CreateParams;
            p.ExStyle |= noActivate | toolWindow;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Look.RoundWindow(Handle, _theme);
    }

    /// <param name="button">Where its button is on the screen.</param>
    public void ShowFor(nint window, string title, Image? icon, Rectangle button)
    {
        Drop();
        (Window, Text, _icon, _overCross) = (window, title, icon, false);
        _cross.Stop();
        var size = new Size(S(PictureWidth), S(PictureHeight));
        // A minimised window has no picture to show, so it gets its icon instead.
        if (!OpenWindows.IsMinimised(window) && DwmRegisterThumbnail(Handle, window, out _picture) == 0
            && DwmQueryThumbnailSourceSize(_picture, out var full) == 0 && full is { Width: > 0, Height: > 0 })
        {
            double scale = Math.Min(1, Math.Min((double)size.Width / full.Width, (double)size.Height / full.Height));
            size = new Size((int)(full.Width * scale), (int)(full.Height * scale));
        }
        else size.Height = S(96);
        int width = Math.Max(size.Width, S(180)) + S(Edge) * 2, height = S(Head) + size.Height + S(Edge);
        var screen = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(button.Left + (button.Width - width) / 2, screen.Left + S(8), screen.Right - width - S(8));
        Bounds = new Rectangle(x, button.Top - height - S(8), width, height);
        if (_picture != 0)
        {
            const uint target = 1, visible = 8;
            int left = (width - size.Width) / 2;
            var options = new Options { Used = target | visible, Target = new Edges { Left = left, Top = S(Head), Right = left + size.Width, Bottom = S(Head) + size.Height }, Visible = 1 };
            DwmUpdateThumbnailProperties(_picture, options);
        }
        Invalidate();
        Visible = true;
        const uint keepPlace = 0x1 | 0x2 | 0x10;
        SetWindowPos(Handle, -1, 0, 0, 0, 0, keepPlace);
    }

    public new void Hide()
    {
        Drop();
        Window = 0;
        _icon = null;
        Visible = false;
    }

    void Drop()
    {
        if (_picture != 0) DwmUnregisterThumbnail(_picture);
        _picture = 0;
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Over(Cross.Contains(e.Location)); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Over(false); }

    void Over(bool cross)
    {
        if (cross == _overCross) return;
        _overCross = cross;
        _cross.To(cross);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!ClientRectangle.Contains(e.Location) || Window == 0) return;
        if (e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left && Cross.Contains(e.Location)) CloseAsked?.Invoke(Window);
        else if (e.Button == MouseButtons.Left) Chosen?.Invoke(Window);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Raised);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        int icon = S(16), left = S(12);
        if (_icon is not null) { g.DrawImage(_icon, left, (S(Head) - icon) / 2, icon, icon); left += icon + S(8); }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Cross.Left - left - S(4), S(Head)), _theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        var red = Color.FromArgb(196, 43, 28);
        Look.Fill(g, Cross, S(5), Look.Mix(_theme.Raised, red, _cross.Value));
        TextRenderer.DrawText(g, Glyphs.Close, Glyphs.Tiny, Cross, Look.Mix(_theme.Text, Color.White, _cross.Value), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (_picture != 0) return;
        int big = S(48);
        var area = new Rectangle(S(Edge), S(Head), Width - S(Edge) * 2, Height - S(Head) - S(Edge));
        Look.Fill(g, area, S(6), _theme.Back);
        if (_icon is not null) g.DrawImage(_icon, area.X + (area.Width - big) / 2, area.Y + (area.Height - big) / 2, big, big);
    }

    protected override void Dispose(bool disposing)
    {
        Drop();
        if (disposing) _cross.Stop();
        base.Dispose(disposing);
    }
}
