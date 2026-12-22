using LenovoHelper.Hardware;

namespace LenovoHelper;

sealed record Reading(double? Cpu, double? Gpu, double? DrainWatts, double MemoryPercent);

/// <summary>Takes one reading a minute for the history graphs and heat alerts. With both off there is no timer.</summary>
sealed class Recorder(ILaptop laptop, Settings settings) : IDisposable
{
    public const int Minutes = 60, HotCpu = 95, HotGpu = 87, HotReadings = 3;

    readonly List<Reading> _points = [];
    System.Windows.Forms.Timer? _timer;
    int _hotCpu, _hotGpu;

    public event Action? Recorded;
    public event Action<string>? TooHot;

    public bool KeepsHistory => settings.History;
    public IReadOnlyList<Reading> Points => _points;

    /// <summary>Call after changing either setting.</summary>
    public void Update()
    {
        if (!settings.History) _points.Clear();
        if (!settings.HeatAlerts) _hotCpu = _hotGpu = 0;
        bool needed = settings.History || settings.HeatAlerts;
        if (needed == _timer is not null) return;
        _timer?.Dispose();
        _timer = null;
        if (!needed) return;
        _timer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _timer.Tick += async (_, _) => Add(await Task.Run(Read));
        _timer.Start();
    }

    Reading Read()
    {
        var (cpu, gpu) = laptop.ReadTemperatures();
        if (!settings.History) return new Reading(cpu, gpu, null, 0);
        double? watts = laptop.ReadBattery()?.Watts;
        return new Reading(cpu, gpu, watts is { } w ? Math.Max(0, -w) : null, laptop.ReadMemoryPercent());
    }

    public void Add(Reading reading)
    {
        if (settings.History)
        {
            _points.Add(reading);
            if (_points.Count > Minutes) _points.RemoveAt(0);
        }
        if (settings.HeatAlerts)
        {
            Watch("CPU", reading.Cpu, HotCpu, ref _hotCpu);
            Watch("GPU", reading.Gpu, HotGpu, ref _hotGpu);
        }
        Recorded?.Invoke();
    }

    // Alerts once per hot spell: the count has to fall back to zero first.
    void Watch(string part, double? celsius, int limit, ref int count)
    {
        count = celsius >= limit ? count + 1 : 0;
        if (count == HotReadings) TooHot?.Invoke($"The {part} has been at {limit} °C or more for {HotReadings} readings in a row, and is now {celsius:0} °C.");
    }

    public void Dispose() => _timer?.Dispose();
}
