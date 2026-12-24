using FanController.Config;
using FanController.Control;

namespace FanController.Tests;

public class FanConfigTests
{
    [Fact]
    public void The_default_config_parses_and_builds()
    {
        FanConfig config = FanConfig.Default;
        Assert.Equal(500, config.IntervalMs);
        Assert.Equal(5, config.MedianWindow);
        Assert.Equal(6, config.StartupIgnoreTicks); // 3000 ms at 500 ms
        Assert.Equal(600, config.ModeCheckTicks); // 5 minutes at 500 ms
        FanPolicy cpu = config.BuildPolicy(Fan.Cpu);
        FanPolicy gpu = config.BuildPolicy(Fan.Gpu);
        Assert.Single(cpu.Rules);
        Assert.Equal([Sensor.Gpu, Sensor.Cpu], gpu.Rules.Select(r => r.Sensor));
        // Matthew's curves, tuned with the graph on 2026-12-23. Each is on auto below its first point.
        AssertCurve(cpu.Rules[0].Curve, (40, 0), (50, 10), (60, 40), (70, 50), (77, 60), (86, 70), (90, 100));
        AssertCurve(gpu.Rules[0].Curve, (50, 0), (55, 40), (58, 80), (59, 90), (60, 100));
        AssertCurve(gpu.Rules[1].Curve, (45, 0), (60, 40), (90, 80), (92, 100));
    }

    /// <summary>Auto (null) just below the first point, every point as given, halfway between each pair, and the last one held.</summary>
    private static void AssertCurve(FanCurve curve, params (double C, int Percent)[] points)
    {
        Assert.Null(curve.Evaluate(points[0].C - 0.1));
        foreach ((double c, int percent) in points)
            Assert.Equal(percent, curve.Evaluate(c));
        foreach (((double C, int Percent) a, (double C, int Percent) b) in points.Zip(points.Skip(1)))
            Assert.InRange(curve.Evaluate((a.C + b.C) / 2)!.Value, (a.Percent + b.Percent) / 2.0 - 0.5, (a.Percent + b.Percent) / 2.0 + 0.5);
        Assert.Equal(points[^1].Percent, curve.Evaluate(points[^1].C + 15));
    }

    [Fact]
    public void The_turbo_guard_is_on_by_default_at_95()
    {
        FanConfig config = FanConfig.Default;
        Assert.True(config.TurboCap.Enabled);
        Assert.Equal(95, config.TurboCap.TriggerC);
        TurboGuard guard = config.BuildTurboGuard()!;
        // 3 s at 500 ms = 6 ticks.
        for (int i = 0; i < 5; i++)
            Assert.False(guard.Update(95));
        Assert.True(guard.Update(95));
    }

    [Fact]
    public void A_config_without_turboCap_gets_it_on_by_default()
    {
        // Matthew's own fan.config predates the guard.
        const string json = """{ "cpuFan": [{ "sensor": "cpu", "curve": [[40, 0], [90, 100]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""";
        Assert.NotNull(FanConfig.Parse(json).BuildTurboGuard());
    }

    [Fact]
    public void The_turbo_guard_can_be_switched_off()
    {
        const string json = """{ "turboCap": { "enabled": false }, "cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""";
        Assert.Null(FanConfig.Parse(json).BuildTurboGuard());
    }

    [Theory]
    [InlineData(500, 3000, 6)]
    [InlineData(1000, 3000, 3)]
    [InlineData(700, 3000, 5)] // rounds up: never fewer ms ignored than asked
    [InlineData(500, 0, 0)]
    public void Startup_ignore_converts_to_ticks(int intervalMs, int ignoreMs, int ticks)
    {
        var config = new FanConfig { IntervalMs = intervalMs, StartupIgnoreMs = ignoreMs };
        Assert.Equal(ticks, config.StartupIgnoreTicks);
    }

    [Fact]
    public void A_bad_curve_is_reported_with_its_source()
    {
        const string json = """{ "cpuFan": [{ "sensor": "cpu", "curve": [[80, 60], [90, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""";
        var ex = Assert.Throws<FormatException>(() => FanConfig.Parse(json, "mine.json"));
        Assert.StartsWith("mine.json:", ex.Message);
        Assert.Contains("must not fall", ex.Message);
    }

    [Theory]
    [InlineData("""{ "cpuFan": [{ "sensor": "cpuu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "intervalMS": 500, "cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "cpuFan": [{ "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "cpuFan": [{ "sensor": "cpu", "curve": [[80, 40, 3]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "cpuFan": [], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "turboCap": { "triggerC": 95, "releaseC": 95 }, "cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "turboCap": { "triggerC": 120 }, "cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "turboCap": { "triggerc": 95 }, "cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "modeCheckSeconds": 0,"cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "startupIgnoreMs": -1,"cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "medianWindow": 0,"cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "smoothing": 0,"cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    public void Typos_and_bad_values_are_refused(string json) =>
        Assert.Throws<FormatException>(() => FanConfig.Parse(json));
}
