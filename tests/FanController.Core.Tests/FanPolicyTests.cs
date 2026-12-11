using FanController.Control;

namespace FanController.Tests;

public class FanPolicyTests
{
    // 80 °C → 40%, 90 °C → 100%: 6% per degree.
    private static readonly FanCurve CpuCurve = new([new(80, 40), new(90, 100)]);
    private static readonly FanCurve GpuCurve = new([new(70, 50), new(80, 100)]);

    private static FanPolicy Policy(params FanRule[] rules) => new(Fan.Cpu, rules, hysteresisC: 4);

    private static Dictionary<Sensor, double> Temps(double cpu) => new() { [Sensor.Cpu] = cpu };

    [Fact]
    public void Starts_on_auto_and_stays_there_while_cool()
    {
        FanPolicy policy = Policy(new FanRule(Sensor.Cpu, CpuCurve));
        Assert.Null(policy.Update(Temps(70)));
    }

    [Fact]
    public void Speeds_up_at_once()
    {
        FanPolicy policy = Policy(new FanRule(Sensor.Cpu, CpuCurve));
        Assert.Equal(70, policy.Update(Temps(85)));
        Assert.Equal(94, policy.Update(Temps(89)));
    }

    [Fact]
    public void Slows_down_only_past_the_hysteresis()
    {
        FanPolicy policy = Policy(new FanRule(Sensor.Cpu, CpuCurve));
        policy.Update(Temps(85));                       // 70%
        Assert.Equal(70, policy.Update(Temps(83)));     // within 4 °C: hold
        Assert.Equal(70, policy.Update(Temps(81)));     // 81 + 4 = 85: still 70%
        Assert.Equal(64, policy.Update(Temps(80)));     // 80 + 4 = 84: 64%
        Assert.Equal(64, policy.Update(Temps(80)));     // and steady there
    }

    [Fact]
    public void Returns_to_auto_only_well_below_the_first_point()
    {
        FanPolicy policy = Policy(new FanRule(Sensor.Cpu, CpuCurve));
        policy.Update(Temps(80));                       // 40%
        Assert.Equal(40, policy.Update(Temps(77)));     // 77 + 4 = 81: hold
        Assert.Null(policy.Update(Temps(75.9)));        // 75.9 + 4 < 80: auto
    }

    [Fact]
    public void Takes_the_highest_rule()
    {
        FanPolicy policy = Policy(new FanRule(Sensor.Cpu, CpuCurve), new FanRule(Sensor.Gpu, GpuCurve));
        var temps = new Dictionary<Sensor, double> { [Sensor.Cpu] = 82, [Sensor.Gpu] = 76 };
        Assert.Equal(80, policy.Update(temps)); // CPU asks 52%, GPU asks 80%
    }

    [Fact]
    public void A_missing_sensor_skips_its_rules()
    {
        FanPolicy policy = Policy(new FanRule(Sensor.Gpu, GpuCurve));
        Assert.Null(policy.Update(Temps(95))); // only a CPU reading: the GPU rule can't ask
    }

    [Fact]
    public void Reset_goes_back_to_auto()
    {
        FanPolicy policy = Policy(new FanRule(Sensor.Cpu, CpuCurve));
        policy.Update(Temps(88));
        policy.Reset();
        Assert.Null(policy.Current);
    }

    [Fact]
    public void Needs_a_rule() => Assert.Throws<ArgumentException>(() => Policy());
}
