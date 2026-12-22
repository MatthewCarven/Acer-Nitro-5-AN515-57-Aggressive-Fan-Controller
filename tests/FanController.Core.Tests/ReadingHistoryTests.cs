using FanController.Control;
using FanController.Display;

namespace FanController.Tests;

public class ReadingHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 12, 0, 0, TimeSpan.FromHours(11));

    private static Reading At(double seconds, float cpuC = 60) =>
        new(Start.AddSeconds(seconds), cpuC, 50, 3000, 2800, false);

    private static List<double> SecondsIn(ReadingHistory history, double fromSeconds = double.MinValue)
    {
        var into = new List<Reading>();
        history.CopySince(fromSeconds == double.MinValue ? DateTimeOffset.MinValue : Start.AddSeconds(fromSeconds), into);
        return into.Select(r => (r.Time - Start).TotalSeconds).ToList();
    }

    [Fact]
    public void Keeps_the_newest_readings_oldest_first_once_full()
    {
        var history = new ReadingHistory(capacity: 3);
        for (int i = 0; i < 5; i++)
            history.Add(At(i));
        Assert.Equal(3, history.Count);
        Assert.Equal([2.0, 3, 4], SecondsIn(history));
    }

    [Fact]
    public void Copies_only_what_is_recent_enough()
    {
        var history = new ReadingHistory();
        for (int i = 0; i < 10; i++)
            history.Add(At(i * 0.5));
        Assert.Equal([3.5, 4, 4.5], SecondsIn(history, fromSeconds: 3.5));
    }

    [Fact]
    public void Copying_replaces_what_the_list_held()
    {
        var history = new ReadingHistory();
        history.Add(At(1));
        var into = new List<Reading> { At(-100), At(-99) };
        history.CopySince(DateTimeOffset.MinValue, into);
        Assert.Equal([At(1)], into);
    }

    [Fact]
    public void A_clock_set_back_starts_the_history_again()
    {
        var history = new ReadingHistory();
        history.Add(At(10));
        history.Add(At(11));
        history.Add(At(5));
        Assert.Equal([5.0], SecondsIn(history));
    }

    [Fact]
    public void Wraps_around_the_ring_more_than_once()
    {
        var history = new ReadingHistory(capacity: 4);
        for (int i = 0; i < 11; i++)
            history.Add(At(i));
        Assert.Equal([7.0, 8, 9, 10], SecondsIn(history));
    }

    [Fact]
    public void A_reading_takes_the_smoothed_temperatures_and_the_rpms()
    {
        var tick = new TickResult(Start, 71, new Dictionary<Sensor, double> { [Sensor.Cpu] = 68.4, [Sensor.Gpu] = 55.2 },
            40, 60, 3900, 5200, null, TurboCapped: true);
        Reading r = Reading.From(tick);
        Assert.Equal(new Reading(Start, 68.4f, 55.2f, 3900, 5200, true), r);
    }

    [Fact]
    public void A_tick_without_readings_becomes_a_gap()
    {
        var warmingUp = new TickResult(Start, 80, new Dictionary<Sensor, double>(), null, null, null, null, null, WarmingUp: true);
        Reading r = Reading.From(warmingUp);
        Assert.True(float.IsNaN(r.CpuC) && float.IsNaN(r.GpuC) && float.IsNaN(r.CpuRpm) && float.IsNaN(r.GpuRpm));
    }

    [Fact]
    public void A_missing_gpu_sensor_leaves_only_the_gpu_temperature_out()
    {
        var tick = new TickResult(Start, 60, new Dictionary<Sensor, double> { [Sensor.Cpu] = 60 }, null, null, 3000, 2900, null);
        Reading r = Reading.From(tick);
        Assert.Equal(60f, r.CpuC);
        Assert.True(float.IsNaN(r.GpuC));
        Assert.Equal(2900f, r.GpuRpm);
    }
}
