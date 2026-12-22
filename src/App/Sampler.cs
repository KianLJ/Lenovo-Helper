using LenovoHelper.Hardware;

namespace LenovoHelper;

sealed record Sample(CpuInfo Cpu, GpuInfo Gpu, BatteryInfo? Battery, MemoryInfo Memory, IReadOnlyList<string> GpuApps, IReadOnlyList<(string Name, double Gb)> TopMemory);

/// <summary>Reads the hardware only while a window is open. With none open there is no timer at all.</summary>
sealed class Sampler(ILaptop laptop)
{
    const int FastMs = 2000, SlowEvery = 5;

    readonly HashSet<object> _viewers = [];
    System.Windows.Forms.Timer? _timer;
    int _tick;
    bool _busy, _detailed;
    Sample? _last;

    public event Action<Sample>? Sampled;

    /// <param name="detailed">Also list which apps use the GPU and memory, which costs more.</param>
    public void Open(object viewer, bool detailed)
    {
        _viewers.Add(viewer);
        _detailed |= detailed;
        _tick = 0;
        _last = null;
        if (_timer is null)
        {
            _timer = new System.Windows.Forms.Timer { Interval = FastMs };
            _timer.Tick += (_, _) => Take();
            _timer.Start();
        }
        Take();
    }

    public bool IsOpen(object viewer) => _viewers.Contains(viewer);

    public void Close(object viewer)
    {
        if (!_viewers.Remove(viewer) || _viewers.Count > 0) return;
        _timer?.Dispose();
        _timer = null;
        _last = null;
        _detailed = false;
        Task.Run(laptop.StopReading);
    }

    async void Take()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            bool slow = _last is null || _tick % SlowEvery == 0, detailed = _detailed;
            _tick++;
            var last = _last;
            var sample = await Task.Run(() => Read(last, slow, detailed));
            if (_viewers.Count == 0) { _ = Task.Run(laptop.StopReading); return; }
            _last = sample;
            Sampled?.Invoke(sample);
        }
        finally { _busy = false; }
    }

    Sample Read(Sample? last, bool slow, bool detailed)
    {
        var battery = slow ? laptop.ReadBattery() : last!.Battery;
        // On battery the GPU is read once: asking it again and again would stop it from falling asleep.
        bool readGpu = last is null || battery is null or { OnMains: true };
        var gpu = readGpu ? laptop.ReadGpu() : last!.Gpu;
        var apps = detailed && slow && readGpu ? laptop.ReadGpuApps() : last?.GpuApps ?? [];
        if (battery is { OnMains: false })
        {
            if (readGpu) laptop.ReleaseGpu();
            var state = laptop.GetGpuState();
            if (state != gpu.State) (gpu, apps) = (new GpuInfo(state, gpu.Name), []);
        }
        return new Sample(laptop.ReadCpu(), gpu, battery, laptop.ReadMemory(), apps,
            detailed && slow ? laptop.ReadTopMemory(3) : last?.TopMemory ?? []);
    }
}
