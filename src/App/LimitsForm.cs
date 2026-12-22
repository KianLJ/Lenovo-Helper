using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>Sets the limits and fan curve for Custom mode, and runs their trial.</summary>
sealed class LimitsForm : Form
{
    const int ContentWidth = 520;

    readonly Theme _theme;
    readonly Controller _controller;
    readonly Settings _settings;
    readonly CustomMode _custom;
    readonly Panel _rows;
    readonly Label _status;
    readonly Button _try, _defaults;
    readonly Dictionary<PowerLimit, int> _values = [];
    readonly Dictionary<PowerLimit, Action<int>> _show = [];
    IReadOnlyDictionary<PowerLimit, LimitRange>? _ranges;
    CurveEditor? _curve;

    public LimitsForm(Theme theme, Controller controller, Settings settings, CustomMode custom)
    {
        (_theme, _controller, _settings, _custom) = (theme, controller, settings, custom);
        Text = "Custom mode";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Look.MatchTitleBar(this, theme);
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = Style.Body;
        ClientSize = new Size(S(ContentWidth + 40), S(730));

        Controls.Add(new Label
        {
            Text = "Lower limits run cooler and quieter. Higher ones run faster and hotter.\nCustom mode only works while plugged in.",
            ForeColor = theme.Muted, Bounds = new Rectangle(S(20), S(14), S(ContentWidth), S(42)),
        });
        _rows = new Panel { Bounds = new Rectangle(S(20), S(66), S(ContentWidth), S(554)) };
        Controls.Add(_rows);

        _try = Style.Button(theme, $"Try for {CustomMode.TrialSeconds} seconds");
        _try.Enabled = false;
        _try.Bounds = new Rectangle(S(20), S(632), S(170), S(34));
        _try.Click += async (_, _) => await TryOrKeep();
        Controls.Add(_try);
        _defaults = Style.Button(theme, "Lenovo's defaults");
        _defaults.Enabled = false;
        _defaults.Bounds = new Rectangle(S(198), S(632), S(150), S(34));
        _defaults.Click += async (_, _) => await DefaultsOrStop();
        Controls.Add(_defaults);
        _status = new Label { Text = "Reading what this laptop allows…", ForeColor = theme.Muted, Bounds = new Rectangle(S(20), S(676), S(ContentWidth), S(42)), AccessibleRole = AccessibleRole.StatusBar };
        Controls.Add(_status);

        custom.Changed += ShowTrial;
        custom.Left += OnLeft;
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    bool Trying => _custom.SecondsLeft is not null;

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        (_ranges, var fans) = await _controller.ReadCustomOptions();
        if (IsDisposed) return;
        if (_ranges is null) { _status.Text = "This laptop didn't report adjustable limits."; return; }
        int y = 0;
        foreach (var (limit, range) in _ranges)
        {
            int saved = _settings.CustomLimits?.GetValueOrDefault(limit) ?? 0;
            _values[limit] = range.Allows(saved) ? saved : range.Default;
            AddRow(limit, range, y);
            y += S(52);
        }
        if (fans is not null)
        {
            _rows.Controls.Add(new Label { Text = "Fan curve", Font = Style.Title, Bounds = new Rectangle(-S(2), y + S(4), S(ContentWidth), S(28)) });
            _curve = new CurveEditor(_theme, fans, _settings.FanCurve is { } saved && fans.Allows(saved) ? saved : FanPoints.Default) { Bounds = new Rectangle(0, y + S(38), S(ContentWidth), S(222)) };
            _rows.Controls.Add(_curve);
            _rows.Controls.Add(new Label { Text = "Drag the bars. The lines are the lowest allowed. Top row is CPU temperature, bottom row is GPU.", Font = Style.Small, ForeColor = _theme.Muted, Bounds = new Rectangle(0, y + S(266), S(ContentWidth), S(20)) });
        }
        _status.Text = "";
        ShowTrial();
    }

    void AddRow(PowerLimit limit, LimitRange range, int y)
    {
        var (name, unit) = Controller.Describe(limit);
        _rows.Controls.Add(new Label { Text = name, TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(0, y, S(170), S(34)) });
        if (range.Steps is { } steps)
        {
            var choice = new Choice<int>(_theme, name, [.. steps.Select(s => (s, $"{s} {unit}"))]) { Bounds = new Rectangle(S(170), y, S(ContentWidth - 170), S(34)) };
            choice.Picked += value => Set(limit, value);
            _show[limit] = value => choice.Select(value, PowerMode.Custom);
            _rows.Controls.Add(choice);
        }
        else
        {
            var text = new Label { TextAlign = ContentAlignment.MiddleRight, Bounds = new Rectangle(S(ContentWidth - 64), y, S(64), S(34)) };
            var slider = new TrackBar
            {
                AccessibleName = $"{name}, {unit}", AutoSize = false, TickStyle = TickStyle.None, Minimum = range.Min, Maximum = range.Max, LargeChange = 5,
                BackColor = _theme.Back, Bounds = new Rectangle(S(162), y + S(4), S(ContentWidth - 230), S(30)),
            };
            slider.ValueChanged += (_, _) => Set(limit, slider.Value);
            _show[limit] = value => { slider.Value = value; text.Text = $"{value} {unit}"; };
            _rows.Controls.Add(slider);
            _rows.Controls.Add(text);
        }
        _show[limit](_values[limit]);
    }

    void Set(PowerLimit limit, int value)
    {
        if (_values[limit] == value) return;
        _values[limit] = value;
        _show[limit](value);
        // The short boost can't be lower than the sustained power, so the other one follows.
        if (limit == PowerLimit.CpuSustained && _values[PowerLimit.CpuBoost] < value) Set(PowerLimit.CpuBoost, value);
        if (limit == PowerLimit.CpuBoost && _values[PowerLimit.CpuSustained] > value) Set(PowerLimit.CpuSustained, value);
    }

    async Task TryOrKeep()
    {
        if (Trying) { _status.Text = _custom.Keep().Text; return; }
        _try.Enabled = _defaults.Enabled = _rows.Enabled = false;
        _status.Text = "Applying…";
        var result = await _custom.Try(new Dictionary<PowerLimit, int>(_values), _curve?.Steps);
        // Closed while applying, so nobody can choose Keep any more.
        if (IsDisposed) { await _custom.CancelTrial(); return; }
        ShowTrial();
        if (!result.Ok) _status.Text = result.Text;
    }

    async Task DefaultsOrStop()
    {
        if (Trying) { await _custom.CancelTrial(); return; }
        foreach (var (limit, range) in _ranges!) Set(limit, range.Default);
        _curve?.Set(FanPoints.Default);
        _status.Text = "Lenovo's own Custom values. Try them to use them.";
    }

    void ShowTrial()
    {
        if (IsDisposed || _ranges is null) return;
        _rows.Enabled = !Trying;
        _try.Enabled = _defaults.Enabled = true;
        _try.Text = Trying ? "Keep these settings" : $"Try for {CustomMode.TrialSeconds} seconds";
        _defaults.Text = Trying ? "Stop" : "Lenovo's defaults";
        if (Trying) _status.Text = $"Custom mode is on. Going back to Balanced in {_custom.SecondsLeft} seconds unless you keep these. {_custom.Reading}";
    }

    void OnLeft(string reason) { if (!IsDisposed) _status.Text = reason; }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys != Keys.Escape) return base.ProcessCmdKey(ref message, keys);
        Close();
        return true;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _custom.Changed -= ShowTrial;
        _custom.Left -= OnLeft;
        _ = _custom.CancelTrial();
        base.OnFormClosed(e);
    }
}
