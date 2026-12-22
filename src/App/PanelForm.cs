using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>The small tray panel. Created when opened and disposed when closed, so it costs nothing while hidden.</summary>
sealed class PanelForm : Form
{
    const int ContentWidth = 372;

    readonly Theme _theme;
    readonly Controller _controller;
    readonly ILaptop _laptop;
    readonly Sampler _sampler;
    readonly Choice<PowerMode> _mode;
    readonly FlowLayoutPanel _rows;
    readonly List<Control> _order = [];
    readonly Label _warning, _status;
    readonly Stat _cpu, _gpu, _battery;
    readonly Control _rateRow, _limitRow, _colorRow;
    readonly Panel _rateHolder;
    readonly Switch _limit;
    readonly ColorDots _colors;
    readonly SoftButton _once;
    Choice<int>? _rate;
    int[] _rates = [];

    public event Action? DashboardRequested, KeybindsRequested, AdvancedRequested;

    public PanelForm(Theme theme, Controller controller, ILaptop laptop, Sampler sampler)
    {
        (_theme, _controller, _laptop, _sampler) = (theme, controller, laptop, sampler);
        Text = "Lenovo Helper";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = Style.Body;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(S(18), S(16), S(18), S(18));

        _rows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(Padding.Left, Padding.Top) };
        Controls.Add(_rows);

        var header = Add(new Panel(), 28);
        _status = new Label { Dock = DockStyle.Fill, Font = Style.Small, ForeColor = theme.Muted, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight, AccessibleRole = AccessibleRole.StatusBar };
        header.Controls.Add(_status);
        header.Controls.Add(new Label { Text = "Lenovo Helper", Font = Style.Title, Dock = DockStyle.Left, Width = S(140), TextAlign = ContentAlignment.MiddleLeft });
        _warning = Add(new Label { Text = "Lenovo Vantage is running and can override these settings.", Font = Style.Small, ForeColor = theme.Muted, Visible = false }, 20, 2);

        _mode = Add(new Choice<PowerMode>(theme, "Power mode", controller.Modes, Style.Glyph), 80, 12);
        _mode.Picked += mode => Do(controller.SetMode(mode));

        (_cpu, _gpu, _battery) = (new Stat(theme, Glyphs.Chip, "CPU"), new Stat(theme, Glyphs.Card, "GPU"), new Stat(theme, Glyphs.Battery, "Battery"));
        AddColumns(86, 10, _cpu, _gpu, _battery);

        _rateHolder = new Panel { Size = new Size(S(160), S(34)) };
        _rateRow = AddRow(Glyphs.Screen, "Refresh rate", _rateHolder, 10);
        _limit = new Switch(theme) { AutoCheck = false, AccessibleName = "Limit battery charge", Size = new Size(S(44), S(26)) };
        _limit.Click += (_, _) => Do(controller.SetChargeLimit(!_limit.Checked));
        _limitRow = AddRow(Glyphs.Shield, "Limit battery charge", _limit);
        _colors = new ColorDots(theme);
        _colors.Picked += color => Do(controller.SetKeyboardColor(color));
        _colorRow = AddRow(Glyphs.Keyboard, "Keyboard", _colors);

        _once = Action("Charge to 100% once", Glyphs.Charging, () => Do(controller.ChargeToFullOnce()));
        AddColumns(38, 10, Action("Battery saver", Glyphs.Saver, () => Do(controller.BatterySaver())), _once);
        AddColumns(38, 6, Action("Dashboard", Glyphs.Pulse, () => DashboardRequested?.Invoke()), Action("Keybinds", Glyphs.Keys, () => KeybindsRequested?.Invoke()), Action("Advanced", Glyphs.Gear, () => AdvancedRequested?.Invoke()));

        SizeChanged += (_, _) => PlaceAtTray();
        Deactivate += (_, _) => { if (!_colors.Picking) Close(); };
        controller.Changed += OnChanged;
        sampler.Sampled += OnSample;
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Look.RoundWindow(Handle, _theme);
    }

    T Add<T>(T control, int height, int above = 0) where T : Control
    {
        control.Size = new Size(S(ContentWidth), S(height));
        control.Margin = new Padding(0, S(above), 0, 0);
        _rows.Controls.Add(control);
        _order.Add(control);
        return control;
    }

    // Windows Forms moves a row to the wrong place when it is first shown late, so the order is put back each time.
    void ShowRow(Control row, bool visible)
    {
        if (row.Visible == visible) return;
        row.Visible = visible;
        for (int i = 0; i < _order.Count; i++) _rows.Controls.SetChildIndex(_order[i], i);
    }

    Card AddRow(string glyph, string name, Control control, int above = 6)
    {
        var row = Add(new Card(_theme) { Visible = false }, 48, above);
        row.Controls.Add(new Label { Text = glyph, Font = Glyphs.Small, ForeColor = _theme.Muted, Bounds = new Rectangle(S(12), 0, S(24), row.Height), TextAlign = ContentAlignment.MiddleLeft });
        row.Controls.Add(new Label { Text = name, Bounds = new Rectangle(S(40), 0, row.Width - control.Width - S(52), row.Height), TextAlign = ContentAlignment.MiddleLeft });
        control.Location = new Point(row.Width - control.Width - S(10), (row.Height - control.Height) / 2);
        row.Controls.Add(control);
        return row;
    }

    SoftButton Action(string text, string glyph, Action run)
    {
        var button = Style.Button(_theme, text, glyph);
        button.Click += (_, _) => run();
        return button;
    }

    void AddColumns(int height, int above, params Control[] controls)
    {
        var row = Add(new Panel(), height, above);
        int gap = S(8), width = (row.Width - gap * (controls.Length - 1)) / controls.Length;
        for (int i = 0; i < controls.Length; i++)
        {
            controls[i].Bounds = new Rectangle(i * (width + gap), 0, width, row.Height);
            row.Controls.Add(controls[i]);
        }
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        PlaceAtTray();
        _sampler.Open(this, detailed: false);
        await RefreshState();
        bool vantage = await Task.Run(_laptop.VantageRunning);
        if (IsDisposed) return;
        ShowRow(_warning, vantage);
    }

    void PlaceAtTray()
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - S(12), area.Bottom - Height - S(12));
    }

    public async Task RefreshState()
    {
        var state = await _controller.ReadState();
        if (IsDisposed) return;
        _mode.Select(state.Mode, state.Mode);
        ShowRow(_limitRow, state.ChargeLimit is not null);
        _limit.Checked = state.ChargeLimit == true;
        _once.Visible = state.ChargeLimit is not null;
        _once.Text = _controller.ChargingToFull ? "Charging to 100%" : "Charge to 100% once";

        ShowRow(_rateRow, state.Rates.Length > 1);
        if (state.Rates.Length > 1 && !state.Rates.SequenceEqual(_rates))
        {
            _rates = state.Rates;
            _rate?.Dispose();
            _rate = new Choice<int>(_theme, "Refresh rate", [.. _rates.Select(r => (r, $"{r} Hz"))]) { Dock = DockStyle.Fill };
            _rate.Picked += hz => Do(_controller.SetRefreshRate(hz));
            _rateHolder.Controls.Add(_rate);
        }
        _rate?.Select(state.Rate, state.Mode);
        ShowRow(_colorRow, state.KeyColor is not null);
        _colors.Select(state.KeyColor);
    }

    void OnSample(Sample s)
    {
        _cpu.Show(Format.Celsius(s.Cpu.Celsius), Format.Rpm(s.Cpu.FanRpm));
        if (s.Gpu.State == GpuState.Awake) _gpu.Show(Format.Celsius(s.Gpu.Celsius), Format.Rpm(s.Gpu.FanRpm));
        else _gpu.Show(s.Gpu.State == GpuState.Asleep ? "Asleep" : "Off", "Saving power");
        if (s.Battery is { } b) _battery.Show(Format.Percent(b.Percent), Format.Power(b));
        else _battery.Show("–", "Unavailable");
    }

    void OnChanged() { if (IsHandleCreated && !IsDisposed) BeginInvoke(async () => await RefreshState()); }

    async void Do(Task<Outcome> change)
    {
        _status.Text = "Applying…";
        var result = await change;
        if (!IsDisposed) _status.Text = result.Text;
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
        _sampler.Sampled -= OnSample;
        _sampler.Close(this);
        base.OnFormClosed(e);
    }
}

static class Format
{
    const string None = "Unavailable";
    public static string Celsius(double? value) => value is { } v ? $"{v:0} °C" : None;
    public static string Rpm(int? value) => value switch { null => "Fan unavailable", 0 => "Fan off", _ => $"{value} rpm" };
    public static string Percent(double value) => $"{Math.Floor(value + 0.05):0}%";
    public static string Unit(double? value, string format, string unit) => value is { } v ? $"{v.ToString(format)}{(unit == "%" ? "" : " ")}{unit}" : None;
    public static string Power(BatteryInfo b) => b.Charging ? "Charging" : b.OnMains ? "Plugged in" : b.TimeLeft is { } left ? $"{Time(left)} left" : "On battery";
    public static string Time(TimeSpan time) => $"{(int)time.TotalHours}h {time.Minutes:00}m";
}
