using System.Text.Json;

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

    /// <summary>Puts back every value <see cref="Cap"/> changed. Safe to call when not capped.</summary>
    void Restore();
}

/// <summary>
/// Turbo off through the power plan's boost mode (0 = Disabled), so the CPU runs at its
/// 2.5 GHz base clock. The original values are written to a state file <em>before</em>
/// anything changes, so that if fanctl dies while capped, the next start puts them back
/// (the constructor does that) and turbo isn't left off for good.
/// </summary>
public sealed class TurboCap : ITurboControl
{
    public const uint BoostDisabled = 0;

    private readonly IPowerSettings _power;
    private readonly string _statePath;
    private readonly Action<string> _log;
    private readonly List<SavedScheme> _saved = [];

    public sealed record SavedScheme(Guid Scheme, uint Ac, uint Dc);

    public TurboCap(IPowerSettings power, string statePath, Action<string>? log = null)
    {
        _power = power;
        _statePath = statePath;
        _log = log ?? (_ => { });
        RecoverLeftovers();
    }

    /// <summary>Where fanctl keeps the state file: %ProgramData%\FanController\turbo-cap.json.</summary>
    public static string DefaultStatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanController", "turbo-cap.json");

    /// <summary>Schemes a run capped and never got to restore, from the state file; empty if there's none.</summary>
    public static IReadOnlyList<SavedScheme> ReadLeftovers(string statePath)
    {
        if (!File.Exists(statePath))
            return [];
        return JsonSerializer.Deserialize<List<SavedScheme>>(File.ReadAllText(statePath)) ?? [];
    }

    /// <summary>Puts back what an earlier run left capped. False if nothing was left capped.</summary>
    public static bool RestoreLeftovers(IPowerSettings power, string statePath, Action<string>? log = null)
    {
        if (ReadLeftovers(statePath).Count == 0)
            return false;
        var cap = new TurboCap(power, statePath, log);
        if (cap.IsCapped)
            throw new InvalidOperationException("couldn't restore every power scheme; the state file is kept for another try.");
        return true;
    }

    public bool IsCapped => _saved.Count > 0;

    public void Cap()
    {
        Guid active = _power.GetActiveScheme();
        if (_saved.Any(s => s.Scheme == active))
        {
            if (_power.ReadBoostMode(active) == (BoostDisabled, BoostDisabled))
                return;
            _log("turbo was switched back on by something else; capping it again");
        }
        else
        {
            (uint ac, uint dc) = _power.ReadBoostMode(active);
            _saved.Add(new SavedScheme(active, ac, dc));
            Save(); // before changing anything
            _log($"turbo capped on power scheme {active} (boost mode was {ac} on AC, {dc} on battery)");
        }
        _power.WriteBoostMode(active, BoostDisabled, BoostDisabled);
        _power.Activate(active);
    }

    public void Restore()
    {
        if (_saved.Count == 0)
            return;
        Guid active = _power.GetActiveScheme();
        var failed = new List<SavedScheme>();
        foreach (SavedScheme s in _saved)
        {
            try
            {
                _power.WriteBoostMode(s.Scheme, s.Ac, s.Dc);
                if (s.Scheme == active)
                    _power.Activate(active);
                _log($"turbo restored on power scheme {s.Scheme} (boost mode {s.Ac} on AC, {s.Dc} on battery)");
            }
            catch (Exception ex)
            {
                failed.Add(s);
                _log($"couldn't restore turbo on power scheme {s.Scheme}: {ex.Message}");
            }
        }
        _saved.Clear();
        _saved.AddRange(failed);
        if (_saved.Count == 0)
            File.Delete(_statePath);
        else
            Save(); // so the next start tries again
    }

    private void RecoverLeftovers()
    {
        IReadOnlyList<SavedScheme> leftovers = ReadLeftovers(_statePath);
        if (leftovers.Count == 0)
            return;
        _log("turbo was left capped ('fanctl turbo off', or a run that stopped while capping); putting it back");
        _saved.AddRange(leftovers);
        Restore();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        string temp = _statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_saved));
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
