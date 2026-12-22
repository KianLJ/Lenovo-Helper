using LenovoHelper.Hardware;

/// <summary>Stands in for the real laptop, so tests never change a setting.</summary>
sealed class FakeLaptop : ILaptop
{
    public PowerMode Mode = PowerMode.Balanced;
    public bool Limit = true, IgnoreChanges;
    public int Rate = 165, Stops, HeatReads, GpuReads, GpuReleases;
    public GpuState Gpu = GpuState.Awake;
    public BatteryInfo Battery = new(98, true, false, 57.3, 58.5, 60, 92, 13.31, 0, null, null, "LiP");

    public event Action? ModeChanged { add { } remove { } }
    public PowerMode? GetMode() => Mode;
    public void SetMode(PowerMode mode) { if (!IgnoreChanges) Mode = mode; }
    public Dictionary<PowerLimit, int> Limits = [];
    public PowerLimit? Stuck;
    public (int? Cpu, int? Gpu) Heat = (68, 51);
    public int? Fan = 1800;
    public IReadOnlyDictionary<PowerLimit, LimitRange>? GetLimitRanges() => new Dictionary<PowerLimit, LimitRange>
    {
        [PowerLimit.CpuSustained] = new(50, 90, 70), [PowerLimit.CpuBoost] = new(60, 162, 125), [PowerLimit.CpuCelsius] = new(85, 97, 97),
        [PowerLimit.GpuWatts] = new(35, 100, 65, [35, 40, 65, 85, 100]), [PowerLimit.GpuCelsius] = new(75, 87, 87),
    };
    public int? GetLimit(PowerLimit limit) => Limits.TryGetValue(limit, out int value) ? value : 1;
    public void SetLimit(PowerLimit limit, int value) { if (limit != Stuck) Limits[limit] = value; }
    public int[]? Curve;
    public FanPoints? GetFanPoints() => new([50, 57, 71, 85, 88, 90, 95, 97, 99, 100], [35, 40, 50, 60, 64, 72, 75, 75, 97, 100],
        [0, 1200, 1700, 2200, 2600, 3300, 3800, 4300, 4600, 4700], [0, 1500, 2100, 2500, 2900, 3500, 4100, 4600, 4900, 5200]);
    public void SetFanCurve(int[] steps) => Curve = steps;
    public int? ReadCpuFan() => Fan;
    public bool? GetChargeLimit() => Limit;
    public void SetChargeLimit(bool on) { if (!IgnoreChanges) Limit = on; }
    public GpuMode GpuMode = GpuMode.Auto;
    public KeyboardLight Light = KeyboardLight.High;
    public bool KeyLock;
    public GpuMode? GetGpuMode() => GpuMode;
    public void SetGpuMode(GpuMode mode) { if (!IgnoreChanges) GpuMode = mode; }
    public KeyboardLight? GetKeyboardLight() => Light;
    public void SetKeyboardLight(KeyboardLight light) { if (!IgnoreChanges) Light = light; }
    public System.Drawing.Color KeyColor = System.Drawing.Color.FromArgb(0, 60, 255);
    public System.Drawing.Color? GetKeyboardColor() => KeyColor;
    public void SetKeyboardColor(System.Drawing.Color color) { if (!IgnoreChanges) KeyColor = color; }
    public bool? GetWindowsKeyLock() => KeyLock;
    public void SetWindowsKeyLock(bool locked) { if (!IgnoreChanges) KeyLock = locked; }
    public (int? Cpu, int? Gpu) ReadTemperatures(bool gpu = true) { HeatReads++; return gpu ? Heat : (Heat.Cpu, null); }
    public int[] GetRefreshRates() => [60, 165];
    public int? GetRefreshRate() => Rate;
    public void SetRefreshRate(int hz) { if (!IgnoreChanges) Rate = hz; }
    public BatteryInfo? ReadBattery() => Battery;
    public CpuInfo ReadCpu() => new("13th Gen Intel(R) Core(TM) i5-13450HX", 10,
        [34, 12, 28, 8, 42, 15, 22, 6, 30, 10, 18, 5, 14, 9, 11, 7], [.. Enumerable.Range(0, 16).Select(i => i >= 12)], 3120, 68, 1800);
    public GpuInfo ReadGpu() { GpuReads++; return new(Gpu, "NVIDIA GeForce RTX 5050 Laptop GPU", 51, 12, 1450, 7.3, 1.2, 8, 2200); }
    public GpuState GetGpuState() => Gpu;
    public void ReleaseGpu() => GpuReleases++;
    public IReadOnlyList<string> ReadGpuApps() => ["game", "browser"];
    public MemoryInfo ReadMemory() => new(13.8, 31.7, "2 × 16 GB DDR5 at 4800 MT/s");
    public double ReadMemoryPercent() => 44;
    public IReadOnlyList<(string Name, double Gb)> ReadTopMemory(int count) => [("browser", 3.2), ("editor", 1.4), ("game", 0.9)];
    public IReadOnlyList<CapacityPoint> ReadCapacityHistory() => [.. Enumerable.Range(0, 30).Select(i => new CapacityPoint($"2026-{i % 12 + 1:00}-01", 59.5 - i * 0.05))];
    public bool VantageRunning() => true;
    public void StopReading() => Stops++;
    public void Dispose() { }
}
