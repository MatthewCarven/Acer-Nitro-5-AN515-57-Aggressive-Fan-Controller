using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using FanController;
using FanController.Config;
using FanController.Control;
using FanController.Hardware;
using FanController.Power;
using FanController.Startup;

namespace FanController.Cli;

internal static class Program
{
    private const string Usage = """
        fanctl: fan control for the Acer Nitro AN515-57, through the firmware's WMI interface.

        usage:
          fanctl status [--watch]             temperatures, fan modes and speeds (--watch: every second)
          fanctl set cpu|gpu|both <0-100>     fixed speed (custom mode), until 'fanctl auto'
          fanctl auto                         hand both fans back to the firmware
          fanctl max                          both fans to maximum
          fanctl run [--config <file>] [--dry-run] [--seconds <n>]
                                              follow the fan curves until Ctrl+C, then auto.
                                              --dry-run reads the sensors but writes nothing;
                                              --seconds stops by itself after n seconds.
                                              At 95 °C it also switches turbo off (see config).
          fanctl turbo [off|restore]          show whether turbo is on, and what holds it off;
                                              off switches it off by hand, and it stays off
                                              (across runs) until restore; restore also puts
                                              back turbo left off by a run that died
          fanctl startup [on|off]             whether fantray (beside fanctl.exe) starts with
                                              Windows: a logon task with administrator rights
          fanctl config                       print the default config, with comments
        """;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args[0] == "config")
        {
            Console.WriteLine(FanConfig.DefaultJson);
            return 0;
        }
        if (!IsAdministrator())
        {
            Console.Error.WriteLine("fanctl needs administrator rights: the firmware's WMI interface refuses others.");
            return 2;
        }
        try
        {
            return args[0] switch
            {
                "status" => Status(watch: args.Contains("--watch")),
                "set" => Set(args),
                "auto" => SetBoth(FanMode.Auto),
                "max" => SetBoth(FanMode.Max),
                "run" => Run(args),
                "turbo" => Turbo(args),
                "startup" => Startup(args),
                _ => BadUsage($"unknown command '{args[0]}'."),
            };
        }
        catch (Exception ex) when (ex is FanHardwareException or FormatException or IOException or InvalidOperationException
            or COMException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int Status(bool watch)
    {
        using AcerGamingWmi hardware = AcerGamingWmi.Open();
        using NvmlGpuTemperature? gpu = NvmlGpuTemperature.TryOpen(out _);
        DescribeTurboHolders(Console.WriteLine);
        while (true)
        {
            (FanMode cpuMode, FanMode gpuMode) = hardware.GetModes();
            int? gpuC = gpu?.Read();
            Console.WriteLine(
                $"{DateTime.Now:HH:mm:ss}  CPU {hardware.ReadCpuTemperature(),3} °C  GPU {(gpuC is int g ? g.ToString() : "--"),3} °C" +
                $"  system {hardware.ReadSystemTemperature(),3} °C" +
                $" | CPU fan {Describe(cpuMode, hardware.GetSpeedPercent(Fan.Cpu)),-6} {hardware.ReadFanRpm(Fan.Cpu),5} rpm" +
                $" | GPU fan {Describe(gpuMode, hardware.GetSpeedPercent(Fan.Gpu)),-6} {hardware.ReadFanRpm(Fan.Gpu),5} rpm" +
                $" | {TurboText()}");
            if (!watch)
                return 0;
            Thread.Sleep(1000);
        }
    }

    private static int Startup(string[] args)
    {
        string fantray = Path.Combine(AppContext.BaseDirectory, "fantray.exe");
        switch (args.Length == 2 ? args[1] : args.Length == 1 ? "" : "?")
        {
            case "on":
                if (!File.Exists(fantray))
                {
                    Console.Error.WriteLine($"there's no fantray.exe beside fanctl.exe ({fantray}).");
                    return 1;
                }
                StartupTask.Register(fantray, []);
                Console.WriteLine($"fantray starts with Windows from now on (logon task {StartupTask.TaskPath}).");
                break;
            case "off":
                StartupTask.Remove();
                Console.WriteLine("fantray no longer starts with Windows.");
                return 0;
            case "":
                break;
            default:
                return BadUsage("usage: fanctl startup [on|off]");
        }
        StartupTaskInfo? task = StartupTask.Query();
        Console.WriteLine(task switch
        {
            null => "fantray doesn't start with Windows ('fanctl startup on' to change that).",
            { Enabled: false } => $"the logon task is there but disabled (in Task Scheduler): {task.Command}",
            _ when !File.Exists(task.Command.Trim('"')) => $"!! the logon task starts {task.Command}, which isn't there any more: 'fanctl startup on' fixes it.",
            _ => $"fantray starts with Windows: {task.Command} {task.Arguments}".TrimEnd(),
        });
        return 0;
    }

    private static int Turbo(string[] args)
    {
        string state = TurboCap.DefaultStatePath;
        if (args.Length == 1)
        {
            Console.WriteLine(TurboText());
            DescribeTurboHolders(Console.WriteLine);
            return 0;
        }
        if (args.Length == 2 && args[1] == "off")
        {
            // The same crash-safe cap the guard uses, held for "manual": it stays until
            // 'fanctl turbo restore', whatever runs start, stop or let go meanwhile.
            new TurboCap(new WindowsPowerSettings(), state, TurboHolder.Manual, log: Console.WriteLine).Cap();
            Console.WriteLine(TurboText());
            Console.WriteLine("turbo stays off until 'fanctl turbo restore'.");
            return 0;
        }
        if (args.Length != 2 || args[1] != "restore")
            return BadUsage("usage: fanctl turbo [off|restore]");
        bool anything = TurboCap.ReadState(state).Count > 0;
        // Constructing it puts back caps left by runs that died; Restore lets go of the manual one.
        var manual = new TurboCap(new WindowsPowerSettings(), state, TurboHolder.Manual, log: Console.WriteLine);
        manual.Restore();
        if (manual.IsCapped)
            throw new InvalidOperationException("couldn't restore every power scheme; the state file is kept for another try.");
        if (!anything)
            Console.WriteLine("nothing to restore: fanctl isn't holding turbo off.");
        Console.WriteLine(TurboText());
        DescribeTurboHolders(Console.WriteLine);
        return 0;
    }

    private static string TurboText()
    {
        try
        {
            var power = new WindowsPowerSettings();
            (uint ac, uint dc) = power.ReadBoostMode(power.GetActiveScheme());
            bool off = ac == TurboCap.BoostDisabled && dc == TurboCap.BoostDisabled;
            return $"turbo {(off ? "OFF" : "on")} (boost mode {ac} on AC, {dc} on battery)";
        }
        catch (InvalidOperationException ex)
        {
            return $"turbo unknown ({ex.Message})";
        }
    }

    /// <summary>One line per scheme fanctl holds turbo off on: by hand, by a run's guard, or left by a dead run.</summary>
    private static void DescribeTurboHolders(Action<string> write)
    {
        foreach (CappedScheme e in TurboCap.ReadState(TurboCap.DefaultStatePath))
        {
            List<TurboHolder> live = e.Holders.Where(TurboHolder.IsAlive).ToList();
            write(live.Count == 0
                ? "!! turbo was left off by a fanctl that stopped while capping: 'fanctl turbo restore' or 'fanctl run' puts it back."
                : "turbo held off by " + string.Join(" and ", live.Select(h => h.IsManual
                    ? "hand ('fanctl turbo off'), until 'fanctl turbo restore'"
                    : $"the heat guard of fanctl run (pid {h.Pid})")) + ".");
        }
    }

    private static int Set(string[] args)
    {
        const string usage = "usage: fanctl set cpu|gpu|both <0-100>";
        if (args.Length != 3 || !int.TryParse(args[2], out int percent) || percent is < 0 or > 100)
            return BadUsage(usage);
        Fan[] fans = args[1] switch
        {
            "cpu" => [Fan.Cpu],
            "gpu" => [Fan.Gpu],
            "both" => [Fan.Cpu, Fan.Gpu],
            _ => [],
        };
        if (fans.Length == 0)
            return BadUsage(usage);

        using AcerGamingWmi hardware = AcerGamingWmi.Open();
        foreach (Fan fan in fans)
            hardware.SetSpeedPercent(fan, percent);
        // The fan(s) not named keep whatever mode they're in.
        (FanMode cpu, FanMode gpu) = hardware.GetModes();
        hardware.SetModes(
            fans.Contains(Fan.Cpu) ? FanMode.Custom : cpu,
            fans.Contains(Fan.Gpu) ? FanMode.Custom : gpu);
        Console.WriteLine($"{args[1]} fan{(fans.Length > 1 ? "s" : "")} at {percent}% (custom) until 'fanctl auto'.");
        return 0;
    }

    private static int SetBoth(FanMode mode)
    {
        using AcerGamingWmi hardware = AcerGamingWmi.Open();
        hardware.SetModes(mode, mode);
        Console.WriteLine($"both fans: {mode.ToString().ToLowerInvariant()}.");
        return 0;
    }

    private static int Run(string[] args)
    {
        string? configPath = OptionValue(args, "--config");
        FanConfig config = configPath is null ? FanConfig.Default : FanConfig.Load(configPath);
        bool dryRun = args.Contains("--dry-run");
        int? seconds = null;
        if (OptionValue(args, "--seconds") is string s)
        {
            if (!int.TryParse(s, out int n) || n < 1)
                return BadUsage("--seconds needs a whole number of seconds, 1 or more.");
            seconds = n;
        }

        // Output can't stall the loop: QuickEdit off, and lines written from a thread of their own.
        using IDisposable? quickEdit = QuickEdit.Disable();
        using var output = new ConsoleOutput();
        s_output = output;

        // One fan driver at a time: another 'fanctl run' or the tray app would fight this one.
        using ControlLock? control = dryRun ? null : ControlLock.TryAcquire();
        if (!dryRun && control is null)
        {
            Console.Error.WriteLine("something else is already driving the fans (another 'fanctl run', or fantray); stop it first.");
            return 1;
        }

        using AcerGamingWmi wmi = AcerGamingWmi.Open();
        IFanHardware hardware = dryRun ? new DryRunFanHardware(wmi, Log) : wmi;

        NvmlGpuTemperature? gpu = null;
        if (config.UseGpuTemperature)
        {
            gpu = NvmlGpuTemperature.TryOpen(out string? gpuError);
            if (gpu is null)
                Log($"no GPU temperature ({gpuError}); GPU rules will be skipped");
        }
        using NvmlGpuTemperature? gpuScope = gpu;

        // The 95 °C guard. A real run first puts back anything a run that died left capped (the
        // TurboCap constructor does that) and leaves a manual 'fanctl turbo off' alone; a dry run
        // writes nothing.
        TurboGuard? turboGuard = config.BuildTurboGuard();
        ITurboControl? turbo = null;
        if (turboGuard is not null)
        {
            turbo = dryRun
                ? new DryRunTurboControl(Log)
                : new TurboCap(new WindowsPowerSettings(), TurboCap.DefaultStatePath, TurboHolder.CurrentRun(), log: Log);
            DescribeTurboHolders(Log);
            Log($"turbo guard on: off at {config.TurboCap.TriggerC} °C for {config.TurboCap.TriggerSeconds} s, " +
                $"back on below {config.TurboCap.ReleaseC} °C for {config.TurboCap.ReleaseSeconds} s");
        }

        var loop = new FanControlLoop(hardware, gpu, config.BuildPolicy(Fan.Cpu), config.BuildPolicy(Fan.Gpu),
            config.Smoothing, config.MedianWindow, config.StartupIgnoreTicks, Log, turboGuard, turbo,
            config.ModeCheckTicks);

        // Every way out hands the fans back to the firmware: Ctrl+C ends the loop and the
        // finally block runs; closing the window, logoff and shutdown arrive as signals.
        using var stop = new CancellationTokenSource();
        if (seconds is int limit)
            stop.CancelAfter(TimeSpan.FromSeconds(limit));
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        using PosixSignalRegistration onClose = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => loop.Release());
        using PosixSignalRegistration onShutdown = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => loop.Release());
        AppDomain.CurrentDomain.ProcessExit += (_, _) => loop.Release();

        Log($"running{(dryRun ? " (dry run: nothing is written)" : "")}; Ctrl+C to stop and hand the fans back to auto");
        try
        {
            while (!stop.IsCancellationRequested)
            {
                output.WriteLine(Format(loop.Tick()));
                stop.Token.WaitHandle.WaitOne(config.IntervalMs);
            }
        }
        finally
        {
            loop.Release();
        }
        return 0;
    }

    private static string Format(TickResult r)
    {
        var line = new StringBuilder($"{r.Time:HH:mm:ss}  ");
        if (r.WarmingUp)
            return line.Append($"CPU raw {r.CpuTemperatureRaw,3} °C  (warming up: fans left as they are)").ToString();
        line.Append(r.Temperatures.TryGetValue(Sensor.Cpu, out double cpu) ? $"CPU {cpu,5:F1} °C ({r.CpuTemperatureRaw,3})" : "CPU    --          ");
        line.Append(r.Temperatures.TryGetValue(Sensor.Gpu, out double gpu) ? $"  GPU {gpu,5:F1} °C" : "  GPU    --   ");
        line.Append(r.Temperatures.TryGetValue(Sensor.System, out double sys) ? $"  system {sys,5:F1} °C" : "  system    --   ");
        line.Append($" | CPU fan {Percent(r.CpuPercent),-4} {Rpm(r.CpuFanRpm)} | GPU fan {Percent(r.GpuPercent),-4} {Rpm(r.GpuFanRpm)}");
        if (r.TurboCapped)
            line.Append("  TURBO OFF (heat guard)");
        if (r.Error is not null)
            line.Append($"  !! {r.Error}");
        return line.ToString();
    }

    private static string Percent(int? percent) => percent is int p ? $"{p}%" : "auto";

    private static string Rpm(int? rpm) => rpm is int r ? $"{r,5} rpm" : "   -- rpm";

    private static string Describe(FanMode mode, int percent) => mode switch
    {
        FanMode.Custom => $"{percent}%",
        _ => mode.ToString().ToLowerInvariant(),
    };

    // Set while 'run' is going, so its log lines can't stall the loop either.
    private static ConsoleOutput? s_output;

    private static void Log(string message)
    {
        string line = $"{DateTime.Now:HH:mm:ss}  >> {message}";
        if (s_output is { } output)
            output.WriteLine(line);
        else
            Console.WriteLine(line);
    }

    private static string? OptionValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int BadUsage(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine("'fanctl help' lists the commands.");
        return 64;
    }

    private static bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
