using System.Security.Claims;
using DeltaForce.Application;

namespace DeltaForce.Api;

public static class RaidSessionEndpoints
{
    public static void MapRaidSessions(this RouteGroupBuilder api)
    {
        api.MapGet("/matching/current", async (ClaimsPrincipal user, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.MatchingAsync(Id(user), ct))).RequireAuthorization();
        api.MapGet("/inventory/holding", async (ClaimsPrincipal user, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.HoldingAsync(Id(user), ct))).RequireAuthorization();
        api.MapPost("/inventory/holding/{itemId:guid}/claim", async (ClaimsPrincipal user, Guid itemId, ClaimHoldingRequest request,
            IRaidSessionService service, CancellationToken ct) => Reply(await service.ClaimAsync(Id(user), itemId, request, ct))).RequireAuthorization();
        var raids = api.MapGroup("/raid-sessions").RequireAuthorization();
        raids.MapGet("/requests/{requestId:guid}", async (ClaimsPrincipal user, Guid requestId, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.ResultAsync(Id(user), requestId, ct)));
        raids.MapGet("/{raidId:guid}/entry", async (ClaimsPrincipal user, Guid raidId, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.EntryAsync(Id(user), raidId, ct)));
        raids.MapGet("/{raidId:guid}/bootstrap", async (ClaimsPrincipal user, Guid raidId, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.BootstrapAsync(Id(user), raidId, ct)));
        raids.MapPost("/{raidId:guid}/plan", async (ClaimsPrincipal user, Guid raidId, RaidPlanRequest request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.PlanAsync(Id(user), raidId, request, ct)));
        raids.MapPost("/{raidId:guid}/events", async (ClaimsPrincipal user, Guid raidId, RaidEventReport request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.EventAsync(Id(user), raidId, request, ct)));
        raids.MapGet("/{raidId:guid}", async (ClaimsPrincipal user, Guid raidId, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.GetAsync(Id(user), raidId, ct)));
        raids.MapPost("/{raidId:guid}/host-ready", async (ClaimsPrincipal user, Guid raidId, HostReadyRequest request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.HostReadyAsync(Id(user), raidId, request, ct)));
        raids.MapPost("/{raidId:guid}/host-creation-failed", async (ClaimsPrincipal user, Guid raidId, RaidAction request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.CreationFailedAsync(Id(user), raidId, request, ct)));
        raids.MapPost("/{raidId:guid}/entry/commit", async (ClaimsPrincipal user, Guid raidId, RaidCommitRequest request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.CommitAsync(Id(user), raidId, request, ct)));
        raids.MapGet("/{raidId:guid}/connection", async (ClaimsPrincipal user, Guid raidId, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.ConnectionAsync(Id(user), raidId, ct)));
        raids.MapPost("/{raidId:guid}/tickets/consume", async (ClaimsPrincipal user, Guid raidId, ConsumeTicketRequest request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.ConsumeAsync(Id(user), raidId, request, ct)));
        raids.MapPost("/{raidId:guid}/members/me/ready", async (ClaimsPrincipal user, Guid raidId, RaidAction request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.ReadyAsync(Id(user), raidId, request, ct)));
        raids.MapPost("/{raidId:guid}/members/me/leave", async (ClaimsPrincipal user, Guid raidId, RaidAction request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.LeaveAsync(Id(user), raidId, request, ct)));
        raids.MapPost("/{raidId:guid}/heartbeat", async (ClaimsPrincipal user, Guid raidId, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.HeartbeatAsync(Id(user), raidId, ct)));
        raids.MapPost("/{raidId:guid}/outcomes", async (ClaimsPrincipal user, Guid raidId, RaidOutcomeRequest request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.OutcomeAsync(Id(user), raidId, request, ct)));
        raids.MapPost("/{raidId:guid}/settlements", async (ClaimsPrincipal user, Guid raidId, SettleRaidRequest request, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.SettleAsync(Id(user), raidId, request, ct)));
        raids.MapGet("/{raidId:guid}/settlement", async (ClaimsPrincipal user, Guid raidId, IRaidSessionService service, CancellationToken ct)
            => Reply(await service.SettlementAsync(Id(user), raidId, ct)));
    }
    private static Guid Id(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static IResult Reply(RaidApiResponse response) => Results.Json(response.Value, statusCode: response.StatusCode);
}
