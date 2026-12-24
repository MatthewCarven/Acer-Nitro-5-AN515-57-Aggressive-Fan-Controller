using FanController.Control;
using FanController.Power;

namespace FanController.Display;

/// <summary>How hot the tray icon says the CPU is.</summary>
public enum Heat
{
    /// <summary>No reading yet (starting, warming up).</summary>
    Unknown,

    /// <summary>The last tick failed and the fans went back to auto.</summary>
    Error,

    Cool,
    Warm,
    Hot,
}

/// <summary>The tray app's words and icon choices, kept out of the UI so they can be tested.</summary>
public static class TrayText
{
    /// <summary>Windows refuses a notification-area tooltip longer than this.</summary>
    public const int MaxTooltip = 127;

    // Windows cuts a notification's title at 63 characters and its text at 255.
    public const string ChargerWarningTitle = "The charger keeps cutting in and out";

    public static string ChargerWarning(int changes) =>
        $"Power switched between mains and battery {changes} times in the last minute. If you're moving the charger " +
        "around, that's fine. If not, check the plug and the port: a loose connection can get hot.";

    public const double WarmFromC = 70;
    public const double HotFromC = 85;

    public static string Describe(ControlMode mode) => mode switch
    {
        ControlMode.Curves => "curves",
        ControlMode.CurvesWithMinimum => $"curves, min {FanControlLoop.MinimumPercent}%",
        ControlMode.Max => "max (100%)",
        ControlMode.FirmwareAuto => "firmware auto",
        _ => mode.ToString(),
    };

    public static Heat HeatOf(TickResult? r)
    {
        if (r is null || r.WarmingUp)
            return Heat.Unknown;
        if (r.Error is not null)
            return Heat.Error;
        if (!r.Temperatures.TryGetValue(Sensor.Cpu, out double cpu))
            return Heat.Unknown;
        return cpu >= HotFromC ? Heat.Hot : cpu >= WarmFromC ? Heat.Warm : Heat.Cool;
    }

    /// <summary>What the icon shows: the CPU temperature, or a sign.</summary>
    public static string IconText(TickResult? r) => HeatOf(r) switch
    {
        Heat.Error => "!",
        Heat.Unknown => "··",
        _ => Math.Round(r!.Temperatures[Sensor.Cpu]).ToString("0"),
    };

    public static string Temperatures(TickResult? r)
    {
        if (r is null)
            return "starting";
        if (r.WarmingUp)
            return $"warming up (CPU {r.CpuTemperatureRaw} °C raw)";
        if (r.Error is not null)
            return $"!! {r.Error}";
        return $"CPU {T(r, Sensor.Cpu)} · GPU {T(r, Sensor.Gpu)} · system {T(r, Sensor.System)}";
    }

    public static string Fans(TickResult? r)
    {
        if (r is null || r.WarmingUp || r.Error is not null)
            return "fans: as they were";
        return $"CPU fan {Fan(r.CpuPercent, r.CpuFanRpm)} · GPU fan {Fan(r.GpuPercent, r.GpuFanRpm)}";
    }

    public static string Turbo(TickResult? r, TurboStatus? turbo)
    {
        if (turbo is null)
            return r?.TurboCapped == true ? "turbo OFF (heat guard)" : "turbo: unknown";
        return turbo.Describe();
    }

    /// <summary>The tooltip, at most <see cref="MaxTooltip"/> characters.</summary>
    public static string Tooltip(TickResult? r, ControlMode mode, TurboStatus? turbo, bool dryRun)
    {
        string head = $"fantray: {Describe(mode)}{(dryRun ? " (dry run)" : "")}";
        string tail = $"\n{Compact(r)}\n{Turbo(r, turbo)}";
        string temps = "\n" + Temperatures(r);
        int room = MaxTooltip - head.Length - tail.Length;
        if (temps.Length > room)
            temps = temps[..Math.Max(0, room - 1)] + "…";
        string text = head + temps + tail;
        return text.Length <= MaxTooltip ? text : text[..(MaxTooltip - 1)] + "…";
    }

    // The fans line, short enough for the tooltip.
    private static string Compact(TickResult? r)
    {
        if (r is null || r.WarmingUp || r.Error is not null)
            return "fans: as they were";
        return $"fans {Fan(r.CpuPercent, r.CpuFanRpm)} · {Fan(r.GpuPercent, r.GpuFanRpm)}";
    }

    private static string T(TickResult r, Sensor s) =>
        r.Temperatures.TryGetValue(s, out double c) ? $"{c:F0} °C" : "--";

    private static string Fan(int? percent, int? rpm) =>
        $"{(percent is int p ? $"{p}%" : "auto")} {(rpm is int n ? $"{n} rpm" : "-- rpm")}";
}
