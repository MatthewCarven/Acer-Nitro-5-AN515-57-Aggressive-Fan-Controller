using FanController.Hardware;

namespace FanController.Tests;

/// <summary>Every vector here is a value the laptop itself gave or accepted on 2026-12-12.</summary>
public class AcerEncodingTests
{
    [Theory]
    [InlineData(AcerEncoding.SensorCpuTemperature, 0x0101u)]
    [InlineData(AcerEncoding.SensorCpuFanRpm, 0x0201u)]
    [InlineData(AcerEncoding.SensorSystemTemperature, 0x0301u)]
    [InlineData(AcerEncoding.SensorGpuFanRpm, 0x0601u)]
    public void Sensor_queries_use_the_older_encoding(byte sensor, uint expected) =>
        Assert.Equal(expected, AcerEncoding.SensorQuery(sensor));

    [Theory]
    [InlineData(0x10FB00ul, 4347)] // CPU fan, as NitroSense showed it
    [InlineData(0x143400ul, 5172)] // GPU fan
    [InlineData(0x4600ul, 70)]     // CPU temperature
    public void Sensor_values_sit_in_bits_8_to_23(ulong output, int expected)
    {
        Assert.Equal(0, AcerEncoding.Status(output));
        Assert.Equal(expected, AcerEncoding.SensorValue(output));
    }

    [Fact]
    public void A_nonzero_low_byte_is_a_failed_call() =>
        Assert.Equal(1, AcerEncoding.Status(0x3201)); // GetGamingFanSpeed(2): no such fan

    [Theory]
    [InlineData(FanMode.Auto, FanMode.Auto, 0x410009ul)]
    [InlineData(FanMode.Max, FanMode.Max, 0x820009ul)]
    [InlineData(FanMode.Custom, FanMode.Custom, 0xC30009ul)]
    [InlineData(FanMode.Custom, FanMode.Auto, 0x430009ul)]
    public void Behavior_setter_packs_both_fans(FanMode cpu, FanMode gpu, ulong expected) =>
        Assert.Equal(expected, AcerEncoding.EncodeSetBehavior(cpu, gpu));

    [Theory]
    [InlineData(0xC300ul, FanMode.Custom, FanMode.Custom)] // NitroSense's Custom
    [InlineData(0x4100ul, FanMode.Auto, FanMode.Auto)]     // after 0x410009
    public void Behavior_getter_unpacks_both_fans(ulong output, FanMode cpu, FanMode gpu)
    {
        Assert.Equal(cpu, AcerEncoding.DecodeBehavior(output, Fan.Cpu));
        Assert.Equal(gpu, AcerEncoding.DecodeBehavior(output, Fan.Gpu));
    }

    [Theory]
    [InlineData(Fan.Cpu, 80, 0x5001ul)]
    [InlineData(Fan.Gpu, 70, 0x4604ul)]
    [InlineData(Fan.Cpu, 0, 0x0001ul)]
    [InlineData(Fan.Gpu, 100, 0x6404ul)]
    public void Speed_setter_is_index_plus_percent(Fan fan, int percent, ulong expected) =>
        Assert.Equal(expected, AcerEncoding.EncodeSetSpeed(fan, percent));

    [Theory]
    [InlineData(0x3200ul, 50)]
    [InlineData(0x2800ul, 40)]
    public void Speed_getter_reads_bits_8_to_15(ulong output, int expected) =>
        Assert.Equal(expected, AcerEncoding.DecodeSpeed(output));

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Speed_outside_0_to_100_is_refused(int percent) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AcerEncoding.EncodeSetSpeed(Fan.Cpu, percent));
}
