using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>System-wide keybinds. Windows wakes the app when one is pressed; nothing is polled.</summary>
sealed class Hotkeys(Settings settings, nint window)
{
    [DllImport("user32")] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint window, int id);

    /// <summary>Actions whose keys another app already holds.</summary>
    public HashSet<HotAction> Failed { get; } = [];

    public void Register()
    {
        Unregister();
        foreach (var (action, keys) in settings.Hotkeys)
        {
            if (keys == Keys.None) continue;
            const uint noRepeat = 0x4000;
            uint modifiers = noRepeat | (keys.HasFlag(Keys.Alt) ? 1u : 0) | (keys.HasFlag(Keys.Control) ? 2u : 0) | (keys.HasFlag(Keys.Shift) ? 4u : 0);
            if (!RegisterHotKey(window, (int)action, modifiers, (uint)(keys & Keys.KeyCode))) Failed.Add(action);
        }
    }

    public void Unregister()
    {
        Failed.Clear();
        foreach (var action in Enum.GetValues<HotAction>()) UnregisterHotKey(window, (int)action);
    }
}

sealed class TrayApp : ApplicationContext
{
    public static readonly uint ShowMessage = RegisterWindowMessageW("LenovoHelper.Show");
    static readonly Guid BatteryPercentage = new("a7ad8041-b45a-4cae-87a3-eecbb468a9e1");
    const int GpuCheckDelayMs = 60_000, ChargeSettleMs = 120_000;

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32")] static extern bool ChangeWindowMessageFilter(uint message, uint action);
    [DllImport("user32")] static extern nint RegisterPowerSettingNotification(nint window, in Guid setting, uint flags);
    [DllImport("user32")] static extern bool UnregisterPowerSettingNotification(nint handle);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);

    readonly ILaptop _laptop;
    readonly Settings _settings;
    readonly Controller _controller;
    readonly Sampler _sampler;
    readonly Listener _listener;
    readonly Hotkeys _hotkeys;
    readonly NotifyIcon _icon;
    readonly SynchronizationContext _ui;
    readonly nint _batteryNotice;
    readonly System.Windows.Forms.Timer _gpuCheck = new() { Interval = GpuCheckDelayMs };
    readonly System.Windows.Forms.Timer _chargeCheck = new() { Interval = ChargeSettleMs };
    bool _wasChargingToFull;
    const int FirstUpdateCheckMs = 60_000, UpdateCheckMs = 24 * 3_600_000, UpdateRetryMs = 6 * 3_600_000, InstallRetryMs = 30_000;
    readonly System.Windows.Forms.Timer _update = new() { Interval = FirstUpdateCheckMs };
    Release? _ready;
    bool _checking;
    PanelForm? _panel;
    DashboardForm? _dashboard;
    KeybindsForm? _keybinds;
    AdvancedForm? _advanced;
    GamesForm? _gamesForm;
    LimitsForm? _limitsForm;
    readonly CustomMode _custom;
    readonly TaskbarHost _taskbar;
    readonly GameWatcher _games;
    readonly GameSession _session;
    readonly Recorder _recorder;
    Toast? _toast;
    PowerMode? _mode;
    bool _onMains = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;
    long _panelClosedAt;

    public TrayApp(ILaptop laptop, Settings settings)
    {
        (_laptop, _settings) = (laptop, settings);
        _controller = new Controller(laptop, settings);
        _sampler = new Sampler(laptop);
        _recorder = new Recorder(laptop, settings);
        _listener = new Listener(this);
        _ui = SynchronizationContext.Current is WindowsFormsSynchronizationContext current ? current : new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(_ui);

        // An admin app doesn't hear about an Explorer restart unless it asks, and would lose its tray icon.
        ChangeWindowMessageFilter(RegisterWindowMessageW("TaskbarCreated"), 1);

        var menu = new ContextMenuStrip();
        foreach (var mode in Enum.GetValues<PowerMode>())
            menu.Items.Add(new ToolStripMenuItem(mode.ToString(), null, (_, _) => Do(_controller.SetMode(mode))) { Tag = mode });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open", null, (_, _) => OpenPanel());
        menu.Items.Add("Dashboard", null, (_, _) => OpenDashboard());
        menu.Items.Add("Keybinds", null, (_, _) => OpenKeybinds());
        menu.Items.Add("Advanced", null, (_, _) => OpenAdvanced());
        menu.Items.Add("Quit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => { foreach (var item in menu.Items.OfType<ToolStripMenuItem>()) { item.Checked = item.Tag is PowerMode m && m == _mode; if (item.Tag is PowerMode.Custom) item.Visible = _controller.HasCustom; } };

        _icon = new NotifyIcon { Text = "Lenovo Helper", ContextMenuStrip = menu, Icon = TrayIcon.Draw(null, Theme.DarkTaskbar()), Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) TogglePanel(fromIcon: true); };

        _hotkeys = new Hotkeys(settings, _listener.Handle);
        _hotkeys.Register();
        if (_hotkeys.Failed.Count > 0)
            _icon.ShowBalloonTip(5000, "Some keybinds are in use", $"Another app already uses the keys for: {string.Join(", ", _hotkeys.Failed.Select(Hotkey.Name))}.", ToolTipIcon.None);

        _custom = new CustomMode(laptop, _controller, settings, () => _onMains);
        _custom.Left += reason => { if (_icon.Visible && _limitsForm is null) _icon.ShowBalloonTip(8000, "Custom mode is off", reason, ToolTipIcon.None); };
        // Left on by a crash, so nobody has been watching it.
        _ = _custom.Leave("Custom mode was still on from before.");
        _controller.Changed += UpdateIcon;
        laptop.ModeChanged += OnFirmwareMode;
        _gpuCheck.Tick += (_, _) => { _gpuCheck.Stop(); WarnIfGpuAwake(); };
        _chargeCheck.Tick += (_, _) => { _chargeCheck.Stop(); FinishFullCharge(settled: true); };
        _controller.Changed += WatchFullCharge;
        _batteryNotice = RegisterPowerSettingNotification(_listener.Handle, BatteryPercentage, 0);
        _session = new GameSession(_controller, settings, () => _onMains);
        _games = new GameWatcher(settings, _ui);
        // No pop-up when a game starts: one could knock a full-screen game out of full screen.
        _games.Started += async game => await _session.Start(game);
        _games.Ended += async () => { if (await _session.End() is { } result) ShowToast(result); };
        _games.Update();
        _recorder.TooHot += text => _icon.ShowBalloonTip(8000, "Running hot", text, ToolTipIcon.None);
        _recorder.Update();
        _update.Tick += (_, _) => OnUpdateTimer();
        if (Updater.IsInstalled) _update.Start();
        _taskbar = new TaskbarHost(_ui);
        _taskbar.TurnedOff += () => { SetTaskbar(false); _advanced?.ShowTaskbar(false); };
        _taskbar.Failed += problem => _icon.ShowBalloonTip(8000, "Lenovo Helper's taskbar", problem, ToolTipIcon.None);
        if (settings.Taskbar && _taskbar.Start() is { } reason) _icon.ShowBalloonTip(8000, "Lenovo Helper's taskbar", reason, ToolTipIcon.None);
        UpdateIcon();
        FinishFullCharge();
    }

    void OnFirmwareMode() => _controller.NotifyChanged();

    async void UpdateIcon()
    {
        var mode = await Task.Run(_laptop.GetMode);
        _ui.Post(_ =>
        {
            if (!_icon.Visible) return;
            _custom.OnMode(mode);
            if (mode == _mode) return;
            _mode = mode;
            var old = _icon.Icon;
            _icon.Icon = TrayIcon.Draw(mode, Theme.DarkTaskbar());
            _icon.Text = mode is null ? "Lenovo Helper" : $"Lenovo Helper: {mode}";
            if (old is not null) { DestroyIcon(old.Handle); old.Dispose(); }
        }, null);
    }

    // The keybinds and tray menu have no window to report in, so a small pop-up shows the result.
    async void Do(Task<Outcome> change)
    {
        ShowToast(await change);
    }

    async void ShowToast(Outcome result)
    {
        var mode = await Task.Run(_laptop.GetMode);
        _toast?.Close();
        _toast = new Toast(Theme.Current(), result.Text, mode);
        _toast.Show();
    }

    void OnHotkey(HotAction action)
    {
        switch (action)
        {
            case HotAction.TogglePanel: TogglePanel(fromIcon: false); break;
            case HotAction.Quiet: Do(_controller.SetMode(PowerMode.Quiet)); break;
            case HotAction.Balanced: Do(_controller.SetMode(PowerMode.Balanced)); break;
            case HotAction.Performance: Do(_controller.SetMode(PowerMode.Performance)); break;
            case HotAction.Custom: Do(_controller.SetMode(PowerMode.Custom)); break;
            case HotAction.ToggleRefreshRate: Do(_controller.ToggleRefreshRate()); break;
            case HotAction.BatterySaver: Do(_controller.BatterySaver()); break;
            case HotAction.ToggleChargeLimit: Do(_controller.ToggleChargeLimit()); break;
        }
    }

    void TogglePanel(bool fromIcon)
    {
        if (_panel is not null) { _panel.Close(); return; }
        // Clicking the icon first takes focus from the panel, which closes it. Don't reopen it on the same click.
        if (fromIcon && Environment.TickCount64 - _panelClosedAt < 300) return;
        OpenPanel();
    }

    public void OpenPanel()
    {
        if (_panel is not null) { _panel.Activate(); return; }
        _panel = new PanelForm(Theme.Current(), _controller, _laptop, _sampler);
        _panel.DashboardRequested += OpenDashboard;
        _panel.KeybindsRequested += OpenKeybinds;
        _panel.AdvancedRequested += OpenAdvanced;
        _panel.FormClosed += (_, _) => { _panel = null; _panelClosedAt = Environment.TickCount64; };
        _panel.Show();
        _panel.Activate();
    }

    public void OpenDashboard()
    {
        if (_dashboard is null)
        {
            _dashboard = new DashboardForm(Theme.Current(), _controller, _laptop, _sampler, _recorder);
            _dashboard.FormClosed += (_, _) => _dashboard = null;
            _dashboard.Show();
        }
        if (_dashboard.WindowState == FormWindowState.Minimized) _dashboard.WindowState = FormWindowState.Normal;
        _dashboard.Activate();
    }

    void OpenKeybinds()
    {
        if (_keybinds is null)
        {
            _keybinds = new KeybindsForm(Theme.Current(), _settings, _hotkeys);
            _keybinds.FormClosed += (_, _) => _keybinds = null;
            _keybinds.Show();
        }
        _keybinds.Activate();
    }

    public void OpenAdvanced()
    {
        if (_advanced is null)
        {
            _advanced = new AdvancedForm(Theme.Current(), _controller, _settings, _recorder, () => CheckForUpdate(asked: true), SetTaskbar);
            _advanced.GamesRequested += OpenGames;
            _advanced.LimitsRequested += OpenLimits;
            _advanced.FormClosed += (_, _) => _advanced = null;
            _advanced.Show();
        }
        _advanced.Activate();
    }

    /// <summary>Returns what went wrong, or null.</summary>
    string? SetTaskbar(bool on)
    {
        if (on && _taskbar.Start() is { } problem) return problem;
        if (!on) _taskbar.Stop();
        _settings.Taskbar = on;
        try { _settings.Save(); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Works until you quit, but couldn't be saved: {e.Message}"; }
    }

    void OpenGames()
    {
        if (_gamesForm is null)
        {
            _gamesForm = new GamesForm(Theme.Current(), _controller, _settings, _games);
            _gamesForm.FormClosed += (_, _) => _gamesForm = null;
            _gamesForm.Show();
        }
        _gamesForm.Activate();
    }

    void OpenLimits()
    {
        if (_limitsForm is null)
        {
            _limitsForm = new LimitsForm(Theme.Current(), _controller, _settings, _custom);
            _limitsForm.FormClosed += (_, _) => _limitsForm = null;
            _limitsForm.Show();
        }
        _limitsForm.Activate();
    }

    public void ReportUpdate(string[] args)
    {
        if (args is ["--updated"])
            _icon.ShowBalloonTip(5000, "Lenovo Helper was updated", $"Now running version {Updater.Current}.", ToolTipIcon.None);
        if (args is not ["--update-failed", var version]) return;
        _settings.SkippedVersion = version;
        try { _settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _update.Stop(); }
        _icon.ShowBalloonTip(8000, "The update didn't work", $"Version {version} couldn't start, so version {Updater.Current} was put back.", ToolTipIcon.None);
    }

    async void OnUpdateTimer()
    {
        _update.Stop();
        if (_ready is not null) { InstallWhenClosed(); return; }
        await Task.Run(Updater.CleanUp);
        if (_settings.AutoUpdate) await CheckForUpdate(asked: false);
        else { _update.Interval = UpdateCheckMs; _update.Start(); }
    }

    /// <param name="asked">The person pressed the button, so a version that failed before gets another try.</param>
    async Task<string> CheckForUpdate(bool asked)
    {
        if (!Updater.IsInstalled) return "Updates only work in the installed app";
        if (_ready is not null) return $"Version {_ready.Version} is ready. Close all app windows to install it";
        if (_checking) return "Already checking";
        _checking = true;
        _update.Stop();
        _update.Interval = UpdateCheckMs;
        try
        {
            var release = await Task.Run(Updater.Check);
            if (release is null || !asked && release.Version.ToString() == _settings.SkippedVersion) return "This is the newest version";
            await Task.Run(() => Updater.Download(release));
            _ready = release;
            _update.Interval = asked ? 5000 : 1000;
            return $"Version {release.Version} is ready. Close all app windows to install it";
        }
        // Being offline or a bad download must never stop the app itself.
        catch (Exception e)
        {
            _update.Interval = UpdateRetryMs;
            return $"Couldn't update: {e.Message}";
        }
        finally
        {
            _checking = false;
            _update.Start();
        }
    }

    void InstallWhenClosed()
    {
        if (_panel is not null || _dashboard is not null || _keybinds is not null || _advanced is not null || _gamesForm is not null || _limitsForm is not null || _session.Active || _mode == PowerMode.Custom)
        {
            _update.Interval = InstallRetryMs;
            _update.Start();
            return;
        }
        try { Updater.StartInstall(); }
        catch (System.ComponentModel.Win32Exception)
        {
            _ready = null;
            _update.Interval = UpdateRetryMs;
            _update.Start();
            return;
        }
        ExitThread();
    }

    // The firmware can change mode by itself when the charger moves, so this waits and goes last.
    async void SwitchProfile(bool mains)
    {
        await Task.Delay(2000);
        if (mains != _onMains || !_settings.AutoSwitch) return;
        Do(_controller.ApplyProfile(mains ? _settings.OnMains : _settings.OnBattery, mains ? "Plugged in" : "On battery"));
    }

    void OnPowerSourceChanged()
    {
        // Also sent when charging stops, which can happen at 99% with no further percentage change.
        FinishFullCharge();
        bool mains = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;
        if (mains == _onMains) return;
        _onMains = mains;
        _gpuCheck.Stop();
        // Checked once, a minute after unplugging, so the GPU gets time to fall asleep by itself.
        if (!mains) _gpuCheck.Start();
        if (!mains) _ = _custom.Leave("Custom mode only runs while plugged in.");
        if (_settings.AutoSwitch) SwitchProfile(mains);
    }

    async void WarnIfGpuAwake()
    {
        var (awake, apps) = await Task.Run(() =>
        {
            if (_laptop.GetGpuState() != GpuState.Awake) return (false, []);
            var using_ = _laptop.ReadGpuApps();
            _laptop.ReleaseGpu();
            return (true, using_);
        });
        if (!awake || _onMains) return;
        _icon.ShowBalloonTip(8000, "The NVIDIA GPU is awake on battery",
            apps.Count > 0 ? $"In use by: {string.Join(", ", apps.Take(5))}. Closing them can save power." : "No app shows up as using it. An external monitor can also keep it on.", ToolTipIcon.None);
    }

    // Only when a full charge begins: restarting the timer on every change would turn it into polling.
    void WatchFullCharge() => _ui.Post(_ =>
    {
        bool now = _controller.ChargingToFull, started = now && !_wasChargingToFull;
        _wasChargingToFull = now;
        if (started && _icon.Visible) _chargeCheck.Start();
    }, null);

    async void FinishFullCharge(bool settled = false)
    {
        if (!_controller.ChargingToFull) return;
        // One more look later, in case charging never starts and Windows has nothing further to report.
        if (!settled) { _chargeCheck.Stop(); _chargeCheck.Start(); }
        if (await _controller.FinishFullCharge(settled) is { } result)
            _icon.ShowBalloonTip(5000, "Charge to 100% once", result.Text, ToolTipIcon.None);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _laptop.ModeChanged -= OnFirmwareMode;
            _controller.Changed -= UpdateIcon;
            _custom.Dispose();
            // Nothing watches Custom mode after this.
            try { if (_laptop.GetMode() == PowerMode.Custom) _laptop.SetMode(PowerMode.Balanced); }
            catch (Exception e) when (e is System.Management.ManagementException or InvalidOperationException) { }
            _controller.Changed -= WatchFullCharge;
            _gpuCheck.Dispose();
            _chargeCheck.Dispose();
            _recorder.Dispose();
            _games.Dispose();
            _taskbar.Dispose();
            _update.Dispose();
            _hotkeys.Unregister();
            if (_batteryNotice != 0) UnregisterPowerSettingNotification(_batteryNotice);
            _icon.Visible = false;
            _icon.Dispose();
            _listener.DestroyHandle();
        }
        base.Dispose(disposing);
    }

    /// <summary>A hidden top-level window: message-only windows don't get power or broadcast messages.</summary>
    sealed class Listener : NativeWindow
    {
        readonly TrayApp _app;
        public Listener(TrayApp app)
        {
            _app = app;
            CreateHandle(new CreateParams { Caption = "LenovoHelper" });
        }

        protected override void WndProc(ref Message m)
        {
            const int hotkey = 0x312, power = 0x218, statusChange = 0xA, settingChange = 0x8013;
            if (m.Msg == hotkey) _app.OnHotkey((HotAction)(int)m.WParam);
            else if (m.Msg == power && m.WParam == statusChange) _app.OnPowerSourceChanged();
            else if (m.Msg == power && m.WParam == settingChange) _app.FinishFullCharge();
            else if (m.Msg == (int)ShowMessage) _app.OpenPanel();
            base.WndProc(ref m);
        }
    }
}

/// <summary>One, two or three filled bars for quiet, balanced and performance, so the shape tells you the mode.</summary>
static class TrayIcon
{
    public static Icon Draw(PowerMode? mode, bool dark)
    {
        using var image = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(image))
        {
            g.SmoothingMode = SmoothingMode.None;
            var theme = Theme.Of(dark);
            using var fill = new SolidBrush(theme.Bar(mode));
            using var outline = new Pen(theme.Bar(mode), 2);
            for (int i = 0; i < 3; i++)
            {
                int height = 12 + i * 8;
                var bar = new Rectangle(2 + i * 10, 30 - height, 8, height);
                if (i < (int)(mode ?? 0)) g.FillRectangle(fill, bar);
                else g.DrawRectangle(outline, bar.X + 1, bar.Y + 1, bar.Width - 2, bar.Height - 2);
            }
        }
        return Icon.FromHandle(image.GetHicon());
    }
}

/// <summary>Short result message. Never takes focus, so it doesn't interrupt a game or typing.</summary>
sealed class Toast : Form
{
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1500 };

    public Toast(Theme theme, string text, PowerMode? mode)
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        (BackColor, ForeColor) = theme.Selected(mode);
        Font = Style.Title;
        int pad = 18 * DeviceDpi / 96;
        var size = TextRenderer.MeasureText(text, Font);
        ClientSize = new Size(size.Width + pad * 2, size.Height + pad);
        Controls.Add(new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - pad * 3);
        _timer.Tick += (_, _) => Close();
        _timer.Start();
        FormClosed += (_, _) => _timer.Dispose();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int noActivate = 0x08000000, toolWindow = 0x80, clickThrough = 0x20;
            var p = base.CreateParams;
            p.ExStyle |= noActivate | toolWindow | clickThrough;
            return p;
        }
    }
}
