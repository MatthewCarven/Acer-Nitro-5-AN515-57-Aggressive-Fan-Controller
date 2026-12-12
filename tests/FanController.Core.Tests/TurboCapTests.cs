using FanController.Power;

namespace FanController.Tests;

public sealed class TurboCapTests : IDisposable
{
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private sealed class FakePower : IPowerSettings
    {
        public Guid Active { get; set; } = Balanced;
        public Dictionary<Guid, (uint Ac, uint Dc)> Boost { get; } = new() { [Balanced] = (2, 2), [HighPerformance] = (2, 1) };
        public List<Guid> Activations { get; } = [];
        public Guid? FailWritesFor { get; set; }

        public Guid GetActiveScheme() => Active;
        public (uint Ac, uint Dc) ReadBoostMode(Guid scheme) => Boost[scheme];
        public void Activate(Guid scheme) => Activations.Add(scheme);

        public void WriteBoostMode(Guid scheme, uint ac, uint dc)
        {
            if (scheme == FailWritesFor)
                throw new InvalidOperationException("PowerWriteACValueIndex failed with error 5.");
            Boost[scheme] = (ac, dc);
        }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FanControllerTests", Guid.NewGuid().ToString("N"));
    private readonly FakePower _power = new();
    private readonly List<string> _log = [];

    private string StatePath => Path.Combine(_dir, "turbo-cap.json");

    private TurboCap NewCap() => new(_power, StatePath, _log.Add);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Cap_switches_turbo_off_and_reapplies_the_scheme()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        Assert.True(cap.IsCapped);
        Assert.Equal((0u, 0u), _power.Boost[Balanced]);
        Assert.Equal([Balanced], _power.Activations);
    }

    [Fact]
    public void The_originals_are_saved_before_anything_changes()
    {
        NewCap().Cap();
        Assert.Equal([new TurboCap.SavedScheme(Balanced, 2, 2)], TurboCap.ReadLeftovers(StatePath));
    }

    [Fact]
    public void Capping_again_changes_nothing()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        cap.Cap();
        cap.Cap();
        Assert.Single(_power.Activations);
        Assert.Single(TurboCap.ReadLeftovers(StatePath)); // still the original 2/2, not the 0/0
        Assert.Equal(2u, TurboCap.ReadLeftovers(StatePath)[0].Ac);
    }

    [Fact]
    public void Restore_puts_back_the_originals_and_removes_the_state_file()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        cap.Restore();
        Assert.False(cap.IsCapped);
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
    }

    [Fact]
    public void Turbo_switched_back_on_by_something_else_is_capped_again()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        _power.Boost[Balanced] = (2, 2); // NitroSense, say
        cap.Cap();
        Assert.Equal((0u, 0u), _power.Boost[Balanced]);
        Assert.Contains(_log, l => l.Contains("switched back on"));
        cap.Restore();
        Assert.Equal((2u, 2u), _power.Boost[Balanced]); // the true original, not what was seen later
    }

    [Fact]
    public void A_scheme_switched_to_while_capped_is_capped_too_and_both_are_restored()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        _power.Active = HighPerformance; // NitroSense's High-Performance mode, say
        cap.Cap();
        Assert.Equal((0u, 0u), _power.Boost[HighPerformance]);
        cap.Restore();
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.Equal((2u, 1u), _power.Boost[HighPerformance]);
    }

    [Fact]
    public void A_crash_while_capped_is_undone_by_the_next_start()
    {
        NewCap().Cap(); // ...and the process dies here, never restoring
        Assert.Equal((0u, 0u), _power.Boost[Balanced]);

        TurboCap next = NewCap();
        Assert.False(next.IsCapped);
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
        Assert.Contains(_log, l => l.Contains("earlier run left turbo capped"));
    }

    [Fact]
    public void RestoreLeftovers_says_whether_there_was_anything()
    {
        Assert.False(TurboCap.RestoreLeftovers(_power, StatePath));
        NewCap().Cap();
        Assert.True(TurboCap.RestoreLeftovers(_power, StatePath));
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
    }

    [Fact]
    public void A_restore_that_fails_keeps_the_state_file_for_another_try()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        _power.FailWritesFor = Balanced;
        cap.Restore();
        Assert.True(cap.IsCapped);
        Assert.Single(TurboCap.ReadLeftovers(StatePath));

        _power.FailWritesFor = null;
        Assert.True(TurboCap.RestoreLeftovers(_power, StatePath));
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
    }
}
