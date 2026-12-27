using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelPlanner.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SnapshotPlanDestination : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PlannedCountryCode",
                table: "Itineraries",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlannedDestination",
                table: "Itineraries",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PlannedCountryCode",
                table: "Itineraries");

            migrationBuilder.DropColumn(
                name: "PlannedDestination",
                table: "Itineraries");
        }
    }
}
