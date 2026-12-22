using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>
/// Watches the laptop while Custom mode is on, and goes back to Balanced when that is safer. New limits get a trial that
/// ends in Balanced unless they are kept. Outside Custom mode no timer runs. Use from the UI thread only.
/// </summary>
sealed class CustomMode : IDisposable
{
    public const int TrialSeconds = 60, BadReadings = 3;
    const int SecondMs = 1000, GuardMs = 60_000, TrialReadingSeconds = 5, FanNeededCelsius = 85, OverLimit = 2;

    readonly ILaptop _laptop;
    readonly Controller _controller;
    readonly Settings _settings;
    readonly Func<bool> _onMains;
    readonly System.Windows.Forms.Timer _timer = new();
    IReadOnlyDictionary<PowerLimit, int>? _trial;
    int[]? _trialCurve;
    int _bad;
    bool _busy;

    /// <summary>The trial moved on or ended.</summary>
    public event Action? Changed;
    /// <summary>Custom mode was switched off for the given reason.</summary>
    public event Action<string>? Left;

    /// <summary>Null when no trial is running.</summary>
    public int? SecondsLeft { get; private set; }
    /// <summary>The newest temperature and fan speed from a trial.</summary>
    public string Reading { get; private set; } = "";

    public CustomMode(ILaptop laptop, Controller controller, Settings settings, Func<bool> onMains)
    {
        (_laptop, _controller, _settings, _onMains) = (laptop, controller, settings, onMains);
        _timer.Tick += async (_, _) => await Tick();
    }

    public async Task<Outcome> Try(IReadOnlyDictionary<PowerLimit, int> limits, int[]? curve = null)
    {
        if (_busy || _trial is not null) return new Outcome(false, "A trial is already running");
        _busy = true;
        try
        {
            var result = await _controller.TryCustom(limits, curve);
            if (!result.Ok) return result;
            (_trial, _trialCurve, SecondsLeft, Reading) = (limits, curve, TrialSeconds, "");
            Start(SecondMs);
            Changed?.Invoke();
            return result;
        }
        finally { _busy = false; }
    }

    public Outcome Keep()
    {
        if (_trial is null) return new Outcome(false, "The trial is over");
        _settings.CustomLimits = new(_trial);
        _settings.FanCurve = _trialCurve;
        (_trial, SecondsLeft) = (null, null);
        Start(GuardMs);
        Changed?.Invoke();
        try { _settings.Save(); return new Outcome(true, "Saved. Custom is now one of your power modes"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new Outcome(false, $"Works until you quit, but couldn't be saved: {e.Message}"); }
    }

    public Task CancelTrial() => _trial is null ? Task.CompletedTask : Leave("The new settings weren't kept.");

    /// <summary>Call when the power mode may have changed. A trial checks the mode itself.</summary>
    public void OnMode(PowerMode? mode)
    {
        if (_trial is not null) return;
        if (mode != PowerMode.Custom) _timer.Stop();
        else if (!_timer.Enabled) Start(GuardMs);
    }

    /// <summary>Goes back to Balanced if Custom mode is on.</summary>
    public async Task Leave(string reason)
    {
        _timer.Stop();
        (_trial, SecondsLeft) = (null, null);
        if (await Task.Run(_laptop.GetMode) == PowerMode.Custom)
        {
            var result = await _controller.SetMode(PowerMode.Balanced);
            Left?.Invoke(result.Ok ? $"{reason} Back to Balanced." : $"{reason} Switching to Balanced failed, so press Fn+Q to change mode.");
            // Still in Custom, so keep watching and try again.
            if (!result.Ok) Start(GuardMs);
        }
        Changed?.Invoke();
    }

    void Start(int interval)
    {
        _bad = 0;
        _timer.Stop();
        _timer.Interval = interval;
        _timer.Start();
    }

    public async Task Tick()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (SecondsLeft is { } left)
            {
                SecondsLeft = left - 1;
                if (left <= 1) { await Leave("The new settings weren't kept."); return; }
                Changed?.Invoke();
                if (SecondsLeft % TrialReadingSeconds != 0) return;
            }
            if (!_onMains()) { await Leave("Custom mode only runs while plugged in."); return; }

            var (mode, heat, fan) = await Task.Run(() => (_laptop.GetMode(), _laptop.ReadTemperatures(), _laptop.ReadCpuFan()));
            // Someone picked another mode, for example with Fn+Q.
            if (mode is not null and not PowerMode.Custom)
            {
                _timer.Stop();
                (_trial, SecondsLeft) = (null, null);
                Changed?.Invoke();
                return;
            }
            Reading = $"CPU {Format.Celsius(heat.Cpu)}, {Format.Rpm(fan)}.";
            _bad = IsUnsafe(heat.Cpu, heat.Gpu, fan, _trial ?? _settings.CustomLimits) ? _bad + 1 : 0;
            if (_bad >= BadReadings) await Leave("The laptop ran too hot, or its temperature couldn't be read.");
        }
        finally { _busy = false; }
    }

    /// <summary>The firmware should hold each temperature limit by itself, so going past one means that isn't working.</summary>
    public static bool IsUnsafe(int? cpu, int? gpu, int? fan, IReadOnlyDictionary<PowerLimit, int>? limits)
    {
        const int cpuFallback = 95, gpuFallback = 85;
        int cpuLimit = limits?.GetValueOrDefault(PowerLimit.CpuCelsius, cpuFallback) ?? cpuFallback;
        int gpuLimit = limits?.GetValueOrDefault(PowerLimit.GpuCelsius, gpuFallback) ?? gpuFallback;
        return cpu is not > 0 || cpu >= cpuLimit + OverLimit || gpu >= gpuLimit + OverLimit || cpu >= FanNeededCelsius && fan is null or 0;
    }

    public void Dispose() => _timer.Dispose();
}
