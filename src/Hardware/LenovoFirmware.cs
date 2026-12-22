using System.ComponentModel;
using System.Management;

namespace LenovoHelper.Hardware;

/// <summary>Power mode, temperatures and fans, through Lenovo's WMI interface. Needs admin rights.</summary>
sealed class LenovoFirmware : IDisposable
{
    const uint CpuFan = 0x04030001, GpuFan = 0x04030002, CpuTemp = 0x05040000;

    readonly Lock _lock = new();
    readonly ManagementObject? _gameZone, _other;
    readonly ManagementEventWatcher? _watcher;

    public event Action? ModeChanged;

    public LenovoFirmware()
    {
        _gameZone = First("LENOVO_GAMEZONE_DATA");
        _other = First("LENOVO_OTHER_METHOD");
        if (_gameZone is null) return;
        try
        {
            _watcher = new ManagementEventWatcher(@"root\WMI", "SELECT * FROM LENOVO_GAMEZONE_SMART_FAN_MODE_EVENT");
            _watcher.EventArrived += (_, _) => ModeChanged?.Invoke();
            _watcher.Start();
        }
        catch (ManagementException) { _watcher = null; }
    }

    static ManagementObject? First(string wmiClass)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {wmiClass}");
            return search.Get().Cast<ManagementObject>().FirstOrDefault();
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException) { return null; }
    }

    public PowerMode? GetMode()
    {
        var value = Get(_gameZone, "GetSmartFanMode", "Data");
        return value is { } v && Enum.IsDefined((PowerMode)v) ? (PowerMode)v : null;
    }

    public void SetMode(PowerMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Send("SetSmartFanMode", "Data", (uint)mode);
    }

    void Send(string method, string parameter, uint value) => Send(_gameZone, method, (parameter, value));

    void Send(ManagementObject? target, string method, params (string Name, uint Value)[] parameters)
    {
        if (target is null) throw new InvalidOperationException("Lenovo's controls aren't available.");
        lock (_lock)
        {
            using var input = target.GetMethodParameters(method);
            foreach (var (name, value) in parameters) input[name] = value;
            using var _ = target.InvokeMethod(method, input, null);
        }
    }

    IReadOnlyDictionary<PowerLimit, LimitRange>? _ranges;

    public IReadOnlyDictionary<PowerLimit, LimitRange>? GetLimitRanges()
    {
        if (_ranges is not null) return _ranges;
        try
        {
            var data = Rows("LENOVO_CAPABILITY_DATA_01", r => (Id: Convert.ToUInt32(r["IDs"]), Min: Convert.ToInt32(r["MinValue"]), Max: Convert.ToInt32(r["MaxValue"]), Default: Convert.ToInt32(r["DefaultValue"])));
            var steps = Rows("LENOVO_DISCRETE_DATA", r => (Id: Convert.ToUInt32(r["IDs"]), Value: Convert.ToInt32(r["Value"])));
            return _ranges = Ranges(data, steps);
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException) { return null; }
    }

    static List<T> Rows<T>(string wmiClass, Func<ManagementBaseObject, T> read)
    {
        using var search = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {wmiClass}");
        using var rows = search.Get();
        return [.. rows.Cast<ManagementBaseObject>().Select(read)];
    }

    /// <summary>The top of each range is the highest value Lenovo uses in Quiet, Balanced or Performance, even where the firmware would take more.</summary>
    public static IReadOnlyDictionary<PowerLimit, LimitRange>? Ranges(List<(uint Id, int Min, int Max, int Default)> data, List<(uint Id, int Value)> steps)
    {
        var ranges = new Dictionary<PowerLimit, LimitRange>();
        foreach (var limit in new[] { PowerLimit.CpuSustained, PowerLimit.CpuBoost, PowerLimit.CpuCelsius, PowerLimit.GpuWatts, PowerLimit.GpuCelsius })
        {
            uint id = (uint)limit;
            var own = data.FirstOrDefault(d => d.Id == id);
            var lenovo = data.Where(d => (d.Id & 0xFFFF00FF) == (id & 0xFFFF00FF) && (d.Id >> 8 & 0xFF) is >= 1 and <= 3).ToList();
            if (own.Id == 0 || lenovo.Count == 0) return null;
            int max = Math.Min(own.Max, lenovo.Max(d => d.Default));
            int[] allowed = [.. steps.Where(s => s.Id == id && s.Value >= own.Min && s.Value <= max).Select(s => s.Value).Distinct().Order()];
            var range = new LimitRange(own.Min, max, own.Default, allowed.Length > 0 ? allowed : null);
            if (own.Min <= 0 || own.Min >= max || !range.Allows(own.Default)) return null;
            ranges[limit] = range;
        }
        return ranges;
    }

    public int? GetLimit(PowerLimit limit) => Feature((uint)limit);

    public void SetLimit(PowerLimit limit, int value)
    {
        if (GetLimitRanges()?.TryGetValue(limit, out var range) != true || !range!.Allows(value)) throw new ArgumentOutOfRangeException(nameof(value));
        Send(_other, "SetFeatureValue", ("IDs", (uint)limit), ("value", (uint)value));
    }

    uint? Zone(string method) => Get(_gameZone, method, "Data");

    public bool? GetWindowsKeyLock() => Zone("IsSupportDisableWinKey") > 0 && Zone("GetWinKeyStatus") is { } locked ? locked != 0 : null;
    public void SetWindowsKeyLock(bool locked) => Send("SetWinKeyStatus", "Data", locked ? 1u : 0);

    public GpuMode? GetGpuMode()
    {
        if (!(Zone("IsSupportGSync") > 0 && Zone("IsSupportIGPUMode") > 0)) return null;
        return (Zone("GetGSyncStatus"), Zone("GetIGPUModeStatus")) switch
        {
            (1, _) => GpuMode.Dedicated,
            (0, 0) => GpuMode.Hybrid,
            (0, 1) => GpuMode.Integrated,
            (0, 2) => GpuMode.Auto,
            _ => null,
        };
    }

    public void SetGpuMode(GpuMode mode)
    {
        uint dedicated = mode == GpuMode.Dedicated ? 1u : 0;
        if (Zone("GetGSyncStatus") != dedicated) Send("SetGSyncStatus", "Data", dedicated);
        // The dedicated mode ignores this second setting, so it keeps its value.
        if (mode != GpuMode.Dedicated && Zone("GetIGPUModeStatus") != (uint)mode) Send("SetIGPUModeStatus", "mode", (uint)mode);
    }

    /// <summary>Tells the firmware whether Windows still sees the NVIDIA GPU, which lets it finish connecting or disconnecting it.</summary>
    public void NotifyGpu(bool present) => Send("NotifyDGPUStatus", "status", present ? 1u : 0);

    public int? GpuCelsius => (int?)Zone("GetGPUTemp");

    public int? CpuCelsius => Feature(CpuTemp);
    public int? CpuFanRpm => Feature(CpuFan);
    public int? GpuFanRpm => Feature(GpuFan);

    int? Feature(uint id) => (int?)Get(_other, "GetFeatureValue", "value", id);

    uint? Get(ManagementObject? target, string method, string result, uint? id = null)
    {
        if (target is null) return null;
        try
        {
            lock (_lock)
            {
                using var input = id is null ? null : target.GetMethodParameters(method);
                if (input is not null) input["IDs"] = id;
                using var output = target.InvokeMethod(method, input, null);
                return Convert.ToUInt32(output[result]);
            }
        }
        catch (ManagementException) { return null; }
    }

    public void Dispose()
    {
        _watcher?.Stop();
        _watcher?.Dispose();
        _gameZone?.Dispose();
        _other?.Dispose();
    }
}

/// <summary>Lenovo's fixed battery charge limit ("conservation mode"), through the ACPI power driver.</summary>
public static class ChargeLimit
{
    const uint ChargeModeCode = 0x831020F8;
    const uint Query = 0xFF, LimitOn = 3, LimitOff = 5, RapidOff = 8;

    public static bool IsOn(uint state) => (state & 1 << 5) != 0;
    public static bool IsRapid(uint state) => (state & 1 << 2) != 0;

    public static bool? Get()
    {
        try { return IsOn(Send(Query)); }
        catch (Win32Exception) { return null; }
    }

    public static void Set(bool on)
    {
        // Rapid charge and the limit exclude each other, so rapid charge goes off first.
        if (on && IsRapid(Send(Query))) Send(RapidOff);
        Send(on ? LimitOn : LimitOff);
    }

    static uint Send(uint command)
    {
        using var device = Native.OpenDevice(@"\\.\EnergyDrv");
        return Native.TryIo(device, ChargeModeCode, command, out uint state) ? state : throw new Win32Exception();
    }
}
