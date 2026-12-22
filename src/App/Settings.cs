using System.Text.Json;
using System.Text.Json.Serialization;
using LenovoHelper.Hardware;

namespace LenovoHelper;

enum HotAction { TogglePanel, Quiet, Balanced, Performance, ToggleRefreshRate, BatterySaver, ToggleChargeLimit, Custom }

/// <summary>What to switch to when the power source changes. Null and 0 mean leave it alone.</summary>
sealed record Profile(PowerMode? Mode, int Rate)
{
    [JsonIgnore] public bool IsValid => (Mode is null || Mode != PowerMode.Custom && Enum.IsDefined(Mode.Value)) && Rate is >= 0 and <= 1000;
}

sealed class Settings
{
    public static readonly string DefaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LenovoHelper", "settings.json");

    const Keys CtrlAlt = Keys.Control | Keys.Alt;
    static readonly Dictionary<HotAction, Keys> DefaultKeys = new()
    {
        [HotAction.TogglePanel] = CtrlAlt | Keys.L,
        [HotAction.Quiet] = CtrlAlt | Keys.D1,
        [HotAction.Balanced] = CtrlAlt | Keys.D2,
        [HotAction.Performance] = CtrlAlt | Keys.D3,
        [HotAction.ToggleRefreshRate] = CtrlAlt | Keys.R,
        [HotAction.BatterySaver] = CtrlAlt | Keys.B,
        [HotAction.ToggleChargeLimit] = CtrlAlt | Keys.C,
        [HotAction.Custom] = CtrlAlt | Keys.D4,
    };

    sealed record Stored(bool ChargeToFullOnce, Dictionary<string, int>? Hotkeys, bool AutoSwitch = false, Profile? OnMains = null, Profile? OnBattery = null, bool History = false, bool HeatAlerts = false, bool AutoUpdate = true, string? SkippedVersion = null, List<GameProfile>? Games = null, bool AllGames = false, Profile? AllGamesProfile = null, Dictionary<string, int>? CustomLimits = null, int[]? FanCurve = null, bool Taskbar = false, bool TaskbarReadings = true, bool TaskbarCentred = false);

    readonly string _path;

    /// <summary>The limit is paused and must come back once the battery is full, even after a restart.</summary>
    public bool ChargeToFullOnce { get; set; }
    /// <summary>Keys.None means the action has no keybind.</summary>
    public Dictionary<HotAction, Keys> Hotkeys { get; } = new(DefaultKeys);

    public bool AutoSwitch { get; set; }
    public Profile OnMains { get; set; } = new(PowerMode.Balanced, 165);
    public Profile OnBattery { get; set; } = new(PowerMode.Quiet, 60);
    public bool History { get; set; }
    public bool HeatAlerts { get; set; }
    public bool AutoUpdate { get; set; } = true;
    /// <summary>A version that failed to install, so it isn't tried again and again.</summary>
    public string? SkippedVersion { get; set; }
    public List<GameProfile> Games { get; } = [];
    /// <summary>Covers installed games that have no settings of their own in <see cref="Games"/>.</summary>
    public bool AllGames { get; set; }
    public Profile AllGamesProfile { get; set; } = new(PowerMode.Performance, 0);

    /// <summary>Limits that were tried and kept, or null if there are none. Checked against the laptop each time they are used.</summary>
    public Dictionary<PowerLimit, int>? CustomLimits { get; set; }
    /// <summary>The kept fan curve, or null for Lenovo's own.</summary>
    public int[]? FanCurve { get; set; }
    /// <summary>Use this app's own taskbar in place of the Windows one.</summary>
    public bool Taskbar { get; set; }
    /// <summary>Show temperatures and battery on it.</summary>
    public bool TaskbarReadings { get; set; } = true;
    public bool TaskbarCentred { get; set; }

    public Settings(string path)
    {
        _path = path;
        Stored? stored;
        try { stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return; }
        if (stored is null) return;
        ChargeToFullOnce = stored.ChargeToFullOnce;
        (AutoSwitch, History, HeatAlerts, AutoUpdate, SkippedVersion) = (stored.AutoSwitch, stored.History, stored.HeatAlerts, stored.AutoUpdate, stored.SkippedVersion);
        if (stored.OnMains is { IsValid: true } mains) OnMains = mains;
        Games.AddRange((stored.Games ?? []).Where(g => g is { Exe: not null, Name.Length: > 0, Profile.IsValid: true }).DistinctBy(g => (g.Game, g.Exe.ToLowerInvariant())));
        AllGames = stored.AllGames;
        if (stored.AllGamesProfile is { IsValid: true } all) AllGamesProfile = all;
        if (stored.CustomLimits is { } limits)
            CustomLimits = Enum.GetValues<PowerLimit>().Where(l => limits.ContainsKey(l.ToString())).ToDictionary(l => l, l => limits[l.ToString()]);
        FanCurve = stored.FanCurve;
        Taskbar = stored.Taskbar;
        TaskbarReadings = stored.TaskbarReadings;
        TaskbarCentred = stored.TaskbarCentred;
        if (stored.OnBattery is { IsValid: true } battery) OnBattery = battery;
        foreach (var action in Enum.GetValues<HotAction>())
            if (stored.Hotkeys?.TryGetValue(action.ToString(), out int keys) == true && (keys == 0 || Hotkey.IsUsable((Keys)keys)))
                Hotkeys[action] = (Keys)keys;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var json = JsonSerializer.Serialize(new Stored(ChargeToFullOnce, Hotkeys.ToDictionary(h => h.Key.ToString(), h => (int)h.Value), AutoSwitch, OnMains, OnBattery, History, HeatAlerts, AutoUpdate, SkippedVersion, Games, AllGames, AllGamesProfile, CustomLimits?.ToDictionary(l => l.Key.ToString(), l => l.Value), FanCurve, Taskbar, TaskbarReadings, TaskbarCentred));
        File.WriteAllText(_path + ".tmp", json);
        File.Move(_path + ".tmp", _path, true);
    }
}

static class Hotkey
{
    public static bool IsUsable(Keys keys)
    {
        var key = keys & Keys.KeyCode;
        if (key is Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin || !Enum.IsDefined(key)) return false;
        return (keys & (Keys.Control | Keys.Alt)) != 0 || key is >= Keys.F1 and <= Keys.F24;
    }

    public static string Text(Keys keys)
    {
        if (keys == Keys.None) return "Not set";
        var key = keys & Keys.KeyCode;
        var name = key is >= Keys.D0 and <= Keys.D9 ? ((char)key).ToString() : key.ToString();
        return (keys.HasFlag(Keys.Control) ? "Ctrl+" : "") + (keys.HasFlag(Keys.Alt) ? "Alt+" : "") + (keys.HasFlag(Keys.Shift) ? "Shift+" : "") + name;
    }

    public static string Name(HotAction action) => action switch
    {
        HotAction.TogglePanel => "Open or close the panel",
        HotAction.ToggleRefreshRate => "Switch refresh rate",
        HotAction.BatterySaver => "Battery saver",
        HotAction.ToggleChargeLimit => "Charge limit on or off",
        HotAction.Custom => "Custom (set up in Advanced)",
        _ => action.ToString(),
    };
}
