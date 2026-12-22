using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace LenovoHelper.Hardware;

/// <summary>Reads the battery driver directly, which costs far less than WMI.</summary>
static unsafe class Battery
{
    const uint QueryTag = 0x294040, QueryInformation = 0x294044, QueryStatus = 0x29404C;
    const uint Unknown = 0xFFFFFFFF;

    struct Question { public uint Tag; public int Level; public int AtRate; }
    struct Information
    {
        public uint Capabilities; public byte Technology; public fixed byte Reserved[3]; public fixed byte Chemistry[4];
        public uint Designed, Full, Alert1, Alert2, CriticalBias, Cycles;
    }
    struct Wait { public uint Tag, Timeout, PowerState, Low, High; }
    struct Status { public uint PowerState, Capacity, Voltage; public int Rate; }

    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out int length, in Guid type, string? device, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(in Guid type, string? device, char[] buffer, int length, uint flags);

    static string? _path;

    static string? FindPath()
    {
        var type = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        if (CM_Get_Device_Interface_List_SizeW(out int length, type, null, 0) != 0 || length < 2) return null;
        var buffer = new char[length];
        if (CM_Get_Device_Interface_ListW(type, null, buffer, length, 0) != 0) return null;
        var path = new string(buffer, 0, Array.IndexOf(buffer, '\0'));
        return path.Length == 0 ? null : path;
    }

    public static BatteryInfo? Read()
    {
        if ((_path ??= FindPath()) is not { } path) return null;
        try
        {
            using var device = Native.OpenDevice(path);
            if (!Native.TryIo(device, QueryTag, 0u, out uint tag) || tag == 0) return null;
            if (!Native.TryIo(device, QueryInformation, new Question { Tag = tag }, out Information info)) return null;
            if (!Native.TryIo(device, QueryStatus, new Wait { Tag = tag }, out Status status)) return null;
            bool hasTemperature = Native.TryIo(device, QueryInformation, new Question { Tag = tag, Level = 2 }, out uint tenthsKelvin);

            bool mains = (status.PowerState & 1) != 0, charging = (status.PowerState & 4) != 0;
            double? remaining = Wh(status.Capacity), full = Wh(info.Full);
            double? watts = status.Rate == int.MinValue ? null : status.Rate / 1000.0;
            double percent = remaining is { } r && full is > 0 ? Math.Min(100, r / full.Value * 100) : 0;
            TimeSpan? left = !mains && watts < -0.1 && remaining is { } have ? TimeSpan.FromHours(have / -watts.Value) : null;

            return new BatteryInfo(percent, mains, charging, remaining, full, Wh(info.Designed),
                info.Cycles == 0 ? null : (int)info.Cycles,
                status.Voltage == Unknown ? null : status.Voltage / 1000.0, watts,
                hasTemperature && tenthsKelvin > 0 ? tenthsKelvin / 10.0 - 273.15 : null, left,
                Encoding.ASCII.GetString(info.Chemistry, 4).TrimEnd('\0', ' '));
        }
        catch (Win32Exception) { _path = null; return null; }
    }

    static double? Wh(uint milliwattHours) => milliwattHours is 0 or Unknown ? null : milliwattHours / 1000.0;

    public static IReadOnlyList<CapacityPoint> History()
    {
        var file = Path.GetTempFileName();
        try
        {
            using var run = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
            {
                ArgumentList = { "/batteryreport", "/xml", "/output", file }, CreateNoWindow = true, RedirectStandardOutput = true,
            })!;
            run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            return run.ExitCode == 0 ? ParseHistory(XDocument.Load(file)) : [];
        }
        finally { File.Delete(file); }
    }

    public static IReadOnlyList<CapacityPoint> ParseHistory(XDocument report) =>
        [.. report.Descendants().Where(e => e.Name.LocalName == "HistoryEntry")
            .Select(e => ((string?)e.Attribute("LocalStartDate") ?? (string?)e.Attribute("StartDate"), (string?)e.Attribute("FullChargeCapacity")))
            .Where(e => e.Item1 is { Length: >= 10 } && double.TryParse(e.Item2, CultureInfo.InvariantCulture, out var c) && c > 0)
            .Select(e => new CapacityPoint(e.Item1![..10], double.Parse(e.Item2!, CultureInfo.InvariantCulture) / 1000))];
}
