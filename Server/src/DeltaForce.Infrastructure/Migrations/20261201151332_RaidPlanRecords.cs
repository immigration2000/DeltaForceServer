using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeltaForce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RaidPlanRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PlanJson",
                table: "RaidSessions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RaidEvents",
                columns: table => new
                {
                    RaidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventInstanceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    SelectionMode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Phase = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaidEvents", x => new { x.RaidId, x.EventInstanceId });
                    table.ForeignKey(
                        name: "FK_RaidEvents_RaidSessions_RaidId",
                        column: x => x.RaidId,
                        principalTable: "RaidSessions",
                        principalColumn: "RaidId",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RaidEvents");

            migrationBuilder.DropColumn(
                name: "PlanJson",
                table: "RaidSessions");
        }
    }
}
