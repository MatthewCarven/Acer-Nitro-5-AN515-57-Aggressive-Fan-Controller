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

    // Two runs (as two fanctl processes would be) and the manual 'fanctl turbo off'.
    private static readonly TurboHolder RunA = new(TurboHolder.RunKind, 101, 1);
    private static readonly TurboHolder RunB = new(TurboHolder.RunKind, 202, 2);
    private static readonly TurboHolder Manual = TurboHolder.Manual;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FanControllerTests", Guid.NewGuid().ToString("N"));
    private readonly FakePower _power = new();
    private readonly List<string> _log = [];
    private readonly HashSet<TurboHolder> _dead = [];

    private string StatePath => Path.Combine(_dir, "turbo-cap.json");

    private TurboCap NewCap(TurboHolder? holder = null) =>
        new(_power, StatePath, holder ?? RunA, h => h.IsManual || !_dead.Contains(h), _log.Add);

    private CappedScheme OnRecord => Assert.Single(TurboCap.ReadState(StatePath));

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
    public void The_original_and_its_holder_are_on_record_before_anything_changes()
    {
        NewCap().Cap();
        Assert.Equal((Balanced, 2u, 2u), (OnRecord.Scheme, OnRecord.Ac, OnRecord.Dc));
        Assert.Equal([RunA], OnRecord.Holders);
    }

    [Fact]
    public void Capping_again_changes_nothing()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        cap.Cap();
        cap.Cap();
        Assert.Single(_power.Activations);
        Assert.Equal(2u, OnRecord.Ac); // still the original 2/2, not the 0/0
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
    public void A_run_that_died_while_capped_is_undone_by_the_next_start()
    {
        NewCap(RunA).Cap(); // ...and the process dies here, never restoring
        _dead.Add(RunA);
        Assert.Equal((0u, 0u), _power.Boost[Balanced]);

        TurboCap next = NewCap(RunB);
        Assert.False(next.IsCapped);
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
        Assert.Contains(_log, l => l.Contains("stopped while capping"));
    }

    [Fact]
    public void A_live_runs_cap_is_not_a_leftover()
    {
        NewCap(RunA).Cap();
        NewCap(RunB); // a second fanctl starting while the first still holds the cap
        NewCap(Manual).Restore(); // or 'fanctl turbo restore'
        Assert.Equal((0u, 0u), _power.Boost[Balanced]);
        Assert.Equal([RunA], OnRecord.Holders);
    }

    [Fact]
    public void A_state_file_from_before_holders_is_put_back()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(StatePath, """[{"Scheme":"381b4222-f694-41f0-9685-ff5bb260df2e","Ac":2,"Dc":2}]""");
        _power.Boost[Balanced] = (0, 0);
        NewCap();
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
    }

    // The bug (2026-12-13): a manual 'turbo off', then the guard of a running fanctl fires. The
    // guard used to read the manual 0/0 as "the original", overwrite the true 2/2 on record, and
    // on release "restore" 0/0 and delete the file: turbo off for good, with nothing to undo it.
    [Fact]
    public void The_guard_firing_after_a_manual_off_keeps_the_true_original_and_leaves_turbo_off()
    {
        TurboCap run = NewCap(RunA); // fanctl run, already going
        NewCap(Manual).Cap(); // 'fanctl turbo off'

        run.Cap(); // the guard fires
        Assert.Equal(2u, OnRecord.Ac);
        Assert.Equal([Manual, RunA], OnRecord.Holders);

        run.Restore(); // the guard lets go
        Assert.Equal((0u, 0u), _power.Boost[Balanced]); // still off by hand
        Assert.Equal((Balanced, 2u, 2u), (OnRecord.Scheme, OnRecord.Ac, OnRecord.Dc));
        Assert.Equal([Manual], OnRecord.Holders);

        NewCap(Manual).Restore(); // 'fanctl turbo restore'
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
    }

    [Fact]
    public void A_manual_restore_while_the_guard_holds_leaves_turbo_off_until_the_guard_lets_go()
    {
        TurboCap run = NewCap(RunA);
        run.Cap(); // the guard fires
        NewCap(Manual).Cap(); // 'fanctl turbo off' on top
        Assert.Equal(2u, OnRecord.Ac);

        NewCap(Manual).Restore(); // 'fanctl turbo restore': the guard still holds it
        Assert.Equal((0u, 0u), _power.Boost[Balanced]);
        Assert.Contains(_log, l => l.Contains("still holds it"));

        run.Restore();
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
    }

    [Fact]
    public void A_manual_off_survives_runs_starting_and_stopping()
    {
        NewCap(Manual).Cap();
        TurboCap run = NewCap(RunA);
        run.Cap();
        run.Restore();
        _dead.Add(RunA);
        NewCap(RunB);
        Assert.Equal((0u, 0u), _power.Boost[Balanced]);
        Assert.Equal([Manual], OnRecord.Holders);
        Assert.True(NewCap(Manual).IsCapped); // a later 'fanctl turbo restore' knows it's holding
    }

    [Fact]
    public void A_restore_that_fails_keeps_the_record_for_another_try()
    {
        TurboCap cap = NewCap();
        cap.Cap();
        _power.FailWritesFor = Balanced;
        cap.Restore();
        Assert.True(cap.IsCapped);
        Assert.Equal([RunA], OnRecord.Holders);

        _power.FailWritesFor = null;
        cap.Restore();
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
    }

    [Fact]
    public void A_failed_restore_by_a_run_that_then_dies_is_retried_by_the_next_start()
    {
        TurboCap cap = NewCap(RunA);
        cap.Cap();
        _power.FailWritesFor = Balanced;
        cap.Restore();
        _dead.Add(RunA);

        _power.FailWritesFor = null;
        NewCap(Manual); // 'fanctl turbo restore', or any fanctl starting
        Assert.Equal((2u, 2u), _power.Boost[Balanced]);
        Assert.False(File.Exists(StatePath));
    }

    [Fact]
    public void Turbo_status_reads_the_setting_and_who_holds_it()
    {
        Func<TurboHolder, bool> alive = h => h.IsManual || !_dead.Contains(h);
        Assert.True(TurboStatus.Read(_power, StatePath, alive).On);

        NewCap(Manual).Cap();
        NewCap(RunA).Cap();
        TurboStatus both = TurboStatus.Read(_power, StatePath, alive);
        Assert.Equal((false, true, true, false), (both.On, both.HeldByHand, both.HeldByGuard, both.LeftByDeadRun));

        NewCap(Manual).Restore();
        _dead.Add(RunA); // and the run dies, still holding it
        TurboStatus left = TurboStatus.Read(_power, StatePath, alive);
        Assert.Equal((false, false, false, true), (left.On, left.HeldByHand, left.HeldByGuard, left.LeftByDeadRun));
    }

    [Fact]
    public void The_current_process_counts_as_alive_and_a_made_up_one_does_not()
    {
        Assert.True(TurboHolder.IsAlive(TurboHolder.CurrentRun()));
        Assert.True(TurboHolder.IsAlive(TurboHolder.Manual));
        TurboHolder me = TurboHolder.CurrentRun();
        Assert.False(TurboHolder.IsAlive(me with { StartedUtcTicks = me.StartedUtcTicks - TimeSpan.TicksPerHour })); // pid reused
    }
}
