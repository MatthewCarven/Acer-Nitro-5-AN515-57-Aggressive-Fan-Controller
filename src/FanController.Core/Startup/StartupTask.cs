using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace FanController.Startup;

/// <summary>What the logon task runs, if there is one.</summary>
public sealed record StartupTaskInfo(string Command, string Arguments, bool Enabled)
{
    /// <summary>Whether it starts this exe (a moved exe leaves the task pointing at nothing).</summary>
    public bool Starts(string exePath) =>
        string.Equals(Path.GetFullPath(Command.Trim('"')), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Starting fantray with Windows: a Task Scheduler task that runs it at this user's logon with
/// highest privileges, so it gets administrator rights without a UAC prompt, which a Run key or
/// the Startup folder can't do. Unlike a task's defaults, it has no time limit (the default
/// ends it after three days), keeps running on battery, and runs at normal priority, not
/// below. It doesn't belong to any terminal, so closing or updating one doesn't take it down.
/// </summary>
public static class StartupTask
{
    public const string FolderPath = @"\FanController";
    public const string TaskName = "fantray";
    public const string TaskPath = FolderPath + @"\" + TaskName;

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    // Task Scheduler's own constants (taskschd.h).
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;

    public static string BuildXml(string exePath, IReadOnlyList<string> arguments, string userSid)
    {
        XElement E(string name, params object?[] content) => new(Ns + name, content);
        var task = E("Task", new XAttribute("version", "1.2"),
            E("RegistrationInfo",
                E("Description", "Starts fantray (fan control for the Acer Nitro AN515-57) at logon, with administrator rights."),
                E("URI", TaskPath)),
            E("Triggers",
                E("LogonTrigger", E("Enabled", "true"), E("UserId", userSid))),
            E("Principals",
                E("Principal", new XAttribute("id", "Author"),
                    E("UserId", userSid),
                    E("LogonType", "InteractiveToken"), // runs in the user's session, so the icon shows
                    E("RunLevel", "HighestAvailable"))), // administrator rights, no UAC prompt
            E("Settings",
                E("MultipleInstancesPolicy", "IgnoreNew"),
                E("DisallowStartIfOnBatteries", "false"),
                E("StopIfGoingOnBatteries", "false"),
                E("AllowHardTerminate", "true"),
                E("StartWhenAvailable", "false"),
                E("RunOnlyIfNetworkAvailable", "false"),
                E("IdleSettings", E("StopOnIdleEnd", "false"), E("RestartOnIdle", "false")),
                E("AllowStartOnDemand", "true"),
                E("Enabled", "true"),
                E("Hidden", "false"),
                E("RunOnlyIfIdle", "false"),
                E("WakeToRun", "false"),
                E("ExecutionTimeLimit", "PT0S"), // no limit; the default, PT72H, would end it after three days
                E("Priority", "4")), // normal; the default, 7, is below normal
            E("Actions", new XAttribute("Context", "Author"),
                E("Exec",
                    E("Command", exePath),
                    arguments.Count > 0 ? E("Arguments", JoinArguments(arguments)) : null,
                    E("WorkingDirectory", Path.GetDirectoryName(exePath)))));
        return new XDocument(task).ToString();
    }

    /// <summary>The command, arguments and enabled flag in a task's XML.</summary>
    public static StartupTaskInfo Parse(string xml)
    {
        XElement task = XDocument.Parse(xml).Root ?? throw new FormatException("the task XML is empty.");
        XElement exec = task.Element(Ns + "Actions")?.Element(Ns + "Exec") ?? throw new FormatException("the task runs no program.");
        string enabled = task.Element(Ns + "Settings")?.Element(Ns + "Enabled")?.Value ?? "true";
        return new StartupTaskInfo(
            exec.Element(Ns + "Command")?.Value ?? "",
            exec.Element(Ns + "Arguments")?.Value ?? "",
            !string.Equals(enabled, "false", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Arguments joined into one command line, quoted the way Windows splits them again.</summary>
    public static string JoinArguments(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Quote));

    private static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0)
            return arg;
        var quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            // Backslashes count only before a quote: there they double, and the quote is escaped.
            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }

    // ---- the real Task Scheduler (COM, late-bound) ----

    /// <summary>The logon task, or null if there's none.</summary>
    public static StartupTaskInfo? Query()
    {
        dynamic service = Connect();
        try
        {
            dynamic task = service.GetFolder(FolderPath).GetTask(TaskName);
            return Parse((string)task.Xml) with { Enabled = (bool)task.Enabled };
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return null;
        }
    }

    /// <summary>Creates the logon task for this user, or replaces it.</summary>
    public static void Register(string exePath, IReadOnlyList<string> arguments)
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value
            ?? throw new InvalidOperationException("couldn't tell who the current user is.");
        dynamic service = Connect();
        dynamic root = service.GetFolder(@"\");
        try
        {
            root.GetFolder(FolderPath);
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            root.CreateFolder(FolderPath);
        }
        root.RegisterTask(TaskPath, BuildXml(exePath, arguments, sid), TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, null);
    }

    /// <summary>Removes the logon task (and its folder, if that's now empty). Fine if there's none.</summary>
    public static void Remove()
    {
        dynamic service = Connect();
        try
        {
            service.GetFolder(FolderPath).DeleteTask(TaskName, 0);
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return;
        }
        try
        {
            service.GetFolder(@"\").DeleteFolder(FolderPath, 0);
        }
        catch (COMException)
        {
            // Not empty: something else of ours is in it. Leave it.
        }
    }

    private static dynamic Connect()
    {
        Type type = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Task Scheduler isn't available.");
        dynamic service = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Task Scheduler didn't start.");
        service.Connect();
        return service;
    }

    // ERROR_FILE_NOT_FOUND and ERROR_PATH_NOT_FOUND, however the COM binder chose to throw them.
    private static bool IsNotFound(Exception ex) =>
        ex is FileNotFoundException or DirectoryNotFoundException
        || ex is COMException { HResult: unchecked((int)0x80070002) or unchecked((int)0x80070003) };
}
