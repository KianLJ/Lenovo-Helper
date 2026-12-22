using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LenovoHelper.Hardware;

/// <summary>NVIDIA readings. Checks the power state through Windows first, because opening NVML wakes the GPU.</summary>
sealed class Gpu : IDisposable
{
    const string Nvml = "nvml.dll";
    struct Rates { public uint Gpu, Memory; }
    struct Memory { public ulong Total, Free, Used; }
    struct AppInfo { public uint Pid; public ulong Used; public uint GpuInstance, ComputeInstance; }
    struct PropertyKey { public Guid Id; public uint Pid; }

    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlShutdown();
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetTemperature(nint device, int sensor, out uint value);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetPowerUsage(nint device, out uint milliwatts);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetUtilizationRates(nint device, out Rates rates);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetClockInfo(nint device, int type, out uint mhz);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetMemoryInfo(nint device, out Memory memory);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetGraphicsRunningProcesses_v3(nint device, ref uint count, [Out] AppInfo[] apps);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetComputeRunningProcesses_v3(nint device, ref uint count, [Out] AppInfo[] apps);

    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int length, string filter, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, char[] buffer, int length, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32")] static extern int CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, byte[] buffer, ref int size, uint flags);

    static readonly PropertyKey PowerData = new() { Id = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 32 };
    static readonly PropertyKey Description = new() { Id = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 2 };

    nint _device;
    string _name = "NVIDIA GPU";

    public GpuState State()
    {
        const string displayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
        const uint byClassAndPresent = 0x300;
        if (CM_Get_Device_ID_List_SizeW(out int length, displayClass, byClassAndPresent) != 0) return GpuState.Missing;
        var buffer = new char[length];
        if (CM_Get_Device_ID_ListW(displayClass, buffer, length, byClassAndPresent) != 0) return GpuState.Missing;
        var id = new string(buffer).Split('\0').FirstOrDefault(i => i.StartsWith(@"PCI\VEN_10DE", StringComparison.OrdinalIgnoreCase));
        if (id is null || CM_Locate_DevNodeW(out uint node, id, 0) != 0) return GpuState.Missing;

        var text = new byte[256];
        int size = text.Length;
        if (CM_Get_DevNode_PropertyW(node, Description, out _, text, ref size, 0) == 0)
            _name = System.Text.Encoding.Unicode.GetString(text, 0, size).TrimEnd('\0');

        // CM_POWER_DATA: the current power state is the second DWORD, and 1 means D0 (fully on).
        var power = new byte[64];
        size = power.Length;
        if (CM_Get_DevNode_PropertyW(node, PowerData, out _, power, ref size, 0) != 0) return GpuState.Missing;
        return BitConverter.ToInt32(power, 4) == 1 ? GpuState.Awake : GpuState.Asleep;
    }

    bool Open()
    {
        if (_device != 0) return true;
        try
        {
            if (nvmlInit_v2() != 0) return false;
            if (nvmlDeviceGetHandleByIndex_v2(0, out _device) == 0) return true;
            _device = 0;
            nvmlShutdown();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return false;
    }

    public GpuInfo Read(int? fan)
    {
        var state = State();
        if (state != GpuState.Awake || !Open()) { Dispose(); return new GpuInfo(state, _name, FanRpm: fan); }
        const double gb = 1024.0 * 1024 * 1024;
        bool memory = nvmlDeviceGetMemoryInfo(_device, out var m) == 0;
        return new GpuInfo(state, _name,
            nvmlDeviceGetTemperature(_device, 0, out uint t) == 0 ? (int)t : null,
            nvmlDeviceGetUtilizationRates(_device, out var r) == 0 ? (int)r.Gpu : null,
            nvmlDeviceGetClockInfo(_device, 0, out uint c) == 0 ? (int)c : null,
            nvmlDeviceGetPowerUsage(_device, out uint w) == 0 ? w / 1000.0 : null,
            memory ? m.Used / gb : null, memory ? m.Total / gb : null, fan);
    }

    public IReadOnlyList<string> Apps()
    {
        if (State() != GpuState.Awake || !Open()) return [];
        var pids = new HashSet<uint>();
        var apps = new AppInfo[128];
        uint count = 128;
        if (nvmlDeviceGetGraphicsRunningProcesses_v3(_device, ref count, apps) == 0) pids.UnionWith(apps.Take((int)count).Select(a => a.Pid));
        count = 128;
        if (nvmlDeviceGetComputeRunningProcesses_v3(_device, ref count, apps) == 0) pids.UnionWith(apps.Take((int)count).Select(a => a.Pid));
        return [.. pids.Select(NameOf).OfType<string>().Distinct().Order()];
    }

    static string? NameOf(uint pid)
    {
        try { using var process = Process.GetProcessById((int)pid); return process.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    public void Dispose()
    {
        if (_device == 0) return;
        _device = 0;
        nvmlShutdown();
    }
}
