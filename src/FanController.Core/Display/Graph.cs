namespace FanController.Display;

/// <summary>A point on the graph: X from 0 (the left edge) to 1 (now), and the value there.</summary>
public readonly record struct GraphPoint(float X, float Value);

/// <summary>
/// The graph's arithmetic, kept out of the window so it can be tested: lines boiled down to one
/// point per pixel column (so drawing an hour costs no more than five minutes), gaps where the
/// readings stop, and the axes.
/// </summary>
public static class Graph
{
    /// <summary>The spans the window offers, shortest first.</summary>
    public static readonly TimeSpan[] Spans = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60)];

    /// <summary>The fan axis tops out here, a little above the fastest either fan has gone (6,666 rpm).</summary>
    public const float RpmAxisTop = 7000;

    /// <summary>
    /// The line for one value: the mean of each column's readings, as runs of points. A wait of
    /// more than <paramref name="maxGap"/> between readings (asleep, failing, not yet started)
    /// ends a run, so the line shows the gap rather than bridging it. Readings must be oldest first.
    /// </summary>
    public static List<List<GraphPoint>> Line(
        ReadOnlySpan<Reading> readings, Func<Reading, float> value,
        DateTimeOffset from, DateTimeOffset to, int columns, TimeSpan maxGap)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        var runs = new List<List<GraphPoint>>();
        double span = (to - from).Ticks;
        if (span <= 0)
            return runs;

        List<GraphPoint>? run = null;
        DateTimeOffset previous = default;
        int column = -1;
        double sum = 0;
        int count = 0;
        foreach (Reading r in readings)
        {
            if (r.Time < from || r.Time > to)
                continue;
            float v = value(r);
            if (!float.IsFinite(v))
                continue;
            int c = Math.Min(columns - 1, (int)((r.Time - from).Ticks / span * columns));
            bool gap = run is null || r.Time - previous > maxGap;
            if (c != column || gap)
            {
                Flush();
                if (gap)
                    runs.Add(run = []);
                column = c;
            }
            sum += v;
            count++;
            previous = r.Time;
        }
        Flush();
        return runs;

        void Flush()
        {
            if (count > 0)
                run!.Add(new GraphPoint((column + 0.5f) / columns, (float)(sum / count)));
            sum = 0;
            count = 0;
        }
    }

    /// <summary>
    /// The stretches when <paramref name="when"/> held, as X ranges (0 to 1). Readings no more
    /// than <paramref name="maxGap"/> apart belong to the same stretch. Readings must be oldest first.
    /// </summary>
    public static List<(float From, float To)> Stretches(
        ReadOnlySpan<Reading> readings, Func<Reading, bool> when,
        DateTimeOffset from, DateTimeOffset to, TimeSpan maxGap)
    {
        var stretches = new List<(float, float)>();
        double span = (to - from).Ticks;
        if (span <= 0)
            return stretches;
        DateTimeOffset? start = null;
        DateTimeOffset end = default;
        foreach (Reading r in readings)
        {
            if (r.Time < from || r.Time > to)
                continue;
            if (!when(r))
            {
                Close();
                continue;
            }
            if (start is not null && r.Time - end > maxGap)
                Close();
            start ??= r.Time;
            end = r.Time;
        }
        Close();
        return stretches;

        void Close()
        {
            if (start is DateTimeOffset s)
                stretches.Add(((float)((s - from).Ticks / span), (float)((end - from).Ticks / span)));
            start = null;
        }
    }

    /// <summary>
    /// The temperature axis: 30 to 100 °C, stretched in steps of 10 if a reading falls outside.
    /// Fixed otherwise, so the lines don't jump about as the readings move.
    /// </summary>
    public static (float Low, float High) TemperatureAxis(float lowest, float highest)
    {
        float low = float.IsFinite(lowest) ? Math.Min(30, MathF.Floor(lowest / 10) * 10) : 30;
        float high = float.IsFinite(highest) ? Math.Max(100, MathF.Ceiling(highest / 10) * 10) : 100;
        return (low, high);
    }

    /// <summary>The fan axis: 0 to 7,000 rpm, or higher in thousands if a fan ever goes faster.</summary>
    public static float RpmAxis(float highest) =>
        float.IsFinite(highest) ? Math.Max(RpmAxisTop, MathF.Ceiling(highest / 1000) * 1000) : RpmAxisTop;

    /// <summary>The time between labels: the shortest of 1, 2, 5, 10, 15 or 30 minutes giving at most six.</summary>
    public static TimeSpan TimeStep(TimeSpan span)
    {
        foreach (int minutes in (ReadOnlySpan<int>)[1, 2, 5, 10, 15, 30])
            if (span.TotalMinutes / minutes <= 6)
                return TimeSpan.FromMinutes(minutes);
        return TimeSpan.FromHours(1);
    }

    /// <summary>A time label: "now", or how long before it.</summary>
    public static string TimeLabel(TimeSpan before) =>
        before <= TimeSpan.Zero ? "now" : $"−{before.TotalMinutes:0} min";

    /// <summary>The words for a span's button.</summary>
    public static string SpanLabel(TimeSpan span) =>
        span.TotalMinutes >= 60 ? $"{span.TotalHours:0} hour" : $"{span.TotalMinutes:0} min";

    /// <summary>The headline for one side, such as "CPU 63 °C · fan 3,450 rpm".</summary>
    public static string Headline(string name, float celsius, float rpm) =>
        $"{name} {(float.IsFinite(celsius) ? $"{celsius:0} °C" : "-- °C")} · fan {(float.IsFinite(rpm) ? $"{rpm:#,0} rpm" : "-- rpm")}";
}
