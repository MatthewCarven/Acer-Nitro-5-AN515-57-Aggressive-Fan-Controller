using System.Globalization;
using System.Management;

namespace FanController.Hardware;

/// <summary>
/// The firmware's fan interface: root\WMI, class AcerGamingFunction. These are the same calls
/// NitroSense's service makes. Needs administrator rights.
/// </summary>
public sealed class AcerGamingWmi : IFanHardware, IDisposable
{
    private readonly ManagementObject _instance;
    private readonly Lock _gate = new();

    private AcerGamingWmi(ManagementObject instance) => _instance = instance;

    public static AcerGamingWmi Open()
    {
        try
        {
            var scope = new ManagementScope(@"root\WMI");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM AcerGamingFunction"));
            foreach (ManagementObject instance in searcher.Get())
                return new AcerGamingWmi(instance);
        }
        catch (ManagementException ex)
        {
            throw new FanHardwareException($"couldn't open the Acer WMI interface: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new FanHardwareException("access denied opening the Acer WMI interface: run as administrator.", ex);
        }
        throw new FanHardwareException(@"no AcerGamingFunction instance in root\WMI: not an Acer gaming laptop, or its WMI driver is missing.");
    }

    public int ReadCpuTemperature() => ReadSensor(AcerEncoding.SensorCpuTemperature);

    public int ReadSystemTemperature() => ReadSensor(AcerEncoding.SensorSystemTemperature);

    public int ReadFanRpm(Fan fan) =>
        ReadSensor(fan == Fan.Cpu ? AcerEncoding.SensorCpuFanRpm : AcerEncoding.SensorGpuFanRpm);

    public (FanMode Cpu, FanMode Gpu) GetModes()
    {
        ulong output = Get("GetGamingFanBehavior", AcerEncoding.BothFansMask);
        return (Known(AcerEncoding.DecodeBehavior(output, Fan.Cpu)), Known(AcerEncoding.DecodeBehavior(output, Fan.Gpu)));
    }

    public void SetModes(FanMode cpu, FanMode gpu) =>
        Set("SetGamingFanBehavior", AcerEncoding.EncodeSetBehavior(cpu, gpu));

    public int GetSpeedPercent(Fan fan) =>
        AcerEncoding.DecodeSpeed(Get("GetGamingFanSpeed", AcerEncoding.SpeedIndex(fan)));

    public void SetSpeedPercent(Fan fan, int percent) =>
        Set("SetGamingFanSpeed", AcerEncoding.EncodeSetSpeed(fan, percent));

    public void Dispose() => _instance.Dispose();

    private int ReadSensor(byte sensor) =>
        AcerEncoding.SensorValue(Get("GetGamingSysInfo", AcerEncoding.SensorQuery(sensor)));

    private static FanMode Known(FanMode mode) =>
        Enum.IsDefined(mode) ? mode : throw new FanHardwareException($"the firmware reported an unknown fan mode, {(int)mode}.");

    // Getters take a UInt32 and answer a UInt64 whose low byte is the status.
    private ulong Get(string method, uint input)
    {
        ulong output = Invoke(method, input);
        byte status = AcerEncoding.Status(output);
        if (status != 0)
            throw new FanHardwareException($"{method}(0x{input:X}) returned status {status}.");
        return output;
    }

    // Setters take a UInt64 and answer a UInt32 status.
    private void Set(string method, ulong input)
    {
        ulong status = Invoke(method, input);
        if (status != 0)
            throw new FanHardwareException($"{method}(0x{input:X}) returned status {status}.");
    }

    private ulong Invoke(string method, object input)
    {
        lock (_gate)
        {
            try
            {
                using ManagementBaseObject inParams = _instance.GetMethodParameters(method);
                inParams["gmInput"] = input;
                using ManagementBaseObject outParams = _instance.InvokeMethod(method, inParams, null);
                return Convert.ToUInt64(outParams["gmOutput"], CultureInfo.InvariantCulture);
            }
            catch (ManagementException ex)
            {
                throw new FanHardwareException($"{method} failed: {ex.Message}", ex);
            }
        }
    }
}
