using FanController.Control;

namespace FanController.Tray;

/// <summary>
/// fantray: fanctl's control loop behind a notification-area icon.
/// usage: fantray [--config &lt;file&gt;] [--dry-run]
/// The config defaults to fan.config beside fantray.exe (the built-in defaults if there's none).
/// "Start with Windows" in its menu (or 'fanctl startup on') makes it start at every sign-in.
/// --dry-run reads the sensors and shows everything, but writes nothing, so it can sit beside a
/// running 'fanctl run'.
/// </summary>
internal static class Program
{
    private const string Title = "fantray";

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool dryRun = args.Contains("--dry-run");
        string? givenConfig = OptionValue(args, "--config");
        string configPath = Path.GetFullPath(givenConfig ?? Path.Combine(AppContext.BaseDirectory, "fan.config"));
        // A start with Windows runs the same setup: the same config, if one was named.
        string[] startupArgs = givenConfig is null ? [] : ["--config", configPath];
        string stateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanController");
        var log = new FileLog(Path.Combine(stateDir, dryRun ? "fantray-dry-run.log" : "fantray.log"));

        // One icon at a time (a dry run may sit beside a real one).
        using var instance = new Mutex(false, @"Global\FanController.Tray" + (dryRun ? ".DryRun" : ""));
        if (!Take(instance))
            return Fail("fantray is already running: look for its icon in the notification area (it may be in the overflow, under the ^).");

        // One fan driver at a time. A dry run writes nothing, so it needs no lock.
        using ControlLock? control = dryRun ? null : ControlLock.TryAcquire();
        if (!dryRun && control is null)
            return Fail("Something else is already driving the fans ('fanctl run', most likely). Stop it, then start fantray again.");

        // A bug in a menu handler is logged, not fatal: the fans stay under control.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => log.Write($"unexpected: {e.Exception}");

        // Above normal, so a full all-core load can't starve the fan loop. It sleeps nearly all
        // the time, so it costs the load nothing.
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            me.PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            log.Write($"couldn't raise the priority: {ex.Message}");
        }

        TrayContext context;
        try
        {
            context = new TrayContext(configPath, dryRun, log, startupArgs);
        }
        catch (Exception ex)
        {
            log.Write($"couldn't start: {ex}");
            return Fail($"fantray couldn't start:\n\n{ex.Message}");
        }
        using (context)
            Application.Run(context);
        return 0;
    }

    private static bool Take(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true; // the last one died without letting go
        }
    }

    private static int Fail(string message)
    {
        MessageBox.Show(message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return 1;
    }

    private static string? OptionValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
