using System.Runtime.InteropServices;
using LenovoHelper.Hardware;
using Microsoft.Win32.SafeHandles;

namespace LenovoHelper;

/// <summary>
/// Settings to use while a game runs. Game is the title of an installed game, which covers every program in its folder.
/// Without one, Exe is the program's file name, such as "game.exe".
/// </summary>
sealed record GameProfile(string Exe, PowerMode? Mode, int Rate, string? Game = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public Profile Profile => new(Mode, Rate);
    [System.Text.Json.Serialization.JsonIgnore] public string Name => Game ?? Path.GetFileNameWithoutExtension(Exe);

    public bool IsSameGame(GameProfile other) => Game == other.Game && Exe.Equals(other.Exe, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Applies a game's settings and puts the earlier ones back afterwards. Use from the UI thread only.</summary>
sealed class GameSession(Controller controller, Settings settings, Func<bool> onMains, int restoreDelayMs = 3000)
{
    State? _before;
    GameProfile? _game;
    bool _startedOnMains;

    public bool Active { get; private set; }

    public async Task<Outcome?> Start(GameProfile game)
    {
        if (Active) return null;
        Active = true;
        _game = game;
        // Still set if a launcher just restarted the game, in which case the older settings are the ones to restore.
        if (_before is null)
        {
            _startedOnMains = onMains();
            _before = await controller.ReadState();
        }
        return await controller.ApplyProfile(game.Profile, game.Name);
    }

    /// <summary>Returns null when there was nothing to put back.</summary>
    public async Task<Outcome?> End()
    {
        if (!Active) return null;
        Active = false;
        await Task.Delay(restoreDelayMs);
        if (Active || _before is not { } before || _game is not { } game) return null;

        bool mains = onMains();
        var now = await controller.ReadState();
        if (Active) return null;
        _before = null;
        if (settings.AutoSwitch && mains != _startedOnMains)
            return await controller.ApplyProfile(mains ? settings.OnMains : settings.OnBattery, mains ? "Plugged in" : "On battery");

        // Anything changed by hand during the game stays as it is.
        var back = new Profile(
            game.Mode is not null && now.Mode == game.Mode && before.Mode != now.Mode ? before.Mode : null,
            game.Rate > 0 && now.Rate == game.Rate && before.Rate != now.Rate ? before.Rate ?? 0 : 0);
        return back == new Profile(null, 0) ? null : await controller.ApplyProfile(back, $"{game.Name} closed");
    }
}

/// <summary>
/// Notices when a listed game comes to the front and when it closes. Windows reports both, so nothing is polled,
/// and with nothing to watch for it isn't even asked to. Only the program's path is read; the game isn't touched.
/// </summary>
sealed class GameWatcher : IDisposable
{
    delegate void WinEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32")] static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("kernel32")] static extern nint OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint process, uint flags, char[] name, ref int size);

    sealed class ProcessWait : WaitHandle
    {
        public ProcessWait(nint process) => SafeWaitHandle = new SafeWaitHandle(process, true);
    }

    readonly Settings _settings;
    readonly SynchronizationContext _ui;
    readonly Func<List<InstalledGame>> _find;
    readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    readonly WinEvent _callback;
    List<InstalledGame> _installed = [];
    nint _hook;
    ProcessWait? _game;
    RegisteredWaitHandle? _wait;

    public event Action<GameProfile>? Started;
    public event Action? Ended;

    public GameWatcher(Settings settings, SynchronizationContext ui, Func<List<InstalledGame>>? find = null)
    {
        (_settings, _ui, _find) = (settings, ui, find ?? InstalledGames.Find);
        // Kept in a field, because Windows holds on to it for as long as the hook lives.
        _callback = (_, _, window, _, _, _, _) => Look(window);
    }

    /// <summary>Call after changing which games to watch for.</summary>
    public void Update()
    {
        bool needed = _settings.AllGames || _settings.Games.Count > 0;
        if (needed && _hook == 0)
        {
            const uint foreground = 3, outOfContext = 0;
            _hook = SetWinEventHook(foreground, foreground, 0, _callback, 0, 0, outOfContext);
        }
        else if (!needed && _hook != 0)
        {
            UnhookWinEvent(_hook);
            _hook = 0;
        }
        if (needed) Look(GetForegroundWindow());
    }

    void Look(nint window)
    {
        if (_game is not null || window == 0) return;
        GetWindowThreadProcessId(window, out uint id);
        const uint synchronize = 0x100000, queryLimited = 0x1000;
        nint process = OpenProcess(synchronize | queryLimited, false, id);
        if (process == 0) return;
        var handle = new ProcessWait(process);
        var name = new char[1024];
        int size = name.Length;
        var program = QueryFullProcessImageNameW(process, 0, name, ref size) ? new string(name, 0, size) : "";
        const uint stillRunning = 258;
        if (Match(program) is not { } game || WaitForSingleObject(process, 0) != stillRunning)
        {
            handle.Dispose();
            // A program not seen before may belong to a game installed since the last look.
            if (program != "" && (_settings.AllGames || _settings.Games.Any(g => g.Game is not null)) && _seen.Add(program)) FindInstalled();
            return;
        }
        _game = handle;
        _wait = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => _ui.Post(_ => OnClosed(handle), null), null, Timeout.Infinite, true);
        Started?.Invoke(game);
    }

    GameProfile? Match(string program)
    {
        var exe = Path.GetFileName(program);
        if (_settings.Games.FirstOrDefault(g => g.Game is null && g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) is { } listed) return listed;
        if (_installed.FirstOrDefault(g => g.Contains(program)) is not { } installed) return null;
        return _settings.Games.FirstOrDefault(g => g.Game == installed.Title)
            ?? (_settings.AllGames ? new GameProfile(exe, _settings.AllGamesProfile.Mode, _settings.AllGamesProfile.Rate, installed.Title) : null);
    }

    void FindInstalled() => Task.Run(() =>
    {
        var found = _find();
        _ui.Post(_ =>
        {
            _installed = found;
            if (_hook != 0) Look(GetForegroundWindow());
        }, null);
    });

    void OnClosed(ProcessWait handle)
    {
        if (_game != handle) return;
        Release();
        Ended?.Invoke();
        // Another listed game may already be in front.
        if (_hook != 0) Look(GetForegroundWindow());
    }

    void Release()
    {
        _wait?.Unregister(null);
        _game?.Dispose();
        (_wait, _game) = (null, null);
    }

    public void Dispose()
    {
        if (_hook != 0) UnhookWinEvent(_hook);
        _hook = 0;
        Release();
    }
}
