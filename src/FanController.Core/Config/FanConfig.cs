using System.Text.Json;
using System.Text.Json.Serialization;
using FanController.Control;

namespace FanController.Config;

/// <summary>Settings for <c>fanctl run</c>, read from JSON (comments allowed).</summary>
public sealed class FanConfig
{
    public const string DefaultJson = """
        {
          // How often to read the sensors and update the fans.
          "intervalMs": 1000,

          // Each reading is first replaced by the median of the last this-many readings, which
          // throws away spikes shorter than half of it. Starting fanctl spikes the CPU to
          // 85 °C for about 2 s. The fans are left alone until the first window has filled.
          "medianWindow": 5,

          // Smoothing, 0-1: the weight each new median gets. The CPU sensor jumps 10 °C or
          // more from one second to the next, so keep this low; 0.3 settles in about 5 s.
          "smoothing": 0.3,

          // A fan slows down only once the temperature is this far below the point that set
          // its speed.
          "hysteresisC": 4,

          // Read the GPU's temperature through NVIDIA's NVML. Reading it may wake a
          // sleeping dGPU, which costs battery.
          "useGpuTemperature": true,

          // Each fan runs at the highest percent any of its rules asks for. A curve is a list
          // of [°C, %] points. Below a rule's first point, that rule asks for nothing, and a
          // fan with nothing asked of it goes back to the firmware's own auto curve.
          // A custom percent counts from auto's current speed (0%) up to the fan's maximum
          // (100%), so no curve can run a fan slower than Acer's auto (WORKLOG, 2026-12-12).
          "cpuFan": [
            { "sensor": "cpu", "curve": [[80, 40], [86, 70], [90, 100]] }
          ],
          "gpuFan": [
            { "sensor": "gpu", "curve": [[70, 40], [78, 70], [84, 100]] },
            // A guess: the GPU fan probably shares heat pipes with the CPU. Tune or remove.
            { "sensor": "cpu", "curve": [[85, 40], [90, 80]] }
          ]
        }
        """;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public int IntervalMs { get; set; } = 1000;

    public int MedianWindow { get; set; } = 5;

    public double Smoothing { get; set; } = 0.3;

    public double HysteresisC { get; set; } = 4;

    public bool UseGpuTemperature { get; set; } = true;

    public List<RuleConfig> CpuFan { get; set; } = [];

    public List<RuleConfig> GpuFan { get; set; } = [];

    public sealed class RuleConfig
    {
        [JsonRequired]
        public Sensor Sensor { get; set; }

        [JsonRequired]
        public List<double[]> Curve { get; set; } = [];
    }

    public static FanConfig Default => Parse(DefaultJson, "the default config");

    public static FanConfig Load(string path) => Parse(File.ReadAllText(path), path);

    /// <summary>Parses and checks a config. Anything wrong throws a FormatException naming <paramref name="source"/>.</summary>
    public static FanConfig Parse(string json, string source = "config")
    {
        FanConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<FanConfig>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"{source}: {ex.Message}", ex);
        }
        if (config is null)
            throw new FormatException($"{source}: empty.");
        config.Validate(source);
        return config;
    }

    public FanPolicy BuildPolicy(Fan fan)
    {
        var rules = (fan == Fan.Cpu ? CpuFan : GpuFan)
            .Select(r => new FanRule(r.Sensor, new FanCurve(r.Curve.Select(ToPoint))));
        return new FanPolicy(fan, rules, HysteresisC);
    }

    private static CurvePoint ToPoint(double[] point) =>
        point.Length == 2
            ? new CurvePoint(point[0], (int)Math.Round(point[1], MidpointRounding.AwayFromZero))
            : throw new ArgumentException($"a curve point is [°C, %], not [{string.Join(", ", point)}].");

    private void Validate(string source)
    {
        try
        {
            if (IntervalMs is < 250 or > 10_000)
                throw new ArgumentException($"intervalMs must be 250-10000, not {IntervalMs}.");
            if (MedianWindow is < 1 or > 15)
                throw new ArgumentException($"medianWindow must be 1-15, not {MedianWindow}.");
            if (Smoothing is <= 0 or > 1)
                throw new ArgumentException($"smoothing must be above 0 and at most 1, not {Smoothing}.");
            if (HysteresisC is < 0 or > 15)
                throw new ArgumentException($"hysteresisC must be 0-15, not {HysteresisC}.");
            BuildPolicy(Fan.Cpu);
            BuildPolicy(Fan.Gpu);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException($"{source}: {ex.Message}", ex);
        }
    }
}
