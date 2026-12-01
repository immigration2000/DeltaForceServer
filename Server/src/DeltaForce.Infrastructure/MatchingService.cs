using DeltaForce.Application;
using DeltaForce.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeltaForce.Infrastructure;

public sealed class MatchingService(InventoryDbContext db, ListenRaidOptions options, DefinitionCatalog catalog)
{
    // Caller owns the raid gate and transaction. The identity sequence is allocated under that gate.
    public async Task AssignAsync(string mapId, CancellationToken ct)
    {
        if (!options.IsAllowed(db)) return;
        while (true)
        {
            var entries = await db.RaidEntries.Where(e => e.IsActive && e.Status == "Reserved" && e.MapId == mapId)
                .OrderBy(e => e.QueueSequence).Take(3).ToArrayAsync(ct);
            if (entries.Length < 3) return;
            await RaidTransactions.LockPlayersAsync(db, entries.Select(e => e.PlayerId), ct);
            var now = DateTimeOffset.UtcNow;
            var session = new RaidSessionRow { RaidId = Guid.NewGuid(), MatchId = Guid.NewGuid(), SquadId = Guid.NewGuid(),
                MapId = mapId, HostPlayerId = entries[0].PlayerId, Phase = RaidPhase.PreparingHost,
                Deadline = now.AddSeconds(options.ConnectSeconds), LastHostSeenAt = now, DefinitionVersion = catalog.Version };
            db.RaidSessions.Add(session);
            foreach (var entry in entries)
            {
                entry.Status = "Matched"; entry.SessionRaidId = session.RaidId;
                db.RaidMembers.Add(new() { RaidId = session.RaidId, PlayerId = entry.PlayerId, EntryId = entry.EntryId,
                    QueueSequence = entry.QueueSequence });
                var runtime = await db.PlayerRuntime.SingleAsync(r => r.PlayerId == entry.PlayerId, ct);
                runtime.CurrentPartyId = session.SquadId; runtime.RaidId = session.RaidId;
                runtime.RaidStatus = PlayerRaidStatus.Preparing; runtime.UpdatedAt = now;
            }
            await db.SaveChangesAsync(ct);
        }
    }
}
