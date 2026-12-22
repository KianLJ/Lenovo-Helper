using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LenovoHelper.Hardware;

/// <summary>Per-thread load and average clock, from kernel counters rather than WMI.</summary>
sealed unsafe class Cpu : IDisposable
{
    struct Times { public long Idle, Kernel, User, Dpc, Interrupt; public uint Interrupts; }
    [StructLayout(LayoutKind.Explicit, Size = 16)] struct CounterValue { [FieldOffset(8)] public double Value; }

    [DllImport("ntdll")] static extern int NtQuerySystemInformation(int type, void* buffer, int length, out int returned);
    [DllImport("kernel32")] static extern bool GetSystemCpuSetInformation(byte* buffer, int length, out int returned, nint process, uint flags);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string? source, nint user, out nint query);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [DllImport("pdh")] static extern int PdhCollectQueryData(nint query);
    [DllImport("pdh")] static extern int PdhGetFormattedCounterValue(nint counter, uint format, nint type, out CounterValue value);
    [DllImport("pdh")] static extern int PdhCloseQuery(nint query);

    readonly string _name;
    readonly int _baseMhz, _cores;
    readonly bool[] _efficient;
    Times[]? _last;
    nint _query, _counter;

    public Cpu()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        _name = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "CPU";
        _baseMhz = key?.GetValue("~MHz") as int? ?? 0;
        (_efficient, _cores) = Topology();
    }

    static (bool[], int) Topology()
    {
        GetSystemCpuSetInformation(null, 0, out int length, 0, 0);
        var buffer = new byte[length];
        fixed (byte* p = buffer)
            if (length == 0 || !GetSystemCpuSetInformation(p, length, out length, 0, 0)) return (new bool[Environment.ProcessorCount], 0);
        var classes = new List<byte>();
        var cores = new HashSet<byte>();
        // SYSTEM_CPU_SET_INFORMATION: size at 0, core index at 15, efficiency class at 18 (higher is faster).
        for (int at = 0; at < length; at += BitConverter.ToInt32(buffer, at))
        {
            classes.Add(buffer[at + 18]);
            cores.Add(buffer[at + 15]);
        }
        return ([.. classes.Select(c => c < classes.Max())], cores.Count);
    }

    public CpuInfo Read(int? celsius, int? fan)
    {
        var now = new Times[Environment.ProcessorCount];
        fixed (Times* p = now) NtQuerySystemInformation(8, p, now.Length * sizeof(Times), out _);
        var load = _last is null ? [] : new float[now.Length];
        if (_last is not null)
            for (int i = 0; i < now.Length; i++)
            {
                long total = now[i].Kernel + now[i].User - _last[i].Kernel - _last[i].User;
                long idle = now[i].Idle - _last[i].Idle;
                load[i] = total <= 0 ? 0 : Math.Clamp(100f * (total - idle) / total, 0, 100);
            }
        _last = now;
        return new CpuInfo(_name, _cores, load, _efficient, Mhz(), celsius, fan);
    }

    double? Mhz()
    {
        if (_query == 0)
        {
            if (PdhOpenQueryW(null, 0, out _query) != 0) { _query = 0; return null; }
            PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Performance", 0, out _counter);
        }
        if (PdhCollectQueryData(_query) != 0 || PdhGetFormattedCounterValue(_counter, 0x200, 0, out var value) != 0) return null;
        return value.Value * _baseMhz / 100;
    }

    public void Dispose()
    {
        _last = null;
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }
}
