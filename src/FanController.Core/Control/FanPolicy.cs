namespace FanController.Control;

/// <summary>One temperature source and the curve a fan follows for it.</summary>
public sealed record FanRule(Sensor Sensor, FanCurve Curve);

/// <summary>
/// What one fan should do: the highest percent any of its rules asks for, or auto (null) when
/// none asks. It speeds up as soon as a rule asks for more. It slows down only once the
/// temperature is <see cref="HysteresisC"/> below the point that set the current speed, so a
/// reading hovering at a curve point doesn't make the fan hunt.
/// </summary>
public sealed class FanPolicy
{
    public FanPolicy(Fan fan, IEnumerable<FanRule> rules, double hysteresisC)
    {
        Rules = rules.ToList();
        if (Rules.Count == 0)
            throw new ArgumentException($"the {fan} fan needs at least one rule.");
        if (hysteresisC < 0)
            throw new ArgumentOutOfRangeException(nameof(hysteresisC), hysteresisC, "hysteresis can't be negative.");
        Fan = fan;
        HysteresisC = hysteresisC;
    }

    public Fan Fan { get; }

    public IReadOnlyList<FanRule> Rules { get; }

    public double HysteresisC { get; }

    /// <summary>The percent last decided, or null for auto.</summary>
    public int? Current { get; private set; }

    /// <summary>Decide from smoothed temperatures. A sensor missing from the map skips its rules.</summary>
    public int? Update(IReadOnlyDictionary<Sensor, double> temperatures)
    {
        // Auto ranks below every percent.
        int current = Current ?? -1;
        int? rising = Target(temperatures, 0);
        int? falling = Target(temperatures, HysteresisC);
        if ((rising ?? -1) > current)
            Current = rising;
        else if ((falling ?? -1) < current)
            Current = falling;
        return Current;
    }

    public void Reset() => Current = null;

    private int? Target(IReadOnlyDictionary<Sensor, double> temperatures, double offsetC)
    {
        int? best = null;
        foreach (FanRule rule in Rules)
        {
            if (!temperatures.TryGetValue(rule.Sensor, out double t))
                continue;
            if (rule.Curve.Evaluate(t + offsetC) is int percent && (best is null || percent > best))
                best = percent;
        }
        return best;
    }
}
