namespace FanController.Control;

public sealed record CurvePoint(double TemperatureC, int Percent);

/// <summary>
/// A fan curve: [°C, %] points, straight lines between them. Below the first point the curve
/// asks for nothing (null), meaning "leave this to the firmware's auto curve".
/// </summary>
public sealed class FanCurve
{
    public IReadOnlyList<CurvePoint> Points { get; }

    public FanCurve(IEnumerable<CurvePoint> points)
    {
        var list = points.ToList();
        if (list.Count == 0)
            throw new ArgumentException("a curve needs at least one point.");
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Percent is < 0 or > 100)
                throw new ArgumentException($"a curve's percent must be 0-100, not {list[i].Percent}.");
            if (i == 0)
                continue;
            if (list[i].TemperatureC <= list[i - 1].TemperatureC)
                throw new ArgumentException($"a curve's temperatures must rise: {list[i - 1].TemperatureC} then {list[i].TemperatureC}.");
            // Never less fan for more heat.
            if (list[i].Percent < list[i - 1].Percent)
                throw new ArgumentException($"a curve's percents must not fall: {list[i - 1].Percent}% then {list[i].Percent}%.");
        }
        Points = list;
    }

    /// <summary>The percent for this temperature, or null below the curve's first point.</summary>
    public int? Evaluate(double temperatureC)
    {
        if (temperatureC < Points[0].TemperatureC)
            return null;
        CurvePoint last = Points[^1];
        if (temperatureC >= last.TemperatureC)
            return last.Percent;
        for (int i = 1; i < Points.Count; i++)
        {
            CurvePoint high = Points[i];
            if (temperatureC >= high.TemperatureC)
                continue;
            CurvePoint low = Points[i - 1];
            double t = (temperatureC - low.TemperatureC) / (high.TemperatureC - low.TemperatureC);
            return (int)Math.Round(low.Percent + t * (high.Percent - low.Percent), MidpointRounding.AwayFromZero);
        }
        return last.Percent;
    }
}
