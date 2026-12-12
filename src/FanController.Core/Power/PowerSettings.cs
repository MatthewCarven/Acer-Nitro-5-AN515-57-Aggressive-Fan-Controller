using System.Runtime.InteropServices;

namespace FanController.Power;

/// <summary>The power plan's "processor performance boost mode": what the turbo cap switches.</summary>
public interface IPowerSettings
{
    Guid GetActiveScheme();

    /// <summary>Boost mode on AC and on battery (DC): 0 Disabled, 1 Enabled, 2 Aggressive, ...</summary>
    (uint Ac, uint Dc) ReadBoostMode(Guid scheme);

    void WriteBoostMode(Guid scheme, uint ac, uint dc);

    /// <summary>Re-applies a scheme. A change to the active scheme takes effect only once it's re-applied.</summary>
    void Activate(Guid scheme);
}

/// <summary>
/// Windows' power plans, through powrprof.dll. The boost-mode setting is hidden from the
/// Control Panel, but reads and writes work all the same (`powercfg /qh` shows it).
/// </summary>
public sealed class WindowsPowerSettings : IPowerSettings
{
    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid PerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");

    public Guid GetActiveScheme()
    {
        Check(NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr scheme), "PowerGetActiveScheme");
        try
        {
            return Marshal.PtrToStructure<Guid>(scheme);
        }
        finally
        {
            NativeMethods.LocalFree(scheme);
        }
    }

    public (uint Ac, uint Dc) ReadBoostMode(Guid scheme)
    {
        Guid sub = SubProcessor, setting = PerfBoostMode;
        Check(NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint ac), "PowerReadACValueIndex");
        Check(NativeMethods.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint dc), "PowerReadDCValueIndex");
        return (ac, dc);
    }

    public void WriteBoostMode(Guid scheme, uint ac, uint dc)
    {
        Guid sub = SubProcessor, setting = PerfBoostMode;
        Check(NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, ac), "PowerWriteACValueIndex");
        Check(NativeMethods.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dc), "PowerWriteDCValueIndex");
    }

    public void Activate(Guid scheme) =>
        Check(NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref scheme), "PowerSetActiveScheme");

    private static void Check(uint result, string call)
    {
        if (result != 0)
            throw new InvalidOperationException($"{call} failed with error {result}.");
    }

    private static class NativeMethods
    {
        [DllImport("powrprof.dll")]
        internal static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll")]
        internal static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);

        [DllImport("powrprof.dll")]
        internal static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);

        [DllImport("powrprof.dll")]
        internal static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, uint value);

        [DllImport("powrprof.dll")]
        internal static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, uint value);

        [DllImport("powrprof.dll")]
        internal static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid scheme);

        [DllImport("kernel32.dll")]
        internal static extern IntPtr LocalFree(IntPtr memory);
    }
}
