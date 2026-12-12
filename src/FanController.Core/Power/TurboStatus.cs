namespace FanController.Power;

/// <summary>Whether turbo is on, and what holds it off: by hand, a running guard, or a run that died.</summary>
public sealed record TurboStatus(uint Ac, uint Dc, bool HeldByHand, bool HeldByGuard, bool LeftByDeadRun)
{
    public bool On => !(Ac == TurboCap.BoostDisabled && Dc == TurboCap.BoostDisabled);

    public static TurboStatus Read(IPowerSettings power, string statePath, Func<TurboHolder, bool>? isAlive = null)
    {
        isAlive ??= TurboHolder.IsAlive;
        (uint ac, uint dc) = power.ReadBoostMode(power.GetActiveScheme());
        bool hand = false, guard = false, dead = false;
        foreach (CappedScheme e in TurboCap.ReadState(statePath))
        {
            List<TurboHolder> live = e.Holders.Where(isAlive).ToList();
            dead |= live.Count == 0;
            hand |= live.Any(h => h.IsManual);
            guard |= live.Any(h => !h.IsManual);
        }
        return new TurboStatus(ac, dc, hand, guard, dead);
    }

    public string Describe() =>
        On ? "turbo on"
        : HeldByHand && HeldByGuard ? "turbo OFF (by hand, and the heat guard)"
        : HeldByHand ? "turbo OFF (by hand)"
        : HeldByGuard ? "turbo OFF (heat guard)"
        : "turbo OFF";
}
