using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobFunnel.Funnel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Reminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StatusEnteredAt",
                schema: "funnel",
                table: "Opportunities",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReminderSettings",
                schema: "funnel",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FollowUpDays = table.Column<int>(type: "int", nullable: false),
                    NoResponseDays = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReminderSettings", x => x.TenantId);
                });

            // Every table is confined to the session's tenant (ADR 0008). StatusEnteredAt is left
            // null on the opportunities already stored rather than backfilled: the backfill would
            // have to switch row-level security off, since a migration sees only one tenant. The
            // aggregate and the list read a null from the transitions instead.
            TenantIsolation.AddTable(migrationBuilder, "funnel.ReminderSettings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolation.DropTable(migrationBuilder, "funnel.ReminderSettings");

            migrationBuilder.DropTable(
                name: "ReminderSettings",
                schema: "funnel");

            migrationBuilder.DropColumn(
                name: "StatusEnteredAt",
                schema: "funnel",
                table: "Opportunities");
        }
    }
}
