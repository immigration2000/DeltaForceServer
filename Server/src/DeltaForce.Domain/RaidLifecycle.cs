namespace DeltaForce.Domain;

public enum RaidPhase { PreparingHost, Connecting, Running, Finalizing, Finished, Cancelled }
public enum RaidOutcome { Pending, Extracted, Dead }

public static class RaidLifecycle
{
    public static bool IsTerminal(RaidPhase phase) => phase is RaidPhase.Finished or RaidPhase.Cancelled;
    public static bool CanCancelCreation(RaidPhase phase) => phase == RaidPhase.PreparingHost;
    public static bool CanExtract(RaidPhase phase) => phase == RaidPhase.Running;
    public static bool RequiresSquadDeath(RaidPhase phase, bool hostLeft)
        => hostLeft || phase is RaidPhase.PreparingHost or RaidPhase.Connecting;
}
