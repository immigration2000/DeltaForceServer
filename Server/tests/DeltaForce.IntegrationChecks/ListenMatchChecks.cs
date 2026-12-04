using System.Net.Http.Json;
using System.Text.Json;
using DeltaForce.Application;
using DeltaForce.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class ListenMatchChecks
{
    private const string ReservePath = "/api/raids/listen/reservations";
    private const string CurrentPath = "/api/raids/listen/current-match";

    public static async Task<ListenMatchAssignment> RunAsync(string connection, string password, HttpClient a,
        HttpClient peer, HttpClient b, Func<string, Task<HttpClient>> login, Action<bool, string> expect, Func<string, Task> sql)
    {
        Guid host;
        await using (var db = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>().UseSqlServer(connection).Options))
        {
            host = await db.Players.Where(p => p.UserId == "demo").Select(p => p.PlayerId).SingleAsync();
            foreach (var name in new[] { "listen-fourth", "listen-other-map" })
            {
                var player = new PlayerRow { PlayerId = Guid.NewGuid(), UserId = name, Nickname = name };
                player.PasswordHash = new PasswordHasher<PlayerRow>().HashPassword(player, password);
                db.Players.Add(player);
            }
            await db.SaveChangesAsync();
        }

        using var c = await login("demo3");
        using var d = await login("listen-fourth");
        using var otherMap = await login("listen-other-map");
        using var anonymous = new HttpClient { BaseAddress = a.BaseAddress };
        var inventoryBefore = await a.GetFromJsonAsync<InventorySnapshot>("/api/inventory", ContractJson.Options);
        expect((int)(await anonymous.GetAsync(CurrentPath)).StatusCode == 401, "listen assignment requires login");
        var hostRequest = new ReserveRaidRequest(Guid.NewGuid(), "beacon");
        var first = await Join(a, hostRequest);
        var repeated = await Join(peer, hostRequest);
        expect(repeated == first && (await Current(a)) is { Status: ListenMatchStatus.Waiting, Match: null },
            "same-key replay in another API process does not occupy another seat");
        using var duplicate = await peer.PostAsJsonAsync(ReservePath, new ReserveRaidRequest(Guid.NewGuid(), "beacon"), ContractJson.Options);
        expect((int)duplicate.StatusCode == 409, "one account cannot occupy multiple listen seats");
        var legacy = await Join(b, new(Guid.NewGuid(), "beacon"), "/api/raids/reservations");
        var alternate = await Join(otherMap, new(Guid.NewGuid(), "second-map"));
        var second = await Join(c, new(Guid.NewGuid(), "beacon"));
        expect((await Current(c)).Status == ListenMatchStatus.Waiting && (int)(await b.GetAsync(CurrentPath)).StatusCode == 404,
            "two listen players keep waiting despite a legacy reservation and a different map");
        await Cancel(b, legacy);
        var thirdRequest = new ReserveRaidRequest(Guid.NewGuid(), "beacon");
        const string trigger = "CREATE TRIGGER [FailListenResultInsert] ON [RaidRequestRecords] AFTER INSERT AS BEGIN THROW 51002, 'Injected listen result failure', 1; END";
        await sql(trigger);
        try
        {
            using var failed = await b.PostAsJsonAsync(ReservePath, thirdRequest, ContractJson.Options);
            expect((int)failed.StatusCode == 503 && (await Current(a)).Status == ListenMatchStatus.Waiting
                && (await Current(c)).Status == ListenMatchStatus.Waiting && (int)(await b.GetAsync(CurrentPath)).StatusCode == 404,
                "failure to persist the third result rolls back both assignment and new seat");
        }
        finally { await sql("DROP TRIGGER [FailListenResultInsert]"); }
        var lastTwo = await Task.WhenAll(Join(b, thirdRequest), Join(d, new(Guid.NewGuid(), "beacon")));
        var views = await Task.WhenAll(Current(peer), Current(c), Current(b), Current(d), Current(otherMap));
        var assignment = views[0].Match!;
        expect(views[0].Status == ListenMatchStatus.Ready && assignment.HostPlayerId == host
            && assignment.PlayerIds.Length == 3 && assignment.PlayerIds.Distinct().Count() == 3
            && views[0].Reservation == first && views[1].Reservation == second,
            "three distinct players share a start signal and the oldest entry becomes host without changing reservation IDs");
        expect(Same(assignment, views[1].Match) &&
            new[] { views[2], views[3] }.Count(v => v.Status == ListenMatchStatus.Ready && Same(assignment, v.Match)) == 1
            && new[] { views[2], views[3] }.Count(v => v.Status == ListenMatchStatus.Waiting && v.Match == null) == 1,
            "concurrent third and fourth joins across API processes assign one trio and leave one waiting");
        expect(views[4] is { Status: ListenMatchStatus.Waiting, Match: null }, "a separate map does not see the trio's assignment");
        expect((await Join(a, hostRequest)) == first, "listen reservation retry keeps its original response after assignment");
        var currentInventory = await a.GetFromJsonAsync<InventorySnapshot>("/api/inventory", ContractJson.Options);
        expect(JsonSerializer.Serialize(currentInventory, ContractJson.Options) ==
            JsonSerializer.Serialize(inventoryBefore, ContractJson.Options), "listen matching leaves inventory and revision unchanged");
        await Cancel(a, first);
        await Cancel(b, lastTwo[0]);
        await Cancel(d, lastTwo[1]);
        await Cancel(otherMap, alternate);
        expect((int)(await a.GetAsync(CurrentPath)).StatusCode == 404 && Same(assignment, (await Current(c)).Match),
            "releasing a seat preserves the original trio for members who have not left");
        using var logoutClient = await login("demo");
        var logoutEntry = await Join(logoutClient, new(Guid.NewGuid(), "beacon"));
        expect((await Current(logoutClient)).Status == ListenMatchStatus.Waiting, "logout test starts with a waiting reservation");
        using (var loggedOut = await logoutClient.PostAsync("/api/auth/logout", null))
            expect((int)loggedOut.StatusCode == 204, "logout succeeds with an active reservation");
        using (var revoked = await logoutClient.GetAsync("/api/inventory"))
            expect((int)revoked.StatusCode == 401, "logout revokes its token after reservation cleanup");
        using (var cleared = await a.GetAsync(CurrentPath))
            expect((int)cleared.StatusCode == 404, "logout released the account's waiting reservation");
        using var relogged = await login("demo");
        var newEntry = await Join(relogged, new(Guid.NewGuid(), "beacon"));
        expect(newEntry.EntryId != logoutEntry.EntryId && Same(assignment, (await Current(c)).Match),
            "relogin can queue again and logout preserves the other account's assignment");
        await Cancel(relogged, newEntry);
        var afterLogout = await relogged.GetFromJsonAsync<InventorySnapshot>("/api/inventory", ContractJson.Options);
        expect(JsonSerializer.Serialize(afterLogout, ContractJson.Options) ==
            JsonSerializer.Serialize(inventoryBefore, ContractJson.Options), "logout cleanup leaves saved inventory unchanged");
        return assignment;
    }

    public static async Task VerifyRestoredAsync(HttpClient client, ListenMatchAssignment expected, Action<bool, string> expect)
    {
        var restored = await Current(client);
        expect(restored.Status == ListenMatchStatus.Ready && Same(expected, restored.Match), "listen start signal survives restart");
        await Cancel(client, restored.Reservation);
    }

    private static async Task<RaidReservation> Join(HttpClient client, ReserveRaidRequest request, string path = ReservePath)
    {
        using var response = await client.PostAsJsonAsync(path, request, ContractJson.Options);
        if ((int)response.StatusCode != 201)
            throw new InvalidOperationException($"Listen reserve returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RaidReservation>(ContractJson.Options))!;
    }

    private static async Task Cancel(HttpClient client, RaidReservation reservation)
    {
        using var response = await client.PostAsJsonAsync($"/api/raids/{reservation.RaidId}/entry/cancel",
            new CancelRaidRequest(Guid.NewGuid(), reservation.EntryId), ContractJson.Options);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<ListenMatchView> Current(HttpClient client)
        => (await client.GetFromJsonAsync<ListenMatchView>(CurrentPath, ContractJson.Options))!;
    private static bool Same(ListenMatchAssignment expected, ListenMatchAssignment? actual)
        => JsonSerializer.Serialize(expected, ContractJson.Options) == JsonSerializer.Serialize(actual, ContractJson.Options);
}
