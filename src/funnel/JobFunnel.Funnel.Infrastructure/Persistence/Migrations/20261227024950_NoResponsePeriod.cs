using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobFunnel.Funnel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NoResponsePeriod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "NoResponseDays",
                schema: "funnel",
                table: "ReminderSettings",
                type: "int",
                nullable: false,
                // A tenant that already changed its settings keeps the default No-response Period.
                defaultValue: 30);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NoResponseDays",
                schema: "funnel",
                table: "ReminderSettings");
        }
    }
}
