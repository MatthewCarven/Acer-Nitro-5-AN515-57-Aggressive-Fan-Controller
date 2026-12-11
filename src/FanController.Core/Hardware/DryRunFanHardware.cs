namespace FanController.Hardware;

/// <summary>
/// Reads go to the real hardware. Writes are only logged, and are kept in a pretend state that
/// the getters report back, so a dry run behaves like the real loop without touching the fans.
/// </summary>
public sealed class DryRunFanHardware(IFanHardware inner, Action<string> log) : IFanHardware
{
    private (FanMode Cpu, FanMode Gpu)? _modes;
    private readonly Dictionary<Fan, int> _speeds = [];

    public int ReadCpuTemperature() => inner.ReadCpuTemperature();

    public int ReadSystemTemperature() => inner.ReadSystemTemperature();

    public int ReadFanRpm(Fan fan) => inner.ReadFanRpm(fan);

    public (FanMode Cpu, FanMode Gpu) GetModes() => _modes ?? inner.GetModes();

    public void SetModes(FanMode cpu, FanMode gpu)
    {
        _modes = (cpu, gpu);
        log($"[dry run] would set modes: CPU fan {cpu}, GPU fan {gpu}");
    }

    public int GetSpeedPercent(Fan fan) => _speeds.TryGetValue(fan, out int percent) ? percent : inner.GetSpeedPercent(fan);

    public void SetSpeedPercent(Fan fan, int percent)
    {
        _speeds[fan] = percent;
        log($"[dry run] would set the {fan} fan to {percent}%");
    }
}
