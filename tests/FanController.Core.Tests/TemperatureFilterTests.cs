using FanController.Control;

namespace FanController.Tests;

public class TemperatureFilterTests
{
    private static double Feed(TemperatureFilter filter, params double[] readings)
    {
        double? value = null;
        foreach (double reading in readings)
            value = filter.Update(reading);
        Assert.NotNull(value);
        return value.Value;
    }

    [Fact]
    public void Without_a_window_the_first_reading_is_taken_as_it_is() =>
        Assert.Equal(75, Feed(new TemperatureFilter(0.3), 75));

    [Fact]
    public void Smoothing_damps_a_spike_the_window_lets_through()
    {
        var filter = new TemperatureFilter(0.3);
        Assert.Equal(79.5, Feed(filter, 75, 90), precision: 6);
        Assert.Equal(78.15, Feed(filter, 75), precision: 6);
    }

    [Fact]
    public void Nothing_comes_out_until_the_window_fills()
    {
        var filter = new TemperatureFilter(0.3, medianWindow: 5);
        for (int i = 0; i < 4; i++)
            Assert.Null(filter.Update(70));
        Assert.Equal(70, filter.Update(70));
    }

    [Fact]
    public void Starts_from_the_first_median_not_the_startup_spike()
    {
        // fanctl's own start, 2026-12-12: 85, 85, 79, 70, 70.
        var filter = new TemperatureFilter(0.3, medianWindow: 5);
        Assert.Equal(79, Feed(filter, 85, 85, 79, 70, 70));
    }

    [Fact]
    public void A_two_second_spike_after_warm_up_changes_nothing()
    {
        var filter = new TemperatureFilter(0.3, medianWindow: 5);
        Feed(filter, 70, 70, 70, 70, 70);
        Assert.Equal(70, Feed(filter, 90, 90));
        Assert.Equal(70, Feed(filter, 70, 70));
    }

    [Fact]
    public void A_sustained_rise_comes_through_within_seconds()
    {
        var filter = new TemperatureFilter(0.3, medianWindow: 5);
        Feed(filter, 70, 70, 70, 70, 70);
        Assert.Equal(70, Feed(filter, 90, 90));                   // still a spike, as far as it knows
        Assert.Equal(76, Feed(filter, 90), precision: 6);         // third reading: the median flips
        Assert.InRange(Feed(filter, 90, 90, 90, 90, 90, 90, 90), 88, 90);
    }

    [Fact]
    public void An_even_window_takes_the_middle_pair()
    {
        var filter = new TemperatureFilter(1, medianWindow: 4);
        Assert.Equal(75, Feed(filter, 70, 90, 80, 60));
    }

    [Fact]
    public void Reset_forgets_the_history()
    {
        var filter = new TemperatureFilter(0.3, medianWindow: 3);
        Feed(filter, 90, 90, 90);
        filter.Reset();
        Assert.Null(filter.Value);
        Assert.Null(filter.Update(60));
        Assert.Equal(60, Feed(filter, 60, 60));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1.5)]
    public void Smoothing_outside_0_to_1_is_refused(double alpha) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TemperatureFilter(alpha));

    [Fact]
    public void A_window_below_1_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TemperatureFilter(0.3, medianWindow: 0));
}
