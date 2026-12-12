using FanController.Control;

namespace FanController.Tests;

public class TurboGuardTests
{
    // 95 °C for 3 ticks to cap; below 85 for 4 ticks to release.
    private static TurboGuard Guard() => new(triggerC: 95, triggerTicks: 3, releaseC: 85, releaseTicks: 4);

    private static List<bool> Feed(TurboGuard guard, params double[] temps) => temps.Select(guard.Update).ToList();

    [Fact]
    public void Caps_only_after_enough_ticks_in_a_row_at_the_trigger()
    {
        TurboGuard guard = Guard();
        Assert.Equal([false, false, true], Feed(guard, 95, 96, 95));
        Assert.True(guard.Capped);
    }

    [Fact]
    public void A_dip_below_the_trigger_starts_the_count_again()
    {
        TurboGuard guard = Guard();
        Feed(guard, 96, 96, 94.9, 96, 96);
        Assert.False(guard.Capped);
        Feed(guard, 96);
        Assert.True(guard.Capped);
    }

    [Fact]
    public void The_cpus_own_92_degree_ceiling_never_trips_it()
    {
        TurboGuard guard = Guard();
        Feed(guard, Enumerable.Repeat(92.0, 1000).ToArray());
        Assert.False(guard.Capped);
    }

    [Fact]
    public void Releases_only_after_enough_ticks_in_a_row_below_the_release()
    {
        TurboGuard guard = Guard();
        Feed(guard, 95, 95, 95);
        Assert.Equal([false, false, false, true], Feed(guard, 84, 80, 70, 84.9));
        Assert.False(guard.Capped);
    }

    [Fact]
    public void Between_release_and_trigger_the_cap_holds()
    {
        TurboGuard guard = Guard();
        Feed(guard, 95, 95, 95);
        Feed(guard, 90, 88, 85, 86, 90, 85, 85, 85, 85); // 85 is not below 85
        Assert.True(guard.Capped);
        Feed(guard, 84, 84, 92, 84, 84, 84); // interrupted, then only 3 in a row
        Assert.True(guard.Capped);
    }

    [Fact]
    public void Release_must_be_below_trigger() =>
        Assert.Throws<ArgumentException>(() => new TurboGuard(95, 3, 95, 4));
}
