using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeltaForce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ListenRaidLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RaidEntries_State",
                table: "RaidEntries");

            migrationBuilder.AddColumn<long>(
                name: "QueueSequence",
                table: "RaidEntries",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("SqlServer:Identity", "1, 1");

            migrationBuilder.AddColumn<Guid>(
                name: "SessionRaidId",
                table: "RaidEntries",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PendingReturns",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RaidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingReturns", x => x.ItemId);
                    table.ForeignKey(
                        name: "FK_PendingReturns_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "PlayerId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RaidCommands",
                columns: table => new
                {
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayloadHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ResponseJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    StatusCode = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaidCommands", x => new { x.PlayerId, x.RequestId });
                });

            migrationBuilder.CreateTable(
                name: "RaidSessions",
                columns: table => new
                {
                    RaidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SquadId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HostPlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MapId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Phase = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    Port = table.Column<int>(type: "int", nullable: true),
                    Deadline = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastHostSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DefinitionVersion = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaidSessions", x => x.RaidId);
                });

            migrationBuilder.CreateTable(
                name: "RaidMembers",
                columns: table => new
                {
                    RaidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QueueSequence = table.Column<long>(type: "bigint", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Connected = table.Column<bool>(type: "bit", nullable: false),
                    Ready = table.Column<bool>(type: "bit", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    SnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TicketHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    TicketProtected = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TicketExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TicketConsumed = table.Column<bool>(type: "bit", nullable: false),
                    Settled = table.Column<bool>(type: "bit", nullable: false),
                    ResultJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaidMembers", x => new { x.RaidId, x.PlayerId });
                    table.ForeignKey(
                        name: "FK_RaidMembers_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "PlayerId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RaidMembers_RaidEntries_EntryId",
                        column: x => x.EntryId,
                        principalTable: "RaidEntries",
                        principalColumn: "EntryId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RaidMembers_RaidSessions_RaidId",
                        column: x => x.RaidId,
                        principalTable: "RaidSessions",
                        principalColumn: "RaidId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RaidItemClaims",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RaidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaidItemClaims", x => new { x.RaidId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_RaidItemClaims_RaidMembers_RaidId_PlayerId",
                        columns: x => new { x.RaidId, x.PlayerId },
                        principalTable: "RaidMembers",
                        principalColumns: new[] { "RaidId", "PlayerId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RaidItemLocks",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RaidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaidItemLocks", x => x.ItemId);
                    table.ForeignKey(
                        name: "FK_RaidItemLocks_RaidMembers_RaidId_PlayerId",
                        columns: x => new { x.RaidId, x.PlayerId },
                        principalTable: "RaidMembers",
                        principalColumns: new[] { "RaidId", "PlayerId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RaidSettlements",
                columns: table => new
                {
                    RaidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayloadHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ResponseJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaidSettlements", x => new { x.RaidId, x.PlayerId });
                    table.ForeignKey(
                        name: "FK_RaidSettlements_RaidMembers_RaidId_PlayerId",
                        columns: x => new { x.RaidId, x.PlayerId },
                        principalTable: "RaidMembers",
                        principalColumns: new[] { "RaidId", "PlayerId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_RaidEntries_State",
                table: "RaidEntries",
                sql: "([Status] IN (N'Reserved', N'Matched', N'InRaid') AND [IsActive] = 1) OR ([Status] IN (N'Cancelled', N'Finished') AND [IsActive] = 0)");

            migrationBuilder.CreateIndex(
                name: "IX_PendingReturns_PlayerId",
                table: "PendingReturns",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_RaidItemClaims_RaidId_PlayerId",
                table: "RaidItemClaims",
                columns: new[] { "RaidId", "PlayerId" });

            migrationBuilder.CreateIndex(
                name: "IX_RaidItemLocks_RaidId_PlayerId",
                table: "RaidItemLocks",
                columns: new[] { "RaidId", "PlayerId" });

            migrationBuilder.CreateIndex(
                name: "IX_RaidMembers_EntryId",
                table: "RaidMembers",
                column: "EntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RaidMembers_PlayerId",
                table: "RaidMembers",
                column: "PlayerId",
                unique: true,
                filter: "[IsActive] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_RaidSessions_MatchId",
                table: "RaidSessions",
                column: "MatchId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RaidSessions_SquadId",
                table: "RaidSessions",
                column: "SquadId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PendingReturns");

            migrationBuilder.DropTable(
                name: "RaidCommands");

            migrationBuilder.DropTable(
                name: "RaidItemClaims");

            migrationBuilder.DropTable(
                name: "RaidItemLocks");

            migrationBuilder.DropTable(
                name: "RaidSettlements");

            migrationBuilder.DropTable(
                name: "RaidMembers");

            migrationBuilder.DropTable(
                name: "RaidSessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_RaidEntries_State",
                table: "RaidEntries");

            migrationBuilder.DropColumn(
                name: "QueueSequence",
                table: "RaidEntries");

            migrationBuilder.DropColumn(
                name: "SessionRaidId",
                table: "RaidEntries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_RaidEntries_State",
                table: "RaidEntries",
                sql: "([Status] = N'Reserved' AND [IsActive] = 1) OR ([Status] = N'Cancelled' AND [IsActive] = 0)");
        }
    }
}
