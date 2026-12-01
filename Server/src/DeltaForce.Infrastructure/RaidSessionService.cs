using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeltaForce.Application;
using DeltaForce.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DeltaForce.Infrastructure;

internal sealed class RaidFailure(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
}

public sealed class RaidSessionService(InventoryDbContext db, ListenRaidOptions options,
    RaidEntryService entryService, RaidSettlementService settlements, ILogger<RaidSessionService> logger) : IRaidSessionService
{
    internal static void Require(bool condition, string code, int status = 409)
    { if (!condition) throw new RaidFailure(status, code); }
    internal static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, ContractJson.Options)));
    internal static RaidApiResponse Error(int status, string code) => new(status, new ApiError(code));

    public async Task<RaidApiResponse> MatchingAsync(Guid playerId, CancellationToken ct)
    {
        // The gate makes reservation and assignment one consistent read across API processes.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RaidTransactions.GateAsync(db, ct);
        var entry = await db.RaidEntries.AsNoTracking().SingleOrDefaultAsync(e => e.PlayerId == playerId && e.IsActive, ct);
        RaidSessionView? assignment = null;
        if (entry?.SessionRaidId is { } id) assignment = await ViewAsync(await db.RaidSessions.SingleAsync(s => s.RaidId == id, ct), ct);
        await transaction.CommitAsync(ct);
        return new(200, new MatchStatusView(assignment != null ? "Matched" : entry != null ? "Queued" : "Idle",
            entry == null ? null : new(entry.RaidId, entry.EntryId, entry.MapId, entry.Status, entry.CreatedAt), assignment));
    }

    public async Task<RaidApiResponse> GetAsync(Guid playerId, Guid raidId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RaidTransactions.GateAsync(db, ct);
        if (!await db.RaidMembers.AnyAsync(m => m.RaidId == raidId && m.PlayerId == playerId, ct)) return Error(404, "RaidNotFound");
        var result = await ViewAsync(await db.RaidSessions.SingleAsync(s => s.RaidId == raidId, ct), ct);
        await transaction.CommitAsync(ct);
        return new(200, result);
    }

    public Task<RaidApiResponse> HostReadyAsync(Guid playerId, Guid raidId, HostReadyRequest request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "HostReady", request }, async session =>
        {
            Host(session, playerId);
            Require(session.Phase == RaidPhase.PreparingHost, "InvalidRaidPhase");
            Require(IPAddress.TryParse(request.Address, out var address) && !IPAddress.Any.Equals(address)
                && !IPAddress.IPv6Any.Equals(address) && !IPAddress.None.Equals(address)
                && request.Port is > 0 and <= 65535, "InvalidServerAddress", 400);
            session.Address = address!.ToString(); session.Port = request.Port;
            session.Phase = RaidPhase.Connecting; session.LastHostSeenAt = DateTimeOffset.UtcNow;
            session.Deadline = DateTimeOffset.UtcNow.AddSeconds(options.ConnectSeconds);
            return await ViewAsync(session, ct);
        }, ct);

    public async Task<RaidApiResponse> ResultAsync(Guid playerId, Guid requestId, CancellationToken ct)
    {
        var result = await db.RaidCommands.AsNoTracking().SingleOrDefaultAsync(r => r.PlayerId == playerId && r.RequestId == requestId, ct);
        return result == null ? Error(404, "RequestNotRecorded") : new(result.StatusCode, JsonSerializer.Deserialize<JsonElement>(result.ResponseJson));
    }

    public Task<RaidApiResponse> EntryAsync(Guid playerId, Guid raidId, CancellationToken ct)
        => ReadPrivateAsync(playerId, raidId, false, ct);
    public Task<RaidApiResponse> BootstrapAsync(Guid playerId, Guid raidId, CancellationToken ct)
        => ReadPrivateAsync(playerId, raidId, true, ct);
    private async Task<RaidApiResponse> ReadPrivateAsync(Guid playerId, Guid raidId, bool bootstrap, CancellationToken ct)
    {
        if (!options.IsAllowed(db)) return Error(403, "ListenDevelopmentOnly");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RaidTransactions.GateAsync(db, ct);
        try
        {
            var session = await SessionAsync(playerId, raidId, ct);
            if (bootstrap) Host(session, playerId);
            var members = await MembersAsync(raidId, ct);
            var selected = bootstrap ? members : members.Where(m => m.PlayerId == playerId).ToArray();
            Require(selected.All(m => m.SnapshotJson != null), "EntryNotCommitted");
            var entries = selected.Select(m =>
            {
                var snapshot = JsonSerializer.Deserialize<InventorySnapshot>(m.SnapshotJson!, ContractJson.Options)!;
                return new RaidEntryView(raidId, m.PlayerId, snapshot,
                    m.IsActive ? snapshot.Items.Select(i => i.ItemId).Order().ToArray() : []);
            }).ToArray();
            object value = bootstrap ? new RaidBootstrapView(raidId, session.SquadId, session.MapId,
                BitConverter.ToInt32(raidId.ToByteArray(), 0) & int.MaxValue, session.DefinitionVersion,
                entries[0].Snapshot.RulesVersion, entries) : entries[0];
            await transaction.CommitAsync(ct);
            return new(200, value);
        }
        catch (RaidFailure e) { return Error(e.Status, e.Message); }
    }

    public Task<RaidApiResponse> CreationFailedAsync(Guid playerId, Guid raidId, RaidAction request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "CreationFailed", request }, async session =>
        {
            Host(session, playerId);
            Require(RaidLifecycle.CanCancelCreation(session.Phase), "HostCreationAlreadyCompleted");
            session.Phase = RaidPhase.Cancelled;
            var members = await MembersAsync(raidId, ct);
            foreach (var member in members) member.IsActive = false;
            await ReleaseAsync(session, members, "Cancelled", ct);
            return await ViewAsync(session, ct);
        }, ct);

    public Task<RaidApiResponse> CommitAsync(Guid playerId, Guid raidId, RaidCommitRequest request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Commit", request }, async session =>
        {
            Require(session.Phase == RaidPhase.Connecting, "HostNotReady");
            return await entryService.CommitAsync(session, await MemberAsync(raidId, playerId, ct), request, ct);
        }, ct);

    public Task<RaidApiResponse> PlanAsync(Guid playerId, Guid raidId, RaidPlanRequest request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Plan", request }, async session =>
        {
            Host(session, playerId);
            Require(session.Phase == RaidPhase.Connecting, "InvalidRaidPhase");
            Require(request.SquadId == session.SquadId && request.MapId == session.MapId
                && request.ServerSeed == (BitConverter.ToInt32(raidId.ToByteArray(), 0) & int.MaxValue)
                && request.DefinitionVersion == session.DefinitionVersion, "RaidPlanMismatch", 422);
            Require(!string.IsNullOrWhiteSpace(request.RaidDefinitionVersion) && request.RaidDefinitionVersion.Length <= 128, "InvalidRaidDefinitionVersion", 400);
            var ids = (await MembersAsync(raidId, ct)).Select(m => m.PlayerId).ToHashSet();
            Require(request.SquadSpawnAssignments is { Length: 3 } && request.SquadSpawnAssignments.All(a => a != null
                && ValidId(a.SpawnGroupId) && ValidId(a.SpawnPointId)) && request.SquadSpawnAssignments.Select(a => a.PlayerId).ToHashSet().SetEquals(ids)
                && request.SquadSpawnAssignments.Select(a => a.SpawnGroupId).Distinct().Count() == 1
                && request.SquadSpawnAssignments.Select(a => a.SpawnPointId).Distinct().Count() == 3, "InvalidSquadSpawns", 422);
            Require(request.ExtractionAssignments is { Length: 3 } && request.ExtractionAssignments.All(a => a != null
                && a.ExtractionIds is { Length: > 0 and <= 32 } && a.ExtractionIds.All(ValidId)
                && a.ExtractionIds.Distinct().Count() == a.ExtractionIds.Length)
                && request.ExtractionAssignments.Select(a => a.PlayerId).ToHashSet().SetEquals(ids)
                && request.ExtractionAssignments.All(a => a.ExtractionIds.ToHashSet().SetEquals(request.ExtractionAssignments[0].ExtractionIds)),
                "InvalidSharedExtractions", 422);
            Require(request.SelectedEvents is { Length: <= 32 } && request.SelectedEvents.All(e => e != null
                && e.SelectionMode == RaidEventSelection.PreRaid && e.Phase == RaidEventPhase.Selected)
                && request.SelectedEvents.Select(e => e.EventInstanceId).Distinct().Count() == request.SelectedEvents.Length, "InvalidSelectedEvents", 422);
            string json = JsonSerializer.Serialize(request with { RequestId = Guid.Empty }, ContractJson.Options);
            Require(session.PlanJson == null || session.PlanJson == json, "RaidPlanAlreadyRecorded");
            if (session.PlanJson == null)
                foreach (var selected in request.SelectedEvents) await RecordEventAsync(session, selected, ct);
            session.PlanJson = json;
            return await ViewAsync(session, ct);
        }, ct);

    public Task<RaidApiResponse> EventAsync(Guid playerId, Guid raidId, RaidEventReport request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Event", request }, async session =>
        {
            Host(session, playerId);
            Require(session.Phase is RaidPhase.Connecting or RaidPhase.Running, "InvalidRaidPhase");
            await RecordEventAsync(session, request, ct);
            return await ViewAsync(session, ct);
        }, ct);
    private async Task RecordEventAsync(RaidSessionRow session, RaidEventReport request, CancellationToken ct)
    {
        Require(request.EventInstanceId != Guid.Empty && ValidId(request.EventId), "InvalidRaidEvent", 400);
        var existing = await db.RaidEvents.SingleOrDefaultAsync(e => e.RaidId == session.RaidId && e.EventInstanceId == request.EventInstanceId, ct);
        if (existing == null)
        {
            Require(request.Phase == RaidEventPhase.Selected && (request.SelectionMode == RaidEventSelection.PreRaid
                ? session.Phase == RaidPhase.Connecting : session.Phase == RaidPhase.Running), "InvalidEventSelectionPhase");
            db.RaidEvents.Add(new() { RaidId = session.RaidId, EventInstanceId = request.EventInstanceId,
                EventId = request.EventId, SelectionMode = request.SelectionMode, Phase = request.Phase });
        }
        else
        {
            Require(existing.EventId == request.EventId && existing.SelectionMode == request.SelectionMode, "EventIdentityConflict");
            Require(request.Phase == existing.Phase || (int)request.Phase == (int)existing.Phase + 1, "InvalidEventTransition");
            Require(request.Phase == RaidEventPhase.Selected || session.Phase == RaidPhase.Running, "RaidNotRunning");
            existing.Phase = request.Phase;
        }
    }
    private static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 128;

    public async Task<RaidApiResponse> ConnectionAsync(Guid playerId, Guid raidId, CancellationToken ct)
    {
        if (!options.IsAllowed(db)) return Error(403, "ListenDevelopmentOnly");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RaidTransactions.GateAsync(db, ct);
        try
        {
            var session = await SessionAsync(playerId, raidId, ct);
            var member = await MemberAsync(raidId, playerId, ct);
            var value = entryService.Connection(session, member);
            await transaction.CommitAsync(ct);
            return new(200, value);
        }
        catch (RaidFailure e) { return Error(e.Status, e.Message); }
    }

    public Task<RaidApiResponse> ConsumeAsync(Guid playerId, Guid raidId, ConsumeTicketRequest request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Consume", request }, async session =>
        {
            Host(session, playerId);
            Require(session.Phase == RaidPhase.Connecting, "InvalidRaidPhase");
            await entryService.ConsumeAsync(await MemberAsync(raidId, request.PlayerId, ct), request.Ticket, ct);
            return await ViewAsync(session, ct);
        }, ct);

    public Task<RaidApiResponse> ReadyAsync(Guid playerId, Guid raidId, RaidAction request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Ready", request }, async session =>
        {
            Require(session.Phase == RaidPhase.Connecting, "InvalidRaidPhase");
            var member = await MemberAsync(raidId, playerId, ct);
            Require(member.Connected && member.SnapshotJson != null && member.Outcome == RaidOutcome.Pending, "EntryNotConnected");
            member.Ready = true;
            var members = await MembersAsync(raidId, ct);
            if (members.Length == 3 && members.All(m => m.Ready && m.Connected && m.Outcome == RaidOutcome.Pending))
            {
                session.Phase = RaidPhase.Running;
                session.Deadline = DateTimeOffset.UtcNow.AddSeconds(options.RaidSeconds);
                foreach (var participant in members)
                {
                    (await db.RaidEntries.SingleAsync(e => e.EntryId == participant.EntryId, ct)).Status = "InRaid";
                    var runtime = await db.PlayerRuntime.SingleAsync(r => r.PlayerId == participant.PlayerId, ct);
                    runtime.RaidStatus = PlayerRaidStatus.InRaid; runtime.UpdatedAt = DateTimeOffset.UtcNow;
                }
            }
            return await ViewAsync(session, ct);
        }, ct);

    public Task<RaidApiResponse> LeaveAsync(Guid playerId, Guid raidId, RaidAction request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Leave", request }, async session =>
        {
            await LeaveWithinTransactionAsync(playerId, raidId, ct);
            return await ViewAsync(session, ct);
        }, ct);

    internal async Task LeaveWithinTransactionAsync(Guid playerId, Guid raidId, CancellationToken ct)
    {
        var session = await SessionAsync(playerId, raidId, ct);
        Require(!RaidLifecycle.IsTerminal(session.Phase), "RaidAlreadyFinished");
        var members = await MembersAsync(raidId, ct);
        await RaidTransactions.LockPlayersAsync(db, members.Select(m => m.PlayerId), ct);
        var member = members.Single(m => m.PlayerId == playerId);
        if (RaidLifecycle.RequiresSquadDeath(session.Phase, playerId == session.HostPlayerId))
            foreach (var participant in members) MarkDead(participant);
        else MarkDead(member);
        await FinalizeIfCompleteAsync(session, members, ct);
    }

    public async Task<RaidApiResponse> HeartbeatAsync(Guid playerId, Guid raidId, CancellationToken ct)
    {
        if (!options.IsAllowed(db)) return Error(403, "ListenDevelopmentOnly");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RaidTransactions.GateAsync(db, ct);
        try
        {
            var session = await SessionAsync(playerId, raidId, ct);
            Host(session, playerId);
            Require(!RaidLifecycle.IsTerminal(session.Phase), "RaidAlreadyFinished");
            // A late heartbeat cannot revive a timed-out session.
            Require(!Expired(session), "RaidTimedOut");
            session.LastHostSeenAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
            return new(200, await ViewAsync(session, ct));
        }
        catch (RaidFailure e) { return Error(e.Status, e.Message); }
    }

    public Task<RaidApiResponse> OutcomeAsync(Guid playerId, Guid raidId, RaidOutcomeRequest request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Outcome", request }, async session =>
        {
            Host(session, playerId);
            Require(request.Outcome is RaidOutcome.Extracted or RaidOutcome.Dead, "InvalidOutcome", 400);
            if (request.Outcome == RaidOutcome.Dead && session.Phase is RaidPhase.PreparingHost or RaidPhase.Connecting)
            {
                Require(request.ReturnedItems == null || request.ReturnedItems.Length == 0, "DeadCannotReturnItems", 400);
                await LeaveWithinTransactionAsync(request.PlayerId, raidId, ct);
                return await ViewAsync(session, ct);
            }
            Require(RaidLifecycle.CanExtract(session.Phase), "RaidNotRunning");
            var member = await MemberAsync(raidId, request.PlayerId, ct);
            var returns = request.ReturnedItems ?? [];
            string json = JsonSerializer.Serialize(returns, ContractJson.Options);
            if (member.Outcome != RaidOutcome.Pending)
            {
                Require(member.Outcome == request.Outcome && member.ResultJson == json, "OutcomeConflict");
                return await ViewAsync(session, ct);
            }
            Require(member.SnapshotJson != null && member.Connected, "EntryNotConnected");
            Require(request.Outcome != RaidOutcome.Dead || returns.Length == 0, "DeadCannotReturnItems", 400);
            await settlements.ValidateReturnsAsync(session, member.PlayerId, returns, ct);
            member.Outcome = request.Outcome; member.ResultJson = json;
            await FinalizeIfCompleteAsync(session, await MembersAsync(raidId, ct), ct);
            return await ViewAsync(session, ct);
        }, ct);

    public Task<RaidApiResponse> SettleAsync(Guid playerId, Guid raidId, SettleRaidRequest request, CancellationToken ct)
        => ExecuteAsync(playerId, raidId, request.RequestId, new { action = "Settle", request }, async session =>
        {
            Host(session, playerId);
            var members = await MembersAsync(raidId, ct);
            Require(request.Players is { Length: 3 } && request.Players.All(p => p != null && p.ReturnedItems != null)
                && request.Players.Select(p => p.PlayerId).Distinct().Count() == 3, "InvalidSettlement", 400);
            foreach (var member in members)
            {
                var input = request.Players.SingleOrDefault(p => p.PlayerId == member.PlayerId);
                Require(input != null && member.Outcome != RaidOutcome.Pending && member.ResultJson != null, "ResultsIncomplete");
                Require(JsonSerializer.Serialize(input!.ReturnedItems, ContractJson.Options) == member.ResultJson, "SettlementConflict");
            }
            await FinalizeIfCompleteAsync(session, members, ct);
            return await ViewAsync(session, ct);
        }, ct, allowFinished: true);

    public async Task<RaidApiResponse> SettlementAsync(Guid playerId, Guid raidId, CancellationToken ct)
    {
        var row = await db.RaidSettlements.AsNoTracking().SingleOrDefaultAsync(s => s.RaidId == raidId && s.PlayerId == playerId, ct);
        return row == null ? Error(404, "SettlementNotFound") : new(200, JsonSerializer.Deserialize<JsonElement>(row.ResponseJson));
    }
    public Task<RaidApiResponse> HoldingAsync(Guid playerId, CancellationToken ct) => settlements.HoldingAsync(playerId, ct);
    public Task<RaidApiResponse> ClaimAsync(Guid playerId, Guid itemId, ClaimHoldingRequest request, CancellationToken ct)
        => ExecuteAsync(playerId, Guid.Empty, request.RequestId, new { action = "ClaimHolding", itemId, request },
            _ => settlements.ClaimAsync(playerId, itemId, request, ct), ct);

    public async Task SweepAsync(CancellationToken ct)
    {
        if (!options.IsAllowed(db)) return;
        var ids = await db.RaidSessions.AsNoTracking().Where(s => s.Phase != RaidPhase.Finished && s.Phase != RaidPhase.Cancelled)
            .OrderBy(s => s.Deadline).Select(s => s.RaidId).Take(100).ToArrayAsync(ct);
        foreach (Guid id in ids)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await RaidTransactions.GateAsync(db, ct);
                var session = await db.RaidSessions.SingleAsync(s => s.RaidId == id, ct);
                if (RaidLifecycle.IsTerminal(session.Phase) || !Expired(session)) { await transaction.CommitAsync(ct); continue; }
                var members = await MembersAsync(id, ct);
                await RaidTransactions.LockPlayersAsync(db, members.Select(m => m.PlayerId), ct);
                foreach (var member in members) MarkDead(member);
                await FinalizeIfCompleteAsync(session, members, ct);
                await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await transaction.RollbackAsync(ct);
                logger.LogError(e, "Raid {RaidId} timeout transaction failed; will retry", id);
            }
            finally { db.ChangeTracker.Clear(); }
        }
    }

    private bool Expired(RaidSessionRow session)
        => session.Deadline <= DateTimeOffset.UtcNow || (session.Phase != RaidPhase.PreparingHost
            && session.LastHostSeenAt.AddSeconds(options.HeartbeatSeconds) <= DateTimeOffset.UtcNow);
    private static void Host(RaidSessionRow session, Guid playerId) => Require(session.HostPlayerId == playerId, "HostOnly", 403);
    private static void MarkDead(RaidMemberRow member)
    {
        if (member.Outcome != RaidOutcome.Pending) return;
        member.Outcome = RaidOutcome.Dead; member.ResultJson = "[]"; member.Connected = false; member.Ready = false;
    }
    private async Task<RaidSessionRow> SessionAsync(Guid playerId, Guid raidId, CancellationToken ct)
    {
        Require(await db.RaidMembers.AnyAsync(m => m.RaidId == raidId && m.PlayerId == playerId, ct), "RaidNotFound", 404);
        return await db.RaidSessions.SingleAsync(s => s.RaidId == raidId, ct);
    }
    private async Task<RaidMemberRow> MemberAsync(Guid raidId, Guid playerId, CancellationToken ct)
    {
        var member = await db.RaidMembers.SingleOrDefaultAsync(m => m.RaidId == raidId && m.PlayerId == playerId, ct);
        Require(member != null, "RaidMemberNotFound", 404); return member!;
    }
    private Task<RaidMemberRow[]> MembersAsync(Guid raidId, CancellationToken ct)
        => db.RaidMembers.Where(m => m.RaidId == raidId).OrderBy(m => m.QueueSequence).ToArrayAsync(ct);
    private async Task<RaidSessionView> ViewAsync(RaidSessionRow session, CancellationToken ct)
        => new(session.RaidId, session.MatchId, session.SquadId, session.HostPlayerId, session.MapId, session.Phase, session.Deadline,
            (await MembersAsync(session.RaidId, ct)).Select(m => new RaidMemberView(m.PlayerId,
                m.QueueSequence.ToString(CultureInfo.InvariantCulture), m.Connected, m.Ready, m.SnapshotJson != null,
                m.Outcome, m.PlayerId == session.HostPlayerId && m.Outcome == RaidOutcome.Extracted
                    && !RaidLifecycle.IsTerminal(session.Phase), m.Settled)).ToArray());

    private async Task FinalizeIfCompleteAsync(RaidSessionRow session, RaidMemberRow[] members, CancellationToken ct)
    {
        if (members.Any(m => m.Outcome == RaidOutcome.Pending) || RaidLifecycle.IsTerminal(session.Phase)) return;
        session.Phase = RaidPhase.Finalizing;
        await settlements.FinalizeAsync(session, members, ct);
        session.Phase = RaidPhase.Finished;
        await ReleaseAsync(session, members, "Finished", ct);
    }
    private async Task ReleaseAsync(RaidSessionRow session, RaidMemberRow[] members, string status, CancellationToken ct)
    {
        db.RaidItemLocks.RemoveRange(await db.RaidItemLocks.Where(l => l.RaidId == session.RaidId).ToArrayAsync(ct));
        foreach (var member in members)
        {
            member.IsActive = false;
            var entry = await db.RaidEntries.SingleAsync(e => e.EntryId == member.EntryId, ct);
            entry.IsActive = false; entry.Status = status;
            var runtime = await db.PlayerRuntime.SingleAsync(r => r.PlayerId == member.PlayerId, ct);
            runtime.CurrentPartyId = null; runtime.RaidId = session.RaidId;
            runtime.RaidStatus = PlayerRaidStatus.Finished; runtime.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    private async Task<RaidApiResponse> ExecuteAsync(Guid playerId, Guid raidId, Guid requestId, object payload,
        Func<RaidSessionRow, Task<object>> action, CancellationToken ct, bool allowFinished = false)
    {
        if (!options.IsAllowed(db)) return Error(403, "ListenDevelopmentOnly");
        if (requestId == Guid.Empty) return Error(400, "InvalidRequest");
        string hash = Hash(new { raidId, payload });
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RaidTransactions.GateAsync(db, ct);
        var existing = await db.RaidCommands.AsNoTracking().SingleOrDefaultAsync(r => r.PlayerId == playerId && r.RequestId == requestId, ct);
        if (existing != null) return Replay(existing, hash);
        try
        {
            RaidSessionRow session;
            if (raidId != Guid.Empty)
            {
                session = await SessionAsync(playerId, raidId, ct);
                await RaidTransactions.LockPlayersAsync(db, (await MembersAsync(raidId, ct)).Select(m => m.PlayerId), ct);
                Require(allowFinished || !RaidLifecycle.IsTerminal(session.Phase), "RaidAlreadyFinished");
                Require(allowFinished || !Expired(session), "RaidTimedOut");
            }
            else { await RaidTransactions.LockPlayersAsync(db, [playerId], ct); session = new(); }
            var value = await action(session);
            var response = new RaidApiResponse(200, value);
            db.RaidCommands.Add(Record(playerId, requestId, hash, response));
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
            return response;
        }
        catch (Exception e) when (e is RaidFailure or InventoryRuleException)
        {
            await transaction.RollbackAsync(ct); db.ChangeTracker.Clear();
            var response = Error(e is RaidFailure failure ? failure.Status : 422, e.Message);
            await using var rejected = await db.Database.BeginTransactionAsync(ct);
            await RaidTransactions.GateAsync(db, ct);
            var winner = await db.RaidCommands.AsNoTracking().SingleOrDefaultAsync(r => r.PlayerId == playerId && r.RequestId == requestId, ct);
            if (winner != null) return Replay(winner, hash);
            db.RaidCommands.Add(Record(playerId, requestId, hash, response));
            await db.SaveChangesAsync(ct); await rejected.CommitAsync(ct);
            return response;
        }
    }
    private static RaidCommandRow Record(Guid playerId, Guid requestId, string hash, RaidApiResponse response)
        => new() { PlayerId = playerId, RequestId = requestId, PayloadHash = hash, StatusCode = response.StatusCode,
            ResponseJson = JsonSerializer.Serialize(response.Value, ContractJson.Options) };
    private static RaidApiResponse Replay(RaidCommandRow row, string hash) => row.PayloadHash == hash
        ? new(row.StatusCode, JsonSerializer.Deserialize<JsonElement>(row.ResponseJson)) : Error(409, "RequestPayloadMismatch");
}
