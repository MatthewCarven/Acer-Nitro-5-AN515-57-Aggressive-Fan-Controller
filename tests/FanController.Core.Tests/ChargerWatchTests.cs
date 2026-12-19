using FanController.Display;
using FanController.Power;

namespace FanController.Tests;

public class ChargerWatchTests
{
    private const bool Mains = true, Battery = false;
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 13, 0, 0, TimeSpan.FromHours(11));
    private readonly ChargerWatch _watch = new();

    private static DateTimeOffset At(string time) => Start.Date + TimeSpan.Parse(time);

    /// <summary>Feeds "HH:mm:ss source" lines, and returns the times it warned.</summary>
    private List<string> Replay(string log)
    {
        var warned = new List<string>();
        foreach (string entry in log.Split(',', StringSplitOptions.TrimEntries))
            if (_watch.Observe(entry.EndsWith("AC"), At(entry[..8])) is not null)
                warned.Add(entry[..8]);
        return warned;
    }

    // Both replays are what fantray logged on Matthew's laptop on 2026-12-19, repeats included.
    [Fact]
    public void The_bad_spell_of_19_December_warns_once()
    {
        _watch.Observe(Mains, At("13:27:59"));
        Assert.Equal(["13:54:37"], Replay("""
            13:54:18 battery, 13:54:21 battery, 13:54:22 battery, 13:54:22 battery, 13:54:23 AC, 13:54:24 AC,
            13:54:27 battery, 13:54:31 AC, 13:54:36 battery, 13:54:37 AC, 13:54:38 AC, 13:55:05 battery,
            13:55:05 battery, 13:55:05 AC, 13:55:25 battery, 13:55:36 AC, 13:55:41 battery, 13:55:48 AC,
            13:55:50 battery, 13:57:19 AC, 13:57:20 battery, 13:57:22 AC, 13:57:23 AC
            """));
    }

    [Fact]
    public void Plugging_the_charger_in_does_not_warn()
    {
        _watch.Observe(Battery, At("16:51:04"));
        Assert.Empty(Replay("17:16:21 AC, 17:16:22 battery, 17:16:23 battery, 17:16:24 battery, 17:16:26 AC"));
    }

    private int? Flip(int count, TimeSpan apart, DateTimeOffset from, bool first = Battery)
    {
        int? last = null;
        for (int i = 0; i < count; i++)
            last = _watch.Observe(i % 2 == 0 ? first : !first, from + i * apart);
        return last;
    }

    [Fact]
    public void The_sixth_change_in_a_minute_warns_and_says_how_many()
    {
        _watch.Observe(Mains, Start);
        Assert.Null(Flip(5, TimeSpan.FromSeconds(12), Start));
        Assert.Equal(6, _watch.Observe(Mains, Start.AddSeconds(60)));
    }

    [Fact]
    public void The_source_it_starts_with_is_not_a_change() =>
        Assert.Null(Flip(6, TimeSpan.FromSeconds(1), Start)); // the first is the start, so 5 changes

    [Fact]
    public void The_same_source_reported_again_is_not_a_change()
    {
        for (int i = 0; i < 50; i++)
            Assert.Null(_watch.Observe(Mains, Start.AddSeconds(i)));
    }

    [Fact]
    public void Changes_spread_out_over_the_day_do_not_warn()
    {
        _watch.Observe(Mains, Start);
        for (int i = 1; i <= 100; i++)
            Assert.Null(_watch.Observe(i % 2 == 0, Start.AddSeconds(i * 13))); // 5 in any minute
    }

    [Fact]
    public void While_it_goes_on_it_warns_every_ten_minutes()
    {
        _watch.Observe(Mains, Start);
        var warnings = new List<double>();
        for (int i = 1; i <= 25 * 60; i++)
            if (_watch.Observe(i % 2 == 0, Start.AddSeconds(i)) is not null)
                warnings.Add(i);
        Assert.Equal([6, 606, 1206], warnings);
    }

    [Fact]
    public void The_warning_fits_a_Windows_notification()
    {
        string text = TrayText.ChargerWarning(100);
        Assert.Contains("100 times", text);
        Assert.InRange(text.Length, 1, 255);
        Assert.InRange(TrayText.ChargerWarningTitle.Length, 1, 63);
    }
}
