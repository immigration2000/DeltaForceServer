using System.Net.Http.Json;
using System.Text.Json;
using DeltaForce.Application;
using DeltaForce.Domain;
using DeltaForce.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class ListenRaidChecks
{
    public static async Task RunAsync(string connection, Func<string, Task<HttpClient>> login,
        Func<string, Task<HttpClient>> peerLogin, Action<bool, string> expect, Func<Task> restart)
    {
        await CreatePlayers(connection);
        var clients = new HttpClient[6]; var peers = new HttpClient[6];
        bool restartedEntry = false;
        for (int i = 0; i < 6; i++) { clients[i] = await login("raid" + i); peers[i] = await peerLogin("raid" + i); }
        try
        {
            var before = await Task.WhenAll(clients.Select(Snapshot));
            await Task.WhenAll(clients.Select((c, i) => Post<RaidReservation>(i % 2 == 0 ? c : peers[i], "/api/raids/reservations",
                new ReserveRaidRequest(Guid.NewGuid(), "beacon"), 201)));
            var matches = await Task.WhenAll(clients.Select(c => Get<MatchStatusView>(c, "/api/matching/current")));
            var squads = matches.Select(m => m.Assignment!).GroupBy(m => m.RaidId).ToArray();
            expect(squads.Length == 2 && squads.All(g => g.Count() == 3), "six concurrent players produce two disjoint three-player raids");
            expect(squads.SelectMany(g => g.First().Members).Select(m => m.PlayerId).Distinct().Count() == 6,
                "no player is assigned twice across API processes");
            foreach (var squad in squads)
            {
                var session = squad.First();
                expect(session.HostPlayerId == session.Members.MinBy(m => long.Parse(m.QueueSequence))!.PlayerId,
                    "host follows database queue sequence");
                int host = await IndexOf(session.HostPlayerId);
                int nonHost = Enumerable.Range(0, 6).First(i => matches[i].Assignment!.RaidId == session.RaidId && i != host);
                await Post<ApiError>(clients[nonHost], Path(session, "host-creation-failed"), new RaidAction(Guid.NewGuid()), 403, "HostOnly");
                var request = new RaidAction(Guid.NewGuid());
                var cancelled = await Post<RaidSessionView>(clients[host], Path(session, "host-creation-failed"), request);
                var replay = await Post<RaidSessionView>(peers[host], Path(session, "host-creation-failed"), request);
                expect(cancelled.Phase == RaidPhase.Cancelled && Same(cancelled, replay), "host creation failure cancels squad and replays durably");
                int foreign = Enumerable.Range(0, 6).First(i => matches[i].Assignment!.RaidId != session.RaidId);
                await Status(clients[foreign], $"/api/raid-sessions/{session.RaidId}", 404);
            }
            expect((await Task.WhenAll(clients.Select(Snapshot))).Zip(before).All(p => Same(p.First, p.Second)),
                "creation failure preserves all inventories and revisions");

            await Post<RaidReservation>(clients[0], "/api/raids/reservations", new ReserveRaidRequest(Guid.NewGuid(), "beacon"), 201);
            await Post<RaidReservation>(clients[1], "/api/raids/reservations", new ReserveRaidRequest(Guid.NewGuid(), "beacon"), 201);
            var failedAssignmentRequest = new ReserveRaidRequest(Guid.NewGuid(), "beacon");
            await Sql(connection, "CREATE TRIGGER FailAssignmentInsert ON RaidRequestRecords AFTER INSERT AS BEGIN THROW 51003, 'Injected assignment failure', 1; END");
            await Post<ApiError>(clients[2], "/api/raids/reservations", failedAssignmentRequest, 503, "DependencyUnavailable");
            expect((await Get<MatchStatusView>(clients[0], "/api/matching/current")).Assignment == null
                && (await Get<MatchStatusView>(clients[2], "/api/matching/current")).Status == "Idle", "failed third reservation rolls back squad, session, member states and request result");
            await Sql(connection, "DROP TRIGGER FailAssignmentInsert");
            await Post<RaidReservation>(peers[2], "/api/raids/reservations", failedAssignmentRequest, 201);
            var recoveredAssignment = (await Get<MatchStatusView>(clients[0], "/api/matching/current")).Assignment!;
            await Post<RaidSessionView>(clients[0], Path(recoveredAssignment, "host-creation-failed"), new RaidAction(Guid.NewGuid()));

            // Ordered three-player assignment and the complete entry protocol.
            var raid = await Match(0);
            await Status(clients[0], Path(raid, "connection"), 409);
            await Post<ApiError>(clients[0], Path(raid, "entry/commit"), new RaidCommitRequest(Guid.NewGuid(), before[0].Revision, before[0].DefinitionVersion), 409, "HostNotReady");
            var hostReady = new HostReadyRequest(Guid.NewGuid(), "127.0.0.1", 7777);
            await Post<RaidSessionView>(clients[0], Path(raid, "host-ready"), hostReady);
            await Post<ApiError>(clients[0], Path(raid, "host-ready"), hostReady with { Port = 7778 }, 409, "RequestPayloadMismatch");
            await Post<ApiError>(clients[0], Path(raid, "host-creation-failed"), new RaidAction(Guid.NewGuid()), 409, "HostCreationAlreadyCompleted");
            var entries = await Enter(raid, 0);
            var ready = await Get<RaidSessionView>(clients[0], $"/api/raid-sessions/{raid.RaidId}");
            expect(ready.Phase == RaidPhase.Running && ready.Members.All(m => m.Connected && m.Ready), "raid starts only after three validated entries and Ready confirmations");
            var bootstrap = await Get<RaidBootstrapView>(clients[0], Path(raid, "bootstrap"));
            expect(bootstrap.Entries.Length == 3 && bootstrap.ServerSeed >= 0 && bootstrap.DefinitionVersion == before[0].DefinitionVersion,
                "host bootstrap supplies stable seed, versions and three carried manifests");
            await Status(clients[1], Path(raid, "bootstrap"), 403);
            expect(Same(entries[1], await Get<RaidEntryView>(clients[1], Path(raid, "entry"))), "participant can recover own carried snapshot after losing the commit response");
            await Post<ApiError>(clients[1], Path(raid, "outcomes"), new RaidOutcomeRequest(Guid.NewGuid(), raid.HostPlayerId, RaidOutcome.Dead), 403, "HostOnly");

            // Host extracts first, carrying another player's bag and contents plus one new loot item.
            Guid newLoot = Guid.NewGuid();
            Guid newBag = Guid.NewGuid(), newBagContent = Guid.NewGuid();
            Guid stash = before[0].Containers.Single(c => c.OwnerItemId == null).ContainerId;
            var ownReturn = Returns(entries[0]).Select(i => i.DefinitionId == "37100200001" ? i with { Quantity = i.Quantity + 5 } : i).ToArray();
            var transfer = Returns(entries[2]).Select(i => i.Location.Type == LocationType.EquipmentSlot
                ? i with { Location = InventoryLocation.Grid(stash, i.Location.SlotTag == "Slot.Helmet" ? 3 : 6, 20) } : i).ToArray();
            var hostReturns = ownReturn.Concat(transfer)
                .Append(new RaidReturnItem(newLoot, "37100200001", 5, 0, InventoryLocation.Grid(stash, 8, 30)))
                .Append(new RaidReturnItem(newBag, "11080001001", 1, 0, InventoryLocation.Grid(stash, 0, 26)))
                .Append(new RaidReturnItem(newBagContent, "37100200001", 5, 0, InventoryLocation.Grid(newBag, 0, 0))).ToArray();
            var invalidContents = hostReturns.Select(i => i.ItemId == newBagContent
                ? i with { Location = InventoryLocation.Grid(newBag, 999, 999) } : i).ToArray();
            await Post<ApiError>(clients[0], Path(raid, "outcomes"), new RaidOutcomeRequest(Guid.NewGuid(), raid.HostPlayerId,
                RaidOutcome.Extracted, invalidContents), 422, "OutOfBounds");
            var extraction = new RaidOutcomeRequest(Guid.NewGuid(), raid.HostPlayerId, RaidOutcome.Extracted, hostReturns);
            var spectating = await Post<RaidSessionView>(clients[0], Path(raid, "outcomes"), extraction);
            expect(spectating.Phase == RaidPhase.Running && spectating.Members.Single(m => m.PlayerId == raid.HostPlayerId).IsSpectating,
                "extracted host spectates while remaining members keep playing");
            await Post<ApiError>(clients[0], Path(raid, "outcomes"), extraction with { RequestId = Guid.NewGuid(), ReturnedItems = [] }, 409, "OutcomeConflict");
            var duplicateClaim = new RaidOutcomeRequest(Guid.NewGuid(), raid.Members[1].PlayerId, RaidOutcome.Extracted,
                [hostReturns[0] with { Location = InventoryLocation.Grid(before[1].Containers.Single(c => c.OwnerItemId == null).ContainerId, 0, 10) }]);
            await Post<ApiError>(clients[0], Path(raid, "outcomes"), duplicateClaim, 409, "DuplicateRaidClaim");
            await Post<RaidSessionView>(clients[0], Path(raid, "outcomes"), new RaidOutcomeRequest(Guid.NewGuid(), raid.Members[1].PlayerId,
                RaidOutcome.Extracted, Returns(entries[1])));
            var leave = new RaidAction(Guid.NewGuid());
            await Sql(connection, "CREATE TRIGGER FailSettlementInsert ON RaidSettlements AFTER INSERT AS BEGIN THROW 51002, 'Injected settlement failure', 1; END");
            await Post<ApiError>(clients[2], Path(raid, "members/me/leave"), leave, 503, "DependencyUnavailable");
            var rolledBack = await Get<RaidSessionView>(clients[0], $"/api/raid-sessions/{raid.RaidId}");
            expect(rolledBack.Phase == RaidPhase.Running && rolledBack.Members[2].Outcome == RaidOutcome.Pending
                && (await Snapshot(clients[2])).Items.Any(i => i.ItemId == entries[2].Snapshot.Items[0].ItemId),
                "failed settlement transaction rolls back outcomes, items, claims and session completion");
            await Sql(connection, "DROP TRIGGER FailSettlementInsert");
            var finished = await Post<RaidSessionView>(clients[2], Path(raid, "members/me/leave"), leave);
            expect(finished.Phase == RaidPhase.Finished && finished.Members.All(m => m.Settled), "all outcomes finalize one atomic squad settlement");
            var after = await Snapshot(clients[0]);
            expect(after.Items.Any(i => i.ItemId == newLoot) && transfer.All(t => after.Items.Any(i => i.ItemId == t.ItemId)),
                "settlement transfers another player's equipment and nested contents without changing item identities");
            expect(after.Containers.Any(c => c.OwnerItemId == newBag) && after.Items.Any(i => i.ItemId == newBagContent && i.Location.ContainerId == newBag),
                "newly looted bag receives its server-defined container and nested contents");
            expect(ownReturn.Where(i => i.DefinitionId == "37100200001").All(i => after.Items.Single(x => x.ItemId == i.ItemId).Quantity == i.Quantity),
                "raid loot may merge into an existing stack within manifest limits");
            expect((await Snapshot(clients[2])).Items.All(i => !entries[2].LockedItemIds.Contains(i.ItemId)), "dead player does not retain transferred raid items");
            var replayFinished = await Post<RaidSessionView>(peers[2], Path(raid, "members/me/leave"), leave);
            expect(Same(finished, replayFinished) && Same(after, await Snapshot(clients[0])), "settlement retry creates no duplicate items or revision increment");
            expect(Same(finished, await Get<RaidSessionView>(clients[2], $"/api/raid-sessions/requests/{leave.RequestId}")), "own command result lookup replays durable response");
            await Status(clients[1], $"/api/raid-sessions/requests/{leave.RequestId}", 404);
            await restart();
            using (var restored = await login("raid2"))
                expect(Same(finished, await Post<RaidSessionView>(restored, Path(raid, "members/me/leave"), leave)), "settlement response survives API process restart");
            for (int i = 0; i < 6; i++) { clients[i].Dispose(); clients[i] = await login("raid" + i); }

            // Host connection loss preserves an already extracted result and kills unfinished peers.
            var disconnected = await Match(0);
            await Post<RaidSessionView>(clients[0], Path(disconnected, "host-ready"), new HostReadyRequest(Guid.NewGuid(), "127.0.0.1", 7777));
            var reconnectEntries = await Enter(disconnected, 0);
            await Post<RaidSessionView>(clients[0], Path(disconnected, "outcomes"), new RaidOutcomeRequest(Guid.NewGuid(), disconnected.HostPlayerId,
                RaidOutcome.Extracted, Returns(reconnectEntries[0])));
            await Sql(connection, $"UPDATE RaidSessions SET LastHostSeenAt=DATEADD(second,-300,SYSUTCDATETIME()) WHERE RaidId='{disconnected.RaidId:D}'");
            var timedOut = await WaitFinished(disconnected, clients[0]);
            expect(timedOut.Members[0].Outcome == RaidOutcome.Extracted && timedOut.Members.Skip(1).All(m => m.Outcome == RaidOutcome.Dead),
                "host heartbeat loss preserves extraction and kills unfinished squad members");
            await Post<ApiError>(clients[0], Path(disconnected, "heartbeat"), new { }, 409, "RaidAlreadyFinished");

            // Queue cancellation racing with assignment must have one consistent winner.
            var reserve3 = await Post<RaidReservation>(clients[3], "/api/raids/reservations", new ReserveRaidRequest(Guid.NewGuid(), "beacon"), 201);
            await Post<RaidReservation>(clients[4], "/api/raids/reservations", new ReserveRaidRequest(Guid.NewGuid(), "beacon"), 201);
            await Task.WhenAll(Post<RaidReservation>(clients[3], $"/api/raids/{reserve3.RaidId}/entry/cancel", new CancelRaidRequest(Guid.NewGuid(), reserve3.EntryId)),
                Post<RaidReservation>(clients[5], "/api/raids/reservations", new ReserveRaidRequest(Guid.NewGuid(), "beacon"), 201));
            await using (var db = Open(connection))
                expect(!await db.RaidMembers.GroupBy(m => m.PlayerId).AnyAsync(g => g.Count(m => m.IsActive) > 1), "queue cancellation and third-player assignment cannot duplicate participants");
            for (int i = 3; i < 6; i++)
            {
                var status = await Get<MatchStatusView>(clients[i], "/api/matching/current");
                if (status.Reservation is { } r)
                    await Post<RaidReservation>(clients[i], $"/api/raids/{r.RaidId}/entry/cancel", new CancelRaidRequest(Guid.NewGuid(), r.EntryId));
            }

            // A pre-start departure is death, never the lossless host-creation exception.
            var prestart = await Match(3);
            var aborted = await Post<RaidSessionView>(clients[4], Path(prestart, "members/me/leave"), new RaidAction(Guid.NewGuid()));
            expect(aborted.Phase == RaidPhase.Finished && aborted.Members.All(m => m.Outcome == RaidOutcome.Dead), "assigned pre-start departure kills squad instead of cancelling losslessly");

            // Full stash sends new loot to durable holding; claiming is revisioned and idempotent.
            await FillStash(connection, "raid3");
            var full = await Match(3);
            await Post<RaidSessionView>(clients[3], Path(full, "host-ready"), new HostReadyRequest(Guid.NewGuid(), "127.0.0.1", 7777));
            var fullEntries = await Enter(full, 3);
            var fullSnapshot = await Snapshot(clients[3]);
            Guid fullStash = fullSnapshot.Containers.Single(c => c.OwnerItemId == null).ContainerId;
            Guid heldId = Guid.NewGuid();
            var fullReturns = Returns(fullEntries[0]).Append(new RaidReturnItem(heldId, "37100200001", 1, 0, InventoryLocation.Grid(fullStash, 0, 0))).ToArray();
            await Post<RaidSessionView>(clients[3], Path(full, "outcomes"), new RaidOutcomeRequest(Guid.NewGuid(), full.HostPlayerId, RaidOutcome.Extracted, fullReturns));
            await Post<RaidSessionView>(clients[4], Path(full, "members/me/leave"), new RaidAction(Guid.NewGuid()));
            await Post<RaidSessionView>(clients[5], Path(full, "members/me/leave"), new RaidAction(Guid.NewGuid()));
            var holding = await Get<HoldingView[]>(clients[3], "/api/inventory/holding");
            expect(holding.Any(h => h.ItemId == heldId), "full-stash loot remains in durable holding");
            var claimSnapshot = await Snapshot(clients[3]);
            await Post<ApiError>(clients[3], $"/api/inventory/holding/{heldId}/claim", new ClaimHoldingRequest(Guid.NewGuid(), claimSnapshot.Revision), 422, "HoldingSpaceUnavailable");
            await using (var db = Open(connection))
            {
                var filler = await db.Items.Include(i => i.Location).FirstAsync(i => i.PlayerId == full.HostPlayerId
                    && i.Location.ContainerId == fullStash && i.Location.X == 0 && i.Location.Y == 0);
                db.Items.Remove(filler); await db.SaveChangesAsync();
            }
            var claim = new ClaimHoldingRequest(Guid.NewGuid(), claimSnapshot.Revision);
            var claimed = await Post<InventorySnapshot>(clients[3], $"/api/inventory/holding/{heldId}/claim", claim);
            var claimedReplay = await Post<InventorySnapshot>(peers[3], $"/api/inventory/holding/{heldId}/claim", claim);
            expect(claimed.Items.Any(i => i.ItemId == heldId) && Same(claimed, claimedReplay)
                && !(await Get<HoldingView[]>(clients[3], "/api/inventory/holding")).Any(h => h.ItemId == heldId), "holding claim places loot exactly once and replays the same revision");

            // The same item can enter and return in a later raid, while claims remain unique per raid.
            var again = await Match(3);
            expect(again.Phase == RaidPhase.PreparingHost, "settled players can queue and receive a new raid");
            await Post<RaidSessionView>(clients[3], Path(again, "host-creation-failed"), new RaidAction(Guid.NewGuid()));
        }
        finally { foreach (var client in clients.Concat(peers)) client.Dispose(); }

        async Task<int> IndexOf(Guid playerId)
        {
            await using var db = Open(connection);
            string user = (await db.Players.SingleAsync(p => p.PlayerId == playerId)).UserId;
            return int.Parse(user[4..]);
        }
        async Task<RaidSessionView> Match(int start)
        {
            for (int i = start; i < start + 3; i++)
                await Post<RaidReservation>(clients[i], "/api/raids/reservations", new ReserveRaidRequest(Guid.NewGuid(), "beacon"), 201);
            var match = await Get<MatchStatusView>(clients[start], "/api/matching/current");
            return match.Assignment ?? throw new InvalidOperationException("Missing assignment");
        }
        async Task<RaidEntryView[]> Enter(RaidSessionView session, int start)
        {
            var entries = new RaidEntryView[3];
            for (int n = 0; n < 3; n++)
            {
                int i = start + n;
                var snapshot = await Snapshot(clients[i]);
                var commit = new RaidCommitRequest(Guid.NewGuid(), snapshot.Revision, snapshot.DefinitionVersion);
                entries[n] = await Post<RaidEntryView>(clients[i], Path(session, "entry/commit"), commit);
                expect(Same(entries[n], await Post<RaidEntryView>(peers[i], Path(session, "entry/commit"), commit)), "entry commit replay preserves exact carried snapshot");
                if (!restartedEntry)
                {
                    await restart(); restartedEntry = true;
                    for (int p = 0; p < 6; p++) { clients[p].Dispose(); clients[p] = await login("raid" + p); }
                    expect(Same(entries[n], await Get<RaidEntryView>(clients[i], Path(session, "entry"))),
                        "active session, entry snapshot and item locks survive API restart");
                }
                var locked = snapshot.Items.FirstOrDefault(x => entries[n].LockedItemIds.Contains(x.ItemId));
                if (locked != null)
                {
                    var command = new InventoryCommand(Guid.NewGuid(), OperationKind.Move, locked.ItemId, locked.Location,
                        InventoryLocation.Grid(snapshot.Containers.Single(c => c.OwnerItemId == null).ContainerId, 0, 10),
                        [new(InventoryViews.Scope, snapshot.Revision)], snapshot.DefinitionVersion);
                    await Post<OperationResult>(clients[i], "/api/inventory/operations", command, 422, "RaidItemLocked");
                }
                var stashItem = snapshot.Items.FirstOrDefault(x => x.Location.Type == LocationType.Grid
                    && snapshot.Containers.Any(c => c.ContainerId == x.Location.ContainerId && c.OwnerItemId == null));
                var carriedContainer = entries[n].Snapshot.Containers.FirstOrDefault();
                if (stashItem != null && carriedContainer != null)
                    await Post<OperationResult>(clients[i], "/api/inventory/operations", new InventoryCommand(Guid.NewGuid(), OperationKind.Move,
                        stashItem.ItemId, stashItem.Location, InventoryLocation.Grid(carriedContainer.ContainerId, 1, 1),
                        [new(InventoryViews.Scope, snapshot.Revision)], snapshot.DefinitionVersion), 422, "RaidItemLocked");
                var connectionInfo = await Get<RaidConnectionView>(clients[i], Path(session, "connection"));
                expect(Same(connectionInfo, await Get<RaidConnectionView>(peers[i], Path(session, "connection"))),
                    "protected entry ticket is recoverable across API processes");
                await Post<ApiError>(clients[start], Path(session, "tickets/consume"), new ConsumeTicketRequest(Guid.NewGuid(), session.Members[n].PlayerId, new string('0', 64)), 403, "InvalidEntryTicket");
                var consume = new ConsumeTicketRequest(Guid.NewGuid(), session.Members[n].PlayerId, connectionInfo.EntryTicket);
                await Post<RaidSessionView>(clients[start], Path(session, "tickets/consume"), consume);
                await Post<RaidSessionView>(peers[start], Path(session, "tickets/consume"), consume);
                await Post<ApiError>(clients[start], Path(session, "tickets/consume"), consume with { RequestId = Guid.NewGuid() }, 409, "TicketAlreadyConsumed");
                if (n == 2)
                {
                    var bootstrap = await Get<RaidBootstrapView>(clients[start], Path(session, "bootstrap"));
                    var selected = new RaidEventReport(Guid.NewGuid(), Guid.NewGuid(), "wall-test", RaidEventSelection.PreRaid, RaidEventPhase.Selected);
                    var plan = new RaidPlanRequest(Guid.NewGuid(), session.SquadId, session.MapId, bootstrap.ServerSeed,
                        bootstrap.DefinitionVersion, "ue-raid-test-v1", session.Members.Select((m, index) =>
                            new RaidSpawnAssignment(m.PlayerId, "spawn-group-A", "spawn-" + index)).ToArray(),
                        session.Members.Select(m => new RaidExtractionAssignment(m.PlayerId, ["EAST"])).ToArray(), [selected]);
                    await Post<RaidSessionView>(clients[start], Path(session, "plan"), plan);
                    await Post<RaidSessionView>(peers[start], Path(session, "plan"), plan);
                    var invalid = plan.ExtractionAssignments.ToArray();
                    invalid[1] = invalid[1] with { ExtractionIds = ["WEST"] };
                    await Post<ApiError>(clients[start], Path(session, "plan"), plan with { RequestId = Guid.NewGuid(), ExtractionAssignments = invalid }, 422, "InvalidSharedExtractions");
                }
                var ready = await Post<RaidSessionView>(clients[i], Path(session, "members/me/ready"), new RaidAction(Guid.NewGuid()));
                expect(ready.Phase == (n == 2 ? RaidPhase.Running : RaidPhase.Connecting), "partial Ready cannot start a three-player raid");
            }
            var during = new RaidEventReport(Guid.NewGuid(), Guid.NewGuid(), "during-test", RaidEventSelection.DuringRaid, RaidEventPhase.Selected);
            await Post<RaidSessionView>(clients[start], Path(session, "events"), during);
            await Post<RaidSessionView>(clients[start], Path(session, "events"), during with { RequestId = Guid.NewGuid(), Phase = RaidEventPhase.Triggered });
            await Post<RaidSessionView>(clients[start], Path(session, "events"), during with { RequestId = Guid.NewGuid(), Phase = RaidEventPhase.Completed });
            await Post<ApiError>(clients[start], Path(session, "events"), during with { RequestId = Guid.NewGuid() }, 409, "InvalidEventTransition");
            return entries;
        }
        async Task<T> Post<T>(HttpClient client, string path, object body, int status = 200, string? error = null)
        {
            using var response = await client.PostAsJsonAsync(path, body, ContractJson.Options);
            string text = await response.Content.ReadAsStringAsync();
            if ((int)response.StatusCode != status) throw new InvalidOperationException($"{path}: expected {status}, received {(int)response.StatusCode}: {text}");
            expect(true, $"listen HTTP {status} {path}");
            if (error != null)
            {
                using var json = JsonDocument.Parse(text);
                expect(json.RootElement.GetProperty("errorCode").GetString() == error, "listen error " + error);
            }
            return JsonSerializer.Deserialize<T>(text, ContractJson.Options)!;
        }
        async Task Status(HttpClient client, string path, int status)
        { using var response = await client.GetAsync(path); expect((int)response.StatusCode == status, "listen access/state protection " + path); }
        async Task<RaidSessionView> WaitFinished(RaidSessionView session, HttpClient client)
        {
            for (int n = 0; n < 60; n++)
            {
                var current = await Get<RaidSessionView>(client, $"/api/raid-sessions/{session.RaidId}");
                if (current.Phase == RaidPhase.Finished) return current;
                await Task.Delay(200);
            }
            throw new InvalidOperationException("Timeout worker did not finish raid");
        }
    }

    private static string Path(RaidSessionView session, string action) => $"/api/raid-sessions/{session.RaidId}/{action}";
    private static RaidReturnItem[] Returns(RaidEntryView entry) => entry.Snapshot.Items.Select(i =>
        new RaidReturnItem(i.ItemId, i.DefinitionId, i.Quantity, i.CurrentDurability, i.Location)).ToArray();
    private static Task<InventorySnapshot> Snapshot(HttpClient client) => Get<InventorySnapshot>(client, "/api/inventory");
    private static async Task<T> Get<T>(HttpClient client, string path)
        => (await client.GetFromJsonAsync<T>(path, ContractJson.Options))!;
    private static bool Same<T>(T a, T b) => JsonSerializer.Serialize(a, ContractJson.Options) == JsonSerializer.Serialize(b, ContractJson.Options);
    private static InventoryDbContext Open(string connection) => new(new DbContextOptionsBuilder<InventoryDbContext>().UseSqlServer(connection).Options);
    private static async Task Sql(string connection, string sql)
    { await using var db = Open(connection); await db.Database.ExecuteSqlRawAsync(sql); }

    private static async Task CreatePlayers(string connection)
    {
        await using var db = Open(connection);
        for (int n = 0; n < 6; n++)
        {
            var player = new PlayerRow { PlayerId = Guid.NewGuid(), UserId = "raid" + n, Nickname = "raid" + n };
            player.PasswordHash = new PasswordHasher<PlayerRow>().HashPassword(player, "1234");
            db.Players.Add(player); await db.SaveChangesAsync();
            db.BlackSites.Add(new() { PlayerId = player.PlayerId }); db.PlayerRuntime.Add(new() { PlayerId = player.PlayerId });
            Guid stash = Guid.NewGuid(), bag = Guid.NewGuid();
            Guid bagContainer = n == 1 ? Guid.NewGuid() : bag;
            var seeds = new InventoryItem[] {
                new(Guid.NewGuid(), "11010006002", 1, 0, InventoryLocation.Slot("Slot.Helmet")),
                new(bag, "11080001001", 1, 0, InventoryLocation.Slot("Slot.Backpack")),
                new(Guid.NewGuid(), "37100200001", 10, 0, InventoryLocation.Grid(bagContainer, 0, 0)),
                new(Guid.NewGuid(), "37100200001", 10, 0, InventoryLocation.Grid(stash, 1, 5)) };
            foreach (var seed in seeds) db.Items.Add(new() { PlayerId = player.PlayerId, ItemId = seed.ItemId,
                DefinitionId = seed.DefinitionId, Quantity = seed.Quantity, CurrentDurability = 0 });
            await db.SaveChangesAsync();
            db.Containers.AddRange(new ContainerRow { PlayerId = player.PlayerId, ContainerId = stash, LayoutId = "Stash_Main_00", StorageTag = "Storage.Stash.Main" },
                new ContainerRow { PlayerId = player.PlayerId, ContainerId = bagContainer, OwnerItemId = bag, LayoutId = "Backpack_Sling_11080001001", StorageTag = "Storage.Backpack" });
            await db.SaveChangesAsync();
            foreach (var seed in seeds) db.Items.Local.Single(i => i.ItemId == seed.ItemId).Location = InventoryService.ToRow(seed, player.PlayerId).Location;
            await db.SaveChangesAsync();
        }
    }
    private static async Task FillStash(string connection, string user)
    {
        await using var db = Open(connection);
        Guid player = (await db.Players.SingleAsync(p => p.UserId == user)).PlayerId;
        Guid stash = (await db.Containers.SingleAsync(c => c.PlayerId == player && c.OwnerItemId == null)).ContainerId;
        var occupied = (await db.Locations.Where(l => l.ContainerId == stash).ToArrayAsync()).Select(l => (l.X, l.Y)).ToHashSet();
        for (int y = 0; y < 35; y++) for (int x = 0; x < 9; x++) if (!occupied.Contains((x, y)))
            db.Items.Add(InventoryService.ToRow(new(Guid.NewGuid(), "37100200001", 1, 0, InventoryLocation.Grid(stash, x, y)), player));
        await db.SaveChangesAsync();
    }
}
