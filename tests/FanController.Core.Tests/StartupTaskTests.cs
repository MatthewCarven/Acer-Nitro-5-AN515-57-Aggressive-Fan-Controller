using System.Xml.Linq;
using FanController.Startup;

namespace FanController.Tests;

public class StartupTaskTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string Exe = @"C:\Users\Someone\Desktop\-=Programming=-\Fan Controller\publish\fantray.exe";

    private static XElement Task(IReadOnlyList<string>? args = null) =>
        XDocument.Parse(StartupTask.BuildXml(Exe, args ?? [], Sid)).Root!;

    private static string Setting(string name) => Task().Element(Ns + "Settings")!.Element(Ns + name)!.Value;

    [Fact]
    public void It_runs_at_this_users_logon_with_administrator_rights_in_their_session()
    {
        XElement task = Task();
        Assert.Equal(Sid, task.Element(Ns + "Triggers")!.Element(Ns + "LogonTrigger")!.Element(Ns + "UserId")!.Value);
        XElement principal = task.Element(Ns + "Principals")!.Element(Ns + "Principal")!;
        Assert.Equal(Sid, principal.Element(Ns + "UserId")!.Value);
        Assert.Equal("HighestAvailable", principal.Element(Ns + "RunLevel")!.Value);
        Assert.Equal("InteractiveToken", principal.Element(Ns + "LogonType")!.Value);
    }

    [Fact]
    public void It_is_never_stopped_for_running_long_or_on_battery()
    {
        Assert.Equal("PT0S", Setting("ExecutionTimeLimit")); // the default would end it after 72 h
        Assert.Equal("false", Setting("DisallowStartIfOnBatteries"));
        Assert.Equal("false", Setting("StopIfGoingOnBatteries"));
        Assert.Equal("false", Task().Element(Ns + "Settings")!.Element(Ns + "IdleSettings")!.Element(Ns + "StopOnIdleEnd")!.Value);
    }

    [Fact]
    public void It_runs_at_normal_priority_and_only_once()
    {
        Assert.InRange(int.Parse(Setting("Priority")), 4, 6); // 7, the default, is below normal
        Assert.Equal("IgnoreNew", Setting("MultipleInstancesPolicy"));
    }

    [Fact]
    public void It_starts_the_exe_from_its_own_folder()
    {
        StartupTaskInfo info = StartupTask.Parse(StartupTask.BuildXml(Exe, [], Sid));
        Assert.Equal(Exe, info.Command);
        Assert.Equal("", info.Arguments);
        Assert.True(info.Enabled);
        Assert.Equal(Path.GetDirectoryName(Exe),
            Task().Element(Ns + "Actions")!.Element(Ns + "Exec")!.Element(Ns + "WorkingDirectory")!.Value);
    }

    [Fact]
    public void Arguments_with_spaces_are_quoted()
    {
        StartupTaskInfo info = StartupTask.Parse(StartupTask.BuildXml(Exe, ["--config", @"C:\My Configs\fan.config"], Sid));
        Assert.Equal(@"--config ""C:\My Configs\fan.config""", info.Arguments);
    }

    [Theory]
    [InlineData(@"plain", @"plain")]
    [InlineData(@"two words", @"""two words""")]
    [InlineData(@"C:\dir with space\", @"""C:\dir with space\\""")] // a trailing backslash would escape the quote
    [InlineData(@"say ""hi""", @"""say \""hi\""""")]
    [InlineData(@"", @"""""")]
    public void Quoting_follows_the_windows_rules(string arg, string expected) =>
        Assert.Equal(expected, StartupTask.JoinArguments([arg]));

    [Fact]
    public void Characters_xml_cares_about_survive()
    {
        const string odd = @"C:\R&D <tools>\fantray.exe";
        Assert.Equal(odd, StartupTask.Parse(StartupTask.BuildXml(odd, [], Sid)).Command);
    }

    [Fact]
    public void A_task_for_another_copy_is_told_apart()
    {
        var info = new StartupTaskInfo(Exe, "", true);
        Assert.True(info.Starts(Exe.ToUpperInvariant()));
        Assert.True((info with { Command = $"\"{Exe}\"" }).Starts(Exe));
        Assert.False(info.Starts(@"C:\Downloads\fantray.exe"));
    }

    [Fact]
    public void A_disabled_task_reads_as_disabled()
    {
        XElement task = Task();
        task.Element(Ns + "Settings")!.Element(Ns + "Enabled")!.Value = "false";
        Assert.False(StartupTask.Parse(task.ToString()).Enabled);
    }
}
