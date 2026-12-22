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
    readonly System.Windows.Forms.Timer _timer = new() { Interval = ReadingMs };
    BarStatus _status = new(null, false);
    bool _connected, _hidden, _reading, _changing;

    public event Action? DashboardAsked;
    /// <summary>Changes the power mode and reports the result.</summary>
    public Func<PowerMode, Task>? SetMode { get; set; }

    public TaskbarFeed(ILaptop laptop, Settings settings, TaskbarHost host)
    {
        (_laptop, _settings, _host) = (laptop, settings, host);
        _timer.Tick += (_, _) => Take();
        host.Connected += () => { (_connected, _hidden) = (true, false); Update(); };
        host.Closed += () => { _connected = false; Update(); };
        host.Said += Hear;
    }

    bool Needed => _connected && !_hidden && _settings.TaskbarReadings;

    /// <summary>Call after changing a taskbar setting.</summary>
    public void Update()
    {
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
        }
        if (_changing || SetMode is null || !word.StartsWith(BarWords.Mode, StringComparison.Ordinal)) return;
        if (!int.TryParse(word.AsSpan(BarWords.Mode.Length), out int number) || !Enum.IsDefined((PowerMode)number)) return;
        var mode = (PowerMode)number;
        if (mode == PowerMode.Custom && !_status.HasCustom) return;
        _changing = true;
        try { await SetMode(mode); }
        finally { _changing = false; }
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

    public void Dispose() => _timer.Dispose();
}
