using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>The small tray panel. Created when opened and disposed when closed, so it costs nothing while hidden.</summary>
sealed class PanelForm : Form
{
    const int ContentWidth = 340;

    readonly Theme _theme;
    readonly Controller _controller;
    readonly ILaptop _laptop;
    readonly Sampler _sampler;
    readonly Choice<PowerMode> _mode;
    readonly FlowLayoutPanel _rows;
    readonly List<Control> _order = [];
    readonly Label _cpu, _gpu, _battery, _warning, _status;
    readonly Control _rateRow, _limitRow, _startupRow;
    readonly CheckBox _limit, _startup;
    readonly Button _once;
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
        Padding = new Padding(S(18), S(14), S(18), S(14));

        _rows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(Padding.Left, Padding.Top) };
        Controls.Add(_rows);

        Add(new Label { Text = "Lenovo Helper", Font = Style.Title }, 30);
        _warning = Add(new Label { Text = "Lenovo Vantage is running and can override these settings.", Font = Style.Small, ForeColor = theme.Muted, Visible = false }, 20);
        _mode = Add(new Choice<PowerMode>(theme, "Power mode", (PowerMode.Quiet, "Quiet"), (PowerMode.Balanced, "Balanced"), (PowerMode.Performance, "Performance")), 38, 4);
        _mode.Picked += mode => Do(controller.SetMode(mode));
        _cpu = AddFact("CPU", 10);
        _gpu = AddFact("GPU");
        _battery = AddFact("Battery");

        _rateRow = AddRow("Refresh rate", new Panel { Width = S(170) }, 10);
        _limit = Check("Limit battery charge");
        _limit.Click += (_, _) => Do(controller.SetChargeLimit(!_limit.Checked));
        _limitRow = AddRow("Limit battery charge", _limit);
        _startup = Check("Start with Windows");
        _startup.Click += (_, _) => ToggleStartup();
        _startupRow = AddRow("Start with Windows", _startup);

        var extras = AddButtons(("Battery saver", () => Do(controller.BatterySaver())), ("Charge to 100% once", () => Do(controller.ChargeToFullOnce())));
        _once = (Button)extras.Controls[1];
        AddButtons(("Dashboard", () => DashboardRequested?.Invoke()), ("Keybinds", () => KeybindsRequested?.Invoke()), ("Advanced", () => AdvancedRequested?.Invoke()));
        _status = Add(new Label { Font = Style.Small, ForeColor = theme.Muted, AutoEllipsis = true, AccessibleRole = AccessibleRole.StatusBar }, 32, 8);

        SizeChanged += (_, _) => PlaceAtTray();
        Deactivate += (_, _) => Close();
        controller.Changed += OnChanged;
        sampler.Sampled += OnSample;
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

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

    Label AddFact(string name, int above = 0)
    {
        var row = Add(new Panel(), 24, above);
        var value = new Label { Text = "Reading…", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true };
        row.Controls.Add(value);
        row.Controls.Add(new Label { Text = name, Dock = DockStyle.Left, Width = S(60), ForeColor = _theme.Muted, TextAlign = ContentAlignment.MiddleLeft });
        return value;
    }

    Panel AddRow(string name, Control control, int above = 0)
    {
        var row = Add(new Panel { Visible = false }, 38, above);
        control.Dock = DockStyle.Right;
        row.Controls.Add(control);
        row.Controls.Add(new Label { Text = name, Dock = DockStyle.Left, Width = S(160), TextAlign = ContentAlignment.MiddleLeft });
        return row;
    }

    CheckBox Check(string name) => new() { AutoCheck = false, AccessibleName = name, Width = S(18), CheckAlign = ContentAlignment.MiddleRight };

    TableLayoutPanel AddButtons(params (string Text, Action Run)[] buttons)
    {
        var row = Add(new TableLayoutPanel { ColumnCount = buttons.Length, RowCount = 1 }, 34, 8);
        for (int i = 0; i < buttons.Length; i++)
        {
            var (text, run) = buttons[i];
            var button = Style.Button(_theme, text);
            button.Dock = DockStyle.Fill;
            button.Margin = new Padding(i == 0 ? 0 : S(3), 0, i == buttons.Length - 1 ? 0 : S(3), 0);
            button.Click += (_, _) => run();
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, text.Length + 6));
            row.Controls.Add(button);
        }
        return row;
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        PlaceAtTray();
        _sampler.Open(this, detailed: false);
        await RefreshState();
        var (vantage, startup) = await Task.Run(() => (_laptop.VantageRunning(), Startup.IsOn()));
        if (IsDisposed) return;
        ShowRow(_warning, vantage);
        ShowRow(_startupRow, startup is not null);
        _startup.Checked = startup == true;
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
            _rateRow.Controls[0].Controls.Add(_rate);
        }
        _rate?.Select(state.Rate, state.Mode);
    }

    void OnSample(Sample s)
    {
        SetText(_cpu, $"{Format.Celsius(s.Cpu.Celsius)}, {Format.Rpm(s.Cpu.FanRpm)}");
        SetText(_gpu, s.Gpu.State == GpuState.Awake ? $"{Format.Celsius(s.Gpu.Celsius)}, {Format.Rpm(s.Gpu.FanRpm)}" : s.Gpu.State == GpuState.Asleep ? "Asleep" : "Off");
        SetText(_battery, s.Battery is { } b ? $"{Format.Percent(b.Percent)}, {Format.Power(b)}" : "Unavailable");
    }

    // Skips the repaint when nothing changed.
    static void SetText(Label label, string text) { if (label.Text != text) label.Text = text; }

    void OnChanged() { if (IsHandleCreated && !IsDisposed) BeginInvoke(async () => await RefreshState()); }

    async void Do(Task<Outcome> change)
    {
        _status.Text = "Applying…";
        var result = await change;
        if (!IsDisposed) _status.Text = result.Text;
    }

    async void ToggleStartup()
    {
        bool on = !_startup.Checked;
        bool ok = await Task.Run(() => Startup.Set(on));
        if (IsDisposed) return;
        if (ok) _startup.Checked = on;
        _status.Text = ok ? $"Start with Windows {(on ? "on" : "off")}" : "Windows refused the startup change";
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys != Keys.Escape) return base.ProcessCmdKey(ref message, keys);
        Close();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var pen = new Pen(_theme.Line);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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
    public static string Rpm(int? value) => value switch { null => "fan unavailable", 0 => "fan off", _ => $"fan {value} rpm" };
    public static string Percent(double value) => $"{Math.Floor(value + 0.05):0}%";
    public static string Unit(double? value, string format, string unit) => value is { } v ? $"{v.ToString(format)}{(unit == "%" ? "" : " ")}{unit}" : None;
    public static string Power(BatteryInfo b) => b.Charging ? "charging" : b.OnMains ? "plugged in" : b.TimeLeft is { } left ? $"{Time(left)} left" : "on battery";
    public static string Time(TimeSpan time) => $"{(int)time.TotalHours}h {time.Minutes:00}m";
}
