using FanController.Hardware;
using FanController.Power;

namespace FanController.Control;

/// <param name="CpuTemperatureRaw">The CPU sensor's reading this tick, before smoothing.</param>
/// <param name="Temperatures">Smoothed temperatures; a sensor that couldn't be read is missing.</param>
/// <param name="CpuPercent">The CPU fan's commanded percent, or null for auto.</param>
/// <param name="GpuPercent">The GPU fan's commanded percent, or null for auto.</param>
/// <param name="Error">Why this tick fell back to auto, if it did.</param>
/// <param name="WarmingUp">The CPU filter is still filling, so the fans were left as they are.</param>
/// <param name="TurboCapped">The 95 °C guard has turbo off, and both fans at 100%.</param>
public sealed record TickResult(
    DateTimeOffset Time,
    int? CpuTemperatureRaw,
    IReadOnlyDictionary<Sensor, double> Temperatures,
    int? CpuPercent,
    int? GpuPercent,
    int? CpuFanRpm,
    int? GpuFanRpm,
    string? Error,
    bool WarmingUp = false,
    bool TurboCapped = false);

/// <summary>
/// One tick: read the sensors, smooth them, decide each fan, and make the firmware match.
/// Writes only what differs from what the firmware reports, and notices when something else
/// (NitroSense's service, say) has changed the fans behind its back. Any failure hands both
/// fans back to the firmware's auto curve.
/// <para>
/// Reading the fan modes stops every CPU core for about 5.8 ms (and setting them, twice that),
/// long enough to upset live USB audio. So they're read only when there's a reason
/// to, never every tick. Temperatures, RPMs and speeds don't do this, read or written
/// (WORKLOG, 2026-12-19).
/// </para>
/// </summary>
public sealed class FanControlLoop
{
    // A reading outside these is a failed sensor, not a temperature.
    private const int MinPlausibleC = 1;
    private const int MaxPlausibleC = 110;

    /// <summary>Five minutes at the default interval.</summary>
    public const int DefaultModeCheckTicks = 600;

    /// <summary>The least either fan runs at in <see cref="ControlMode.CurvesWithMinimum"/> (Matthew, 2026-12-24).</summary>
    public const int MinimumPercent = 65;

    private static readonly IReadOnlyDictionary<Sensor, double> NoTemperatures = new Dictionary<Sensor, double>();

    private readonly IFanHardware _hardware;
    private readonly IGpuTemperature? _gpu;
    private readonly FanPolicy _cpuFan;
    private readonly FanPolicy _gpuFan;
    private readonly Dictionary<Sensor, TemperatureFilter> _filters;
    private readonly Action<string> _log;
    private readonly Dictionary<Fan, int> _lastSetSpeed = [];
    private readonly Lock _sync = new();
    // What the firmware's modes should be: last read or set. Null when that isn't known.
    private (FanMode Cpu, FanMode Gpu)? _modes;
    private readonly int _modeCheckTicks;
    private int _ticksSinceModeCheck;
    private volatile bool _recheckModes;
    private readonly int _startupIgnoreTicks;
    private readonly TurboGuard? _turboGuard;
    private readonly ITurboControl? _turbo;
    private int _ignoredTicks;
    private bool _inFailSafe;
    private bool _released;
    private volatile ControlMode _mode = ControlMode.Curves;

    /// <summary>
    /// Who decides the speeds, from the next tick on; safe to set from another thread. The
    /// 95 °C guard overrides every mode.
    /// </summary>
    public ControlMode Mode
    {
        get => _mode;
        set => _mode = value;
    }

    /// <summary>
    /// Read the fan modes back on the next tick: call it when the firmware may have reset them
    /// (waking up, a change of power source). Safe to call from another thread.
    /// </summary>
    public void RecheckModes() => _recheckModes = true;

    /// <param name="startupIgnoreTicks">
    /// Ticks at the start whose readings are checked but not used: fanctl's own start heats the
    /// CPU sensor (85 °C raw for about 2 s, against 69 just before).
    /// </param>
    /// <param name="turboGuard">With <paramref name="turbo"/>: the 95 °C safety net. Both, or neither.</param>
    /// <param name="modeCheckTicks">
    /// Read the fan modes back at least this often, in case something else changed them. Each
    /// read stops the whole machine for about 5.8 ms, so keep it rare.
    /// </param>
    public FanControlLoop(
        IFanHardware hardware,
        IGpuTemperature? gpu,
        FanPolicy cpuFan,
        FanPolicy gpuFan,
        double smoothing,
        int medianWindow = 1,
        int startupIgnoreTicks = 0,
        Action<string>? log = null,
        TurboGuard? turboGuard = null,
        ITurboControl? turbo = null,
        int modeCheckTicks = DefaultModeCheckTicks)
    {
        if (cpuFan.Fan != Fan.Cpu || gpuFan.Fan != Fan.Gpu)
            throw new ArgumentException("the policies are for the wrong fans.");
        if ((turboGuard is null) != (turbo is null))
            throw new ArgumentException("the turbo guard needs both a guard and a turbo control, or neither.");
        ArgumentOutOfRangeException.ThrowIfNegative(startupIgnoreTicks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(modeCheckTicks);
        _modeCheckTicks = modeCheckTicks;
        _turboGuard = turboGuard;
        _turbo = turbo;
        _hardware = hardware;
        _gpu = gpu;
        _cpuFan = cpuFan;
        _gpuFan = gpuFan;
        _filters = Enum.GetValues<Sensor>().ToDictionary(s => s, _ => new TemperatureFilter(smoothing, medianWindow));
        _startupIgnoreTicks = startupIgnoreTicks;
        _log = log ?? (_ => { });
    }

    public TickResult Tick()
    {
        lock (_sync)
        {
            var now = DateTimeOffset.Now;
            if (_released)
                return new TickResult(now, null, NoTemperatures, null, null, null, null, "stopped");

            int cpuRaw;
            Dictionary<Sensor, double>? temperatures;
            try
            {
                if (_ignoredTicks < _startupIgnoreTicks)
                {
                    // Still read and check the sensor, so a broken one fails safe from the start.
                    cpuRaw = _hardware.ReadCpuTemperature();
                    if (!Plausible(cpuRaw))
                        throw new FanHardwareException($"implausible CPU temperature, {cpuRaw} °C");
                    _ignoredTicks++;
                    return new TickResult(now, cpuRaw, NoTemperatures, null, null, null, null, null, WarmingUp: true);
                }
                temperatures = ReadTemperatures(out cpuRaw);
            }
            catch (Exception ex)
            {
                string error = $"sensor read failed: {ex.Message}";
                FailSafe(error);
                return new TickResult(now, null, NoTemperatures, null, null, null, null, error);
            }
            if (temperatures is null)
                return new TickResult(now, cpuRaw, NoTemperatures, null, null, null, null, null, WarmingUp: true);

            // The policies run in every mode, so their hysteresis is current when the curves take over again.
            int? cpuPercent = _cpuFan.Update(temperatures);
            int? gpuPercent = _gpuFan.Update(temperatures);
            switch (_mode)
            {
                case ControlMode.CurvesWithMinimum:
                    // A fan its curve would leave on auto (null) runs at the minimum too.
                    cpuPercent = Math.Max(cpuPercent ?? 0, MinimumPercent);
                    gpuPercent = Math.Max(gpuPercent ?? 0, MinimumPercent);
                    break;
                case ControlMode.Max:
                    cpuPercent = 100;
                    gpuPercent = 100;
                    break;
                case ControlMode.FirmwareAuto:
                    cpuPercent = null;
                    gpuPercent = null;
                    break;
            }
            bool capped = UpdateTurbo(temperatures[Sensor.Cpu]);
            if (capped)
            {
                // Everything the fans have, for as long as the cap is on.
                cpuPercent = 100;
                gpuPercent = 100;
            }
            try
            {
                Apply(cpuPercent, gpuPercent, capped);
                _inFailSafe = false;
                return new TickResult(now, cpuRaw, temperatures, cpuPercent, gpuPercent,
                    _hardware.ReadFanRpm(Fan.Cpu), _hardware.ReadFanRpm(Fan.Gpu), null, TurboCapped: capped);
            }
            catch (Exception ex)
            {
                string error = $"couldn't set the fans: {ex.Message}";
                FailSafe(error);
                return new TickResult(now, cpuRaw, temperatures, null, null, null, null, error);
            }
        }
    }

    /// <summary>
    /// Hand both fans back to the firmware for good: later ticks do nothing. Call it on every
    /// way out. It's safe to call from another thread, and more than once.
    /// </summary>
    public void Release()
    {
        lock (_sync)
        {
            if (_released)
                return;
            _released = true;
            try
            {
                _hardware.SetModes(FanMode.Auto, FanMode.Auto);
                _log("fans handed back to the firmware's auto");
            }
            catch (Exception ex)
            {
                _log($"couldn't hand the fans back to auto: {ex.Message}");
            }
            // Turbo comes back on every way out; leaving it off would be a silent loss of speed.
            // (If even this fails, the state file lets the next start put it back.)
            try
            {
                _turbo?.Restore();
            }
            catch (Exception ex)
            {
                _log($"couldn't switch turbo back on: {ex.Message}");
            }
        }
    }

    /// <summary>Runs the 95 °C guard on the smoothed CPU temperature. True while turbo is capped.</summary>
    private bool UpdateTurbo(double cpuC)
    {
        if (_turboGuard is null || _turbo is null)
            return false;
        bool changed = _turboGuard.Update(cpuC);
        try
        {
            if (_turboGuard.Capped)
            {
                if (changed)
                    _log($"CPU at {cpuC:F1} °C: switching turbo off and running both fans flat out");
                // Every tick, not only on the change: it also catches a power plan switched since.
                _turbo.Cap();
            }
            else if (changed)
            {
                _log($"CPU down to {cpuC:F1} °C: turbo back on");
                _turbo.Restore();
            }
        }
        catch (Exception ex)
        {
            // The fans still go to 100% while the guard says so, even if the power plan refused.
            _log($"turbo cap: {ex.Message}");
        }
        return _turboGuard.Capped;
    }

    /// <summary>Smoothed temperatures, or null while the CPU filter is still filling.</summary>
    private Dictionary<Sensor, double>? ReadTemperatures(out int cpuRaw)
    {
        cpuRaw = _hardware.ReadCpuTemperature();
        if (!Plausible(cpuRaw))
            throw new FanHardwareException($"implausible CPU temperature, {cpuRaw} °C");
        double? cpu = _filters[Sensor.Cpu].Update(cpuRaw);
        // The other sensors are fed every tick too, so their windows fill alongside the CPU's.
        var temperatures = new Dictionary<Sensor, double>();
        AddOptional(temperatures, Sensor.System, _hardware.ReadSystemTemperature());
        AddOptional(temperatures, Sensor.Gpu, _gpu?.Read());
        if (cpu is not double cpuC)
            return null;
        temperatures[Sensor.Cpu] = cpuC;
        return temperatures;
    }

    private void AddOptional(Dictionary<Sensor, double> temperatures, Sensor sensor, int? reading)
    {
        if (reading is int t && Plausible(t))
        {
            if (_filters[sensor].Update(t) is double value)
                temperatures[sensor] = value;
        }
        else
        {
            _filters[sensor].Reset();
        }
    }

    private static bool Plausible(int celsius) => celsius is >= MinPlausibleC and <= MaxPlausibleC;

    private void Apply(int? cpuPercent, int? gpuPercent, bool capped)
    {
        // Speeds before modes: the firmware keeps a fan's percent while it's on auto, so a fan
        // switching to custom starts at our speed rather than whatever was stored before.
        SetSpeedIfNeeded(Fan.Cpu, cpuPercent);
        SetSpeedIfNeeded(Fan.Gpu, gpuPercent);

        (FanMode Cpu, FanMode Gpu) wanted = (ModeFor(cpuPercent), ModeFor(gpuPercent));
        // While the guard has turbo capped, the fans matter more than a skip in the audio.
        _ticksSinceModeCheck++;
        if (_modes is null || _recheckModes || capped || _ticksSinceModeCheck >= _modeCheckTicks)
        {
            _recheckModes = false; // before the read, so a request made during it still counts
            (FanMode Cpu, FanMode Gpu) actual = _hardware.GetModes();
            _ticksSinceModeCheck = 0;
            if (_modes is not null && actual != _modes && actual != wanted)
                _log($"fan modes changed behind our back (CPU {actual.Cpu}, GPU {actual.Gpu}); setting them again");
            _modes = actual;
        }
        if (_modes != wanted)
            SetModes(wanted.Cpu, wanted.Gpu);
    }

    private void SetModes(FanMode cpu, FanMode gpu)
    {
        _modes = null; // unknown, if the write fails
        _hardware.SetModes(cpu, gpu);
        _modes = (cpu, gpu);
    }

    private void SetSpeedIfNeeded(Fan fan, int? percent)
    {
        if (percent is not int wanted)
            return;
        int actual = _hardware.GetSpeedPercent(fan);
        if (actual == wanted)
            return;
        if (_lastSetSpeed.TryGetValue(fan, out int last) && last == wanted)
        {
            _log($"{fan} fan speed changed behind our back ({actual}%); setting {wanted}% again");
            _recheckModes = true; // whatever did that may have changed the modes too
        }
        _hardware.SetSpeedPercent(fan, wanted);
        _lastSetSpeed[fan] = wanted;
    }

    private static FanMode ModeFor(int? percent) => percent is null ? FanMode.Auto : FanMode.Custom;

    private void FailSafe(string reason)
    {
        _cpuFan.Reset();
        _gpuFan.Reset();
        foreach (TemperatureFilter filter in _filters.Values)
            filter.Reset();
        if (_inFailSafe)
            return;
        _log($"fail-safe: {reason}; handing both fans back to the firmware's auto");
        try
        {
            SetModes(FanMode.Auto, FanMode.Auto);
            _inFailSafe = true;
        }
        catch (Exception ex)
        {
            // Not marked as done, so the next failing tick tries again.
            _log($"fail-safe couldn't set auto: {ex.Message}");
        }
    }
}
