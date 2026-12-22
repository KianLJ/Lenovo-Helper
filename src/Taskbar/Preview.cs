using System.Runtime.InteropServices;

namespace LenovoHelper.Taskbar;

/// <summary>A small window above a button on the bar. It never takes the focus.</summary>
abstract class Floating : Form
{
    [DllImport("user32")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    protected Theme Theme { get; }

    protected Floating(Theme theme)
    {
        Theme = theme;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = theme.Raised;
        ForeColor = theme.Text;
        Font = new Font("Segoe UI", 9f);
        DoubleBuffered = true;
    }

    protected int S(int pixels) => pixels * DeviceDpi / 96;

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
        Look.RoundWindow(Handle, Theme);
    }

    protected void PlaceAbove(Rectangle button, int width, int height)
    {
        var screen = Screen.PrimaryScreen!.Bounds;
        int x = Math.Clamp(button.Left + (button.Width - width) / 2, screen.Left + S(8), screen.Right - width - S(8));
        Bounds = new Rectangle(x, button.Top - height - S(8), width, height);
    }

    protected void Raise()
    {
        Invalidate();
        Visible = true;
        const uint keepPlace = 0x1 | 0x2 | 0x10;
        SetWindowPos(Handle, -1, 0, 0, 0, 0, keepPlace);
    }
}

/// <summary>The details behind one reading.</summary>
sealed class DetailsCard : Floating
{
    const int CardWidth = 290, Edge = 14, Row = 22, Head = 82;
    static readonly Font Large = new("Segoe UI Semibold", 15f);

    Details? _details;

    public DetailsCard(Theme theme) : base(theme) => AccessibleName = "Reading details";

    /// <param name="button">Where its button is on the screen.</param>
    public void ShowFor(Details details, Rectangle button)
    {
        _details = details;
        Text = details.Title;
        AccessibleDescription = string.Join(", ", [details.Big, details.Note, .. details.Facts.Select(f => $"{f.Label} {f.Value}")]);
        PlaceAbove(button, S(CardWidth), S(Head + Edge) + details.Facts.Length * S(Row));
        Raise();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Raised);
        if (_details is not { } d) return;
        const TextFormatFlags left = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        int edge = S(Edge), width = Width - edge * 2;
        TextRenderer.DrawText(g, d.Title, Font, new Rectangle(edge, S(8), width, S(18)), Theme.Muted, left);
        TextRenderer.DrawText(g, d.Big, Large, new Rectangle(edge, S(26), width, S(30)), Theme.Text, left);
        TextRenderer.DrawText(g, d.Note, Font, new Rectangle(edge, S(56), width, S(18)), Theme.Muted, left);
        using var line = new Pen(Theme.Line);
        if (d.Facts.Length > 0) g.DrawLine(line, edge, S(80), Width - edge, S(80));
        for (int i = 0; i < d.Facts.Length; i++)
        {
            var row = new Rectangle(edge, S(Head + Edge / 2) + i * S(Row), width, S(Row));
            TextRenderer.DrawText(g, d.Facts[i].Label, Font, row, Theme.Muted, left);
            TextRenderer.DrawText(g, d.Facts[i].Value, Font, row, Theme.Text, left | TextFormatFlags.Right);
        }
    }
}

/// <summary>
/// A live picture of one window, with a cross to close it. Windows draws the picture itself, so nothing is copied here,
/// and it only exists while it is on screen.
/// </summary>
sealed class Preview : Floating
{
    [StructLayout(LayoutKind.Sequential)] struct Edges { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Options { public uint Used; public Edges Target, Source; public byte Opacity; public int Visible, ClientOnly; }

    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(nint target, nint source, out nint picture);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(nint picture);
    [DllImport("dwmapi")] static extern int DwmQueryThumbnailSourceSize(nint picture, out Size size);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(nint picture, in Options options);

    const int PictureWidth = 256, PictureHeight = 160, Head = 36, Edge = 10;

    readonly Fade _cross;
    nint _picture;
    Image? _icon;
    bool _overCross;

    public nint Window { get; private set; }
    public event Action<nint>? Chosen, CloseAsked;

    public Preview(Theme theme) : base(theme)
    {
        _cross = new Fade(this);
        AccessibleName = "Window preview";
    }

    public Rectangle Cross => new(Width - S(34), S(5), S(28), S(26));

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
        PlaceAbove(button, width, height);
        if (_picture != 0)
        {
            const uint target = 1, visible = 8;
            int left = (width - size.Width) / 2;
            var options = new Options { Used = target | visible, Target = new Edges { Left = left, Top = S(Head), Right = left + size.Width, Bottom = S(Head) + size.Height }, Visible = 1 };
            DwmUpdateThumbnailProperties(_picture, options);
        }
        Raise();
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
        g.Clear(Theme.Raised);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        int icon = S(16), left = S(12);
        if (_icon is not null) { g.DrawImage(_icon, left, (S(Head) - icon) / 2, icon, icon); left += icon + S(8); }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Cross.Left - left - S(4), S(Head)), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        var red = Color.FromArgb(196, 43, 28);
        Look.Fill(g, Cross, S(5), Look.Mix(Theme.Raised, red, _cross.Value));
        TextRenderer.DrawText(g, Glyphs.Close, Glyphs.Tiny, Cross, Look.Mix(Theme.Text, Color.White, _cross.Value), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (_picture != 0) return;
        int big = S(48);
        var area = new Rectangle(S(Edge), S(Head), Width - S(Edge) * 2, Height - S(Head) - S(Edge));
        Look.Fill(g, area, S(6), Theme.Back);
        if (_icon is not null) g.DrawImage(_icon, area.X + (area.Width - big) / 2, area.Y + (area.Height - big) / 2, big, big);
    }

    protected override void Dispose(bool disposing)
    {
        Drop();
        if (disposing) _cross.Stop();
        base.Dispose(disposing);
    }
}
