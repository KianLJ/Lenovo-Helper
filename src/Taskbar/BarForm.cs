using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LenovoHelper.Taskbar;

/// <summary>The bar itself. Call <see cref="Replace"/> to make it take over; until then it is only a window.</summary>
sealed class BarForm : Form
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    delegate void WinEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32")] static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint window, char[] name, int size);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    const int DefaultHeight = 48, PeekSeconds = 8;
    static readonly uint ExplorerRestarted = RegisterWindowMessageW("TaskbarCreated");

    readonly Theme _theme;
    readonly BarItem _clock;
    readonly ToolTip _tips = new();
    readonly System.Windows.Forms.Timer _minute = new(), _peek = new() { Interval = 1000 };
    readonly WinEvent _onForeground, _onShown;
    nint _foregroundHook, _shownHook;
    bool _replacing;
    int _peekLeft;

    public event Action? TurnOffRequested;

    public BarForm(Theme theme, List<Pin> pins)
    {
        _theme = theme;
        Text = "Lenovo Helper taskbar";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = new Font("Segoe UI", 9f);
        Padding = new Padding(0, S(2), 0, 0);
        Place();

        const string start = "\uECA5", quickSettings = "\uE9E9", up = "\uE70E";
        const Keys windows = Keys.LWin;
        // Docked items stack from the edge inwards, and the last one added is the outermost.
        var right = new List<BarItem>
        {
            Item("Show hidden icons", up, null, 36, () => _ = ShowTray()),
            Item("Wi-Fi, sound and other quick settings", quickSettings, null, 40, () => Press(windows, Keys.A)),
        };
        _clock = Item("Notifications and calendar", null, null, 88, () => Press(windows, Keys.N));
        right.Add(_clock);
        foreach (var item in right) { item.Dock = DockStyle.Right; Controls.Add(item); }

        var left = new List<BarItem> { Item("Start", start, null, 48, () => Press(windows)) };
        left[0].RightClicked += () => Press(windows, Keys.X);
        left.AddRange(pins.Select(p => Item(p.Name, null, p.Icon(), 44, p.Open)));
        foreach (var item in Enumerable.Reverse(left)) { item.Dock = DockStyle.Left; Controls.Add(item); }

        var menu = new ContextMenuStrip();
        menu.Items.Add("Task Manager", null, (_, _) => Press(Keys.ControlKey, Keys.ShiftKey, Keys.Escape));
        menu.Items.Add("Show the Windows taskbar for a moment", null, (_, _) => Peek());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Turn this taskbar off", null, (_, _) => TurnOffRequested?.Invoke());
        ContextMenuStrip = menu;

        ShowTime();
        _minute.Tick += (_, _) => ShowTime();
        _peek.Tick += (_, _) => PeekTick();
        // Kept in fields, because Windows holds on to them for as long as the hooks live.
        _onForeground = (_, _, _, _, _, _, _) => MakeWay();
        _onShown = (_, _, window, objectId, _, _, _) => { if (objectId == 0 && window == WindowsTaskbar.Window && Hiding) WindowsTaskbar.Hide(); };
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    bool Hiding => _replacing && _peekLeft == 0;

    BarItem Item(string name, string? glyph, Image? icon, int width, Action click)
    {
        var item = new BarItem(_theme, name, glyph, icon) { Width = S(width) };
        item.Clicked += click;
        _tips.SetToolTip(item, name);
        return item;
    }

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

    /// <summary>Hides the Windows taskbar and starts listening for full-screen windows.</summary>
    public void Replace()
    {
        const uint foreground = 3, outOfContext = 0;
        _replacing = true;
        _foregroundHook = SetWinEventHook(foreground, foreground, 0, _onForeground, 0, 0, outOfContext);
        TakeOver();
    }

    // Also needed after Explorer restarts, since that makes a new taskbar in a new process.
    void TakeOver()
    {
        const uint shown = 0x8002, outOfContext = 0;
        if (_shownHook != 0) UnhookWinEvent(_shownHook);
        uint thread = GetWindowThreadProcessId(WindowsTaskbar.Window, out uint explorer);
        _shownHook = thread == 0 ? 0 : SetWinEventHook(shown, shown, 0, _onShown, explorer, thread, outOfContext);
        if (Hiding) WindowsTaskbar.Hide();
        Place();
        MakeWay();
    }

    /// <summary>Covers the strip that Windows keeps free for its own taskbar.</summary>
    void Place()
    {
        var screen = Screen.PrimaryScreen!;
        int height = screen.Bounds.Bottom - screen.WorkingArea.Bottom;
        if (height <= 0) height = S(DefaultHeight);
        Bounds = new Rectangle(screen.Bounds.Left, screen.Bounds.Bottom - height, screen.Bounds.Width, height);
    }

    public static bool IsFullScreen(Rectangle window, Rectangle screen, string windowClass) =>
        windowClass is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow") && window.Contains(screen);

    void MakeWay()
    {
        if (!_replacing || _peekLeft > 0) return;
        nint window = GetForegroundWindow();
        var name = new char[128];
        bool full = window != 0 && GetWindowRect(window, out var r)
            && IsFullScreen(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), Screen.PrimaryScreen!.Bounds, new string(name, 0, GetClassNameW(window, name, name.Length)));
        SetVisible(!full);
    }

    void SetVisible(bool visible)
    {
        const uint keepPlace = 0x1 | 0x2 | 0x10;
        const nint topmost = -1;
        if (Visible != visible) Visible = visible;
        if (visible) SetWindowPos(Handle, topmost, 0, 0, 0, 0, keepPlace);
    }

    /// <summary>Opens Windows' own popup of tray icons, which works while its taskbar is hidden.</summary>
    async Task ShowTray()
    {
        if (WindowsTaskbar.TrayPopupIsOpen)
        {
            if (GetForegroundWindow() == WindowsTaskbar.TrayPopup) Press(Keys.Escape);
            return;
        }
        Press(Keys.LWin, Keys.B);
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(50);
            if (IsDisposed) return;
            // Enter may only be pressed once the tray has the focus, or it would go to the person's own window.
            if (GetForegroundWindow() is not 0 and var window && window == WindowsTaskbar.Window) { Press(Keys.Enter); return; }
        }
        // Windows ignores these keys while an admin window is in front.
        Peek();
    }

    /// <summary>Swaps the Windows taskbar in until the mouse has left it for a while.</summary>
    void Peek()
    {
        if (!_replacing) return;
        _peekLeft = PeekSeconds;
        WindowsTaskbar.Show();
        Visible = false;
        _peek.Start();
    }

    void PeekTick()
    {
        _peekLeft = Bounds.Contains(Cursor.Position) ? PeekSeconds : _peekLeft - 1;
        if (_peekLeft > 0) return;
        _peek.Stop();
        WindowsTaskbar.Hide();
        MakeWay();
    }

    void ShowTime()
    {
        var now = DateTime.Now;
        _clock.SetText($"{now:t}\n{now:d}");
        // Wakes once a minute, just after it changes.
        _minute.Interval = 60_050 - (now.Second * 1000 + now.Millisecond);
        _minute.Start();
    }

    static void Press(params Keys[] keys)
    {
        const uint up = 2;
        foreach (var key in keys) keybd_event((byte)key, 0, 0, 0);
        foreach (var key in keys.Reverse()) keybd_event((byte)key, 0, up, 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var line = new SolidBrush(_theme.Bar(null));
        e.Graphics.FillRectangle(line, 0, 0, Width, S(2));
    }

    protected override void WndProc(ref Message m)
    {
        const int displayChange = 0x7E, settingChange = 0x1A, timeChange = 0x1E;
        base.WndProc(ref m);
        if (!_replacing) return;
        if (m.Msg == (int)ExplorerRestarted) TakeOver();
        else if (m.Msg is displayChange or settingChange) { Place(); MakeWay(); }
        else if (m.Msg == timeChange) ShowTime();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
        if (_shownHook != 0) UnhookWinEvent(_shownHook);
        if (_replacing) { _replacing = false; WindowsTaskbar.Show(); }
        _minute.Dispose();
        _peek.Dispose();
        _tips.Dispose();
        base.OnFormClosed(e);
    }
}

/// <summary>One flat button on the bar: a symbol, an app icon or text.</summary>
sealed class BarItem : Control
{
    static readonly Font Symbols = new("Segoe Fluent Icons", 12f);

    readonly Theme _theme;
    readonly string? _glyph;
    readonly Image? _icon;
    string _text = "";
    bool _hover;

    public event Action? Clicked, RightClicked;

    public BarItem(Theme theme, string name, string? glyph, Image? icon)
    {
        (_theme, _glyph, _icon) = (theme, glyph, icon);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleName = name;
        AccessibleRole = AccessibleRole.PushButton;
    }

    public void SetText(string text)
    {
        if (_text == text) return;
        _text = text;
        AccessibleDescription = text;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (ClientRectangle.Contains(e.Location))
        {
            if (e.Button == MouseButtons.Left) Clicked?.Invoke();
            // Items without a right click of their own open the bar's menu.
            else if (e.Button == MouseButtons.Right && RightClicked is not null) { RightClicked(); return; }
        }
        base.OnMouseUp(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int contextMenu = 0x7B;
        if (m.Msg == contextMenu && RightClicked is not null) return;
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_hover ? _theme.Raised : _theme.Back);
        const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        if (_icon is not null)
        {
            int size = 24 * DeviceDpi / 96;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(_icon, (Width - size) / 2, (Height - size) / 2, size, size);
        }
        else if (_glyph is not null) TextRenderer.DrawText(g, _glyph, Symbols, ClientRectangle, _theme.Text, centre);
        // An app without an icon still needs to be recognisable.
        else TextRenderer.DrawText(g, _text.Length > 0 ? _text : AccessibleName, Font, ClientRectangle, _theme.Text, _text.Length > 0 ? centre : centre | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _icon?.Dispose();
        base.Dispose(disposing);
    }
}
