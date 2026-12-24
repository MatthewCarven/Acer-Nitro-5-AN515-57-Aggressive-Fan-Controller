using FanController.Control;
using FanController.Hardware;
using FanController.Power;

namespace FanController.Tests;

public class FanControlLoopTests
{
    private sealed class FakeHardware : IFanHardware
    {
        public int CpuTemperature { get; set; } = 60;
        public int SystemTemperature { get; set; } = 70;
        public Exception? ReadFailure { get; set; }
        public Exception? WriteFailure { get; set; }
        public Exception? AnyModeWriteFailure { get; set; } // even handing back to auto
        public (FanMode Cpu, FanMode Gpu) Modes { get; set; } = (FanMode.Auto, FanMode.Auto);
        public Dictionary<Fan, int> Speeds { get; } = new() { [Fan.Cpu] = 50, [Fan.Gpu] = 40 };
        public List<string> Writes { get; } = [];
        public int ModeReads { get; private set; }

        public int ReadCpuTemperature() => ReadFailure is { } e ? throw e : CpuTemperature;
        public int ReadSystemTemperature() => SystemTemperature;
        public int ReadFanRpm(Fan fan) => 3448;
        public (FanMode Cpu, FanMode Gpu) GetModes()
        {
            ModeReads++;
            return Modes;
        }
        public int GetSpeedPercent(Fan fan) => Speeds[fan];

        public void SetModes(FanMode cpu, FanMode gpu)
        {
            if (AnyModeWriteFailure is { } any)
                throw any;
            if (WriteFailure is { } e && cpu != FanMode.Auto)
                throw e;
            Modes = (cpu, gpu);
            Writes.Add($"modes {cpu}/{gpu}");
        }

        public void SetSpeedPercent(Fan fan, int percent)
        {
            if (WriteFailure is { } e)
                throw e;
            Speeds[fan] = percent;
            Writes.Add($"speed {fan} {percent}");
        }
    }

    private sealed class FakeGpu : IGpuTemperature
    {
        public int? Celsius { get; set; } = 55;
        public int? Read() => Celsius;
    }

    private readonly FakeHardware _hardware = new();
    private readonly FakeGpu _gpu = new();
    private readonly List<string> _log = [];
    private readonly FanControlLoop _loop;

    public FanControlLoopTests() => _loop = Loop(medianWindow: 1);

    // Smoothing 1 and a window of 1: no filtering, so each tick sees the reading as it is.
    private FanControlLoop Loop(int medianWindow, int startupIgnoreTicks = 0, int modeCheckTicks = FanControlLoop.DefaultModeCheckTicks)
    {
        var cpuFan = new FanPolicy(Fan.Cpu, [new FanRule(Sensor.Cpu, new FanCurve([new(80, 40), new(90, 100)]))], 4);
        var gpuFan = new FanPolicy(Fan.Gpu, [new FanRule(Sensor.Gpu, new FanCurve([new(70, 40), new(80, 100)]))], 4);
        return new FanControlLoop(_hardware, _gpu, cpuFan, gpuFan, smoothing: 1, medianWindow: medianWindow,
            startupIgnoreTicks: startupIgnoreTicks, log: _log.Add, modeCheckTicks: modeCheckTicks);
    }

    private sealed class FakeTurbo : ITurboControl
    {
        public int Caps { get; private set; }
        public int Restores { get; private set; }
        public bool IsCapped { get; private set; }
        public void Cap() { Caps++; IsCapped = true; }
        public void Restore() { Restores++; IsCapped = false; }
    }

    private FanControlLoop LoopWithTurbo(FakeTurbo turbo)
    {
        var cpuFan = new FanPolicy(Fan.Cpu, [new FanRule(Sensor.Cpu, new FanCurve([new(80, 40), new(90, 100)]))], 4);
        var gpuFan = new FanPolicy(Fan.Gpu, [new FanRule(Sensor.Gpu, new FanCurve([new(70, 40), new(80, 100)]))], 4);
        var guard = new TurboGuard(triggerC: 95, triggerTicks: 2, releaseC: 85, releaseTicks: 2);
        return new FanControlLoop(_hardware, _gpu, cpuFan, gpuFan, smoothing: 1, log: _log.Add, turboGuard: guard, turbo: turbo);
    }

    [Fact]
    public void Max_mode_runs_both_fans_at_100_whatever_the_curves_say()
    {
        _hardware.CpuTemperature = 60; // below both curves: they'd say auto
        _loop.Mode = ControlMode.Max;
        TickResult r = _loop.Tick();
        Assert.Equal((100, 100), (r.CpuPercent, r.GpuPercent));
        Assert.Equal((FanMode.Custom, FanMode.Custom), _hardware.Modes);
        Assert.Equal(100, _hardware.Speeds[Fan.Cpu]);
        Assert.Equal(100, _hardware.Speeds[Fan.Gpu]);
    }

    [Theory]
    [InlineData(60, 55, 65, 65)]   // both curves would leave their fan on auto
    [InlineData(82, 72, 65, 65)]   // both ask for 52%
    [InlineData(88, 55, 88, 65)]   // each fan on its own: the CPU's curve is above the minimum
    [InlineData(60, 78, 65, 88)]
    [InlineData(95, 85, 100, 100)]
    public void With_the_minimum_each_fan_follows_its_curve_but_never_under_65(int cpuC, int gpuC, int cpuFan, int gpuFan)
    {
        _hardware.CpuTemperature = cpuC;
        _gpu.Celsius = gpuC;
        _loop.Mode = ControlMode.CurvesWithMinimum;

        TickResult r = _loop.Tick();

        Assert.Equal((cpuFan, gpuFan), (r.CpuPercent, r.GpuPercent));
        Assert.Equal((FanMode.Custom, FanMode.Custom), _hardware.Modes);
        Assert.Equal((cpuFan, gpuFan), (_hardware.Speeds[Fan.Cpu], _hardware.Speeds[Fan.Gpu]));
    }

    [Fact]
    public void The_minimum_holds_for_the_gpu_fan_when_the_gpu_cannot_be_read()
    {
        _gpu.Celsius = null;
        _loop.Mode = ControlMode.CurvesWithMinimum;
        Assert.Equal(65, _loop.Tick().GpuPercent);
        Assert.Equal((FanMode.Custom, FanMode.Custom), _hardware.Modes);
    }

    [Fact]
    public void Cooling_down_under_the_minimum_writes_nothing_more()
    {
        _hardware.CpuTemperature = 82;
        _loop.Mode = ControlMode.CurvesWithMinimum;
        _loop.Tick();
        _hardware.Writes.Clear();
        foreach (int c in new[] { 79, 70, 45, 81, 60 }) // on plain curves this goes to auto and back
        {
            _hardware.CpuTemperature = c;
            _loop.Tick();
        }
        Assert.Empty(_hardware.Writes);
    }

    [Fact]
    public void Leaving_the_minimum_the_plain_curves_take_over()
    {
        _loop.Mode = ControlMode.CurvesWithMinimum;
        _loop.Tick();
        _loop.Mode = ControlMode.Curves;
        TickResult r = _loop.Tick();
        Assert.Equal((null, null), (r.CpuPercent, r.GpuPercent));
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void With_the_minimum_a_failed_sensor_still_hands_the_fans_back()
    {
        _loop.Mode = ControlMode.CurvesWithMinimum;
        _loop.Tick();
        _hardware.ReadFailure = new FanHardwareException("no");
        Assert.NotNull(_loop.Tick().Error);
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void The_heat_guard_overrides_the_minimum()
    {
        FanControlLoop loop = LoopWithTurbo(new FakeTurbo());
        loop.Mode = ControlMode.CurvesWithMinimum;
        _hardware.CpuTemperature = 96;
        TickResult r = loop.Tick();
        for (int i = 0; i < 10 && !r.TurboCapped; i++)
            r = loop.Tick();
        Assert.True(r.TurboCapped);
        Assert.Equal((100, 100), (r.CpuPercent, r.GpuPercent));
    }

    [Fact]
    public void Firmware_auto_mode_hands_both_fans_to_the_firmware_but_keeps_reading()
    {
        _hardware.CpuTemperature = 88;
        _gpu.Celsius = 78;
        _loop.Tick();
        Assert.Equal((FanMode.Custom, FanMode.Custom), _hardware.Modes);

        _loop.Mode = ControlMode.FirmwareAuto;
        TickResult r = _loop.Tick();
        Assert.Equal((null, null), (r.CpuPercent, r.GpuPercent));
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
        Assert.Equal(88, r.Temperatures[Sensor.Cpu]);
    }

    [Fact]
    public void Back_to_curves_the_curves_take_over_again()
    {
        _hardware.CpuTemperature = 85;
        _loop.Mode = ControlMode.Max;
        _loop.Tick();
        _loop.Mode = ControlMode.Curves;
        TickResult r = _loop.Tick();
        Assert.Equal(70, r.CpuPercent); // 85 °C on the 80→40, 90→100 curve
        Assert.Equal(70, _hardware.Speeds[Fan.Cpu]);
    }

    [Fact]
    public void The_heat_guard_overrides_firmware_auto()
    {
        var turbo = new FakeTurbo();
        FanControlLoop loop = LoopWithTurbo(turbo);
        loop.Mode = ControlMode.FirmwareAuto;
        _hardware.CpuTemperature = 96;
        loop.Tick();
        TickResult r = loop.Tick();
        Assert.True(r.TurboCapped);
        Assert.Equal((100, 100), (r.CpuPercent, r.GpuPercent));
        Assert.Equal((FanMode.Custom, FanMode.Custom), _hardware.Modes);
    }

    [Fact]
    public void At_95_degrees_turbo_goes_off_and_both_fans_go_to_100()
    {
        var turbo = new FakeTurbo();
        FanControlLoop loop = LoopWithTurbo(turbo);
        _hardware.CpuTemperature = 96;
        Assert.False(loop.Tick().TurboCapped); // one tick isn't enough
        TickResult capped = loop.Tick();
        Assert.True(capped.TurboCapped);
        Assert.Equal(100, capped.CpuPercent);
        Assert.Equal(100, capped.GpuPercent); // the GPU itself is cool (55 °C)
        Assert.Equal((FanMode.Custom, FanMode.Custom), _hardware.Modes);
        Assert.Equal(100, _hardware.Speeds[Fan.Gpu]);
        Assert.True(turbo.IsCapped);

        loop.Tick();
        Assert.Equal(2, turbo.Caps); // asked every tick, to catch a power plan switched since
    }

    [Fact]
    public void Turbo_comes_back_once_cool_and_the_fans_follow_their_curves_again()
    {
        var turbo = new FakeTurbo();
        FanControlLoop loop = LoopWithTurbo(turbo);
        _hardware.CpuTemperature = 96;
        loop.Tick();
        loop.Tick();
        _hardware.CpuTemperature = 70;
        Assert.True(loop.Tick().TurboCapped);
        TickResult released = loop.Tick();
        Assert.False(released.TurboCapped);
        Assert.Equal(1, turbo.Restores);
        Assert.NotEqual(100, released.GpuPercent);
        Assert.Contains(_log, l => l.Contains("turbo back on"));
    }

    [Fact]
    public void Stopping_fanctl_while_capped_puts_turbo_back()
    {
        var turbo = new FakeTurbo();
        FanControlLoop loop = LoopWithTurbo(turbo);
        _hardware.CpuTemperature = 96;
        loop.Tick();
        loop.Tick();
        loop.Release();
        Assert.False(turbo.IsCapped);
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void A_sensor_failure_while_capped_leaves_turbo_off()
    {
        var turbo = new FakeTurbo();
        FanControlLoop loop = LoopWithTurbo(turbo);
        _hardware.CpuTemperature = 96;
        loop.Tick();
        loop.Tick();
        _hardware.ReadFailure = new FanHardwareException("GetGamingSysInfo returned status 1.");
        loop.Tick();
        Assert.True(turbo.IsCapped); // no reading is no reason to switch turbo back on
        Assert.Equal(0, turbo.Restores);
    }

    [Fact]
    public void A_guard_needs_a_turbo_control_and_the_other_way_round()
    {
        var cpuFan = new FanPolicy(Fan.Cpu, [new FanRule(Sensor.Cpu, new FanCurve([new(80, 40)]))], 4);
        var gpuFan = new FanPolicy(Fan.Gpu, [new FanRule(Sensor.Gpu, new FanCurve([new(70, 40)]))], 4);
        Assert.Throws<ArgumentException>(() => new FanControlLoop(_hardware, _gpu, cpuFan, gpuFan, 1, turbo: new FakeTurbo()));
        Assert.Throws<ArgumentException>(() => new FanControlLoop(_hardware, _gpu, cpuFan, gpuFan, 1, turboGuard: new TurboGuard(95, 1, 85, 1)));
    }

    [Fact]
    public void Ignores_the_startup_spike_entirely()
    {
        // fanctl's own start: 85, 85, 79, then back to normal. With 3 ticks ignored and a
        // window of 3, the spike never enters the filter at all.
        FanControlLoop loop = Loop(medianWindow: 3, startupIgnoreTicks: 3);
        var results = new List<TickResult>();
        foreach (int celsius in new[] { 85, 85, 79, 66, 65, 66 })
        {
            _hardware.CpuTemperature = celsius;
            results.Add(loop.Tick());
        }
        Assert.All(results.Take(5), r => Assert.True(r.WarmingUp)); // 3 ignored + 2 filling the window
        Assert.False(results[5].WarmingUp);
        Assert.Equal(66, results[5].Temperatures[Sensor.Cpu]);
        Assert.Empty(_hardware.Writes);
    }

    [Fact]
    public void A_broken_sensor_fails_safe_even_during_the_startup_ignore()
    {
        FanControlLoop loop = Loop(medianWindow: 1, startupIgnoreTicks: 5);
        _hardware.Modes = (FanMode.Custom, FanMode.Custom); // left behind by something else
        _hardware.CpuTemperature = 0;
        TickResult result = loop.Tick();
        Assert.Contains("implausible", result.Error);
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void Leaves_the_fans_alone_while_warming_up()
    {
        FanControlLoop loop = Loop(medianWindow: 3);
        _hardware.CpuTemperature = 85; // fanctl's own startup spike
        TickResult first = loop.Tick();
        TickResult second = loop.Tick();
        Assert.True(first.WarmingUp);
        Assert.True(second.WarmingUp);
        Assert.Equal(85, first.CpuTemperatureRaw);
        Assert.Empty(_hardware.Writes);

        _hardware.CpuTemperature = 70; // window 85, 85, 70: median 85, a real reading now
        TickResult third = loop.Tick();
        Assert.False(third.WarmingUp);
        Assert.Equal(70, third.CpuPercent);
    }

    [Fact]
    public void A_short_spike_never_reaches_the_fans()
    {
        FanControlLoop loop = Loop(medianWindow: 5);
        foreach (int celsius in new[] { 70, 70, 70, 70, 70, 89, 89, 70, 70 })
        {
            _hardware.CpuTemperature = celsius;
            loop.Tick();
        }
        Assert.Empty(_hardware.Writes);
    }

    [Fact]
    public void Cool_and_already_on_auto_writes_nothing()
    {
        TickResult result = _loop.Tick();
        Assert.Empty(_hardware.Writes);
        Assert.Null(result.CpuPercent);
        Assert.Null(result.Error);
        Assert.Equal(60, result.Temperatures[Sensor.Cpu]);
        Assert.Equal(55, result.Temperatures[Sensor.Gpu]);
        Assert.Equal(70, result.Temperatures[Sensor.System]);
    }

    [Fact]
    public void Hot_cpu_sets_the_speed_before_the_mode()
    {
        _hardware.CpuTemperature = 85;
        TickResult result = _loop.Tick();
        Assert.Equal(["speed Cpu 70", "modes Custom/Auto"], _hardware.Writes);
        Assert.Equal(70, result.CpuPercent);
        Assert.Null(result.GpuPercent);
    }

    [Fact]
    public void A_steady_state_is_not_written_again()
    {
        _hardware.CpuTemperature = 85;
        _loop.Tick();
        _hardware.Writes.Clear();
        _loop.Tick();
        Assert.Empty(_hardware.Writes);
    }

    [Fact]
    public void Notices_and_undoes_a_change_behind_its_back()
    {
        _hardware.CpuTemperature = 85;
        _loop.Tick();
        _hardware.Writes.Clear();

        _hardware.Modes = (FanMode.Auto, FanMode.Auto); // NitroSense, say
        _hardware.Speeds[Fan.Cpu] = 30;
        _loop.Tick();

        Assert.Equal(["speed Cpu 70", "modes Custom/Auto"], _hardware.Writes);
        Assert.Contains(_log, line => line.Contains("speed changed behind our back"));
        Assert.Contains(_log, line => line.Contains("modes changed behind our back"));
    }

    // Each read of the modes stops every core for about 5.8 ms. Matthew's USB mic was skipping.
    [Fact]
    public void The_fan_modes_are_not_read_every_tick()
    {
        for (int i = 0; i < 100; i++)
        {
            _hardware.CpuTemperature = 70 + i % 25; // on and off the curve, so the modes change too
            _loop.Tick();
        }
        Assert.True(_hardware.Writes.Count(w => w.StartsWith("modes")) > 2);
        Assert.Equal(1, _hardware.ModeReads);
    }

    [Fact]
    public void Changed_modes_alone_are_noticed_at_the_next_check()
    {
        FanControlLoop loop = Loop(medianWindow: 1, modeCheckTicks: 5);
        _hardware.CpuTemperature = 85;
        loop.Tick();
        _hardware.Modes = (FanMode.Auto, FanMode.Auto);
        for (int i = 0; i < 4; i++)
            loop.Tick();
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
        loop.Tick();
        Assert.Equal((FanMode.Custom, FanMode.Auto), _hardware.Modes);
        Assert.Contains(_log, line => line.Contains("modes changed behind our back"));
        Assert.Equal(2, _hardware.ModeReads);
    }

    [Fact]
    public void RecheckModes_looks_on_the_next_tick_once()
    {
        _hardware.CpuTemperature = 85;
        _loop.Tick();
        _hardware.Modes = (FanMode.Auto, FanMode.Auto); // the firmware, after a sleep
        _loop.RecheckModes();
        _loop.Tick();
        Assert.Equal((FanMode.Custom, FanMode.Auto), _hardware.Modes);
        _loop.Tick();
        Assert.Equal(2, _hardware.ModeReads);
    }

    [Fact]
    public void While_the_guard_holds_turbo_off_the_modes_are_checked_every_tick()
    {
        FanControlLoop loop = LoopWithTurbo(new FakeTurbo());
        _hardware.CpuTemperature = 96;
        loop.Tick();
        Assert.True(loop.Tick().TurboCapped);
        _hardware.Modes = (FanMode.Auto, FanMode.Auto);
        loop.Tick();
        Assert.Equal((FanMode.Custom, FanMode.Custom), _hardware.Modes);
    }

    [Fact]
    public void A_failed_hand_back_to_auto_is_not_taken_as_done()
    {
        _hardware.CpuTemperature = 85;
        _loop.Tick();
        Assert.Equal((FanMode.Custom, FanMode.Auto), _hardware.Modes);

        _hardware.ReadFailure = new FanHardwareException("no sensor");
        _hardware.AnyModeWriteFailure = new FanHardwareException("no writes either");
        _loop.Tick();

        // Both work again, and it's cool: the fan must really go back to auto.
        _hardware.ReadFailure = null;
        _hardware.AnyModeWriteFailure = null;
        _hardware.CpuTemperature = 60;
        Assert.Null(_loop.Tick().Error);
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void A_failed_sensor_hands_the_fans_back_to_auto_once()
    {
        _hardware.CpuTemperature = 85;
        _loop.Tick();
        _hardware.Writes.Clear();

        _hardware.ReadFailure = new FanHardwareException("GetGamingSysInfo returned status 1.");
        TickResult first = _loop.Tick();
        TickResult second = _loop.Tick();

        Assert.Contains("sensor read failed", first.Error);
        Assert.NotNull(second.Error);
        Assert.Equal(["modes Auto/Auto"], _hardware.Writes);
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public void An_implausible_cpu_reading_counts_as_a_failure(int celsius)
    {
        _hardware.Modes = (FanMode.Custom, FanMode.Custom);
        _hardware.CpuTemperature = celsius;
        TickResult result = _loop.Tick();
        Assert.Contains("implausible", result.Error);
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void A_failed_write_hands_the_fans_back_to_auto()
    {
        _hardware.Modes = (FanMode.Custom, FanMode.Custom);
        _hardware.CpuTemperature = 85;
        _hardware.WriteFailure = new FanHardwareException("SetGamingFanSpeed returned status 1.");
        TickResult result = _loop.Tick();
        Assert.Contains("couldn't set the fans", result.Error);
        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void Recovers_after_a_failure()
    {
        _hardware.ReadFailure = new FanHardwareException("boom");
        _loop.Tick();
        _hardware.ReadFailure = null;
        _hardware.CpuTemperature = 85;
        TickResult result = _loop.Tick();
        Assert.Null(result.Error);
        Assert.Equal(70, result.CpuPercent);
        Assert.Equal((FanMode.Custom, FanMode.Auto), _hardware.Modes);
    }

    [Fact]
    public void Gpu_fan_follows_the_gpu_and_goes_to_auto_when_it_cannot_be_read()
    {
        _gpu.Celsius = 75;
        Assert.Equal(70, _loop.Tick().GpuPercent);
        _gpu.Celsius = null; // asleep, or NVML gone
        TickResult result = _loop.Tick();
        Assert.Null(result.GpuPercent);
        Assert.False(result.Temperatures.ContainsKey(Sensor.Gpu));
        Assert.Equal(FanMode.Auto, _hardware.Modes.Gpu);
    }

    [Fact]
    public void Release_hands_back_to_auto_and_stops_the_loop()
    {
        _hardware.CpuTemperature = 85;
        _loop.Tick();
        _loop.Release();
        _hardware.Writes.Clear();

        TickResult after = _loop.Tick();
        _loop.Release();

        Assert.Equal((FanMode.Auto, FanMode.Auto), _hardware.Modes);
        Assert.Equal("stopped", after.Error);
        Assert.Empty(_hardware.Writes);
    }
}
