using System.Data;
using DeltaForce.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DeltaForce.Infrastructure;

public sealed class ListenRaidOptions(IConfiguration configuration, IHostEnvironment environment)
{
    public bool IsAllowed(InventoryDbContext db) => environment.IsDevelopment()
        && configuration.GetValue<bool>("Raid:ListenEnabled")
        && configuration.GetValue<bool>("Raid:AllowDevelopmentSettlement")
        && !string.IsNullOrEmpty(configuration["Raid:SettlementDatabase"])
        && new SqlConnectionStringBuilder(db.Database.GetConnectionString()).InitialCatalog
            == configuration["Raid:SettlementDatabase"];
    public int ConnectSeconds => Math.Clamp(configuration.GetValue("Raid:ConnectTimeoutSeconds", 120), 5, 600);
    public int HeartbeatSeconds => Math.Clamp(configuration.GetValue("Raid:HeartbeatTimeoutSeconds", 30), 5, 120);
    public int RaidSeconds => Math.Clamp(configuration.GetValue("Raid:MaxRaidSeconds", 1800), 30, 14400);
}

public sealed class RaidSessionRow
{
    public Guid RaidId { get; set; }
    public Guid MatchId { get; set; }
    public Guid SquadId { get; set; }
    public Guid HostPlayerId { get; set; }
    public string MapId { get; set; } = "";
    public RaidPhase Phase { get; set; }
    public string? Address { get; set; }
    public int? Port { get; set; }
    public DateTimeOffset Deadline { get; set; }
    public DateTimeOffset LastHostSeenAt { get; set; }
    public string DefinitionVersion { get; set; } = "";
    public string? PlanJson { get; set; }
}
public sealed class RaidEventRow
{
    public Guid RaidId { get; set; }
    public Guid EventInstanceId { get; set; }
    public string EventId { get; set; } = "";
    public DeltaForce.Application.RaidEventSelection SelectionMode { get; set; }
    public DeltaForce.Application.RaidEventPhase Phase { get; set; }
}
public sealed class RaidMemberRow
{
    public Guid RaidId { get; set; }
    public Guid PlayerId { get; set; }
    public Guid EntryId { get; set; }
    public long QueueSequence { get; set; }
    public bool IsActive { get; set; } = true;
    public bool Connected { get; set; }
    public bool Ready { get; set; }
    public RaidOutcome Outcome { get; set; }
    public string? SnapshotJson { get; set; }
    public string? TicketHash { get; set; }
    public string? TicketProtected { get; set; }
    public DateTimeOffset? TicketExpiresAt { get; set; }
    public bool TicketConsumed { get; set; }
    public bool Settled { get; set; }
    public string? ResultJson { get; set; }
}
public sealed class RaidItemLockRow
{
    public Guid ItemId { get; set; }
    public Guid RaidId { get; set; }
    public Guid PlayerId { get; set; }
}
public sealed class RaidCommandRow
{
    public Guid PlayerId { get; set; }
    public Guid RequestId { get; set; }
    public string PayloadHash { get; set; } = "";
    public string ResponseJson { get; set; } = "";
    public int StatusCode { get; set; }
}
public sealed class RaidSettlementRow
{
    public Guid RaidId { get; set; }
    public Guid PlayerId { get; set; }
    public string PayloadHash { get; set; } = "";
    public string ResponseJson { get; set; } = "";
}
public sealed class RaidItemClaimRow
{
    public Guid ItemId { get; set; }
    public Guid RaidId { get; set; }
    public Guid PlayerId { get; set; }
}
public sealed class PendingReturnRow
{
    public Guid ItemId { get; set; }
    public Guid PlayerId { get; set; }
    public Guid RaidId { get; set; }
    public string PayloadJson { get; set; } = "";
}

internal static class RaidSessionModel
{
    public static void Configure(ModelBuilder model)
    {
        var session = model.Entity<RaidSessionRow>();
        session.ToTable("RaidSessions"); session.HasKey(x => x.RaidId);
        session.Property(x => x.Phase).HasConversion<string>().HasMaxLength(32);
        session.Property(x => x.MapId).HasMaxLength(64);
        session.Property(x => x.Address).HasMaxLength(255);
        session.Property(x => x.DefinitionVersion).HasMaxLength(80);
        session.HasIndex(x => x.MatchId).IsUnique(); session.HasIndex(x => x.SquadId).IsUnique();
        var raidEvent = model.Entity<RaidEventRow>();
        raidEvent.ToTable("RaidEvents"); raidEvent.HasKey(e => new { e.RaidId, e.EventInstanceId });
        raidEvent.Property(e => e.EventId).HasMaxLength(128);
        raidEvent.Property(e => e.SelectionMode).HasConversion<string>().HasMaxLength(16);
        raidEvent.Property(e => e.Phase).HasConversion<string>().HasMaxLength(16);
        raidEvent.HasOne<RaidSessionRow>().WithMany().HasForeignKey(e => e.RaidId).OnDelete(DeleteBehavior.Restrict);
        var member = model.Entity<RaidMemberRow>();
        member.ToTable("RaidMembers"); member.HasKey(x => new { x.RaidId, x.PlayerId });
        member.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16);
        member.Property(x => x.TicketHash).HasMaxLength(64).IsUnicode(false);
        member.HasIndex(x => x.PlayerId).IsUnique().HasFilter("[IsActive] = 1");
        member.HasIndex(x => x.EntryId).IsUnique();
        member.HasOne<RaidSessionRow>().WithMany().HasForeignKey(x => x.RaidId).OnDelete(DeleteBehavior.Restrict);
        member.HasOne<PlayerRow>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        member.HasOne<RaidEntryRow>().WithOne().HasForeignKey<RaidMemberRow>(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        var itemLock = model.Entity<RaidItemLockRow>();
        itemLock.ToTable("RaidItemLocks"); itemLock.HasKey(x => x.ItemId);
        itemLock.HasIndex(x => new { x.RaidId, x.PlayerId });
        itemLock.HasOne<RaidMemberRow>().WithMany().HasForeignKey(x => new { x.RaidId, x.PlayerId }).OnDelete(DeleteBehavior.Restrict);
        var command = model.Entity<RaidCommandRow>();
        command.ToTable("RaidCommands"); command.HasKey(x => new { x.PlayerId, x.RequestId });
        command.Property(x => x.PayloadHash).HasMaxLength(64).IsUnicode(false);
        var settlement = model.Entity<RaidSettlementRow>();
        settlement.ToTable("RaidSettlements"); settlement.HasKey(x => new { x.RaidId, x.PlayerId });
        settlement.Property(x => x.PayloadHash).HasMaxLength(64).IsUnicode(false);
        settlement.HasOne<RaidMemberRow>().WithMany().HasForeignKey(x => new { x.RaidId, x.PlayerId }).OnDelete(DeleteBehavior.Restrict);
        var claim = model.Entity<RaidItemClaimRow>();
        claim.ToTable("RaidItemClaims"); claim.HasKey(x => new { x.RaidId, x.ItemId });
        claim.HasOne<RaidMemberRow>().WithMany().HasForeignKey(x => new { x.RaidId, x.PlayerId }).OnDelete(DeleteBehavior.Restrict);
        var pending = model.Entity<PendingReturnRow>();
        pending.ToTable("PendingReturns"); pending.HasKey(x => x.ItemId); pending.HasIndex(x => x.PlayerId);
        pending.HasOne<PlayerRow>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal static class RaidTransactions
{
    // One transaction-owned gate is sufficient for the temporary one-squad LAN server.
    // Always acquire it before player rows; inventory-only requests never acquire this gate.
    public static Task GateAsync(InventoryDbContext db, CancellationToken ct) => db.Database.ExecuteSqlRawAsync("""
        DECLARE @result int;
        EXEC @result = sys.sp_getapplock @Resource=N'DeltaForce.Raids', @LockMode='Exclusive',
            @LockOwner='Transaction', @LockTimeout=15000;
        IF @result < 0 THROW 51000, 'Raid transaction gate unavailable', 1;
        """, ct);
    public static async Task LockPlayersAsync(InventoryDbContext db, IEnumerable<Guid> players, CancellationToken ct)
    {
        foreach (Guid id in players.Distinct().Order())
            await db.Players.FromSqlInterpolated($"SELECT * FROM [Players] WITH (UPDLOCK,HOLDLOCK) WHERE [PlayerId]={id}").SingleAsync(ct);
    }
}
