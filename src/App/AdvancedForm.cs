using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>Less common controls, kept out of the small panel.</summary>
sealed class AdvancedForm : Form
{
    const int ContentWidth = 500, LabelWidth = 140, Edge = 16, Pad = 18;

    public event Action? GamesRequested, LimitsRequested;

    readonly Theme _theme;
    readonly Controller _controller;
    readonly Settings _settings;
    readonly Recorder _recorder;
    readonly Label _status, _gpuNote;
    readonly Choice<GpuMode> _gpu;
    readonly Choice<KeyboardLight> _light;
    readonly Switch _keyLock, _taskbar, _startup;
    readonly ColorDots _colors;
    Card _card = null!;
    int _column;
    readonly List<Action<int[]>> _rateRows = [];
    GpuMode? _gpuMode;
    int _y;

    public AdvancedForm(Theme theme, Controller controller, Settings settings, Recorder recorder, Func<Task<string>> checkForUpdate, Func<bool, string?> setTaskbar, Action taskbarReadingsChanged)
    {
        (_theme, _controller, _settings, _recorder) = (theme, controller, settings, recorder);
        Text = "Advanced";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = Style.Body;
        Look.MatchTitleBar(this, theme);

        Heading("Graphics", Glyphs.Card);
        _gpu = new Choice<GpuMode>(theme, "GPU mode", [(GpuMode.Auto, "Auto"), (GpuMode.Hybrid, "Hybrid"), (GpuMode.Integrated, "Intel only"), (GpuMode.Dedicated, "NVIDIA only")]);
        _gpu.Picked += PickGpu;
        Row("GPU mode", _gpu);
        _gpuNote = Note("Auto turns the NVIDIA GPU off on battery. NVIDIA only needs a restart, both ways.");

        Heading("Keyboard", Glyphs.Keyboard);
        _light = new Choice<KeyboardLight>(theme, "Keyboard light", [(KeyboardLight.Off, "Off"), (KeyboardLight.Low, "Low"), (KeyboardLight.High, "High")]);
        _light.Picked += light => Do(controller.SetKeyboardLight(light));
        Row("Brightness", _light);
        _colors = new ColorDots(theme);
        _colors.Picked += color => Do(controller.SetKeyboardColor(color));
        var dots = new Panel();
        dots.Controls.Add(_colors);
        Row("Colour", dots);
        _colors.Top = (dots.Height - _colors.Height) / 2;
        Note("Uses Windows' Dynamic Lighting. Moving effects are in Windows Settings.");
        _keyLock = Toggle("Lock the Windows key", false, on => Do(controller.SetWindowsKeyLock(on)));

        Heading("Automatic switching", Glyphs.Charging);
        Toggle("Switch when the charger is plugged in or out", settings.AutoSwitch, on => { settings.AutoSwitch = on; Saved(); }, instant: true);
        ProfileRows("Plugged in", () => settings.OnMains, p => settings.OnMains = p);
        ProfileRows("On battery", () => settings.OnBattery, p => settings.OnBattery = p);

        var more = new Panel();
        var games = Style.Button(theme, "Game profiles");
        games.Click += (_, _) => GamesRequested?.Invoke();
        var limits = Style.Button(theme, "Custom mode");
        limits.Click += (_, _) => LimitsRequested?.Invoke();
        more.Controls.AddRange([games, limits]);
        Row("More settings", more);
        int half = (more.Width - S(6)) / 2;
        games.Bounds = new Rectangle(0, 0, half, more.Height);
        limits.Bounds = new Rectangle(more.Width - half, 0, half, more.Height);

        _column = 1;
        Heading("Background readings", Glyphs.Pulse);
        Toggle("Keep one hour of history", settings.History, on => { settings.History = on; recorder.Update(); Saved(); }, instant: true);
        Toggle("Warn me about high temperatures", settings.HeatAlerts, on => { settings.HeatAlerts = on; recorder.Update(); Saved(); }, instant: true);
        Note($"One reading a minute while either is on. Warns after {Recorder.HotReadings} at {Recorder.HotCpu} °C (CPU) or {Recorder.HotGpu} °C (GPU).");

        Heading("Taskbar", "\uE90E");
        _taskbar = Toggle("Use Lenovo Helper's own taskbar", settings.Taskbar, on =>
        {
            var problem = setTaskbar(on);
            ShowTaskbar(settings.Taskbar);
            _status!.Text = problem ?? (on ? "Taskbar on" : "The Windows taskbar is back");
        });
        Toggle("Show temperatures and battery on it", settings.TaskbarReadings, on => { settings.TaskbarReadings = on; taskbarReadingsChanged(); Saved(); }, instant: true);
        Toggle("Centre the apps", settings.TaskbarCentred, on => { settings.TaskbarCentred = on; taskbarReadingsChanged(); Saved(); }, instant: true);
        Note("Reads every 5 seconds, but not behind full-screen apps. Right-click the bar to turn it off.");

        Heading("App", Glyphs.Gear);
        _startup = Toggle("Start with Windows", false, ToggleStartup);
        _startup.Enabled = false;
        Toggle("Install updates automatically", settings.AutoUpdate, on => { settings.AutoUpdate = on; Saved(); }, instant: true);
        Note($"This is version {Updater.Current}. Checks GitHub once a day, and installs when no app window is open.");

        _y += S(4);
        var restore = Style.Button(theme, "Restore defaults", "\uE7A7");
        restore.Bounds = new Rectangle(S(Pad), _y, S(166), S(36));
        restore.Click += (_, _) => Do(controller.RestoreDefaults());
        _card.Controls.Add(restore);
        var update = Style.Button(theme, "Check for updates", "\uE895");
        update.Bounds = new Rectangle(S(Pad + 174), _y, S(174), S(36));
        update.Click += async (_, _) =>
        {
            _status!.Text = "Checking…";
            var result = await checkForUpdate();
            if (!IsDisposed) _status.Text = result;
        };
        _card.Controls.Add(update);
        _y += S(40);
        _status = new Label { Bounds = new Rectangle(S(Pad), _y, S(ContentWidth), S(24)), ForeColor = theme.Muted, Font = Style.Small, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        _card.Controls.Add(_status);
        _y += S(24);
        EndCard();
        // Both columns end at the same height.
        int bottom = Controls.OfType<Card>().Max(c => c.Bottom);
        foreach (var last in Controls.OfType<Card>().GroupBy(c => c.Left).Select(g => g.MaxBy(c => c.Bottom)!)) last.Height = bottom - last.Top;
        ClientSize = new Size(S((ContentWidth + Pad * 2) * 2 + Edge * 3 - 4), bottom + S(Edge));
        controller.Changed += OnChanged;
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    void Heading(string text, string glyph)
    {
        int width = S(ContentWidth + Pad * 2), left = S(Edge) + _column * (width + S(Edge - 4));
        if (_card is not null) EndCard();
        int top = Controls.OfType<Card>().Where(c => c.Left == left).Select(c => c.Bottom + S(Edge - 4)).DefaultIfEmpty(S(Edge)).Max();
        _card = new Card(_theme) { Bounds = new Rectangle(left, top, width, 0) };
        Controls.Add(_card);
        _card.Controls.Add(new Label { Text = glyph, Font = Glyphs.Small, ForeColor = _theme.Muted, Bounds = new Rectangle(S(Pad), S(12), S(26), S(28)), TextAlign = ContentAlignment.MiddleLeft });
        _card.Controls.Add(new Label { Text = text, Font = Style.Title, Bounds = new Rectangle(S(Pad + 26), S(11), S(ContentWidth - 26), S(28)) });
        _y = S(46);
    }

    void EndCard() { if (_card.Height == 0) _card.Height = _y + S(12); }

    void Row(string name, Control control)
    {
        _card.Controls.Add(new Label { Text = name, Bounds = new Rectangle(S(Pad), _y, S(LabelWidth), S(34)), TextAlign = ContentAlignment.MiddleLeft });
        control.Bounds = new Rectangle(S(Pad + LabelWidth), _y, S(ContentWidth - LabelWidth), S(34));
        _card.Controls.Add(control);
        _y += S(40);
    }

    Label Note(string text)
    {
        var note = new Label { Text = text, Font = Style.Small, ForeColor = _theme.Muted, Bounds = new Rectangle(S(Pad), _y, S(ContentWidth), S(20)) };
        _card.Controls.Add(note);
        _y += S(24);
        return note;
    }

    /// <param name="instant">The app's own setting, so the tick can change at once. Hardware settings wait to be read back.</param>
    Switch Toggle(string name, bool on, Action<bool> changed, bool instant = false)
    {
        var box = new Switch(_theme) { Text = name, Checked = on, AutoCheck = false, Bounds = new Rectangle(S(Pad), _y, S(ContentWidth), S(30)) };
        box.Click += (_, _) =>
        {
            bool next = !box.Checked;
            if (instant) box.Checked = next;
            changed(next);
        };
        _card.Controls.Add(box);
        _y += S(34);
        return box;
    }

    void ProfileRows(string name, Func<Profile> get, Action<Profile> set)
    {
        const int leave = 0;
        var mode = new Choice<int>(_theme, $"{name}: power mode", [(leave, "Leave"), ((int)PowerMode.Quiet, "Quiet"), ((int)PowerMode.Balanced, "Balanced"), ((int)PowerMode.Performance, "Performance")]);
        void ShowMode() => mode.Select((int)(get().Mode ?? 0), null);
        mode.Picked += m => { set(get() with { Mode = m == leave ? null : (PowerMode)m }); ShowMode(); Saved(); };
        Row(name, mode);
        ShowMode();

        var holder = new Panel();
        Row("", holder);
        _rateRows.Add(rates =>
        {
            if (holder.Controls.Count > 0) return;
            var rate = new Choice<int>(_theme, $"{name}: refresh rate", [(leave, "Leave"), .. rates.Select(r => (r, $"{r} Hz"))]) { Dock = DockStyle.Fill };
            rate.Picked += r => { set(get() with { Rate = r }); rate.Select(r, null); Saved(); };
            holder.Controls.Add(rate);
            rate.Select(get().Rate, null);
        });
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        await RefreshState();
        bool? startup = await Task.Run(Startup.IsOn);
        if (IsDisposed) return;
        _startup.Enabled = startup is not null;
        _startup.Checked = startup == true;
    }

    async void ToggleStartup(bool on)
    {
        bool ok = await Task.Run(() => Startup.Set(on));
        if (IsDisposed) return;
        if (ok) _startup.Checked = on;
        _status.Text = ok ? $"Start with Windows {(on ? "on" : "off")}" : "Windows refused the startup change";
    }

    async Task RefreshState()
    {
        var state = await _controller.ReadAdvanced();
        if (IsDisposed) return;
        _gpuMode = state.Gpu;
        _gpu.Enabled = state.Gpu is not null;
        if (state.Gpu is null) _gpuNote.Text = "This laptop didn't report a GPU mode.";
        _gpu.Select(state.Gpu, null);
        _light.Enabled = state.Light is not null;
        _light.Select(state.Light, null);
        _colors.Enabled = state.KeyColor is not null;
        _colors.Select(state.KeyColor);
        _keyLock.Enabled = state.KeyLock is not null;
        _keyLock.Checked = state.KeyLock == true;
        foreach (var show in _rateRows) show(state.Rates);
    }

    public void ShowTaskbar(bool on) => _taskbar.Checked = on;

    void PickGpu(GpuMode mode)
    {
        if (mode == _gpuMode) return;
        var warning = Controller.NeedsRestart(_gpuMode, mode)
            ? "This only finishes after you restart Windows. Save your work before restarting."
            : mode == GpuMode.Integrated
                ? "This disconnects the NVIDIA GPU. Close games and other apps using it first, or they may crash. A monitor connected through it will go dark."
                : null;
        if (warning is not null && MessageBox.Show(this, warning, "Change GPU mode?", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        Do(_controller.SetGpuMode(mode));
    }

    void OnChanged() { if (IsHandleCreated && !IsDisposed) BeginInvoke(async () => await RefreshState()); }

    async void Do(Task<Outcome> change)
    {
        _status.Text = "Applying…";
        var result = await change;
        if (!IsDisposed) _status.Text = result.Text;
    }

    void Saved()
    {
        try { _settings.Save(); _status.Text = "Saved"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status.Text = $"Works until you quit, but couldn't be saved: {e.Message}"; }
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys != Keys.Escape) return base.ProcessCmdKey(ref message, keys);
        Close();
        return true;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _controller.Changed -= OnChanged;
        base.OnFormClosed(e);
    }
}
