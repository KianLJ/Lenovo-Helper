using LenovoHelper.Hardware;
using LenovoHelper.Taskbar;

namespace LenovoHelper;

/// <summary>Gives the taskbar its readings and carries out what it asks for. Reads nothing while the bar is off or hidden by a full-screen app.</summary>
sealed class TaskbarFeed : IDisposable
{
    const int ReadingMs = 5000;

    readonly ILaptop _laptop;
    readonly Settings _settings;
    readonly TaskbarHost _host;
    readonly Sampler _sampler;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = ReadingMs };
    BarStatus _status = new(null, false);
    bool _connected, _hidden, _reading, _changing;
    string? _topic;
    Sample? _sample;

    public event Action? DashboardAsked;
    /// <summary>Changes the power mode and reports the result.</summary>
    public Func<PowerMode, Task>? SetMode { get; set; }

    public TaskbarFeed(ILaptop laptop, Settings settings, TaskbarHost host, Sampler sampler)
    {
        (_laptop, _settings, _host, _sampler) = (laptop, settings, host, sampler);
        _timer.Tick += (_, _) => Take();
        host.Connected += () => { (_connected, _hidden) = (true, false); Update(); };
        host.Closed += () => { _connected = false; Update(); };
        host.Said += Hear;
        sampler.Sampled += sample => { if (_topic is null) return; _sample = sample; SendDetails(); };
    }

    bool Needed => _connected && !_hidden && _settings.TaskbarReadings;

    /// <summary>Call after changing a taskbar setting.</summary>
    public void Update()
    {
        if (!Needed) Explain(null);
        if (!_settings.TaskbarReadings) _status = new(_status.Mode, _status.HasCustom);
        _status = _status with { Centred = _settings.TaskbarCentred };
        _timer.Enabled = Needed;
        _host.Send(_status.ToLine());
        if (Needed) Take();
    }

    public void OnMode(PowerMode? mode)
    {
        _status = _status with { Mode = mode, HasCustom = _settings.CustomLimits is not null };
        _host.Send(_status.ToLine());
    }

    async void Hear(string word)
    {
        switch (word)
        {
            case BarWords.Hidden: _hidden = true; Update(); return;
            case BarWords.Shown when _hidden: _hidden = false; Update(); return;
            case BarWords.Dashboard: DashboardAsked?.Invoke(); return;
            case BarWords.Less: Explain(null); return;
            case BarWords.More + BarWords.Cpu or BarWords.More + BarWords.Gpu or BarWords.More + BarWords.Battery when Needed: Explain(word[BarWords.More.Length..]); return;
        }
        if (_changing || SetMode is null || !word.StartsWith(BarWords.Mode, StringComparison.Ordinal)) return;
        if (!int.TryParse(word.AsSpan(BarWords.Mode.Length), out int number) || !Enum.IsDefined((PowerMode)number)) return;
        var mode = (PowerMode)number;
        if (mode == PowerMode.Custom && !_status.HasCustom) return;
        _changing = true;
        try { await SetMode(mode); }
        finally { _changing = false; }
    }

    /// <summary>Takes full readings only while the mouse rests on one of them.</summary>
    void Explain(string? topic)
    {
        _topic = topic;
        if (topic is null)
        {
            _sampler.Close(this);
            _sample = null;
            _status = _status with { Details = null };
        }
        else if (!_sampler.IsOpen(this)) _sampler.Open(this, detailed: false);
        else SendDetails();
    }

    void SendDetails()
    {
        if (_topic is null || _sample is null) return;
        var c = _topic switch { BarWords.Cpu => DashboardForm.CpuContent(_sample.Cpu), BarWords.Gpu => DashboardForm.GpuContent(_sample), _ => DashboardForm.BatteryContent(_sample.Battery) };
        // Which apps use the GPU isn't read here, because it costs more.
        var facts = c.Facts.Where(f => f.Value != "Unavailable" && f.Label != "Used by").ToArray();
        _status = _status with { Details = new Details(_topic, c.Title, c.Big, c.Note, facts).ToText() };
        _host.Send(_status.ToLine());
    }

    async void Take()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var power = SystemInformation.PowerStatus;
            bool mains = power.PowerLineStatus != PowerLineStatus.Offline;
            // Asking a GPU for its temperature again and again could stop it from falling asleep, which matters on battery.
            var (cpu, gpu, state) = await Task.Run(() => { var (c, g) = _laptop.ReadTemperatures(gpu: mains); return (c, g, _laptop.GetGpuState()); });
            if (!Needed) return;
            bool unknown = power.BatteryChargeStatus == BatteryChargeStatus.Unknown || power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery);
            _status = _status with
            {
                Readings = true, Cpu = cpu, Gpu = state, GpuCelsius = gpu,
                Battery = unknown ? null : (int)Math.Round(power.BatteryLifePercent * 100), Charging = !unknown && power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Charging),
            };
            _host.Send(_status.ToLine());
        }
        finally { _reading = false; }
    }

    public void Dispose() { Explain(null); _timer.Dispose(); }
}
