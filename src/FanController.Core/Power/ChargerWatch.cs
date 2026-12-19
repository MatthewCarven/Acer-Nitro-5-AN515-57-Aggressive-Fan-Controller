namespace FanController.Power;

/// <summary>
/// Spots a charger that keeps cutting in and out: a loose plug or port at around 10 A gets hot.
/// In Windows' own record of this laptop (28 August to 19 December 2026), plugging in bounces 3
/// or 4 times at most, and the two bad spells reached 6 and 10 changes in a minute.
/// Not thread-safe: feed it from one thread.
/// </summary>
public sealed class ChargerWatch
{
    public const int ChangesToWarn = 6;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>After a warning, the next one waits this long.</summary>
    public static readonly TimeSpan QuietAfterWarning = TimeSpan.FromMinutes(10);

    private readonly Queue<DateTimeOffset> _changes = new();
    private bool? _onMains;
    private DateTimeOffset? _lastWarning;

    /// <summary>
    /// Takes the power source as it is now. Returns the number of changes in the last minute when
    /// it's time to warn, otherwise null. Windows often reports the same source twice, and only a
    /// real change counts. The first call only says where things start.
    /// </summary>
    public int? Observe(bool onMains, DateTimeOffset now)
    {
        bool changed = _onMains is bool before && before != onMains;
        _onMains = onMains;
        if (!changed)
            return null;
        _changes.Enqueue(now);
        while (now - _changes.Peek() > Window)
            _changes.Dequeue();
        if (_changes.Count < ChangesToWarn || now - _lastWarning < QuietAfterWarning)
            return null;
        _lastWarning = now;
        return _changes.Count;
    }
}
