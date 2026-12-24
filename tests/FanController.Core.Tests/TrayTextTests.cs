using FanController.Control;
using FanController.Display;
using FanController.Power;

namespace FanController.Tests;

public class TrayTextTests
{
    private static TickResult Tick(double? cpu = 79, double? gpu = 53, double? system = 80, int? cpuPct = 54, int? gpuPct = 57,
        string? error = null, bool warmingUp = false, bool capped = false)
    {
        var temps = new Dictionary<Sensor, double>();
        if (cpu is double c) temps[Sensor.Cpu] = c;
        if (gpu is double g) temps[Sensor.Gpu] = g;
        if (system is double s) temps[Sensor.System] = s;
        return new TickResult(DateTimeOffset.Now, 79, temps, cpuPct, gpuPct, 4347, 5454, error, warmingUp, capped);
    }

    private static readonly TurboStatus On = new(2, 2, false, false, false);
    private static readonly TurboStatus OffByHand = new(0, 0, true, false, false);

    [Theory]
    [InlineData(40, Heat.Cool)]
    [InlineData(69.9, Heat.Cool)]
    [InlineData(70, Heat.Warm)]
    [InlineData(84.9, Heat.Warm)]
    [InlineData(85, Heat.Hot)]
    [InlineData(92, Heat.Hot)]
    public void Heat_follows_the_smoothed_cpu_temperature(double cpu, Heat heat) =>
        Assert.Equal(heat, TrayText.HeatOf(Tick(cpu)));

    [Fact]
    public void No_reading_yet_and_failures_have_their_own_look()
    {
        Assert.Equal(Heat.Unknown, TrayText.HeatOf(null));
        Assert.Equal(Heat.Unknown, TrayText.HeatOf(Tick(warmingUp: true)));
        Assert.Equal(Heat.Error, TrayText.HeatOf(Tick(error: "sensor read failed: x")));
        Assert.Equal("!", TrayText.IconText(Tick(error: "x")));
        Assert.Equal("··", TrayText.IconText(null));
        Assert.Equal("79", TrayText.IconText(Tick(78.6)));
    }

    [Fact]
    public void The_tooltip_says_mode_temperatures_fans_and_turbo()
    {
        string text = TrayText.Tooltip(Tick(), ControlMode.Curves, On, dryRun: false);
        Assert.Equal("fantray: curves\nCPU 79 °C · GPU 53 °C · system 80 °C\nfans 54% 4347 rpm · 57% 5454 rpm\nturbo on", text);
        Assert.Contains("turbo OFF (by hand)", TrayText.Tooltip(Tick(), ControlMode.Max, OffByHand, dryRun: true));
        Assert.StartsWith("fantray: max (100%) (dry run)", TrayText.Tooltip(Tick(), ControlMode.Max, OffByHand, dryRun: true));
    }

    [Fact]
    public void The_minimum_is_named_in_the_tooltip() =>
        Assert.StartsWith("fantray: curves, min 65%\n", TrayText.Tooltip(Tick(), ControlMode.CurvesWithMinimum, On, false));

    [Fact]
    public void A_fan_on_auto_says_so()
    {
        string text = TrayText.Tooltip(Tick(cpuPct: null, gpuPct: null), ControlMode.FirmwareAuto, On, false);
        Assert.Contains("fans auto 4347 rpm · auto 5454 rpm", text);
    }

    [Fact]
    public void A_long_error_is_cut_to_fit_and_the_turbo_line_survives()
    {
        string text = TrayText.Tooltip(Tick(error: "couldn't set the fans: " + new string('x', 300)), ControlMode.Curves, OffByHand, false);
        Assert.True(text.Length <= TrayText.MaxTooltip, $"{text.Length} characters");
        Assert.EndsWith("turbo OFF (by hand)", text);
        Assert.Contains("…", text);
    }

    [Fact]
    public void Every_combination_fits_the_tooltip()
    {
        TickResult?[] results = [null, Tick(), Tick(warmingUp: true), Tick(error: "e"), Tick(cpu: null, gpu: null, system: null), Tick(capped: true)];
        TurboStatus?[] turbos = [null, On, OffByHand, new(0, 0, true, true, false)];
        foreach (TickResult? r in results)
            foreach (TurboStatus? t in turbos)
                foreach (ControlMode mode in Enum.GetValues<ControlMode>())
                    Assert.True(TrayText.Tooltip(r, mode, t, dryRun: true).Length <= TrayText.MaxTooltip);
    }

    [Fact]
    public void Turbo_capped_by_the_guard_shows_even_without_a_status_read() =>
        Assert.Equal("turbo OFF (heat guard)", TrayText.Turbo(Tick(capped: true), null));

    [Theory]
    [InlineData(2u, 2u, false, false, "turbo on")]
    [InlineData(0u, 0u, true, false, "turbo OFF (by hand)")]
    [InlineData(0u, 0u, false, true, "turbo OFF (heat guard)")]
    [InlineData(0u, 0u, true, true, "turbo OFF (by hand, and the heat guard)")]
    [InlineData(0u, 0u, false, false, "turbo OFF")]
    public void Turbo_status_says_who_holds_it(uint ac, uint dc, bool hand, bool guard, string text) =>
        Assert.Equal(text, new TurboStatus(ac, dc, hand, guard, false).Describe());
}
