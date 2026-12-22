using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace LenovoHelper.Hardware;

public sealed class LenovoLaptop : ILaptop
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    const double Gb = 1024.0 * 1024 * 1024;

    // One lock for the readers: a closing window must not release NVML while a reading is using it.
    readonly Lock _reading = new();
    readonly LenovoFirmware _firmware = new();
    readonly Cpu _cpu = new();
    readonly Gpu _gpu = new();
    string? _sticks;
    CancellationTokenSource? _gpuChange;
    long _keepOffGpuUntil;

    public event Action? ModeChanged
    {
        add => _firmware.ModeChanged += value;
        remove => _firmware.ModeChanged -= value;
    }

    public PowerMode? GetMode() => _firmware.GetMode();
    public void SetMode(PowerMode mode) => _firmware.SetMode(mode);
    public IReadOnlyDictionary<PowerLimit, LimitRange>? GetLimitRanges() => _firmware.GetLimitRanges();
    public int? GetLimit(PowerLimit limit) => _firmware.GetLimit(limit);
    public void SetLimit(PowerLimit limit, int value) => _firmware.SetLimit(limit, value);
    public FanPoints? GetFanPoints() => _firmware.GetFanPoints();
    public void SetFanCurve(int[] steps) => _firmware.SetFanCurve(steps);
    public static FanPoints? ParseFanPoints(List<(int Mode, int Fan, int Sensor, int[] Rpm, int[] Celsius)> rows) => LenovoFirmware.Points(rows);
    public static FanPoints? ReadFanPoints() => LenovoFirmware.ReadFanPoints();
    public static byte[] FanTable(int[] steps) => LenovoFirmware.FanTable(steps);
    public int? ReadCpuFan() => _firmware.CpuFanRpm;
    public static IReadOnlyDictionary<PowerLimit, LimitRange>? LimitRanges(List<(uint Id, int Min, int Max, int Default)> data, List<(uint Id, int Value)> steps) => LenovoFirmware.Ranges(data, steps);
    public bool? GetChargeLimit() => ChargeLimit.Get();
    public void SetChargeLimit(bool on) => ChargeLimit.Set(on);
    public int[] GetRefreshRates() => Display.Rates();
    public int? GetRefreshRate() => Display.Current();
    public void SetRefreshRate(int hz) => Display.Set(hz);

    public BatteryInfo? ReadBattery() => Battery.Read();
    public IReadOnlyList<CapacityPoint> ReadCapacityHistory() => Battery.History();
    public static IReadOnlyList<CapacityPoint> ParseCapacityHistory(System.Xml.Linq.XDocument report) => Battery.ParseHistory(report);
    public CpuInfo ReadCpu() { lock (_reading) return _cpu.Read(_firmware.CpuCelsius, _firmware.CpuFanRpm); }
    public GpuInfo ReadGpu()
    {
        lock (_reading)
            return Environment.TickCount64 < _keepOffGpuUntil ? new GpuInfo(_gpu.State()) : _gpu.Read(_firmware.GpuFanRpm);
    }

    public GpuState GetGpuState() { lock (_reading) return _gpu.State(); }
    public void ReleaseGpu() { lock (_reading) _gpu.Dispose(); }
    public IReadOnlyList<string> ReadGpuApps() { lock (_reading) return Environment.TickCount64 < _keepOffGpuUntil ? [] : _gpu.Apps(); }

    public (int? Cpu, int? Gpu) ReadTemperatures(bool gpu = true) => (_firmware.CpuCelsius, gpu && GetGpuState() == GpuState.Awake ? _firmware.GpuCelsius : null);

    public GpuMode? GetGpuMode() => _firmware.GetGpuMode();
    public KeyboardLight? GetKeyboardLight() => Lighting.Get();
    public void SetKeyboardLight(KeyboardLight light) => Lighting.Set(light);
    public static int PackColor(System.Drawing.Color color) => Lighting.Pack(color);
    public static System.Drawing.Color UnpackColor(int value) => Lighting.Unpack(value);
    public System.Drawing.Color? GetKeyboardColor() => Lighting.GetColor();
    public void SetKeyboardColor(System.Drawing.Color color) => Lighting.SetColor(color);
    public bool? GetWindowsKeyLock() => _firmware.GetWindowsKeyLock();
    public void SetWindowsKeyLock(bool locked) => _firmware.SetWindowsKeyLock(locked);

    public void SetGpuMode(GpuMode mode)
    {
        const int settleMs = 5000, attempts = 5;
        _gpuChange?.Cancel();
        // An open NVML handle would stop the GPU from disconnecting.
        lock (_reading)
        {
            _keepOffGpuUntil = Environment.TickCount64 + settleMs * (attempts + 1);
            _gpu.Dispose();
        }
        bool restart = mode == GpuMode.Dedicated || _firmware.GetGpuMode() == GpuMode.Dedicated;
        _firmware.SetGpuMode(mode);
        if (restart) return;

        var change = _gpuChange = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < (mode == GpuMode.Integrated ? attempts : 1); i++)
            {
                await Task.Delay(settleMs, change.Token);
                bool present = GetGpuState() != GpuState.Missing;
                if (mode == GpuMode.Integrated && !present) return;
                try { _firmware.NotifyGpu(present); }
                catch (ManagementException) { return; }
            }
        }, change.Token);
    }

    public MemoryInfo ReadMemory()
    {
        var status = MemoryNow();
        return new MemoryInfo((status.Total - status.Free) / Gb, status.Total / Gb, _sticks ??= Sticks());
    }

    public double ReadMemoryPercent()
    {
        var status = MemoryNow();
        return 100.0 * (status.Total - status.Free) / status.Total;
    }

    static MemoryStatus MemoryNow()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref status);
        return status;
    }

    static string Sticks()
    {
        try
        {
            using var search = new ManagementObjectSearcher("SELECT Capacity, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory");
            var sticks = search.Get().Cast<ManagementObject>()
                .Select(s => (Size: Convert.ToUInt64(s["Capacity"]) / Gb, Speed: Convert.ToInt32(s["ConfiguredClockSpeed"]), Type: Convert.ToInt32(s["SMBIOSMemoryType"])));
            return string.Join(" + ", sticks.GroupBy(s => s).Select(g =>
                $"{g.Count()} × {g.Key.Size:0} GB {g.Key.Type switch { 26 => "DDR4", 34 => "DDR5", 35 => "LPDDR5", _ => "" }} at {g.Key.Speed} MT/s"));
        }
        catch (ManagementException) { return ""; }
    }

    public IReadOnlyList<(string Name, double Gb)> ReadTopMemory(int count)
    {
        var processes = Process.GetProcesses();
        try
        {
            return [.. processes.GroupBy(p => p.ProcessName).Select(g => (g.Key, g.Sum(p => p.WorkingSet64) / Gb)).OrderByDescending(g => g.Item2).Take(count)];
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public bool VantageRunning()
    {
        var found = Process.GetProcessesByName("LenovoVantageService");
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    public void StopReading()
    {
        lock (_reading) { _cpu.Dispose(); _gpu.Dispose(); }
    }

    public void Dispose() { _gpuChange?.Cancel(); StopReading(); _firmware.Dispose(); }
}
