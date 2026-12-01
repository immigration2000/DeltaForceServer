using DeltaForce.Domain;

namespace DeltaForce.Application;

public sealed record RaidAction(Guid RequestId);
public sealed record HostReadyRequest(Guid RequestId, string Address, int Port);
public sealed record RaidCommitRequest(Guid RequestId, string ExpectedRevision, string DefinitionVersion);
public sealed record ConsumeTicketRequest(Guid RequestId, Guid PlayerId, string Ticket);
public sealed record RaidOutcomeRequest(Guid RequestId, Guid PlayerId, RaidOutcome Outcome, RaidReturnItem[]? ReturnedItems = null);
public sealed record RaidMemberView(Guid PlayerId, string QueueSequence, bool Connected, bool Ready,
    bool EntryCommitted, RaidOutcome Outcome, bool IsSpectating, bool Settled);
public sealed record RaidSessionView(Guid RaidId, Guid MatchId, Guid SquadId, Guid HostPlayerId,
    string MapId, RaidPhase Phase, DateTimeOffset Deadline, RaidMemberView[] Members);
public sealed record MatchStatusView(string Status, RaidReservation? Reservation, RaidSessionView? Assignment);
public sealed record RaidConnectionView(Guid RaidId, string ServerType, string Address, int Port,
    string EntryTicket, DateTimeOffset ExpiresAt);
public sealed record RaidEntryView(Guid RaidId, Guid PlayerId, InventorySnapshot Snapshot, Guid[] LockedItemIds);
public sealed record RaidBootstrapView(Guid RaidId, Guid SquadId, string MapId, int ServerSeed,
    string DefinitionVersion, string RulesVersion, RaidEntryView[] Entries);
public sealed record RaidReturnItem(Guid ItemId, string DefinitionId, int Quantity, double CurrentDurability,
    InventoryLocation Location);
public sealed record RaidPlayerSettlement(Guid PlayerId, RaidReturnItem[] ReturnedItems);
public sealed record SettleRaidRequest(Guid RequestId, RaidPlayerSettlement[] Players);
public sealed record RaidSettlementView(Guid RaidId, Guid PlayerId, RaidOutcome Outcome, string Status,
    string PersistentRevision, int HoldingItemCount);
public sealed record HoldingView(Guid ItemId, Guid RaidId, RaidReturnItem[] Items);
public sealed record ClaimHoldingRequest(Guid RequestId, string ExpectedRevision);
public sealed record RaidApiResponse(int StatusCode, object Value);

public interface IRaidSessionService
{
    Task<RaidApiResponse> MatchingAsync(Guid playerId, CancellationToken ct);
    Task<RaidApiResponse> GetAsync(Guid playerId, Guid raidId, CancellationToken ct);
    Task<RaidApiResponse> EntryAsync(Guid playerId, Guid raidId, CancellationToken ct);
    Task<RaidApiResponse> BootstrapAsync(Guid playerId, Guid raidId, CancellationToken ct);
    Task<RaidApiResponse> PlanAsync(Guid playerId, Guid raidId, RaidPlanRequest request, CancellationToken ct);
    Task<RaidApiResponse> EventAsync(Guid playerId, Guid raidId, RaidEventReport request, CancellationToken ct);
    Task<RaidApiResponse> ResultAsync(Guid playerId, Guid requestId, CancellationToken ct);
    Task<RaidApiResponse> HostReadyAsync(Guid playerId, Guid raidId, HostReadyRequest request, CancellationToken ct);
    Task<RaidApiResponse> CreationFailedAsync(Guid playerId, Guid raidId, RaidAction request, CancellationToken ct);
    Task<RaidApiResponse> CommitAsync(Guid playerId, Guid raidId, RaidCommitRequest request, CancellationToken ct);
    Task<RaidApiResponse> ConnectionAsync(Guid playerId, Guid raidId, CancellationToken ct);
    Task<RaidApiResponse> ConsumeAsync(Guid playerId, Guid raidId, ConsumeTicketRequest request, CancellationToken ct);
    Task<RaidApiResponse> ReadyAsync(Guid playerId, Guid raidId, RaidAction request, CancellationToken ct);
    Task<RaidApiResponse> LeaveAsync(Guid playerId, Guid raidId, RaidAction request, CancellationToken ct);
    Task<RaidApiResponse> HeartbeatAsync(Guid playerId, Guid raidId, CancellationToken ct);
    Task<RaidApiResponse> OutcomeAsync(Guid playerId, Guid raidId, RaidOutcomeRequest request, CancellationToken ct);
    Task<RaidApiResponse> SettleAsync(Guid playerId, Guid raidId, SettleRaidRequest request, CancellationToken ct);
    Task<RaidApiResponse> SettlementAsync(Guid playerId, Guid raidId, CancellationToken ct);
    Task<RaidApiResponse> HoldingAsync(Guid playerId, CancellationToken ct);
    Task<RaidApiResponse> ClaimAsync(Guid playerId, Guid itemId, ClaimHoldingRequest request, CancellationToken ct);
    Task SweepAsync(CancellationToken ct);
}
