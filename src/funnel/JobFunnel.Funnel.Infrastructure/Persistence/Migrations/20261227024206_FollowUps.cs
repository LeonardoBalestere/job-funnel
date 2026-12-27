using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobFunnel.Funnel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FollowUps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StatusEnteredAt",
                schema: "funnel",
                table: "Opportunities",
                type: "datetimeoffset",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.CreateTable(
                name: "ReminderSettings",
                schema: "funnel",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FollowUpDays = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReminderSettings", x => x.TenantId);
                });

            // Every tenant's opportunities get the time they entered their status, as the
            // aggregate now keeps it: the latest transition that still counts and brought it
            // there other than a correction; else, for a status only reached by a voided skip,
            // the latest transition; else, never moved, when it entered the funnel. Row-level
            // security would confine the update to the migrating session's tenant, so the policy
            // is off for this one statement.
            migrationBuilder.Sql($"ALTER SECURITY POLICY {TenantIsolation.PolicyName} WITH (STATE = OFF);");
            migrationBuilder.Sql("""
                UPDATE o SET StatusEnteredAt = COALESCE(
                    (SELECT TOP (1) t.OccurredAt
                       FROM funnel.Transitions t
                      WHERE t.TenantId = o.TenantId AND t.OpportunityId = o.Id
                        AND t.Voided = 0 AND t.ToStatus = o.Status
                        AND NOT (t.FromStatus <> 'Discarded' AND t.ToStatus <> 'Discarded'
                                 AND CHARINDEX(',' + t.ToStatus + ',', ',New,ToApply,Applied,Interview,Offer,Accepted,')
                                   < CHARINDEX(',' + t.FromStatus + ',', ',New,ToApply,Applied,Interview,Offer,Accepted,'))
                      ORDER BY t.OccurredAt DESC, t.Id DESC),
                    (SELECT MAX(t.OccurredAt)
                       FROM funnel.Transitions t
                      WHERE t.TenantId = o.TenantId AND t.OpportunityId = o.Id),
                    o.CreatedAt)
                FROM funnel.Opportunities o;
                """);
            migrationBuilder.Sql($"ALTER SECURITY POLICY {TenantIsolation.PolicyName} WITH (STATE = ON);");

            // Every table is confined to the session's tenant (ADR 0008).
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
