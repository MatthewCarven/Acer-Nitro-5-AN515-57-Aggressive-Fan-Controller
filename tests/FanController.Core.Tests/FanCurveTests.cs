using FanController.Control;

namespace FanController.Tests;

public class FanCurveTests
{
    private static FanCurve Curve(params (double C, int Percent)[] points) =>
        new(points.Select(p => new CurvePoint(p.C, p.Percent)));

    [Fact]
    public void Below_the_first_point_asks_for_nothing() =>
        Assert.Null(Curve((80, 40), (90, 100)).Evaluate(79.9));

    [Theory]
    [InlineData(80, 40)]
    [InlineData(85, 70)]
    [InlineData(82.5, 55)]
    [InlineData(90, 100)]
    [InlineData(105, 100)]
    public void Interpolates_between_points_and_holds_the_last(double celsius, int expected) =>
        Assert.Equal(expected, Curve((80, 40), (90, 100)).Evaluate(celsius));

    [Fact]
    public void Follows_each_segment_of_a_bent_curve()
    {
        FanCurve curve = Curve((80, 40), (86, 70), (90, 100));
        Assert.Equal(55, curve.Evaluate(83));
        Assert.Equal(85, curve.Evaluate(88));
    }

    [Fact]
    public void A_single_point_is_a_step() =>
        Assert.Equal(60, Curve((75, 60)).Evaluate(80));

    [Fact]
    public void Needs_a_point() => Assert.Throws<ArgumentException>(() => Curve());

    [Fact]
    public void Temperatures_must_rise() =>
        Assert.Throws<ArgumentException>(() => Curve((80, 40), (80, 60)));

    [Fact]
    public void Percents_must_not_fall() =>
        Assert.Throws<ArgumentException>(() => Curve((80, 60), (90, 40)));

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Percents_stay_in_0_to_100(int percent) =>
        Assert.Throws<ArgumentException>(() => Curve((80, percent)));
}
