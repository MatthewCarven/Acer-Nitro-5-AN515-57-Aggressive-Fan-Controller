namespace FanController.Hardware;

/// <summary>The laptop's fan controls and sensors, as the firmware exposes them.</summary>
public interface IFanHardware
{
    /// <summary>CPU temperature, °C. Noisy: it can jump 10 °C from one second to the next.</summary>
    int ReadCpuTemperature();

    /// <summary>The firmware's second temperature sensor, °C (it runs warmer than the CPU at idle).</summary>
    int ReadSystemTemperature();

    int ReadFanRpm(Fan fan);

    (FanMode Cpu, FanMode Gpu) GetModes();

    void SetModes(FanMode cpu, FanMode gpu);

    /// <summary>The stored custom percent. The firmware keeps it while the fan is on auto.</summary>
    int GetSpeedPercent(Fan fan);

    void SetSpeedPercent(Fan fan, int percent);
}

public interface IGpuTemperature
{
    /// <summary>The GPU's temperature in °C, or null when it can't be read.</summary>
    int? Read();
}
