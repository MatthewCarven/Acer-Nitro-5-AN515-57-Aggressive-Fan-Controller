namespace FanController.Hardware;

/// <summary>
/// Bit layouts of the AcerGamingFunction WMI methods on the Nitro AN515-57 (BIOS V1.20).
/// Decoded 2026-12-12 against NitroSense's own readouts and confirmed by a write test and
/// a speed sweep; see WORKLOG.md. Pure arithmetic, so it's testable without the hardware.
/// </summary>
public static class AcerEncoding
{
    // GetGamingSysInfo: input (sensor << 8) | 0x01. Output bits 0-7 are the status (0 = OK),
    // bits 8-23 the value. Linux acer-wmi's newer "| 0x02" form returns nothing on this BIOS.
    public const byte SensorCpuTemperature = 0x01;
    public const byte SensorCpuFanRpm = 0x02;
    public const byte SensorSystemTemperature = 0x03;
    public const byte SensorGpuFanRpm = 0x06;

    public static uint SensorQuery(byte sensor) => ((uint)sensor << 8) | 0x01;

    /// <summary>The status byte of a getter's output: 0 means OK.</summary>
    public static byte Status(ulong output) => (byte)(output & 0xFF);

    public static int SensorValue(ulong output) => (int)((output >> 8) & 0xFFFF);

    // GetGamingFanBehavior(mask): mask CPU 0x1, GPU 0x8. Output: CPU mode in bits 8-9,
    // GPU mode in bits 14-15. SetGamingFanBehavior(mask | modes << 16), where the modes word
    // has the CPU in bits 0-1 and the GPU in bits 6-7: all auto 0x410009, all custom 0xC30009.
    public const uint BothFansMask = 0x9;

    public static ulong EncodeSetBehavior(FanMode cpu, FanMode gpu)
    {
        ulong modes = (ulong)cpu | ((ulong)gpu << 6);
        return BothFansMask | (modes << 16);
    }

    public static FanMode DecodeBehavior(ulong output, Fan fan) =>
        (FanMode)(int)((output >> (fan == Fan.Cpu ? 8 : 14)) & 0x3);

    // GetGamingFanSpeed(index) / SetGamingFanSpeed(index | percent << 8): CPU index 1,
    // GPU index 4. The percent comes back in bits 8-15.
    public static uint SpeedIndex(Fan fan) => fan == Fan.Cpu ? 1u : 4u;

    public static ulong EncodeSetSpeed(Fan fan, int percent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(percent, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        return SpeedIndex(fan) | ((ulong)percent << 8);
    }

    public static int DecodeSpeed(ulong output) => (int)((output >> 8) & 0xFF);
}
