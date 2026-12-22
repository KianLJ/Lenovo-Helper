using LenovoHelper.Hardware;

namespace LenovoHelper;

sealed class DashboardForm : Form
{
    readonly Controller _controller;
    readonly ILaptop _laptop;
    readonly Sampler _sampler;
    readonly Theme _theme;
    readonly Choice<PowerMode> _mode;
    readonly Section _battery, _cpu, _gpu, _memory, _history;
    readonly Button _showHistory;
    readonly Section[] _hour;
    readonly Recorder _recorder;
    Sample? _last;
    PowerMode? _current;

    public DashboardForm(Theme theme, Controller controller, ILaptop laptop, Sampler sampler, Recorder recorder)
    {
        (_theme, _controller, _laptop, _sampler) = (theme, controller, laptop, sampler);
        _recorder = recorder;
        Text = "Lenovo Helper dashboard";
        AutoScaleMode = AutoScaleMode.None;
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = Style.Body;
        AutoScroll = true;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = TrayIcon.Draw(PowerMode.Balanced, theme.Dark);

        const int left = 24, width = 760, half = 364;
        _mode = new Choice<PowerMode>(theme, "Power mode", (PowerMode.Quiet, "Quiet"), (PowerMode.Balanced, "Balanced"), (PowerMode.Performance, "Performance"));
        _mode.Picked += mode => _ = controller.SetMode(mode);
        Place(_mode, left + width - 340, 16, 340, 38);
        Place(new Label { Text = "Lenovo Helper", Font = Style.Title, TextAlign = ContentAlignment.MiddleLeft }, left, 16, 300, 38);
        _battery = Place(new Section(theme, Graphic.BatteryCells), left, 68, width, 262);
        _showHistory = Place(Style.Button(theme, "Show capacity history"), left + width - 180, 84, 180, 32);
        _showHistory.BringToFront();
        _showHistory.Click += (_, _) => ShowHistory();
        _cpu = Place(new Section(theme, Graphic.Threads), left, 334, half, 278);
        _gpu = Place(new Section(theme, Graphic.Bar), left + width - half, 334, half, 278);
        _memory = Place(new Section(theme, Graphic.Bar), left, 616, width, 186);
        const int third = 240, gap = (width - third * 3) / 2;
        _hour = recorder.KeepsHistory ? [.. Enumerable.Range(0, 3).Select(i => Place(new Section(theme, Graphic.History), left + i * (third + gap), 806, third, 186))] : [];
        _history = Place(new Section(theme, Graphic.History), left, _hour.Length > 0 ? 996 : 806, width, 186);
        _history.Visible = false;
        ClientSize = new Size(S(width + left * 2), Math.Min(S(812), Screen.PrimaryScreen!.WorkingArea.Height - S(60)));
        if (ClientSize.Height < S(812)) Width += SystemInformation.VerticalScrollBarWidth;

        controller.Changed += OnChanged;
        sampler.Sampled += OnSample;
        recorder.Recorded += ShowHour;
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    T Place<T>(T control, int x, int y, int width, int height) where T : Control
    {
        control.SetBounds(S(x), S(y), S(width), S(height));
        Controls.Add(control);
        return control;
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        await RefreshState();
        if (!IsDisposed) _sampler.Open(this, detailed: true);
    }

    // Minimised counts as closed: nothing is read or drawn.
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!IsHandleCreated || _last is null) return;
        if (WindowState == FormWindowState.Minimized) _sampler.Close(this);
        else if (!_sampler.IsOpen(this)) _sampler.Open(this, detailed: true);
    }

    async Task RefreshState()
    {
        var state = await _controller.ReadState();
        if (IsDisposed) return;
        _current = state.Mode;
        _mode.Select(state.Mode, state.Mode);
        if (_last is not null) OnSample(_last);
        ShowHour();
    }

    void OnChanged() { if (IsHandleCreated && !IsDisposed) BeginInvoke(async () => await RefreshState()); }

    void OnSample(Sample s)
    {
        _last = s;
        _battery.Show(BatteryContent(s.Battery), _current);
        _cpu.Show(CpuContent(s.Cpu), _current);
        _gpu.Show(GpuContent(s), _current);
        _memory.Show(MemoryContent(s), _current);
    }

    void ShowHour()
    {
        if (_hour.Length == 0) return;
        var points = _recorder.Points;
        ShowOne(_hour[0], "CPU temperature, last hour", p => p.Cpu, 100, v => $"{v:0} °C");
        ShowOne(_hour[1], "Battery drain, last hour", p => p.DrainWatts, 100, v => $"{v:0.0} W");
        ShowOne(_hour[2], "Memory in use, last hour", p => p.MemoryPercent, 100, v => $"{v:0}%");

        void ShowOne(Section section, string title, Func<Reading, double?> pick, double top, Func<double, string> text)
        {
            var values = points.Select(pick).ToArray();
            var known = values.OfType<double>().ToArray();
            var bars = Enumerable.Repeat(float.NaN, Recorder.Minutes - values.Length).Concat(values.Select(v => v is { } x ? (float)(x / top) : float.NaN));
            section.Show(new(title, known.Length == 0 ? "No data" : text(known[^1]), known.Length == 0 ? "The first reading takes a minute" : $"Highest {text(known.Max())}", [], [.. bars]), _current);
        }
    }

    static Section.Content BatteryContent(BatteryInfo? b)
    {
        if (b is null) return new("Battery", "Unavailable", "Windows can't find a battery", [], [0, 1]);
        double? health = b.Full / b.Design * 100;
        var flow = b.Watts is not { } w ? "Unavailable" : Math.Abs(w) < 0.05 ? "0.0 W" : w > 0 ? $"{w:0.0} W in" : $"{-w:0.0} W out";
        var facts = new List<(string, string)>
        {
            ("Health", Format.Unit(health, "0.0", "%")),
            ("Full charge", $"{Format.Unit(b.Full, "0.0", "Wh")} of {Format.Unit(b.Design, "0.0", "Wh")}"),
            ("Charge now", Format.Unit(b.Remaining, "0.0", "Wh")),
            ("Cycles", b.Cycles?.ToString() ?? "Unavailable"),
            ("Voltage", Format.Unit(b.Volts, "0.00", "V")),
            ("Power flow", flow),
            ("Type", b.Chemistry switch { "LiP" => "Lithium polymer", "LION" or "Li-I" => "Lithium ion", "" => "Unavailable", var c => c }),
        };
        if (b.Celsius is not null) facts.Add(("Temperature", Format.Celsius(b.Celsius)));
        var note = b.Charging ? "Charging" : b.OnMains ? "Plugged in, not charging" : b.TimeLeft is { } t ? $"{Format.Time(t)} left at this rate" : "On battery";
        return new("Battery", Format.Percent(b.Percent), note, [.. facts],
            [(float)((b.Remaining ?? 0) / (b.Design ?? b.Full ?? 1)), (float)((b.Full ?? 1) / (b.Design ?? b.Full ?? 1))]);
    }

    static Section.Content CpuContent(CpuInfo c)
    {
        var order = Enumerable.Range(0, c.ThreadLoad.Length).OrderBy(i => c.EfficientThread[i]).ToArray();
        int fast = c.EfficientThread.Count(e => !e), slow = c.EfficientThread.Length - fast;
        var threads = slow == 0 ? $"{fast} threads" : $"{fast} performance threads, {slow} efficient";
        return new(c.Name, Format.Celsius(c.Celsius), threads,
            [
                ("Load", c.ThreadLoad.Length == 0 ? "Measuring" : $"{c.Load:0}%"),
                ("Average clock", Format.Unit(c.Mhz / 1000, "0.00", "GHz")),
                ("Fan", c.FanRpm is { } rpm ? $"{rpm} rpm" : "Unavailable"),
                ("Cores", c.Cores == 0 ? "Unavailable" : c.Cores.ToString()),
            ],
            [.. order.Select(i => c.ThreadLoad[i] / 100)], slow == 0 ? -1 : fast);
    }

    static Section.Content GpuContent(Sample s)
    {
        var g = s.Gpu;
        var fan = ("Fan", g.FanRpm is { } rpm ? $"{rpm} rpm" : "Unavailable");
        if (g.State != GpuState.Awake)
            return new(g.Name, g.State == GpuState.Asleep ? "Asleep" : "Off", g.State == GpuState.Asleep ? "Saving power. Readings return when it wakes" : "Not visible to Windows", [fan], [0]);
        return new(g.Name, Format.Celsius(g.Celsius),
            $"Video memory, {Format.Unit(g.UsedGb, "0.0", "GB")} of {Format.Unit(g.TotalGb, "0.0", "GB")}",
            [
                ("Load", g.Load is { } load ? $"{load}%" : "Unavailable"),
                ("Power", Format.Unit(g.Watts, "0.0", "W")),
                ("Clock", Format.Unit(g.Mhz, "0", "MHz")),
                fan,
                ("Used by", s.GpuApps.Count == 0 ? "No apps found" : string.Join(", ", s.GpuApps)),
                .. s.Battery is { OnMains: false } ? new[] { ("Reading", "Taken once, on battery") } : [],
            ],
            [(float)((g.UsedGb ?? 0) / (g.TotalGb ?? 1))]);
    }

    static Section.Content MemoryContent(Sample s) =>
        new("Memory", $"{s.Memory.UsedGb:0.0} GB", $"{s.Memory.UsedGb / s.Memory.TotalGb:0%} of {s.Memory.TotalGb:0.0} GB in use{(s.Memory.Sticks.Length > 0 ? ", " + s.Memory.Sticks : "")}",
            [.. s.TopMemory.Select(t => (t.Name, $"{t.Gb:0.0} GB"))], [(float)(s.Memory.UsedGb / s.Memory.TotalGb)]);

    async void ShowHistory()
    {
        _showHistory.Text = "Reading…";
        IReadOnlyList<CapacityPoint> history;
        try { history = await Task.Run(_laptop.ReadCapacityHistory); }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or System.ComponentModel.Win32Exception) { history = []; }
        if (IsDisposed) return;
        if (history.Count == 0) { _showHistory.Text = "No history found"; return; }
        double top = history.Max(h => h.Full), low = history.Min(h => h.Full), floor = low * 0.9;
        _history.Show(new("Full charge capacity over time", $"{history[^1].Full:0.0} Wh",
            $"{history[0].Full:0.0} Wh on {history[0].Date}. Bars start at {floor:0} Wh, so small changes show",
            [], [.. history.Select(h => (float)((h.Full - floor) / (top - floor)))]), _current);
        _history.Visible = true;
        _showHistory.Visible = false;
        ScrollControlIntoView(_history);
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
        _recorder.Recorded -= ShowHour;
        _sampler.Close(this);
        base.OnFormClosed(e);
    }
}
