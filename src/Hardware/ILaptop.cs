namespace LenovoHelper.Hardware;

/// <summary>Auto switches the NVIDIA GPU off on battery. Dedicated uses only the NVIDIA GPU, and entering or leaving it needs a restart.</summary>
public enum GpuMode { Hybrid, Integrated, Auto, Dedicated }
public enum KeyboardLight { Off, Low, High }

/// <summary>Custom runs on the <see cref="PowerLimit"/> values instead of Lenovo's fixed ones.</summary>
public enum PowerMode { Quiet = 1, Balanced = 2, Performance = 3, Custom = 255 }

/// <summary>The values are the firmware's own numbers for each limit in Custom mode.</summary>
public enum PowerLimit : uint { CpuSustained = 0x0102FF00, CpuBoost = 0x0101FF00, CpuCelsius = 0x0104FF00, GpuWatts = 0x0202FF00, GpuCelsius = 0x0203FF00 }

/// <param name="Steps">The only allowed values, or null if everything from Min to Max works.</param>
public sealed record LimitRange(int Min, int Max, int Default, int[]? Steps = null)
{
    public bool Allows(int value) => value >= Min && value <= Max && Steps?.Contains(value) != false;
}

/// <summary>Capacities in Wh, power in W (negative while draining). Null means the battery did not report it.</summary>
public sealed record BatteryInfo(
    double Percent, bool OnMains, bool Charging, double? Remaining, double? Full, double? Design,
    int? Cycles, double? Volts, double? Watts, double? Celsius, TimeSpan? TimeLeft, string Chemistry);

/// <summary>ThreadLoad is empty on the first reading, because load is measured between two readings.</summary>
public sealed record CpuInfo(string Name, int Cores, float[] ThreadLoad, bool[] EfficientThread, double? Mhz, int? Celsius, int? FanRpm)
{
    public double Load => ThreadLoad.Length == 0 ? 0 : ThreadLoad.Average();
}

public enum GpuState { Missing, Asleep, Awake }

public sealed record GpuInfo(
    GpuState State, string Name = "NVIDIA GPU", int? Celsius = null, int? Load = null, int? Mhz = null,
    double? Watts = null, double? UsedGb = null, double? TotalGb = null, int? FanRpm = null);

public sealed record MemoryInfo(double UsedGb, double TotalGb, string Sticks);
public sealed record CapacityPoint(string Date, double Full);

public interface ILaptop : IDisposable
{
    /// <summary>Raised on a background thread when the firmware changes power mode, for example with Fn+Q.</summary>
    event Action? ModeChanged;

    PowerMode? GetMode();
    void SetMode(PowerMode mode);

    /// <summary>Null unless the firmware offers every limit. Never goes past what Lenovo uses in its own three modes.</summary>
    IReadOnlyDictionary<PowerLimit, LimitRange>? GetLimitRanges();
    int? GetLimit(PowerLimit limit);
    /// <summary>Only has an effect in Custom mode. Refuses values outside the range.</summary>
    void SetLimit(PowerLimit limit, int value);

    bool? GetChargeLimit();
    void SetChargeLimit(bool on);

    // Null means this laptop doesn't offer the control.
    GpuMode? GetGpuMode();
    void SetGpuMode(GpuMode mode);
    KeyboardLight? GetKeyboardLight();
    void SetKeyboardLight(KeyboardLight light);
    bool? GetWindowsKeyLock();
    void SetWindowsKeyLock(bool locked);

    /// <summary>A cheap reading for the background history. The GPU is null unless it is already awake.</summary>
    (int? Cpu, int? Gpu) ReadTemperatures();

    int? ReadCpuFan();

    /// <summary>The slowest (60 Hz or above) and fastest rates of the built-in screen. Empty if it is off.</summary>
    int[] GetRefreshRates();
    int? GetRefreshRate();
    void SetRefreshRate(int hz);

    BatteryInfo? ReadBattery();
    CpuInfo ReadCpu();
    /// <summary>Never wakes a sleeping GPU.</summary>
    GpuInfo ReadGpu();
    GpuState GetGpuState();
    /// <summary>Lets the GPU sleep again after a reading.</summary>
    void ReleaseGpu();
    IReadOnlyList<string> ReadGpuApps();
    MemoryInfo ReadMemory();
    /// <summary>Skips the memory stick details, whose first lookup is slow.</summary>
    double ReadMemoryPercent();
    IReadOnlyList<(string Name, double Gb)> ReadTopMemory(int count);
    IReadOnlyList<CapacityPoint> ReadCapacityHistory();
    bool VantageRunning();

    /// <summary>Releases handles that could keep the GPU awake or cost CPU while no window is open.</summary>
    void StopReading();
}
