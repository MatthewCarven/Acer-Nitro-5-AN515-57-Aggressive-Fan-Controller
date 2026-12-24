using System.Text.Json;
using System.Text.Json.Serialization;
using FanController.Control;

namespace FanController.Config;

/// <summary>Settings for <c>fanctl run</c>, read from JSON (comments allowed).</summary>
public sealed class FanConfig
{
    public const string DefaultJson = """
        {
          // These defaults are Matthew's own tuning, which on real use was "faster on the up,
          // quicker on the down, overall temperature variance lower". The curves are the ones
          // tuned with fantray's graph on 2026-12-23.

          // How often to read the sensors and update the fans.
          "intervalMs": 500,

          // Readings in the first this-many ms are checked but not used. Starting fanctl
          // heats the CPU sensor itself (85 °C raw for about 2 s).
          "startupIgnoreMs": 3000,

          // Each reading is first replaced by the median of the last this-many readings,
          // which throws away spikes shorter than half of the window (2.5 s at 500 ms). The
          // fans are left alone until the first window has filled.
          "medianWindow": 5,

          // Smoothing, 0-1: the weight each new median gets. The CPU sensor jumps 10 °C or
          // more from one second to the next, so keep this low; at 500 ms, 0.3 settles
          // in about 2.5 s.
          "smoothing": 0.3,

          // A fan slows down only once the temperature is this far below the point that set
          // its speed.
          "hysteresisC": 4,

          // How often to check that nothing else has changed the fan modes. Each check stops
          // the whole machine for about 6 ms, which can make a live USB microphone skip, so
          // keep it rare. It's also checked after waking up, after a change between mains and
          // battery, and all the time while the 95 °C guard below is holding turbo off.
          "modeCheckSeconds": 300,

          // Read the GPU's temperature through NVIDIA's NVML. Reading it may wake a
          // sleeping dGPU, which costs battery.
          "useGpuTemperature": true,

          // Safety net (Matthew, 2026-12-12). If the smoothed CPU temperature stays at or above
          // triggerC for triggerSeconds, both fans go to 100% and turbo boost goes off (the
          // power plan's processor performance boost mode), so the CPU runs at its 2.5 GHz
          // base clock. Turbo comes back once the temperature has stayed below releaseC for
          // releaseSeconds, and always when fanctl stops. The CPU normally holds itself at
          // 92 °C, so this should rarely fire.
          "turboCap": { "enabled": true, "triggerC": 95, "triggerSeconds": 3, "releaseC": 85, "releaseSeconds": 30 },

          // Each fan runs at the highest percent any of its rules asks for. A curve is a list
          // of [°C, %] points. Below a rule's first point, that rule asks for nothing, and a
          // fan with nothing asked of it goes back to the firmware's own auto curve.
          // A custom percent counts from auto's current speed (0%) up to the fan's maximum
          // (100%), so no curve can run a fan slower than Acer's auto (WORKLOG, 2026-12-12).
          // They put cooling before quiet. The CPU fan climbs from 40 °C, rather than sitting
          // on auto and then jumping at 80. The GPU fan climbs steeply, to 100% at a GPU
          // temperature of 60 °C, so expect to hear it in games. For less noise, raise the
          // temperatures in its first rule.
          "cpuFan": [
            { "sensor": "cpu", "curve": [[40, 0], [50, 10], [60, 40], [70, 50], [77, 60], [86, 70], [90, 100]] }
          ],
          "gpuFan": [
            { "sensor": "gpu", "curve": [[50, 0], [55, 40], [58, 80], [59, 90], [60, 100]] },
            // A guess: the GPU fan probably shares heat pipes with the CPU. Tune or remove.
            { "sensor": "cpu", "curve": [[45, 0], [60, 40], [90, 80], [92, 100]] }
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

    public int IntervalMs { get; set; } = 500;

    public int StartupIgnoreMs { get; set; } = 3000;

    /// <summary>How many ticks <see cref="StartupIgnoreMs"/> covers at <see cref="IntervalMs"/>.</summary>
    public int StartupIgnoreTicks => (StartupIgnoreMs + IntervalMs - 1) / IntervalMs;

    public int MedianWindow { get; set; } = 5;

    public double Smoothing { get; set; } = 0.3;

    public double HysteresisC { get; set; } = 4;

    public double ModeCheckSeconds { get; set; } = 300;

    /// <summary>How many ticks <see cref="ModeCheckSeconds"/> covers at <see cref="IntervalMs"/>.</summary>
    public int ModeCheckTicks => Ticks(ModeCheckSeconds);

    public bool UseGpuTemperature { get; set; } = true;

    public TurboCapConfig TurboCap { get; set; } = new();

    public sealed class TurboCapConfig
    {
        public bool Enabled { get; set; } = true;
        public double TriggerC { get; set; } = 95;
        public double TriggerSeconds { get; set; } = 3;
        public double ReleaseC { get; set; } = 85;
        public double ReleaseSeconds { get; set; } = 30;
    }

    /// <summary>The 95 °C guard as configured, or null when it's switched off.</summary>
    public TurboGuard? BuildTurboGuard() =>
        TurboCap.Enabled
            ? new TurboGuard(TurboCap.TriggerC, Ticks(TurboCap.TriggerSeconds), TurboCap.ReleaseC, Ticks(TurboCap.ReleaseSeconds))
            : null;

    // Rounds up: never less time than asked for, and at least one tick.
    private int Ticks(double seconds) => Math.Max(1, (int)Math.Ceiling(seconds * 1000 / IntervalMs));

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
            if (TurboCap.TriggerC is < 60 or > 105)
                throw new ArgumentException($"turboCap.triggerC must be 60-105, not {TurboCap.TriggerC}.");
            if (TurboCap.ReleaseC >= TurboCap.TriggerC)
                throw new ArgumentException($"turboCap.releaseC ({TurboCap.ReleaseC}) must be below triggerC ({TurboCap.TriggerC}).");
            if (TurboCap.TriggerSeconds is < 0.5 or > 600 || TurboCap.ReleaseSeconds is < 0.5 or > 600)
                throw new ArgumentException("turboCap's triggerSeconds and releaseSeconds must be 0.5-600.");
            if (ModeCheckSeconds is not (>= 1 and <= 86_400))
                throw new ArgumentException($"modeCheckSeconds must be 1-86400, not {ModeCheckSeconds}.");
            if (StartupIgnoreMs is < 0 or > 10_000)
                throw new ArgumentException($"startupIgnoreMs must be 0-10000, not {StartupIgnoreMs}.");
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
