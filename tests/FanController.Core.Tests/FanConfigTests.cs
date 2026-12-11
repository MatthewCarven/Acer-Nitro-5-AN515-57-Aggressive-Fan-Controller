using FanController.Config;
using FanController.Control;

namespace FanController.Tests;

public class FanConfigTests
{
    [Fact]
    public void The_default_config_parses_and_builds()
    {
        FanConfig config = FanConfig.Default;
        Assert.Equal(1000, config.IntervalMs);
        Assert.Equal(5, config.MedianWindow);
        FanPolicy cpu = config.BuildPolicy(Fan.Cpu);
        FanPolicy gpu = config.BuildPolicy(Fan.Gpu);
        Assert.Single(cpu.Rules);
        Assert.Equal([Sensor.Gpu, Sensor.Cpu], gpu.Rules.Select(r => r.Sensor));
        Assert.Null(cpu.Rules[0].Curve.Evaluate(79)); // idle is left to auto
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
    [InlineData("""{ "medianWindow": 0, "cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    [InlineData("""{ "smoothing": 0,"cpuFan": [{ "sensor": "cpu", "curve": [[80, 40]] }], "gpuFan": [{ "sensor": "gpu", "curve": [[70, 40]] }] }""")]
    public void Typos_and_bad_values_are_refused(string json) =>
        Assert.Throws<FormatException>(() => FanConfig.Parse(json));
}
