using System.Globalization;
using System.Text.Json;
using DeltaForce.Application;
using DeltaForce.Domain;
using Microsoft.EntityFrameworkCore;
using static DeltaForce.Infrastructure.RaidSessionService;

namespace DeltaForce.Infrastructure;

internal sealed record ReturnGroup(RaidReturnItem[] Items, ContainerView[] Containers);

public sealed class RaidSettlementService(InventoryDbContext db, InventoryService inventory,
    DefinitionCatalog catalog, InventoryEngine engine, ContainerItemCatalog containerItems)
{
    internal async Task ValidateReturnsAsync(RaidSessionRow session, Guid playerId, RaidReturnItem[] items, CancellationToken ct)
    {
        Require(items.Length <= 512 && items.All(i => i != null && i.Location != null), "InvalidReturnedItems", 400);
        Require(items.Select(i => i.ItemId).Distinct().Count() == items.Length, "DuplicateReturnedItem", 422);
        var snapshots = await SnapshotsAsync(session.RaidId, ct);
        var origins = snapshots.SelectMany(s => s.Items).ToDictionary(i => i.ItemId);
        var originalContainers = ReturnContainers(snapshots.SelectMany(s => s.Containers), items);
        foreach (var item in items)
        {
            Require(item.ItemId != Guid.Empty && !string.IsNullOrEmpty(item.DefinitionId)
                && catalog.Items.ContainsKey(item.DefinitionId), "InvalidItemDefinition", 422);
            var definition = catalog.Items[item.DefinitionId];
            Require(item.Quantity > 0 && item.Quantity <= definition.MaxStack && double.IsFinite(item.CurrentDurability)
                && item.CurrentDurability >= 0 && item.CurrentDurability <= definition.MaxDurability, "InvalidItemValues", 422);
            Require(item.Location.IsValid(), "InvalidLocation", 400);
            if (origins.TryGetValue(item.ItemId, out var origin))
                // The UE raid authority can merge looted stacks into an original stack.
                // Quantity bounds come from the manifest, not the entry quantity.
                Require(item.DefinitionId == origin.DefinitionId, "OriginItemMismatch", 422);
            else
                Require(!await db.Items.AnyAsync(i => i.ItemId == item.ItemId, ct)
                    && !await db.RetiredItems.AnyAsync(i => i.ItemId == item.ItemId, ct)
                    && !await db.RaidItemClaims.AnyAsync(i => i.ItemId == item.ItemId, ct), "ItemIdentityConflict", 409);
            if (item.Location.Type == LocationType.Grid && !originalContainers.ContainsKey(item.Location.ContainerId!.Value))
                Require(await db.Containers.AnyAsync(c => c.ContainerId == item.Location.ContainerId && c.PlayerId == playerId && c.OwnerItemId == null, ct),
                    "InvalidReturnContainer", 422);
        }
        // Validate carried container contents now; invalid contents must never become unclaimable holding.
        foreach (var group in Groups(items, originalContainers))
        {
            var occupied = new HashSet<(Guid, int, int, int)>();
            foreach (var item in group.Items.Skip(1))
            {
                Require(item.Location.Type == LocationType.Grid
                    && originalContainers.ContainsKey(item.Location.ContainerId!.Value), "InvalidReturnContainer", 422);
                var container = originalContainers[item.Location.ContainerId!.Value];
                var grids = catalog.Layouts[container.LayoutId].Grids;
                var definition = catalog.Items[item.DefinitionId];
                Require(item.Location.GridIndex < grids.Length && PlacementRules.Fits(grids[item.Location.GridIndex], definition, item.Location),
                    "OutOfBounds", 422);
                var rule = catalog.StorageRules[container.StorageTag];
                Require(rule.AllowAnyItem || rule.AllowedTags.Any(t => DefinitionCatalog.MatchesTag(definition.CategoryTag, t)
                    || definition.ItemTags.Any(tag => DefinitionCatalog.MatchesTag(tag, t))), "CategoryMismatch", 422);
                Require(container.Level == 0 || definition.ItemLevel <= container.Level, "ItemLevelTooHigh", 422);
                int width = item.Location.Rotated ? definition.Height : definition.Width;
                int height = item.Location.Rotated ? definition.Width : definition.Height;
                for (int y = item.Location.CellPosition!.Y; y < item.Location.CellPosition.Y + height; y++)
                    for (int x = item.Location.CellPosition.X; x < item.Location.CellPosition.X + width; x++)
                        Require(occupied.Add((container.ContainerId, item.Location.GridIndex, x, y)), "Collision", 422);
            }
        }
        var otherResults = await db.RaidMembers.Where(m => !m.Settled
                && (m.RaidId != session.RaidId || m.PlayerId != playerId) && m.ResultJson != null)
            .Select(m => m.ResultJson!).ToArrayAsync(ct);
        var claimed = otherResults.SelectMany(ReadItems).Select(i => i.ItemId).ToHashSet();
        Require(!items.Any(i => claimed.Contains(i.ItemId)), "DuplicateRaidClaim");
    }

    internal async Task FinalizeAsync(RaidSessionRow session, RaidMemberRow[] members, CancellationToken ct)
    {
        Require(members.All(m => m.Outcome != RaidOutcome.Pending && m.ResultJson != null), "ResultsIncomplete");
        var allSnapshots = members.Where(m => m.SnapshotJson != null).Select(m => ReadSnapshot(m.SnapshotJson!)).ToArray();
        var originalItems = allSnapshots.SelectMany(s => s.Items).ToDictionary(i => i.ItemId);
        var results = members.ToDictionary(m => m.PlayerId, m => ReadItems(m.ResultJson!));
        var returns = results.Values.SelectMany(x => x).ToArray();
        var originalContainers = ReturnContainers(allSnapshots.SelectMany(s => s.Containers), returns);
        Require(returns.Select(i => i.ItemId).Distinct().Count() == returns.Length, "DuplicateRaidClaim");
        var itemIds = originalItems.Keys.ToArray();
        var locks = await db.RaidItemLocks.Where(l => l.RaidId == session.RaidId).ToArrayAsync(ct);
        Require(locks.Select(l => l.ItemId).ToHashSet().SetEquals(itemIds), "RaidLockMismatch");

        // Remove the complete carried closure first. Locations must precede containers,
        // which must precede their owner items. This also allows ownership transfer.
        await db.Locations.Where(l => itemIds.Contains(l.ItemId)).ExecuteDeleteAsync(ct);
        await db.Containers.Where(c => c.OwnerItemId != null && itemIds.Contains(c.OwnerItemId.Value)).ExecuteDeleteAsync(ct);
        await db.Items.Where(i => itemIds.Contains(i.ItemId)).ExecuteDeleteAsync(ct);
        // Previous reads in this request may have tracked original inventory rows.
        foreach (var tracked in db.ChangeTracker.Entries().Where(e => e.Entity is ItemRow i && itemIds.Contains(i.ItemId)
            || e.Entity is LocationRow l && itemIds.Contains(l.ItemId)
            || e.Entity is ContainerRow c && c.OwnerItemId is { } id && itemIds.Contains(id)).ToArray())
            tracked.State = EntityState.Detached;

        var returnedIds = returns.Select(i => i.ItemId).ToHashSet();
        foreach (var itemLock in locks.Where(l => !returnedIds.Contains(l.ItemId)))
            db.RetiredItems.Add(new() { ItemId = itemLock.ItemId, PlayerId = itemLock.PlayerId, RequestId = session.RaidId });

        foreach (var member in members)
        {
            var state = await inventory.LoadAsync(member.PlayerId, ct);
            int held = 0;
            foreach (var group in Groups(results[member.PlayerId], originalContainers))
            {
                if (TryPlace(state, group, out var next, out var placed))
                {
                    AddRows(member.PlayerId, placed!); state = next!;
                }
                else
                {
                    db.PendingReturns.Add(new() { ItemId = group.Items[0].ItemId, PlayerId = member.PlayerId,
                        RaidId = session.RaidId, PayloadJson = JsonSerializer.Serialize(group, ContractJson.Options) });
                    held += group.Items.Length;
                }
            }
            foreach (var item in results[member.PlayerId])
                db.RaidItemClaims.Add(new() { RaidId = session.RaidId, ItemId = item.ItemId, PlayerId = member.PlayerId });
            var player = await db.Players.SingleAsync(p => p.PlayerId == member.PlayerId, ct);
            bool changed = locks.Any(l => l.PlayerId == member.PlayerId) || results[member.PlayerId].Length > 0;
            if (changed) { player.Revision = checked(player.Revision + 1); player.UpdatedAt = DateTime.UtcNow; }
            var view = new RaidSettlementView(session.RaidId, member.PlayerId, member.Outcome, "Settled",
                player.Revision.ToString(CultureInfo.InvariantCulture), held);
            db.RaidSettlements.Add(new() { RaidId = session.RaidId, PlayerId = member.PlayerId,
                PayloadHash = Hash(new { member.Outcome, items = results[member.PlayerId] }),
                ResponseJson = JsonSerializer.Serialize(view, ContractJson.Options) });
            member.Settled = true;
        }
    }

    public async Task<RaidApiResponse> HoldingAsync(Guid playerId, CancellationToken ct)
    {
        var rows = await db.PendingReturns.AsNoTracking().Where(p => p.PlayerId == playerId).ToArrayAsync(ct);
        return new(200, rows.Select(r => new HoldingView(r.ItemId, r.RaidId, ReadGroup(r.PayloadJson).Items)).ToArray());
    }
    internal async Task<object> ClaimAsync(Guid playerId, Guid itemId, ClaimHoldingRequest request, CancellationToken ct)
    {
        var row = await db.PendingReturns.SingleOrDefaultAsync(r => r.ItemId == itemId && r.PlayerId == playerId, ct);
        Require(row != null, "HoldingNotFound", 404);
        var player = await db.Players.SingleAsync(p => p.PlayerId == playerId, ct);
        Require(long.TryParse(request.ExpectedRevision, NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            && revision > 0, "InvalidRevision", 400);
        Require(player.Revision == revision, "RevisionMismatch");
        var state = await inventory.LoadAsync(playerId, ct);
        Require(TryPlace(state, ReadGroup(row!.PayloadJson), out var next, out var group), "HoldingSpaceUnavailable", 422);
        AddRows(playerId, group!); db.PendingReturns.Remove(row);
        player.Revision = checked(player.Revision + 1); player.UpdatedAt = DateTime.UtcNow;
        return InventoryViews.Snapshot(next!, player.Revision, catalog);
    }

    private async Task<InventorySnapshot[]> SnapshotsAsync(Guid raidId, CancellationToken ct)
        => (await db.RaidMembers.Where(m => m.RaidId == raidId && m.SnapshotJson != null).Select(m => m.SnapshotJson!).ToArrayAsync(ct))
            .Select(ReadSnapshot).ToArray();
    private static InventorySnapshot ReadSnapshot(string json) => JsonSerializer.Deserialize<InventorySnapshot>(json, ContractJson.Options)!;
    private static RaidReturnItem[] ReadItems(string json) => JsonSerializer.Deserialize<RaidReturnItem[]>(json, ContractJson.Options)!;
    private static ReturnGroup ReadGroup(string json) => JsonSerializer.Deserialize<ReturnGroup>(json, ContractJson.Options)!;

    private Dictionary<Guid, ContainerView> ReturnContainers(IEnumerable<ContainerView> original, RaidReturnItem[] items)
    {
        var containers = original.ToDictionary(c => c.ContainerId);
        foreach (var item in items)
        {
            if (item == null || string.IsNullOrEmpty(item.DefinitionId)) continue; // Shape validation below reports malformed input.
            if (containerItems.Items.TryGetValue(item.DefinitionId, out var binding)
                && !containers.Values.Any(c => c.OwnerItemId == item.ItemId))
            {
                Require(!containers.ContainsKey(item.ItemId), "ContainerIdentityConflict");
                containers.Add(item.ItemId, new(item.ItemId, item.ItemId, binding.LayoutId, binding.StorageTag, 0,
                    false, catalog.Layouts[binding.LayoutId].Grids));
            }
            else if (catalog.Items.TryGetValue(item.DefinitionId, out var definition)
                && DefinitionCatalog.MatchesTag(definition.CategoryTag, "Item.Category.Container")
                && !containers.Values.Any(c => c.OwnerItemId == item.ItemId))
                throw new RaidFailure(422, "ContainerDefinitionMissing");
        }
        return containers;
    }

    private static ReturnGroup[] Groups(RaidReturnItem[] items, Dictionary<Guid, ContainerView> containers)
    {
        var byId = items.ToDictionary(i => i.ItemId);
        var groups = new Dictionary<Guid, List<RaidReturnItem>>();
        foreach (var item in items)
        {
            var current = item; var visited = new HashSet<Guid>();
            while (current.Location.Type == LocationType.Grid && containers.TryGetValue(current.Location.ContainerId!.Value, out var container))
            {
                Require(visited.Add(current.ItemId), "CycleDetected", 422);
                Require(container.OwnerItemId is { } owner && byId.ContainsKey(owner), "MissingReturnedParent", 422);
                current = byId[container.OwnerItemId!.Value];
            }
            if (!groups.TryGetValue(current.ItemId, out var group)) groups[current.ItemId] = group = [];
            group.Add(item);
        }
        return groups.OrderBy(p => p.Key).Select(p =>
        {
            var members = p.Value.OrderBy(i => i.ItemId == p.Key ? 0 : 1).ThenBy(i => i.ItemId).ToArray();
            var ids = members.Select(i => i.ItemId).ToHashSet();
            return new ReturnGroup(members, containers.Values.Where(c => c.OwnerItemId is { } id && ids.Contains(id)).ToArray());
        }).ToArray();
    }

    private bool TryPlace(InventoryState before, ReturnGroup group, out InventoryState? after, out ReturnGroup? placed)
    {
        var root = group.Items[0];
        bool Attempt(InventoryLocation location, out InventoryState? state, out ReturnGroup? value)
        {
            var incoming = group.Items.Select(i => i.ItemId == root.ItemId ? i with { Location = location } : i).ToArray();
            var items = before.Items.ToDictionary(); var containers = before.Containers.ToDictionary();
            foreach (var item in incoming) items.Add(item.ItemId, new(item.ItemId, item.DefinitionId, item.Quantity, item.CurrentDurability, item.Location));
            foreach (var container in group.Containers)
                containers.Add(container.ContainerId, new(container.ContainerId, container.OwnerItemId, container.LayoutId, container.StorageTag, container.Level));
            state = new(items, containers);
            try { engine.Validate(state); value = new(incoming, group.Containers); return true; }
            catch (InventoryRuleException) { state = null; value = null; return false; }
        }
        if (Attempt(root.Location, out after, out placed)) return true;
        foreach (var stash in before.Containers.Values.Where(c => c.OwnerItemId == null).OrderBy(c => c.ContainerId))
        {
            var location = PlacementRules.FindFirstFit(before, catalog, stash.ContainerId, root.DefinitionId, root.Location.Rotated);
            if (location != null && Attempt(location, out after, out placed)) return true;
        }
        after = null; placed = null; return false;
    }

    private void AddRows(Guid playerId, ReturnGroup group)
    {
        foreach (var item in group.Items)
            db.Items.Add(InventoryService.ToRow(new(item.ItemId, item.DefinitionId, item.Quantity, item.CurrentDurability, item.Location), playerId));
        foreach (var container in group.Containers)
            db.Containers.Add(new() { PlayerId = playerId, ContainerId = container.ContainerId, OwnerItemId = container.OwnerItemId,
                LayoutId = container.LayoutId, StorageTag = container.StorageTag, Level = container.Level });
    }
}
