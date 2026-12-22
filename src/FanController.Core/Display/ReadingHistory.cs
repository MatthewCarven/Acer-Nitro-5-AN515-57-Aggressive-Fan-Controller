using FanController.Control;

namespace FanController.Display;

/// <summary>One tick's readings, as the graph keeps them. NaN where there was no reading.</summary>
public readonly record struct Reading(
    DateTimeOffset Time, float CpuC, float GpuC, float CpuRpm, float GpuRpm, bool TurboCapped)
{
    /// <summary>
    /// The smoothed temperatures (what the fans follow) and the RPMs. A tick that was warming up
    /// or failed has neither, so it shows as a gap.
    /// </summary>
    public static Reading From(TickResult r) => new(
        r.Time,
        Temperature(r, Sensor.Cpu),
        Temperature(r, Sensor.Gpu),
        r.CpuFanRpm ?? float.NaN,
        r.GpuFanRpm ?? float.NaN,
        r.TurboCapped);

    private static float Temperature(TickResult r, Sensor sensor) =>
        r.Temperatures.TryGetValue(sensor, out double c) ? (float)c : float.NaN;
}

/// <summary>
/// The last few thousand readings, for the graph. A fixed ring, so recording a tick allocates
/// nothing and the memory never grows. Safe to add from the loop thread while the UI reads.
/// </summary>
public sealed class ReadingHistory
{
    /// <summary>An hour at the fastest interval fan.config allows (250 ms); two at the default.</summary>
    public const int DefaultCapacity = 14_400;

    private readonly Reading[] _ring;
    private readonly Lock _sync = new();
    private int _next; // where the next reading goes
    private int _count;

    public ReadingHistory(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _ring = new Reading[capacity];
    }

    public int Count
    {
        get
        {
            lock (_sync)
                return _count;
        }
    }

    public void Add(Reading reading)
    {
        lock (_sync)
        {
            // The clock went back (set by hand, say): what's kept would be out of order, so start again.
            if (_count > 0 && reading.Time < _ring[(_next - 1 + _ring.Length) % _ring.Length].Time)
                _count = 0;
            _ring[_next] = reading;
            _next = (_next + 1) % _ring.Length;
            _count = Math.Min(_count + 1, _ring.Length);
        }
    }

    /// <summary>
    /// Fills <paramref name="into"/> with the readings at or after <paramref name="from"/>, oldest
    /// first. Reusing one list keeps the graph's redraw from allocating.
    /// </summary>
    public void CopySince(DateTimeOffset from, List<Reading> into)
    {
        into.Clear();
        lock (_sync)
        {
            int oldest = (_next - _count + _ring.Length) % _ring.Length;
            for (int i = 0; i < _count; i++)
            {
                Reading r = _ring[(oldest + i) % _ring.Length];
                if (r.Time >= from)
                    into.Add(r);
            }
        }
    }
}
