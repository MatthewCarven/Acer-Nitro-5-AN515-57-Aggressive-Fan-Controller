using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanController.Power;

/// <summary>Switches turbo boost off and back on.</summary>
public interface ITurboControl
{
    bool IsCapped { get; }

    /// <summary>
    /// Turbo off on the active power scheme. Safe to call every tick: it also catches a
    /// scheme that became active since (NitroSense's power modes switch schemes), and turbo
    /// switched back on by something else.
    /// </summary>
    void Cap();

    /// <summary>Lets go of every cap <see cref="Cap"/> took. Safe to call when not capped.</summary>
    void Restore();
}

/// <summary>
/// Who holds turbo off: 'fanctl turbo off' (until 'fanctl turbo restore'), or a running
/// fanctl's 95 °C guard (until it lets go, or that process is gone).
/// </summary>
public sealed record TurboHolder(string Kind, int Pid = 0, long StartedUtcTicks = 0)
{
    public const string ManualKind = "manual";
    public const string RunKind = "run";

    public static TurboHolder Manual { get; } = new(ManualKind);

    public static TurboHolder CurrentRun()
    {
        using Process me = Process.GetCurrentProcess();
        return new TurboHolder(RunKind, me.Id, me.StartTime.ToUniversalTime().Ticks);
    }

    [JsonIgnore]
    public bool IsManual => Kind == ManualKind;

    /// <summary>A manual hold lasts until restored; a run's lasts while that very process runs.</summary>
    public static bool IsAlive(TurboHolder holder)
    {
        if (holder.IsManual)
            return true;
        try
        {
            using Process p = Process.GetProcessById(holder.Pid);
            // The same pid with another start time is a different process reusing the number.
            return Math.Abs(p.StartTime.ToUniversalTime().Ticks - holder.StartedUtcTicks) < TimeSpan.TicksPerSecond;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public override string ToString() => IsManual ? "'fanctl turbo off'" : $"fanctl run (pid {Pid})";
}

/// <summary>A power scheme fanctl has turbo off on: its original boost mode, and who holds it off.</summary>
public sealed class CappedScheme
{
    public Guid Scheme { get; set; }

    /// <summary>The original boost mode on AC, put back once nobody holds the cap.</summary>
    public uint Ac { get; set; }

    public uint Dc { get; set; }

    /// <summary>Empty in a state file from before holders were recorded: nobody's, so put back.</summary>
    public List<TurboHolder> Holders { get; set; } = [];
}

/// <summary>
/// Turbo off through the power plan's boost mode (0 = Disabled), so the CPU runs at its 2.5 GHz
/// base clock. Several holders can share one cap (the guard in 'fanctl run' and 'fanctl turbo off'
/// by hand, in two processes), so a state file keeps, per scheme, the <em>original</em> boost
/// mode, written before anything changes, and who holds it off. The original goes back only
/// when the last holder lets go. A run that dies while capping stops counting as a holder,
/// and whichever fanctl starts next puts its caps back.
/// </summary>
public sealed class TurboCap : ITurboControl
{
    public const uint BoostDisabled = 0;

    private readonly IPowerSettings _power;
    private readonly string _statePath;
    private readonly TurboHolder _self;
    private readonly Func<TurboHolder, bool> _isAlive;
    private readonly Action<string> _log;
    private readonly HashSet<Guid> _held = [];

    /// <param name="self">Who this instance caps for.</param>
    /// <param name="isAlive">Whether a holder still holds (default <see cref="TurboHolder.IsAlive"/>).</param>
    public TurboCap(IPowerSettings power, string statePath, TurboHolder self,
        Func<TurboHolder, bool>? isAlive = null, Action<string>? log = null)
    {
        _power = power;
        _statePath = statePath;
        _self = self;
        _isAlive = isAlive ?? TurboHolder.IsAlive;
        _log = log ?? (_ => { });
        WithState(entries =>
        {
            PutBackAbandoned(entries);
            foreach (CappedScheme e in entries)
                if (e.Holders.Contains(_self))
                    _held.Add(e.Scheme); // a manual hold taken by an earlier 'fanctl turbo off'
            Write(entries);
        });
    }

    /// <summary>Where fanctl keeps the state file: %ProgramData%\FanController\turbo-cap.json.</summary>
    public static string DefaultStatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanController", "turbo-cap.json");

    /// <summary>Every scheme fanctl has turbo off on, from the state file; empty if there's none.</summary>
    public static IReadOnlyList<CappedScheme> ReadState(string statePath)
    {
        if (!File.Exists(statePath))
            return [];
        List<CappedScheme> entries = JsonSerializer.Deserialize<List<CappedScheme>>(File.ReadAllText(statePath)) ?? [];
        foreach (CappedScheme e in entries)
            e.Holders ??= [];
        return entries;
    }

    public bool IsCapped => _held.Count > 0;

    public void Cap()
    {
        Guid active = _power.GetActiveScheme();
        if (_held.Contains(active) && _power.ReadBoostMode(active) == (BoostDisabled, BoostDisabled))
            return; // the every-tick case: nothing to do, and no file to touch
        WithState(entries =>
        {
            CappedScheme? entry = entries.Find(e => e.Scheme == active);
            if (entry is null)
            {
                (uint ac, uint dc) = _power.ReadBoostMode(active);
                entries.Add(new CappedScheme { Scheme = active, Ac = ac, Dc = dc, Holders = [_self] });
                Write(entries); // the original goes on record before anything changes
                _log($"turbo capped on power scheme {active} (boost mode was {ac} on AC, {dc} on battery)");
            }
            else
            {
                if (!entry.Holders.Contains(_self))
                {
                    // Someone else's cap: what the scheme reads now is their 0, not the original,
                    // so the original on record stays as it is.
                    string others = Describe(entry.Holders);
                    entry.Holders.Add(_self);
                    Write(entries);
                    _log($"turbo already capped on power scheme {active}{(others.Length > 0 ? $" by {others}" : "")}; {_self} holds it too");
                }
                if (_power.ReadBoostMode(active) == (BoostDisabled, BoostDisabled))
                {
                    _held.Add(active);
                    return;
                }
                _log("turbo was switched back on by something else; capping it again");
            }
            _held.Add(active);
            _power.WriteBoostMode(active, BoostDisabled, BoostDisabled);
            _power.Activate(active);
        });
    }

    public void Restore()
    {
        if (_held.Count == 0)
            return;
        WithState(entries =>
        {
            foreach (CappedScheme e in entries.Where(e => e.Holders.Contains(_self)).ToList())
            {
                List<TurboHolder> others = e.Holders.Where(h => !h.Equals(_self) && _isAlive(h)).ToList();
                if (others.Count > 0)
                {
                    e.Holders.Remove(_self);
                    _log($"turbo stays off on power scheme {e.Scheme}: {Describe(others)} still holds it");
                }
                else
                {
                    // On failure this stays a holder: a later Restore tries again, and so does the
                    // next fanctl to start once this process is gone.
                    PutBack(entries, e);
                }
            }
            _held.RemoveWhere(s => !entries.Any(e => e.Scheme == s && e.Holders.Contains(_self)));
            Write(entries);
        });
    }

    /// <summary>Puts back the original on every scheme whose holders are all gone.</summary>
    private void PutBackAbandoned(List<CappedScheme> entries)
    {
        foreach (CappedScheme e in entries.ToList())
        {
            e.Holders.RemoveAll(h => !h.Equals(_self) && !_isAlive(h));
            if (e.Holders.Count > 0)
                continue;
            _log($"turbo was left capped on power scheme {e.Scheme} by a fanctl that stopped while capping; putting it back");
            PutBack(entries, e);
        }
    }

    private bool PutBack(List<CappedScheme> entries, CappedScheme e)
    {
        try
        {
            _power.WriteBoostMode(e.Scheme, e.Ac, e.Dc);
            if (e.Scheme == _power.GetActiveScheme())
                _power.Activate(e.Scheme);
            entries.Remove(e);
            _log($"turbo restored on power scheme {e.Scheme} (boost mode {e.Ac} on AC, {e.Dc} on battery)");
            return true;
        }
        catch (Exception ex)
        {
            _log($"couldn't restore turbo on power scheme {e.Scheme}: {ex.Message}");
            return false;
        }
    }

    private static string Describe(IEnumerable<TurboHolder> holders) => string.Join(" and ", holders);

    /// <summary>Read, change and write the state file with no other fanctl doing the same.</summary>
    private void WithState(Action<List<CappedScheme>> change)
    {
        using var mutex = new Mutex(false, MutexName(_statePath));
        try
        {
            mutex.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // A fanctl died holding it. It's ours now, and the file is replaced whole, never half-written.
        }
        try
        {
            change(ReadState(_statePath).ToList());
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static string MutexName(string statePath)
    {
        byte[] path = Encoding.UTF8.GetBytes(Path.GetFullPath(statePath).ToUpperInvariant());
        return @"Global\FanController.TurboCap." + Convert.ToHexString(SHA256.HashData(path))[..16];
    }

    private void Write(List<CappedScheme> entries)
    {
        if (entries.Count == 0)
        {
            // File.Delete is a no-op for a missing file, but throws for a missing folder (a machine
            // that has never capped turbo).
            if (File.Exists(_statePath))
                File.Delete(_statePath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        string temp = _statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries));
        File.Move(temp, _statePath, overwrite: true);
    }
}

/// <summary>For dry runs: logs what it would do, and changes nothing.</summary>
public sealed class DryRunTurboControl(Action<string> log) : ITurboControl
{
    public bool IsCapped { get; private set; }

    public void Cap()
    {
        if (IsCapped)
            return;
        IsCapped = true;
        log("[dry run] would switch turbo off");
    }

    public void Restore()
    {
        if (!IsCapped)
            return;
        IsCapped = false;
        log("[dry run] would switch turbo back on");
    }
}
