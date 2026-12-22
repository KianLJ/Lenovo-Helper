using LenovoHelper.Hardware;

namespace LenovoHelper;

sealed record Outcome(bool Ok, string Text);
sealed record AdvancedState(GpuMode? Gpu, KeyboardLight? Light, Color? KeyColor, bool? KeyLock, int[] Rates);
sealed record State(PowerMode? Mode, bool? ChargeLimit, int[] Rates, int? Rate, Color? KeyColor);

/// <summary>Every hardware change goes through here: one at a time, off the UI thread, and read back before it counts.</summary>
sealed class Controller(ILaptop laptop, Settings settings)
{
    readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Raised after any attempt to change something. May be on a background thread.</summary>
    public event Action? Changed;

    public bool ChargingToFull => settings.ChargeToFullOnce;

    /// <summary>The firmware changed mode by itself, for example with Fn+Q.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    public Task<State> ReadState() => Task.Run(() => new State(laptop.GetMode(), laptop.GetChargeLimit(), laptop.GetRefreshRates(), laptop.GetRefreshRate(), laptop.GetKeyboardColor()));

    public Task<AdvancedState> ReadAdvanced() => Task.Run(() => new AdvancedState(laptop.GetGpuMode(), laptop.GetKeyboardLight(), laptop.GetKeyboardColor(), laptop.GetWindowsKeyLock(), laptop.GetRefreshRates()));

    public Task<Outcome> SetMode(PowerMode mode) => Run(() => ApplyMode(mode));
    public Task<Outcome> TryCustom(IReadOnlyDictionary<PowerLimit, int> limits, int[]? curve) => Run(() => ApplyCustom(limits, curve));
    public Task<(IReadOnlyDictionary<PowerLimit, LimitRange>? Limits, FanPoints? Fans)> ReadCustomOptions() => Task.Run(() => (laptop.GetLimitRanges(), laptop.GetFanPoints()));
    /// <summary>Custom mode only becomes a choice once some limits have been tried and kept.</summary>
    public bool HasCustom => settings.CustomLimits is not null;
    public (PowerMode, string)[] Modes => [.. Enum.GetValues<PowerMode>().Where(m => m != PowerMode.Custom || HasCustom).Select(m => (m, m.ToString()))];
    public Task<Outcome> SetRefreshRate(int hz) => Run(() => ApplyRate(hz));

    public Task<Outcome> ToggleRefreshRate() => Run(() =>
    {
        var rates = laptop.GetRefreshRates();
        return rates.Length < 2 ? new Outcome(false, "Only one refresh rate available") : ApplyRate(laptop.GetRefreshRate() == rates[0] ? rates[^1] : rates[0]);
    });

    public Task<Outcome> SetChargeLimit(bool on) => Run(() => ApplyLimit(on));
    public Task<Outcome> ToggleChargeLimit() => Run(() =>
        laptop.GetChargeLimit() is { } on ? ApplyLimit(!on) : new Outcome(false, "Charge limit unavailable"));

    public Task<Outcome> BatterySaver() => Run(() =>
    {
        var mode = ApplyMode(PowerMode.Quiet);
        var rates = laptop.GetRefreshRates();
        var rate = rates.Length < 2 ? new Outcome(true, "") : ApplyRate(rates[0]);
        return !mode.Ok ? mode : !rate.Ok ? rate : new Outcome(true, rates.Length < 2 ? "Battery saver: Quiet" : $"Battery saver: Quiet, {rates[0]} Hz");
    });

    public Task<Outcome> SetKeyboardLight(KeyboardLight light) => Run(() =>
        Apply(() => laptop.SetKeyboardLight(light), () => laptop.GetKeyboardLight() == light, $"Keyboard light {light.ToString().ToLowerInvariant()}"));

    public Task<Outcome> SetKeyboardColor(Color color) => Run(() =>
        Apply(() => laptop.SetKeyboardColor(color), () => laptop.GetKeyboardColor()?.ToArgb() == color.ToArgb(), "Keyboard colour changed"));

    public Task<Outcome> SetWindowsKeyLock(bool locked) => Run(() => ApplyKeyLock(locked));

    public static bool NeedsRestart(GpuMode? from, GpuMode to) => from != to && (from == GpuMode.Dedicated || to == GpuMode.Dedicated);

    public Task<Outcome> SetGpuMode(GpuMode mode) => Run(() =>
    {
        bool restart = NeedsRestart(laptop.GetGpuMode(), mode);
        var result = Apply(() => laptop.SetGpuMode(mode), () => laptop.GetGpuMode() == mode, $"GPU mode: {mode}");
        return result.Ok && restart ? result with { Text = $"{result.Text}. Restart Windows to finish" } : result;
    });

    public Task<Outcome> ApplyProfile(Profile profile, string source) => Run(() =>
    {
        Outcome[] results =
        [
            profile.Mode is { } mode ? ApplyMode(mode) : new(true, ""),
            // The built-in screen can be off, for example with the lid closed.
            profile.Rate > 0 && laptop.GetRefreshRates().Contains(profile.Rate) ? ApplyRate(profile.Rate) : new(true, ""),
        ];
        return results.FirstOrDefault(r => !r.Ok) ?? new Outcome(true, $"{source}: {string.Join(", ", results.Select(r => r.Text).Where(t => t.Length > 0))}");
    });

    public Task<Outcome> RestoreDefaults() => Run(() =>
    {
        var rates = laptop.GetRefreshRates();
        Outcome[] results =
        [
            ApplyMode(PowerMode.Balanced),
            rates.Length < 2 ? new(true, "") : ApplyRate(rates[^1]),
            laptop.GetChargeLimit() is null ? new(true, "") : ApplyLimit(false),
            laptop.GetWindowsKeyLock() is null ? new(true, "") : ApplyKeyLock(false),
        ];
        return results.FirstOrDefault(r => !r.Ok) ?? new Outcome(true, "Defaults restored");
    });

    public Task<Outcome> ChargeToFullOnce() => Run(() =>
    {
        if (laptop.GetChargeLimit() != true) return new Outcome(false, "The charge limit is already off");
        if (laptop.ReadBattery() is { } battery && IsFull(battery)) return new Outcome(false, "The battery is already full");
        // Saved before the limit goes off, so a crash in between still brings it back.
        settings.ChargeToFullOnce = true;
        settings.Save();
        var result = Limit(false);
        if (result.Ok) return new Outcome(true, "Charging to 100% once");
        settings.ChargeToFullOnce = false;
        settings.Save();
        return result;
    });

    /// <summary>Puts the limit back once a one-off full charge is done. Returns null while there is nothing to do.</summary>
    /// <param name="settled">Charging has had time to start, so a battery that isn't charging won't.</param>
    public async Task<Outcome?> FinishFullCharge(bool settled = false)
    {
        if (!settings.ChargeToFullOnce) return null;
        var result = await Run(() =>
        {
            if (!settings.ChargeToFullOnce || laptop.ReadBattery() is not { } battery || !IsFull(battery, settled)) return new Outcome(true, "");
            var limit = Limit(true);
            if (!limit.Ok) return limit;
            settings.ChargeToFullOnce = false;
            settings.Save();
            return new Outcome(true, battery.Percent >= 99 ? "Battery full. Charge limit is back on" : $"The laptop stopped charging at {battery.Percent:0}%. Charge limit is back on");
        });
        return result.Text.Length == 0 ? null : result;
    }

    // Batteries often stop at 99%, and a laptop may not top up at all from 95% or above.
    public static bool IsFull(BatteryInfo battery, bool settled = false) =>
        battery.OnMains && (battery.Percent >= 99.95 || !battery.Charging && battery.Percent >= (settled ? 95 : 99));

    public static (string Name, string Unit) Describe(PowerLimit limit) => limit switch
    {
        PowerLimit.CpuSustained => ("CPU sustained power", "W"),
        PowerLimit.CpuBoost => ("CPU short boost", "W"),
        PowerLimit.CpuCelsius => ("CPU temperature limit", "°C"),
        PowerLimit.GpuWatts => ("GPU power", "W"),
        _ => ("GPU temperature limit", "°C"),
    };

    /// <param name="curve">Null uses Lenovo's own.</param>
    Outcome ApplyCustom(IReadOnlyDictionary<PowerLimit, int>? limits, int[]? curve)
    {
        if (limits is null) return new Outcome(false, "Set up Custom mode in Advanced first");
        if (laptop.GetLimitRanges() is not { } ranges) return new Outcome(false, "This laptop didn't report adjustable limits");
        if (ranges.Any(r => !limits.TryGetValue(r.Key, out int value) || !r.Value.Allows(value)) || limits[PowerLimit.CpuBoost] < limits[PowerLimit.CpuSustained])
            return new Outcome(false, "These limits aren't allowed on this laptop. Set them again in Advanced");
        var fans = laptop.GetFanPoints();
        if (curve is not null && fans?.Allows(curve) != true) return new Outcome(false, "This fan curve isn't allowed on this laptop. Set it again in Advanced");
        if (laptop.ReadBattery()?.OnMains != true) return new Outcome(false, "Custom mode only works while plugged in");

        Outcome result;
        try
        {
            result = Apply(() => laptop.SetMode(PowerMode.Custom), () => laptop.GetMode() == PowerMode.Custom, "Custom");
            foreach (var limit in ranges.Keys)
            {
                if (!result.Ok) break;
                var (name, unit) = Describe(limit);
                if (!Apply(() => laptop.SetLimit(limit, limits[limit]), () => laptop.GetLimit(limit) == limits[limit], name).Ok)
                    result = new Outcome(false, $"{name} stayed at {laptop.GetLimit(limit)?.ToString() ?? "an unknown"} {unit} instead of {limits[limit]} {unit}");
            }
            // Always sent, so a curve from another program or an earlier trial can't linger.
            if (result.Ok && fans is not null) laptop.SetFanCurve(curve ?? FanPoints.Default);
        }
        catch (Exception e) { result = new Outcome(false, $"Custom mode didn't work: {e.Message}"); }
        if (result.Ok) return result;
        // Never stay in a half-applied Custom mode.
        return new Outcome(false, $"{result.Text}. {(ApplyMode(PowerMode.Balanced).Ok ? "Back to Balanced" : "Press Fn+Q to change mode")}");
    }

    Outcome ApplyMode(PowerMode mode) => mode == PowerMode.Custom ? ApplyCustom(settings.CustomLimits, settings.FanCurve) : Apply(() => laptop.SetMode(mode), () => laptop.GetMode() == mode, mode.ToString());
    Outcome ApplyRate(int hz) => Apply(() => laptop.SetRefreshRate(hz), () => laptop.GetRefreshRate() == hz, $"{hz} Hz");

    Outcome ApplyKeyLock(bool locked) => Apply(() => laptop.SetWindowsKeyLock(locked), () => laptop.GetWindowsKeyLock() == locked, locked ? "Windows key locked" : "Windows key unlocked");

    Outcome ApplyLimit(bool on)
    {
        var result = Limit(on);
        if (result.Ok && settings.ChargeToFullOnce)
        {
            settings.ChargeToFullOnce = false;
            settings.Save();
        }
        return result;
    }

    Outcome Limit(bool on) => Apply(() => laptop.SetChargeLimit(on), () => laptop.GetChargeLimit() == on, on ? "Charge limit on" : "Charge limit off");

    static Outcome Apply(Action change, Func<bool> applied, string name)
    {
        change();
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (applied()) return new Outcome(true, name);
            Thread.Sleep(150);
        }
        return new Outcome(false, $"{name} didn't apply. Another app or the charger may be blocking it");
    }

    async Task<Outcome> Run(Func<Outcome> work)
    {
        await _gate.WaitAsync();
        try { return await Task.Run(work); }
        catch (Exception e) { return new Outcome(false, $"That didn't work: {e.Message}"); }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }
}
