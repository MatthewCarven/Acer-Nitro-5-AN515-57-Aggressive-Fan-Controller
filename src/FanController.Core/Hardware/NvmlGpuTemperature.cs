using System.Runtime.InteropServices;

namespace FanController.Hardware;

/// <summary>
/// GPU temperature through NVIDIA's NVML (nvml.dll ships with the driver). The firmware's own
/// GPU sensor (0x0A01) reads 0 on this laptop.
/// Caveat: a query may wake the dGPU from its Optimus sleep, which costs battery. See TODO.md.
/// </summary>
public sealed class NvmlGpuTemperature : IGpuTemperature, IDisposable
{
    private const int Success = 0;
    private const int TemperatureGpu = 0;

    private readonly IntPtr _device;
    private bool _open = true;

    private NvmlGpuTemperature(IntPtr device) => _device = device;

    /// <summary>Opens the first NVIDIA GPU, or returns null with the reason in <paramref name="error"/>.</summary>
    public static NvmlGpuTemperature? TryOpen(out string? error)
    {
        try
        {
            int result = NativeMethods.nvmlInit_v2();
            if (result != Success)
            {
                error = $"nvmlInit failed ({result})";
                return null;
            }
            result = NativeMethods.nvmlDeviceGetHandleByIndex_v2(0, out IntPtr device);
            if (result != Success)
            {
                NativeMethods.nvmlShutdown();
                error = $"no NVIDIA GPU found ({result})";
                return null;
            }
            error = null;
            return new NvmlGpuTemperature(device);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            error = $"nvml.dll unavailable: {ex.Message}";
            return null;
        }
    }

    public int? Read()
    {
        if (!_open)
            return null;
        return NativeMethods.nvmlDeviceGetTemperature(_device, TemperatureGpu, out uint celsius) == Success
            ? (int)celsius
            : null;
    }

    public void Dispose()
    {
        if (!_open)
            return;
        _open = false;
        NativeMethods.nvmlShutdown();
    }

    private static class NativeMethods
    {
        [DllImport("nvml.dll")]
        internal static extern int nvmlInit_v2();

        [DllImport("nvml.dll")]
        internal static extern int nvmlShutdown();

        [DllImport("nvml.dll")]
        internal static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll")]
        internal static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temperature);
    }
}
