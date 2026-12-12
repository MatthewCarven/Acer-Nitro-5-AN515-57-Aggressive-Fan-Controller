using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace FanController.Cli;

/// <summary>
/// Console output on a thread of its own, so a console that stops taking text can't stall the
/// fan loop. Examples: a selection in a classic console window with QuickEdit on, or a paused
/// terminal. Once 1,000 lines are waiting, new ones are dropped and counted instead of queued.
/// </summary>
internal sealed class ConsoleOutput : IDisposable
{
    private readonly BlockingCollection<string> _lines = new(boundedCapacity: 1000);
    private readonly Thread _writer;
    private int _dropped;

    public ConsoleOutput()
    {
        _writer = new Thread(Write) { IsBackground = true, Name = "console output" };
        _writer.Start();
    }

    public void WriteLine(string line)
    {
        try
        {
            if (!_lines.TryAdd(line))
                Interlocked.Increment(ref _dropped);
        }
        catch (InvalidOperationException)
        {
            // After Dispose (a late signal handler, say): write it directly.
            Console.WriteLine(line);
        }
    }

    public void Dispose()
    {
        _lines.CompleteAdding();
        // A stalled console mustn't hold up the exit (or the fans' hand-back before it).
        _writer.Join(TimeSpan.FromSeconds(2));
    }

    private void Write()
    {
        foreach (string line in _lines.GetConsumingEnumerable())
        {
            int dropped = Interlocked.Exchange(ref _dropped, 0);
            if (dropped > 0)
                Console.WriteLine($"   ({dropped} lines dropped while the console wasn't taking output)");
            Console.WriteLine(line);
        }
    }
}

/// <summary>
/// QuickEdit lets a click in a classic console window start a selection, which pauses every
/// write to that console until it's cleared. Windows Terminal doesn't do this; conhost does.
/// </summary>
internal static class QuickEdit
{
    private const int StdInputHandle = -10;
    private const uint EnableQuickEditMode = 0x0040;
    private const uint EnableExtendedFlags = 0x0080;

    /// <summary>Turns QuickEdit off for this console. Disposing the result puts it back.</summary>
    public static IDisposable? Disable()
    {
        IntPtr input = GetStdHandle(StdInputHandle);
        if (input == IntPtr.Zero || input == new IntPtr(-1) || !GetConsoleMode(input, out uint mode))
            return null;
        if ((mode & EnableQuickEditMode) == 0)
            return null;
        if (!SetConsoleMode(input, (mode & ~EnableQuickEditMode) | EnableExtendedFlags))
            return null;
        return new Restore(input, mode);
    }

    private sealed class Restore(IntPtr input, uint mode) : IDisposable
    {
        public void Dispose() => SetConsoleMode(input, mode);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr handle, uint mode);
}
