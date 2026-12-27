using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobFunnel.Funnel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Outbox",
                schema: "funnel",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "json", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    TraceParent = table.Column<string>(type: "varchar(55)", unicode: false, maxLength: 55, nullable: true),
                    TraceState = table.Column<string>(type: "varchar(512)", unicode: false, maxLength: 512, nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Outbox", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Outbox_Unpublished",
                schema: "funnel",
                table: "Outbox",
                column: "Id",
                filter: "[PublishedAt] IS NULL");

            TenantIsolation.AddOutbox(migrationBuilder, "funnel.Outbox");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolation.DropOutbox(migrationBuilder, "funnel.Outbox");

            migrationBuilder.DropTable(
                name: "Outbox",
                schema: "funnel");
        }
    }
}
