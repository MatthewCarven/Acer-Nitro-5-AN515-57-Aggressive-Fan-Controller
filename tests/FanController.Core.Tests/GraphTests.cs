using FanController.Display;

namespace FanController.Tests;

public class GraphTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 12, 0, 0, TimeSpan.FromHours(11));
    private static readonly TimeSpan FiveSeconds = TimeSpan.FromSeconds(5);

    private static DateTimeOffset T(double seconds) => Start.AddSeconds(seconds);

    private static Reading At(double seconds, float cpuC, bool capped = false) =>
        new(T(seconds), cpuC, float.NaN, float.NaN, float.NaN, capped);

    /// <summary>Readings every half second (the default interval) from <paramref name="from"/> up to, not including, <paramref name="to"/>.</summary>
    private static IEnumerable<Reading> Ticks(double from, double to, Func<double, float> cpuC, Func<double, bool>? capped = null)
    {
        for (double s = from; s < to; s += 0.5)
            yield return At(s, cpuC(s), capped?.Invoke(s) ?? false);
    }

    private static List<List<GraphPoint>> CpuLine(IEnumerable<Reading> readings, double fromSeconds, double toSeconds, int columns) =>
        Graph.Line(readings.ToArray(), r => r.CpuC, T(fromSeconds), T(toSeconds), columns, FiveSeconds);

    [Fact]
    public void Each_column_gets_one_point_the_mean_of_its_readings()
    {
        // 30 s in 10 columns: six readings of 0.5 s each per column; the CPU climbs 1 °C a second.
        List<List<GraphPoint>> runs = CpuLine(Ticks(0, 30, s => (float)(50 + s)), 0, 30, 10);
        List<GraphPoint> run = Assert.Single(runs);
        Assert.Equal(10, run.Count);
        Assert.Equal(new GraphPoint(0.05f, 51.25f), run[0]); // 50, 50.5 ... 52.5
        Assert.Equal(new GraphPoint(0.95f, 78.25f), run[9]);
    }

    [Fact]
    public void An_hour_boils_down_to_the_width_in_points()
    {
        List<List<GraphPoint>> runs = CpuLine(Ticks(0, 3600, _ => 60), 0, 3600, 700);
        Assert.Equal(700, Assert.Single(runs).Count);
    }

    [Fact]
    public void Fewer_readings_than_columns_gives_a_point_per_reading_and_no_breaks()
    {
        // Five minutes over 800 columns (0.375 s each): some columns have nothing in them.
        List<List<GraphPoint>> runs = CpuLine(Ticks(0, 300, _ => 60), 0, 300, 800);
        Assert.Equal(600, Assert.Single(runs).Count);
    }

    [Fact]
    public void A_wait_longer_than_the_gap_breaks_the_line()
    {
        // Asleep from 10 s to 40 s.
        Reading[] readings = [.. Ticks(0, 10, _ => 60), .. Ticks(40, 60, _ => 70)];
        List<List<GraphPoint>> runs = CpuLine(readings, 0, 60, 60);
        Assert.Equal(2, runs.Count);
        Assert.All(runs[0], p => Assert.Equal(60, p.Value));
        Assert.All(runs[1], p => Assert.Equal(70, p.Value));
        Assert.True(runs[0][^1].X < 10 / 60f && runs[1][0].X > 40 / 60f);
    }

    [Fact]
    public void A_short_wait_does_not_break_the_line()
    {
        Reading[] readings = [.. Ticks(0, 10, _ => 60), .. Ticks(14, 20, _ => 60)]; // 4.5 s between
        Assert.Single(CpuLine(readings, 0, 20, 20));
    }

    [Fact]
    public void A_gap_that_falls_inside_one_column_still_breaks_the_line()
    {
        // An hour over 60 columns: a column is a minute, and the 20 s without readings sits inside one.
        Reading[] readings = [.. Ticks(0, 90, _ => 60), .. Ticks(110, 180, _ => 60)];
        Assert.Equal(2, CpuLine(readings, 0, 3600, 60).Count);
    }

    [Fact]
    public void Missing_readings_are_left_out_and_a_long_run_of_them_is_a_gap()
    {
        Reading[] readings = [.. Ticks(0, 10, _ => 60), .. Ticks(10, 20, _ => float.NaN), .. Ticks(20, 30, _ => 60)];
        List<List<GraphPoint>> runs = CpuLine(readings, 0, 30, 30);
        Assert.Equal(2, runs.Count);
        Assert.All(runs.SelectMany(r => r), p => Assert.Equal(60, p.Value));
    }

    [Fact]
    public void A_few_missing_readings_are_bridged()
    {
        Reading[] readings = [.. Ticks(0, 10, _ => 60), .. Ticks(10, 12, _ => float.NaN), .. Ticks(12, 20, _ => 60)];
        Assert.Single(CpuLine(readings, 0, 20, 20));
    }

    [Fact]
    public void Readings_outside_the_span_are_ignored_and_the_newest_lands_in_the_last_column()
    {
        Reading[] readings = [At(-5, 99), At(0, 50), At(4, 60), At(9, 99)];
        List<GraphPoint> run = Assert.Single(CpuLine(readings, 0, 4, 10));
        Assert.Equal([new GraphPoint(0.05f, 50), new GraphPoint(0.95f, 60)], run);
    }

    [Fact]
    public void Nothing_to_draw_gives_no_runs()
    {
        Assert.Empty(CpuLine([], 0, 60, 100));
        Assert.Empty(CpuLine(Ticks(0, 10, _ => float.NaN), 0, 60, 100));
    }

    [Fact]
    public void The_heat_guard_stretch_runs_from_its_first_to_its_last_capped_reading()
    {
        Reading[] readings = [.. Ticks(0, 40, s => 90, capped: s => s is >= 10 and <= 20)];
        (float from, float to) = Assert.Single(Graph.Stretches(readings, r => r.TurboCapped, T(0), T(40), FiveSeconds));
        Assert.Equal(0.25f, from);
        Assert.Equal(0.5f, to);
    }

    [Fact]
    public void Two_spells_of_the_heat_guard_are_two_stretches()
    {
        Reading[] readings = [.. Ticks(0, 60, s => 90, capped: s => s is (>= 10 and < 20) or (>= 40 and < 50))];
        var stretches = Graph.Stretches(readings, r => r.TurboCapped, T(0), T(60), FiveSeconds);
        Assert.Equal(2, stretches.Count);
        Assert.Equal(40 / 60f, stretches[1].From);
    }

    [Fact]
    public void A_heat_guard_spell_still_going_ends_at_the_newest_reading()
    {
        Reading[] readings = [.. Ticks(0, 30, s => 96, capped: s => s >= 20)];
        (float from, float to) = Assert.Single(Graph.Stretches(readings, r => r.TurboCapped, T(0), T(30), FiveSeconds));
        Assert.Equal(20 / 30f, from);
        Assert.Equal(29.5f / 30, to);
    }

    [Fact]
    public void A_long_wait_splits_a_heat_guard_stretch()
    {
        // Capped, asleep for a minute, then capped again on waking.
        Reading[] readings = [.. Ticks(0, 10, s => 96, capped: _ => true), .. Ticks(70, 80, s => 96, capped: _ => true)];
        Assert.Equal(2, Graph.Stretches(readings, r => r.TurboCapped, T(0), T(80), FiveSeconds).Count);
    }

    [Theory]
    [InlineData(45, 92, 30, 100)]
    [InlineData(25, 104, 20, 110)]
    [InlineData(30, 100, 30, 100)]
    [InlineData(float.NaN, float.NaN, 30, 100)]
    public void The_temperature_axis_is_30_to_100_unless_a_reading_falls_outside(float lowest, float highest, float low, float high) =>
        Assert.Equal((low, high), Graph.TemperatureAxis(lowest, highest));

    [Theory]
    [InlineData(6666, 7000)]
    [InlineData(1200, 7000)]
    [InlineData(7200, 8000)]
    [InlineData(float.NaN, 7000)]
    public void The_fan_axis_is_0_to_7000_unless_a_fan_goes_faster(float fastest, float top) =>
        Assert.Equal(top, Graph.RpmAxis(fastest));

    [Theory]
    [InlineData(5, 1)]
    [InlineData(15, 5)]
    [InlineData(60, 10)]
    [InlineData(180, 30)]
    [InlineData(600, 60)]
    public void Time_labels_come_at_most_six_to_a_span(int spanMinutes, int stepMinutes) =>
        Assert.Equal(TimeSpan.FromMinutes(stepMinutes), Graph.TimeStep(TimeSpan.FromMinutes(spanMinutes)));

    [Fact]
    public void Labels_read_as_people_say_them()
    {
        Assert.Equal("now", Graph.TimeLabel(TimeSpan.Zero));
        Assert.Equal("−10 min", Graph.TimeLabel(TimeSpan.FromMinutes(10)));
        Assert.Equal(["5 min", "15 min", "1 hour"], Graph.Spans.Select(Graph.SpanLabel));
        Assert.Equal("CPU 63 °C · fan 3,450 rpm", Graph.Headline("CPU", 63.4f, 3450));
        Assert.Equal("GPU -- °C · fan -- rpm", Graph.Headline("GPU", float.NaN, float.NaN));
    }
}
