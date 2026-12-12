namespace FanController.Control;

/// <summary>
/// Decides when to cap turbo (Matthew, 2026-12-12). It caps once the smoothed CPU temperature
/// has been at or above <c>triggerC</c> for <c>triggerTicks</c> ticks in a row, and lifts the cap
/// once it has been below <c>releaseC</c> for <c>releaseTicks</c> in a row. In between, the
/// state holds.
/// </summary>
public sealed class TurboGuard
{
    private readonly double _triggerC;
    private readonly int _triggerTicks;
    private readonly double _releaseC;
    private readonly int _releaseTicks;
    private int _run;

    public TurboGuard(double triggerC, int triggerTicks, double releaseC, int releaseTicks)
    {
        if (releaseC >= triggerC)
            throw new ArgumentException($"the release temperature ({releaseC}) must be below the trigger ({triggerC}).");
        ArgumentOutOfRangeException.ThrowIfLessThan(triggerTicks, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(releaseTicks, 1);
        _triggerC = triggerC;
        _triggerTicks = triggerTicks;
        _releaseC = releaseC;
        _releaseTicks = releaseTicks;
    }

    public bool Capped { get; private set; }

    /// <summary>Feeds one smoothed CPU temperature. Returns true when <see cref="Capped"/> changed.</summary>
    public bool Update(double cpuC)
    {
        bool towardChange = Capped ? cpuC < _releaseC : cpuC >= _triggerC;
        _run = towardChange ? _run + 1 : 0;
        if (_run < (Capped ? _releaseTicks : _triggerTicks))
            return false;
        Capped = !Capped;
        _run = 0;
        return true;
    }
}
