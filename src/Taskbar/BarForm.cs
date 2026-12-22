using System.Diagnostics;
using System.Runtime.InteropServices;
using LenovoHelper.Hardware;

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
    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] static extern bool RegisterShellHookWindow(nint window);
    [DllImport("user32")] static extern bool DeregisterShellHookWindow(nint window);
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    const int DefaultHeight = 48, PeekSeconds = 8, StartWidth = 48, IconWidth = 44, WindowWidth = 170, PreviewDelayMs = 350, PreviewLeaveMs = 220;
    static readonly uint ExplorerRestarted = RegisterWindowMessageW("TaskbarCreated"), ShellHook = RegisterWindowMessageW("SHELLHOOK");

    sealed record OpenWindow(nint Handle, App App, Pin? Pin, BarItem Item);

    readonly Theme _theme;
    readonly BarItem _clock, _cpu, _gpu, _battery, _mode;
    readonly BarItem _start;
    readonly Preview _preview;
    readonly DetailsCard _details;
    readonly System.Windows.Forms.Timer _open = new() { Interval = PreviewDelayMs }, _leave = new() { Interval = PreviewLeaveMs };
    nint _hovered;
    /// <summary>The reading under the mouse. Its details are asked for once the mouse has rested there.</summary>
    (string Name, BarItem Item)? _topic;
    bool _asked;
    readonly ToolTip _tips = new();
    readonly System.Windows.Forms.Timer _minute = new(), _peek = new() { Interval = 1000 }, _refresh = new() { Interval = 100 };
    readonly WinEvent _onForeground, _onShown, _onCloaked;
    readonly List<(Pin Pin, BarItem Item)> _pins = [];
    readonly List<OpenWindow> _windows = [];
    /// <summary>Pins and windows from left to right. A pin whose app is open is hidden just before its first window.</summary>
    readonly List<BarItem> _order = [];
    BarItem? _dragged;
    int _appsLeft;
    nint _foregroundHook, _shownHook, _cloakedHook;
    bool _replacing, _tracking;
    int _peekLeft;

    BarStatus? _status;

    /// <summary>One of <see cref="BarWords"/>, for Lenovo Helper.</summary>
    public event Action<string>? Say;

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
        Place();

        const string start = "\uECA5", quickSettings = "\uE9E9", up = "\uE70E";
        const Keys windows = Keys.LWin;
        // Docked items stack from the edge inwards, and the last one added is the outermost.
        _cpu = Reading("CPU temperature", "CPU", 56, BarWords.Cpu);
        _gpu = Reading("NVIDIA GPU temperature", "GPU", 58, BarWords.Gpu);
        _battery = Reading("Battery", "Battery", 64, BarWords.Battery);
        _mode = Item("Power mode", null, null, 118, ShowModes);
        _mode.Symbol = (g, box) => ModeBars.Draw(g, box, _theme, _status?.Mode);
        _mode.Shown = false;
        var right = new List<BarItem>
        {
            _cpu, _gpu, _battery, _mode,
            Item("Show hidden icons", up, null, 36, () => _ = ShowTray()),
            Item("Wi-Fi, sound and other quick settings", quickSettings, null, 40, () => Press(windows, Keys.A)),
        };
        _clock = Item("Notifications and calendar", null, null, 88, () => Press(windows, Keys.N));
        right.Add(_clock);
        foreach (var item in right) { item.Dock = DockStyle.Right; Controls.Add(item); }

        _start = Item("Start", start, null, StartWidth, () => Press(windows));
        _start.RightClicked += () => Press(windows, Keys.X);
        Controls.Add(_start);
        foreach (var pin in pins) AddPin(pin);
        Arrange();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Task Manager", null, (_, _) => Press(Keys.ControlKey, Keys.ShiftKey, Keys.Escape));
        menu.Items.Add("Show the Windows taskbar for a moment", null, (_, _) => Peek());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Turn this taskbar off", null, (_, _) => Say?.Invoke(BarWords.TurnOff));
        MenuLook.Apply(menu, theme);
        ContextMenuStrip = menu;

        _preview = new Preview(theme);
        _preview.MouseEnter += (_, _) => _leave.Stop();
        _preview.MouseLeave += (_, _) => _leave.Start();
        _preview.Chosen += window => { HidePreview(); OpenWindows.Switch(window); };
        _preview.CloseAsked += window => { HidePreview(); OpenWindows.Close(window); };
        _details = new DetailsCard(theme);
        _open.Tick += (_, _) => { _open.Stop(); if (_topic is null) ShowPreview(); else AskDetails(); };
        _leave.Tick += (_, _) => HidePreview();

        ShowTime();
        _minute.Tick += (_, _) => ShowTime();
        _peek.Tick += (_, _) => PeekTick();
        // Kept in fields, because Windows holds on to them for as long as the hooks live.
        _onForeground = (_, _, _, _, _, _, _) => { MakeWay(); MarkFront(); };
        _onCloaked = (_, _, _, objectId, _, _, _) => { if (objectId == 0) RefreshSoon(); };
        _refresh.Tick += (_, _) => { _refresh.Stop(); RefreshWindows(); };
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

    BarItem Reading(string name, string caption, int width, string topic)
    {
        var item = Item(name, null, null, width, () =>
        {
            // Without this the dashboard could open behind the window in front.
            const int anyProcess = -1;
            AllowSetForegroundWindow(anyProcess);
            Say?.Invoke(BarWords.Dashboard);
        });
        item.Caption = caption;
        item.Shown = false;
        // The card says more than a tip would.
        _tips.SetToolTip(item, null);
        item.MouseEnter += (_, _) => Hover(item, topic);
        item.MouseLeave += (_, _) => { _open.Stop(); _leave.Start(); };
        item.MouseDown += (_, _) => HidePreview();
        return item;
    }

    public void ShowStatus(BarStatus status)
    {
        bool rearrange = _status is null || _status.Readings != status.Readings || _status.Mode is null != status.Mode is null || _status.Battery is null != status.Battery is null || _status.Centred != status.Centred;
        _status = status;
        _cpu.SetText(status.Cpu is { } cpu ? $"{cpu} °C" : "–");
        _gpu.SetText(status.GpuText);
        _battery.Caption = status.Charging ? "Charging" : "Battery";
        _battery.SetText($"{status.Battery}%");
        _mode.SetText(status.Mode?.ToString() ?? "");
        ShowDetails();
        if (!rearrange) return;
        _cpu.Shown = _gpu.Shown = status.Readings;
        _battery.Shown = status is { Readings: true, Battery: not null };
        _mode.Shown = status.Mode is not null;
        Arrange();
    }

    void ShowModes()
    {
        if (_status is null) return;
        var modes = Enum.GetValues<PowerMode>().Where(m => m != PowerMode.Custom || _status.HasCustom).ToArray();
        ShowMenu(_mode, Array.IndexOf(modes, _status.Mode), [.. modes.Select(m => (m.ToString(), (Action)(() => Say?.Invoke(BarWords.Mode + (int)m))))]);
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
        _replacing = true;
        TrackWindows();
        TakeOver();
    }

    /// <summary>Starts showing open windows. Windows reports each change, so nothing here checks on a timer.</summary>
    public void TrackWindows()
    {
        const uint foreground = 3, cloaked = 0x8017, uncloaked = 0x8018, outOfContext = 0;
        _tracking = true;
        _foregroundHook = SetWinEventHook(foreground, foreground, 0, _onForeground, 0, 0, outOfContext);
        // Changing virtual desktop only cloaks windows.
        _cloakedHook = SetWinEventHook(cloaked, uncloaked, 0, _onCloaked, 0, 0, outOfContext);
        RegisterShellHookWindow(Handle);
        RefreshWindows();
    }

    // One start opens several windows at once, and a new window often gets its title a moment later.
    void RefreshSoon()
    {
        if (_tracking && Visible && !_refresh.Enabled) _refresh.Start();
    }

    void RefreshWindows()
    {
        if (!_tracking) return;
        var open = OpenWindows.All();
        foreach (var gone in _windows.Where(w => !open.Contains(w.Handle)).ToList())
        {
            if (_preview.Window == gone.Handle || _hovered == gone.Handle) HidePreview();
            _windows.Remove(gone);
            Discard(gone.Item);
        }
        // Oldest first, so that a new window goes to the end.
        foreach (nint window in Enumerable.Reverse(open).Where(h => _windows.All(w => w.Handle != h)).ToList())
        {
            var app = OpenWindows.AppOf(window);
            var pin = _pins.Select(p => p.Pin).FirstOrDefault(p => p.Owns(app));
            var icon = pin?.Icon() ?? (app.Launch is { } launch ? Shell.Icon(launch) : null);
            var item = Item(OpenWindows.Title(window), null, icon, WindowWidth, () => OpenWindows.SwitchOrMinimise(window));
            item.IsWindow = true;
            // The preview shows the title.
            _tips.SetToolTip(item, null);
            item.MouseEnter += (_, _) => Hover(window);
            item.MouseLeave += (_, _) => { _open.Stop(); _leave.Start(); };
            item.MouseDown += (_, _) => HidePreview();
            item.MiddleClicked += () => OpenAnother(window);
            item.RightClicked += () => ShowMenu(window);
            Movable(item);
            Controls.Add(item);
            // Next to the app's other windows, or where its pin is, or else at the end.
            var beside = _windows.LastOrDefault(w => pin is not null && w.Pin == pin)?.Item ?? _pins.Find(p => p.Pin == pin).Item;
            _order.Insert(beside is null ? _order.Count : _order.IndexOf(beside) + 1, item);
            _windows.Add(new(window, app, pin, item));
        }
        foreach (var w in _windows) ShowTitle(w);
        MarkFront();
        Arrange();
    }

    void ShowTitle(OpenWindow window)
    {
        var title = OpenWindows.Title(window.Handle);
        if (title.Length == 0 || title == window.Item.AccessibleName) return;
        window.Item.AccessibleName = title;
        window.Item.Invalidate();
    }

    void Hover(BarItem reading, string topic)
    {
        if (_topic is null) HidePreview();
        _leave.Stop();
        _topic = (topic, reading);
        if (_details.Visible) AskDetails();
        else { _open.Stop(); _open.Start(); }
    }

    void AskDetails()
    {
        if (!Visible || _topic is not { } topic) return;
        _asked = true;
        Say?.Invoke(BarWords.More + topic.Name);
    }

    void ShowDetails()
    {
        if (_asked && _topic is { } topic && Details.Parse(_status?.Details) is { } details && details.Topic == topic.Name)
            _details.ShowFor(details, topic.Item.RectangleToScreen(topic.Item.ClientRectangle));
    }

    void Hover(nint window)
    {
        if (_topic is not null) HidePreview();
        _leave.Stop();
        _hovered = window;
        // Once one is open, moving along the bar changes it at once.
        if (_preview.Visible) ShowPreview();
        else { _open.Stop(); _open.Start(); }
    }

    void ShowPreview()
    {
        if (!Visible || _windows.Find(w => w.Handle == _hovered) is not { } w) return;
        _preview.ShowFor(w.Handle, w.Item.AccessibleName ?? "", w.Item.Icon, w.Item.RectangleToScreen(w.Item.ClientRectangle));
    }

    void HidePreview()
    {
        _open.Stop();
        _leave.Stop();
        _hovered = 0;
        if (_preview.Visible) _preview.Hide();
        _topic = null;
        _details.Visible = false;
        if (!_asked) return;
        _asked = false;
        Say?.Invoke(BarWords.Less);
    }

    void MarkFront()
    {
        foreach (var w in _windows) w.Item.InFront = OpenWindows.IsInFront(w.Handle);
    }

    void AddPin(Pin pin)
    {
        var item = Item(pin.Name, null, pin.Icon(), IconWidth, pin.Open);
        item.MiddleClicked += pin.Open;
        item.RightClicked += () => ShowMenu(item, -1, ("Unpin", () => Unpin(pin)));
        Movable(item);
        Controls.Add(item);
        _order.Add(item);
        _pins.Add((pin, item));
    }

    void Unpin(Pin pin)
    {
        if (!pin.Remove()) return;
        var entry = _pins.First(p => p.Pin == pin);
        _pins.Remove(entry);
        Discard(entry.Item);
        MatchPins();
    }

    void PinApp(App app)
    {
        if (Pin.Add(app) is not { } pin) return;
        AddPin(pin);
        MatchPins();
        SaveOrder();
    }

    void SaveOrder() => Pin.SaveOrder(_pins.OrderBy(p => _order.IndexOf(p.Item)).Select(p => p.Pin));

    void Movable(BarItem item)
    {
        item.Dragged += left => Drag(item, left);
        item.Dropped += () =>
        {
            _dragged = null;
            Arrange();
            SaveOrder();
        };
    }

    void Drag(BarItem item, int left)
    {
        if (_dragged != item) { HidePreview(); item.BringToFront(); }
        _dragged = item;
        var others = _order.Where(i => i.Shown && i != item).ToList();
        item.Left = Math.Clamp(left, _appsLeft, _appsLeft + others.Sum(i => i.Width));
        // Measured as if the others were closed up, so that making room doesn't change the answer.
        int x = _appsLeft;
        var next = others.Find(i => { int middle = x + i.Width / 2; x += i.Width; return item.Left < middle; });
        _order.Remove(item);
        _order.Insert(next is null ? _order.Count : _order.IndexOf(next), item);
        Arrange();
    }

    void MatchPins()
    {
        for (int i = 0; i < _windows.Count; i++)
        {
            var app = _windows[i].App;
            _windows[i] = _windows[i] with { Pin = _pins.Select(p => p.Pin).FirstOrDefault(p => p.Owns(app)) };
        }
        Arrange();
    }

    void Discard(BarItem item)
    {
        _tips.SetToolTip(item, null);
        _order.Remove(item);
        if (_dragged == item) _dragged = null;
        Controls.Remove(item);
        item.Dispose();
    }

    void OpenAnother(nint window)
    {
        if (_windows.Find(w => w.Handle == window) is not { } w) return;
        if (w.Pin is not null) w.Pin.Open();
        else if (w.App.Launch is { } launch) Shell.Open(launch);
    }

    void ShowMenu(nint window)
    {
        if (_windows.Find(w => w.Handle == window) is not { } w) return;
        List<(string, Action)> entries = [("Open another window", () => OpenAnother(window))];
        if (w.Pin is null && w.App.Launch is not null) entries.Add(("Pin", () => PinApp(w.App)));
        else if (w.Pin is { } pin) entries.Add(("Unpin", () => Unpin(pin)));
        entries.Add(("Close window", () => OpenWindows.Close(window)));
        ShowMenu(w.Item, -1, [.. entries]);
    }

    void ShowMenu(BarItem item, int ticked, params (string Text, Action Act)[] entries)
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = ticked >= 0 };
        foreach (var (text, act) in entries) menu.Items.Add(text, null, (_, _) => BeginInvoke(act));
        if (ticked >= 0) ((ToolStripMenuItem)menu.Items[ticked]).Checked = true;
        MenuLook.Apply(menu, _theme);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        // A menu only closes on a click elsewhere if its program is in front.
        SetForegroundWindow(Handle);
        menu.Show(item, Point.Empty, ToolStripDropDownDirection.AboveRight);
    }

    void Arrange()
    {
        // Also called while the bar is still being built.
        if (_start is null) return;
        int right = Controls.OfType<BarItem>().Where(c => c.Dock == DockStyle.Right && c.Shown).Sum(c => c.Width), room = ClientSize.Width - S(StartWidth) - right;
        var free = _pins.Where(p => _windows.All(w => w.Pin != p.Pin)).ToList();
        // shortcut: past about 35 windows the last ones are cut off, add a scroll or an overflow list if that ever happens
        int width = _windows.Count == 0 ? 0 : Math.Clamp((room - free.Count * S(IconWidth)) / _windows.Count, S(IconWidth), S(WindowWidth));
        int used = S(StartWidth) + free.Count * S(IconWidth) + _windows.Count * width;
        // Centred on the screen, but pushed left once it would reach the readings.
        int x = _status?.Centred == true ? Math.Max(0, Math.Min((ClientSize.Width - used) / 2, ClientSize.Width - right - used)) : 0;
        void Put(BarItem item, int itemWidth)
        {
            // A button being dragged follows the mouse, and only its place is kept free.
            item.Bounds = new Rectangle(item == _dragged ? item.Left : x, 0, itemWidth, ClientSize.Height);
            x += itemWidth;
        }
        Put(_start, S(StartWidth));
        foreach (var (pin, item) in _pins)
        {
            item.Shown = free.Any(f => f.Pin == pin);
            if (item.Shown) continue;
            _order.Remove(item);
            _order.Insert(_order.FindIndex(i => _windows.Any(w => w.Item == i && w.Pin == pin)), item);
        }
        _appsLeft = x;
        foreach (var item in _order) if (item.Shown) Put(item, item.IsWindow ? width : S(IconWidth));
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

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
        if (Visible != visible)
        {
            if (!visible) HidePreview();
            Visible = visible;
            Say?.Invoke(visible ? BarWords.Shown : BarWords.Hidden);
            // Nothing is followed while a full-screen game hides the bar.
            if (visible) RefreshWindows();
        }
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
        HidePreview();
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

    protected override void WndProc(ref Message m)
    {
        const int displayChange = 0x7E, settingChange = 0x1A, timeChange = 0x1E;
        base.WndProc(ref m);
        if (_tracking && m.Msg == (int)ShellHook) OnShellHook((int)m.WParam, m.LParam);
        if (!_replacing) return;
        if (m.Msg == (int)ExplorerRestarted) TakeOver();
        else if (m.Msg is displayChange or settingChange) { Place(); MakeWay(); }
        else if (m.Msg == timeChange) ShowTime();
    }

    void OnShellHook(int code, nint window)
    {
        const int created = 1, destroyed = 2, redraw = 6, replaced = 13;
        if (code is created or destroyed or replaced) RefreshSoon();
        else if (code == redraw && Visible)
        {
            // Some windows only get a title, and with it their place here, after they open.
            if (_windows.Find(w => w.Handle == window) is { } known) ShowTitle(known);
            else RefreshSoon();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
        if (_shownHook != 0) UnhookWinEvent(_shownHook);
        if (_cloakedHook != 0) UnhookWinEvent(_cloakedHook);
        if (_tracking) DeregisterShellHookWindow(Handle);
        _tracking = false;
        _refresh.Dispose();
        _open.Dispose();
        _leave.Dispose();
        _preview.Dispose();
        _details.Dispose();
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
    static readonly Font Small = new("Segoe UI", 8f);
    string _text = "", _caption = "";
    readonly Fade _hover, _front;
    bool _pressed, _inFront, _dragging, _shown = true;
    Point? _grabbed;

    public Image? Icon => _icon;

    public event Action? Clicked, RightClicked, MiddleClicked, Dropped;
    /// <summary>Says where its left edge should go. Only buttons that listen can be dragged.</summary>
    public event Action<int>? Dragged;

    /// <summary>A small label above the text.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Caption { get => _caption; set { if (_caption == value) return; _caption = value; Invalidate(); } }

    /// <summary>Draws a symbol left of the text.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Action<Graphics, Rectangle>? Symbol { get; set; }

    /// <summary>Like "Visible", which would also say no while the whole bar is hidden.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Shown { get => _shown; set { _shown = value; Visible = value; } }

    /// <summary>Shows its name next to the icon, and a line below that says it is open.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsWindow { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool InFront
    {
        get => _inFront;
        set { if (_inFront == value) return; _inFront = value; AccessibleDescription = value ? "In front" : null; _front.To(value); }
    }

    public BarItem(Theme theme, string name, string? glyph, Image? icon)
    {
        (_theme, _glyph, _icon) = (theme, glyph, icon);
        (_hover, _front) = (new Fade(this), new Fade(this));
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

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(true); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(false); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; _grabbed = e.Button == MouseButtons.Left ? e.Location : null; Invalidate(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_grabbed is not { } start || Dragged is null) return;
        // A shaky click shouldn't move anything.
        _dragging |= Math.Abs(e.X - start.X) > 8 * DeviceDpi / 96;
        if (_dragging) Dragged(Left + e.X - start.X);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        // Windows can end a drag by itself, for example when the screen locks.
        if (!Capture) EndDrag();
    }

    bool EndDrag()
    {
        bool dragged = _dragging;
        (_grabbed, _dragging, _pressed) = (null, false, false);
        Invalidate();
        if (dragged) Dropped?.Invoke();
        return dragged;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (EndDrag()) { base.OnMouseUp(e); return; }
        if (ClientRectangle.Contains(e.Location))
        {
            if (e.Button == MouseButtons.Left) Clicked?.Invoke();
            else if (e.Button == MouseButtons.Middle) MiddleClicked?.Invoke();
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
        g.Clear(_theme.Back);
        int unit = DeviceDpi / 96;
        var glow = Look.Mix(Look.Mix(_theme.Back, _theme.Raised, _front.Value), _theme.Hover, _pressed ? 0.5f : _hover.Value);
        if (_hover.Value > 0 || _front.Value > 0) Look.Fill(g, new RectangleF(2 * unit, 4 * unit, Width - 4 * unit, Height - 8 * unit), 6 * unit, glow);
        const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        if (_icon is not null)
        {
            const int normal = 24;
            // Grows a little under the mouse and gives way when pressed.
            float size = (normal + (_pressed ? -2 : 2 * _hover.Value)) * unit;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            int gap = 10 * DeviceDpi / 96;
            bool named = IsWindow && Width >= normal * 3 * unit;
            int text = normal * unit + gap + gap / 2;
            g.DrawImage(_icon, named ? gap + (normal * unit - size) / 2 : (Width - size) / 2, (Height - size) / 2, size, size);
            if (named) TextRenderer.DrawText(g, AccessibleName, Font, new Rectangle(text, 0, Width - text - gap / 2, Height), _theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        else if (Symbol is not null)
        {
            int size = DeviceDpi / 96 * 16, gap = 10 * DeviceDpi / 96;
            Symbol(g, new Rectangle(gap, (Height - size) / 2, size, size));
            TextRenderer.DrawText(g, _text, Font, new Rectangle(gap + size + gap / 2, 0, Width - size - gap * 2, Height), _theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        else if (_caption.Length > 0)
        {
            int row = Height * 3 / 8, top = Height / 2 - row;
            TextRenderer.DrawText(g, _caption, Small, new Rectangle(0, top, Width, row), _theme.Muted, centre);
            TextRenderer.DrawText(g, _text, Font, new Rectangle(0, top + row, Width, row), _theme.Text, centre);
        }
        else if (_glyph is not null) TextRenderer.DrawText(g, _glyph, Symbols, ClientRectangle, _theme.Text, centre);
        // An app without an icon still needs to be recognisable.
        else TextRenderer.DrawText(g, _text.Length > 0 ? _text : AccessibleName, Font, ClientRectangle, _theme.Text, _text.Length > 0 ? centre : centre | TextFormatFlags.EndEllipsis);
        if (!IsWindow) return;
        // A short line means open, and a longer one in front.
        float line = (6 + 14 * _front.Value) * unit;
        Look.Fill(g, new RectangleF((Width - line) / 2, Height - 4 * unit, line, 3 * unit), 2 * unit, Look.Mix(_theme.Muted, _theme.Text, _front.Value));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _icon?.Dispose(); _hover.Stop(); _front.Stop(); }
        base.Dispose(disposing);
    }
}
