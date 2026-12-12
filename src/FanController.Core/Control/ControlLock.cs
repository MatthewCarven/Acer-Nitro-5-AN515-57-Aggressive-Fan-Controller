namespace FanController.Control;

/// <summary>
/// Only one program drives the fans at a time: 'fanctl run' and the tray app both take this
/// before writing anything, so two control loops never fight over the firmware. A process
/// that dies holding it frees it (the OS abandons the mutex). Dispose on the thread that took it.
/// </summary>
public sealed class ControlLock : IDisposable
{
    public const string DefaultName = @"Global\FanController.Control";

    private readonly Mutex _mutex;
    private bool _disposed;

    private ControlLock(Mutex mutex) => _mutex = mutex;

    /// <summary>The lock, or null if another program holds it.</summary>
    public static ControlLock? TryAcquire(string name = DefaultName)
    {
        var mutex = new Mutex(false, name);
        try
        {
            if (!mutex.WaitOne(0))
            {
                mutex.Dispose();
                return null;
            }
        }
        catch (AbandonedMutexException)
        {
            // Whoever held it died without letting go; it's ours now.
        }
        return new ControlLock(mutex);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
