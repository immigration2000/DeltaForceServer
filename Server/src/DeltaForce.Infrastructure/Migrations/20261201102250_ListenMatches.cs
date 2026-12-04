using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeltaForce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ListenMatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsListenQueue",
                table: "RaidEntries",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ListenMatchId",
                table: "RaidEntries",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ListenMatches",
                columns: table => new
                {
                    MatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HostPlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ListenMatches", x => x.MatchId);
                    table.ForeignKey(
                        name: "FK_ListenMatches_Players_HostPlayerId",
                        column: x => x.HostPlayerId,
                        principalTable: "Players",
                        principalColumn: "PlayerId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RaidEntries_ListenMatchId",
                table: "RaidEntries",
                column: "ListenMatchId");

            migrationBuilder.CreateIndex(
                name: "IX_RaidEntries_ListenWaiting",
                table: "RaidEntries",
                columns: new[] { "MapId", "CreatedAt", "EntryId" },
                filter: "[IsListenQueue] = 1 AND [IsActive] = 1 AND [ListenMatchId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ListenMatches_HostPlayerId",
                table: "ListenMatches",
                column: "HostPlayerId");

            migrationBuilder.AddForeignKey(
                name: "FK_RaidEntries_ListenMatches_ListenMatchId",
                table: "RaidEntries",
                column: "ListenMatchId",
                principalTable: "ListenMatches",
                principalColumn: "MatchId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RaidEntries_ListenMatches_ListenMatchId",
                table: "RaidEntries");

            migrationBuilder.DropTable(
                name: "ListenMatches");

            migrationBuilder.DropIndex(
                name: "IX_RaidEntries_ListenMatchId",
                table: "RaidEntries");

            migrationBuilder.DropIndex(
                name: "IX_RaidEntries_ListenWaiting",
                table: "RaidEntries");

            migrationBuilder.DropColumn(
                name: "IsListenQueue",
                table: "RaidEntries");

            migrationBuilder.DropColumn(
                name: "ListenMatchId",
                table: "RaidEntries");
        }
    }
}
