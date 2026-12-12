using System.Diagnostics;
using System.Text.Json;
using FanController.Config;
using FanController.Control;
using FanController.Display;
using FanController.Hardware;
using FanController.Power;
using Microsoft.Win32;

namespace FanController.Tray;

/// <summary>What the loop thread hands the UI after each tick.</summary>
internal sealed record Snapshot(TickResult Result, TurboStatus? Turbo);

/// <summary>
/// The tray app: the fan loop on a thread of its own, so a busy or hung UI can't stall it, and a
/// notification-area icon showing the CPU temperature, with a tooltip and a menu. Every way out
/// hands the fans back to the firmware's auto and lets go of the guard's turbo cap.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly string _configPath;
    private readonly bool _dryRun;
    private readonly FileLog _log;
    private readonly AcerGamingWmi _wmi;
    private readonly IFanHardware _hardware;
    private readonly WindowsPowerSettings _power = new();
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _tempsLine = InfoLine();
    private readonly ToolStripMenuItem _fansLine = InfoLine();
    private readonly ToolStripMenuItem _turboLine = InfoLine();
    private readonly ToolStripMenuItem _curves;
    private readonly ToolStripMenuItem _firmwareAuto;
    private readonly ToolStripMenuItem _max;
    private readonly ToolStripMenuItem _turbo;
    private readonly SynchronizationContext _ui;
    private readonly Lock _loopGate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private NvmlGpuTemperature? _gpu;
    private FanConfig _config;
    private FanControlLoop _loop;
    private ControlMode _mode = ControlMode.Curves;
    private Snapshot? _latest;
    private int _postPending;
    private Snapshot? _shown;
    private IntPtr _iconHandle;
    private string _iconKey = "";
    private DateTime _nextStatusLog = DateTime.MinValue;
    private bool _exiting;

    public TrayContext(string configPath, bool dryRun, FileLog log)
    {
        _configPath = configPath;
        _dryRun = dryRun;
        _log = log;
        _config = LoadConfig();
        _wmi = AcerGamingWmi.Open();
        _hardware = dryRun ? new DryRunFanHardware(_wmi, _log.Write) : _wmi;
        OpenGpuIfWanted();
        _loop = NewLoop();

        _curves = new ToolStripMenuItem("Fans: &curves (fan.config)", null, (_, _) => SetMode(ControlMode.Curves));
        _firmwareAuto = new ToolStripMenuItem("Fans: &firmware auto", null, (_, _) => SetMode(ControlMode.FirmwareAuto));
        _max = new ToolStripMenuItem("Fans: &max (100%)", null, (_, _) => SetMode(ControlMode.Max));
        _turbo = new ToolStripMenuItem("&Turbo boost", null, (_, _) => ToggleTurbo()) { Checked = true };
        _menu = new ContextMenuStrip();
        _menu.Items.AddRange(
        [
            _tempsLine, _fansLine, _turboLine,
            new ToolStripSeparator(),
            _curves, _firmwareAuto, _max,
            new ToolStripSeparator(),
            _turbo,
            new ToolStripSeparator(),
            new ToolStripMenuItem("&Open config", null, (_, _) => OpenConfig()),
            new ToolStripMenuItem("&Reload config", null, (_, _) => ReloadConfig()),
            new ToolStripMenuItem("Open &log", null, (_, _) => OpenInNotepad(_log.Path)),
            new ToolStripSeparator(),
            new ToolStripMenuItem("E&xit (fans back to auto)", null, (_, _) => Exit()),
        ]);
        UpdateModeChecks();
        // Creating the menu (a control) installed the WinForms context; ticks are posted through it.
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _icon = new NotifyIcon { ContextMenuStrip = _menu, Text = "fantray: starting", Visible = true };
        Show(null);

        SystemEvents.SessionEnded += OnSessionEnded;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        _log.Write($"fantray started{(dryRun ? " (dry run: nothing is written)" : "")}; config: " +
            (File.Exists(configPath) ? configPath : $"the defaults (there's no {configPath})"));

        _thread = new Thread(RunLoop) { IsBackground = true, Name = "fan loop" };
        _thread.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnded -= OnSessionEnded;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            _stop.Cancel();
            _thread.Join(TimeSpan.FromSeconds(5));
            ReleaseFans(); // in case nothing else did
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
            TrayIconPainter.Destroy(_iconHandle);
            _gpu?.Dispose();
            _wmi.Dispose();
            _stop.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---- the loop thread ----

    private void RunLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            int interval = 1000;
            try
            {
                TickResult result;
                lock (_loopGate)
                {
                    interval = _config.IntervalMs;
                    result = _loop.Tick();
                }
                Publish(new Snapshot(result, ReadTurbo()));
            }
            catch (Exception ex)
            {
                // Tick catches its own failures; this is anything else, and the loop must go on.
                _log.Write($"loop: {ex.Message}");
            }
            _stop.Token.WaitHandle.WaitOne(interval);
        }
    }

    private TurboStatus? ReadTurbo()
    {
        try
        {
            return TurboStatus.Read(_power, TurboCap.DefaultStatePath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // the UI keeps the last one it knew
        }
    }

    /// <summary>Hands the newest snapshot to the UI; a UI that falls behind skips to the latest.</summary>
    private void Publish(Snapshot snapshot)
    {
        Volatile.Write(ref _latest, snapshot);
        if (Interlocked.Exchange(ref _postPending, 1) == 0)
            _ui.Post(_ =>
            {
                Interlocked.Exchange(ref _postPending, 0);
                if (!_exiting)
                    Show(Volatile.Read(ref _latest));
            }, null);
    }

    // ---- the UI thread ----

    private void Show(Snapshot? s)
    {
        TickResult? r = s?.Result;
        TurboStatus? turbo = s?.Turbo ?? _shown?.Turbo;
        _icon.Text = TrayText.Tooltip(r, _mode, turbo, _dryRun);
        _tempsLine.Text = TrayText.Temperatures(r);
        _fansLine.Text = TrayText.Fans(r) + (_dryRun ? " (dry run)" : "");
        _turboLine.Text = TrayText.Turbo(r, turbo);
        _turbo.Checked = turbo is not { HeldByHand: true };
        _turbo.Text = turbo is { HeldByGuard: true } ? "&Turbo boost (the heat guard holds it off)" : "&Turbo boost";

        Heat heat = TrayText.HeatOf(r);
        string text = TrayText.IconText(r);
        bool turboOff = turbo is { On: false } || r?.TurboCapped == true;
        string key = $"{text}|{heat}|{turboOff}";
        if (key != _iconKey)
        {
            IntPtr old = _iconHandle;
            _iconHandle = TrayIconPainter.Paint(text, heat, turboOff, SystemInformation.SmallIconSize);
            Icon? previous = _icon.Icon;
            _icon.Icon = Icon.FromHandle(_iconHandle);
            previous?.Dispose(); // doesn't own its handle...
            TrayIconPainter.Destroy(old); // ...so destroy that here
            _iconKey = key;
        }

        Notify(_shown?.Result, r);
        if (s is not null)
            _shown = s with { Turbo = turbo };
        if (r is not null && !r.WarmingUp && DateTime.Now >= _nextStatusLog)
        {
            _log.Write($"{TrayText.Temperatures(r)} | {TrayText.Fans(r)} | {TrayText.Turbo(r, turbo)} | fans: {TrayText.Describe(_mode)}");
            _nextStatusLog = DateTime.Now.AddMinutes(1);
        }
    }

    private void Notify(TickResult? before, TickResult? now)
    {
        if (now is null)
            return;
        if (now.TurboCapped && before?.TurboCapped != true)
            Balloon($"CPU at {_config.TurboCap.TriggerC:0} °C",
                $"Turbo is off and both fans are at 100% until the CPU is back under {_config.TurboCap.ReleaseC:0} °C.",
                ToolTipIcon.Warning);
        else if (!now.TurboCapped && before?.TurboCapped == true)
            Balloon("CPU cooled down", "Turbo is back on, and the fans follow the curves again.", ToolTipIcon.Info);
        if (now.Error is not null && before?.Error is null && now.Error != "stopped")
            Balloon("Fans handed back to the firmware", now.Error, ToolTipIcon.Error);
    }

    private void SetMode(ControlMode mode)
    {
        _mode = mode;
        _loop.Mode = mode; // read by the loop thread on its next tick; only this thread swaps _loop
        UpdateModeChecks();
        _log.Write($"fans: {TrayText.Describe(mode)}");
        Show(_shown);
    }

    private void UpdateModeChecks()
    {
        _curves.Checked = _mode == ControlMode.Curves;
        _firmwareAuto.Checked = _mode == ControlMode.FirmwareAuto;
        _max.Checked = _mode == ControlMode.Max;
    }

    private void ToggleTurbo()
    {
        bool switchOff = _turbo.Checked; // checked: nothing holds it off by hand
        if (_dryRun)
        {
            _log.Write($"[dry run] would switch turbo {(switchOff ? "off" : "back on")} by hand");
            Balloon("Dry run", $"Would switch turbo {(switchOff ? "off" : "back on")}; nothing was changed.", ToolTipIcon.Info);
            return;
        }
        try
        {
            // The same hold as 'fanctl turbo off': it lasts, across restarts, until released.
            var manual = new TurboCap(_power, TurboCap.DefaultStatePath, TurboHolder.Manual, log: _log.Write);
            if (switchOff)
                manual.Cap();
            else
                manual.Restore();
            _turbo.Checked = !switchOff;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Write($"couldn't switch turbo: {ex.Message}");
            Balloon("Couldn't switch turbo", ex.Message, ToolTipIcon.Error);
        }
    }

    private void OpenConfig()
    {
        try
        {
            if (!File.Exists(_configPath))
            {
                File.WriteAllText(_configPath, FanConfig.DefaultJson);
                _log.Write($"wrote the default config to {_configPath}");
            }
            OpenInNotepad(_configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Couldn't open {_configPath}:\n\n{ex.Message}", "fantray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ReloadConfig()
    {
        FanConfig config;
        try
        {
            config = LoadConfig();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"The config has a problem, so the old settings stay:\n\n{ex.Message}", "fantray",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        lock (_loopGate)
        {
            // A fresh loop: the old one hands the fans to auto and lets go of turbo first, and the
            // new one warms its filters up before writing anything.
            _loop.Release();
            _config = config;
            OpenGpuIfWanted();
            _loop = NewLoop();
        }
        _log.Write($"config reloaded from {_configPath}");
        Balloon("Config reloaded", "The new curves take over in a few seconds.", ToolTipIcon.Info);
    }

    private void Exit()
    {
        if (_exiting)
            return;
        _exiting = true;
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(5));
        ReleaseFans();
        _icon.Visible = false;
        _log.Write("fantray stopped");
        ExitThread();
    }

    // ---- any thread ----

    private void ReleaseFans()
    {
        lock (_loopGate)
            _loop.Release();
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e)
    {
        _log.Write($"Windows is ending the session ({e.Reason}); fans back to auto");
        ReleaseFans();
    }

    private void OnProcessExit(object? sender, EventArgs e) => ReleaseFans();

    // ---- helpers ----

    private FanConfig LoadConfig() => File.Exists(_configPath) ? FanConfig.Load(_configPath) : FanConfig.Default;

    private void OpenGpuIfWanted()
    {
        if (!_config.UseGpuTemperature || _gpu is not null)
            return;
        _gpu = NvmlGpuTemperature.TryOpen(out string? error);
        if (_gpu is null)
            _log.Write($"no GPU temperature ({error}); GPU rules will be skipped");
    }

    private FanControlLoop NewLoop()
    {
        TurboGuard? guard = _config.BuildTurboGuard();
        ITurboControl? turbo = guard is null ? null
            : _dryRun ? new DryRunTurboControl(_log.Write)
            : new TurboCap(_power, TurboCap.DefaultStatePath, TurboHolder.CurrentRun(), log: _log.Write);
        return new FanControlLoop(_hardware, _config.UseGpuTemperature ? _gpu : null,
            _config.BuildPolicy(Fan.Cpu), _config.BuildPolicy(Fan.Gpu), _config.Smoothing, _config.MedianWindow,
            _config.StartupIgnoreTicks, _log.Write, guard, turbo)
        { Mode = _mode };
    }

    private void Balloon(string title, string text, ToolTipIcon icon) => _icon.ShowBalloonTip(5000, title, text, icon);

    private static ToolStripMenuItem InfoLine() => new("…") { Enabled = false };

    private static void OpenInNotepad(string path)
    {
        var start = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
        start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
    }
}
