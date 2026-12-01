using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeltaForce.Application;
using DeltaForce.Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static DeltaForce.Infrastructure.RaidSessionService;

namespace DeltaForce.Infrastructure;

public sealed class RaidEntryService(InventoryDbContext db, InventoryService inventory,
    DefinitionCatalog catalog, IDataProtectionProvider protection, ListenRaidOptions options)
{
    private readonly IDataProtector protector = protection.CreateProtector("DeltaForce.Listen.EntryTicket.v1");

    internal async Task<RaidEntryView> CommitAsync(RaidSessionRow session, RaidMemberRow member,
        RaidCommitRequest request, CancellationToken ct)
    {
        Require(member.Outcome == RaidOutcome.Pending, "MemberAlreadyFinished");
        Require(member.SnapshotJson == null, "EntryAlreadyCommitted");
        var player = await db.Players.SingleAsync(p => p.PlayerId == member.PlayerId, ct);
        Require(long.TryParse(request.ExpectedRevision, NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            && revision > 0, "InvalidRevision", 400);
        Require(player.Revision == revision, "RevisionMismatch");
        Require(request.DefinitionVersion == catalog.Version && session.DefinitionVersion == catalog.Version, "DefinitionMismatch");
        var state = await inventory.LoadAsync(member.PlayerId, ct);
        var selected = state.Items.Values.Where(i => i.Location.Type == LocationType.EquipmentSlot).Select(i => i.ItemId).ToHashSet();
        bool changed;
        do
        {
            changed = false;
            var containerIds = state.Containers.Values.Where(c => c.OwnerItemId is { } id && selected.Contains(id)).Select(c => c.ContainerId).ToHashSet();
            foreach (var item in state.Items.Values.Where(i => i.Location.ContainerId is { } id && containerIds.Contains(id)))
                changed |= selected.Add(item.ItemId);
        } while (changed);
        var carried = new InventoryState(state.Items.Where(p => selected.Contains(p.Key)).ToDictionary(),
            state.Containers.Where(p => p.Value.OwnerItemId is { } id && selected.Contains(id)).ToDictionary());
        var snapshot = InventoryViews.Snapshot(carried, player.Revision, catalog);
        member.SnapshotJson = JsonSerializer.Serialize(snapshot, ContractJson.Options);
        foreach (Guid id in selected)
            db.RaidItemLocks.Add(new() { ItemId = id, RaidId = session.RaidId, PlayerId = member.PlayerId });
        string ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        member.TicketHash = TicketHash(ticket); member.TicketProtected = protector.Protect(ticket);
        member.TicketExpiresAt = session.Deadline;
        var runtime = await db.PlayerRuntime.SingleAsync(r => r.PlayerId == member.PlayerId, ct);
        runtime.RaidStatus = PlayerRaidStatus.Joining; runtime.UpdatedAt = DateTimeOffset.UtcNow;
        return new(session.RaidId, member.PlayerId, snapshot, selected.Order().ToArray());
    }

    internal RaidConnectionView Connection(RaidSessionRow session, RaidMemberRow member)
    {
        Require(session.Phase == RaidPhase.Connecting && session.Address != null && session.Port != null, "HostNotReady");
        Require(session.Deadline > DateTimeOffset.UtcNow
            && session.LastHostSeenAt.AddSeconds(options.HeartbeatSeconds) > DateTimeOffset.UtcNow, "RaidTimedOut");
        Require(member.Outcome == RaidOutcome.Pending && member.SnapshotJson != null, "EntryNotCommitted");
        Require(!member.TicketConsumed && member.TicketExpiresAt > DateTimeOffset.UtcNow, "EntryTicketUnavailable");
        return new(session.RaidId, "ListenDevelopment", session.Address!, session.Port!.Value,
            protector.Unprotect(member.TicketProtected!), member.TicketExpiresAt!.Value);
    }

    internal Task ConsumeAsync(RaidMemberRow member, string ticket, CancellationToken ct)
    {
        Require(member.Outcome == RaidOutcome.Pending && member.SnapshotJson != null, "EntryNotCommitted");
        Require(!member.TicketConsumed, "TicketAlreadyConsumed");
        Require(member.TicketExpiresAt > DateTimeOffset.UtcNow, "TicketExpired", 403);
        Require(ticket is { Length: 64 } && member.TicketHash != null
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(TicketHash(ticket)), Encoding.ASCII.GetBytes(member.TicketHash)),
            "InvalidEntryTicket", 403);
        member.TicketConsumed = true; member.Connected = true;
        return Task.CompletedTask;
    }
    private static string TicketHash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
