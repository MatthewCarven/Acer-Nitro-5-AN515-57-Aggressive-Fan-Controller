namespace FanController.Control;

/// <summary>
/// Cleans up a jumpy sensor in two stages. First, the median of the last few readings throws
/// away short spikes entirely. Second, exponential smoothing: each median moves the value by
/// <c>alpha</c> of the gap. The CPU sensor jumps 10 °C or more from one second to the next
/// (72 → 89 → 76 at a steady load), and starting fanctl spikes it to 85 for a couple of
/// seconds, so fans that followed it raw would hunt.
/// The value stays null until the median window has filled; smoothing then starts from that
/// first median, not from the first (possibly spiked) reading.
/// </summary>
public sealed class TemperatureFilter
{
    private readonly double _alpha;
    private readonly int _window;
    private readonly Queue<double> _recent = new();

    public TemperatureFilter(double alpha, int medianWindow = 1)
    {
        if (alpha is <= 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(alpha), alpha, "smoothing must be above 0 and at most 1.");
        ArgumentOutOfRangeException.ThrowIfLessThan(medianWindow, 1);
        _alpha = alpha;
        _window = medianWindow;
    }

    /// <summary>The filtered temperature, or null while the median window is still filling.</summary>
    public double? Value { get; private set; }

    public double? Update(double reading)
    {
        _recent.Enqueue(reading);
        if (_recent.Count > _window)
            _recent.Dequeue();
        if (_recent.Count < _window)
            return null;
        double median = Median();
        Value = Value is double current ? current + _alpha * (median - current) : median;
        return Value;
    }

    /// <summary>Forget the history: the window fills again before there's a value.</summary>
    public void Reset()
    {
        _recent.Clear();
        Value = null;
    }

    private double Median()
    {
        double[] sorted = [.. _recent.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
