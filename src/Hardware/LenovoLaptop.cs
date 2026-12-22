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

    public event Action? ModeChanged
    {
        add => _firmware.ModeChanged += value;
        remove => _firmware.ModeChanged -= value;
    }

    public PowerMode? GetMode() => _firmware.GetMode();
    public void SetMode(PowerMode mode) => _firmware.SetMode(mode);
    public bool? GetChargeLimit() => ChargeLimit.Get();
    public void SetChargeLimit(bool on) => ChargeLimit.Set(on);
    public int[] GetRefreshRates() => Display.Rates();
    public int? GetRefreshRate() => Display.Current();
    public void SetRefreshRate(int hz) => Display.Set(hz);

    public BatteryInfo? ReadBattery() => Battery.Read();
    public IReadOnlyList<CapacityPoint> ReadCapacityHistory() => Battery.History();
    public static IReadOnlyList<CapacityPoint> ParseCapacityHistory(System.Xml.Linq.XDocument report) => Battery.ParseHistory(report);
    public CpuInfo ReadCpu() { lock (_reading) return _cpu.Read(_firmware.CpuCelsius, _firmware.CpuFanRpm); }
    public GpuInfo ReadGpu() { lock (_reading) return _gpu.Read(_firmware.GpuFanRpm); }
    public GpuState GetGpuState() { lock (_reading) return _gpu.State(); }
    public void ReleaseGpu() { lock (_reading) _gpu.Dispose(); }
    public IReadOnlyList<string> ReadGpuApps() { lock (_reading) return _gpu.Apps(); }

    public MemoryInfo ReadMemory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref status);
        return new MemoryInfo((status.Total - status.Free) / Gb, status.Total / Gb, _sticks ??= Sticks());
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

    public void Dispose() { StopReading(); _firmware.Dispose(); }
}
