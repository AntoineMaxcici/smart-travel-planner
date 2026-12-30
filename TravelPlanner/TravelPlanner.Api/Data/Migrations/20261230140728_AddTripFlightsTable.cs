using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TravelPlanner.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTripFlightsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TripFlights",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TripId = table.Column<int>(type: "integer", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Direction = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FlightNumber = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Time = table.Column<TimeOnly>(type: "time without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TripFlights", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TripFlights_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TripFlights_Trips_TripId",
                        column: x => x.TripId,
                        principalTable: "Trips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TripFlights_TripId_UserId_Direction",
                table: "TripFlights",
                columns: new[] { "TripId", "UserId", "Direction" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TripFlights_UserId",
                table: "TripFlights",
                column: "UserId");

            // Each trip's flights so far were its owner's: they become the owner's rows, before the old columns go.
            migrationBuilder.Sql("""
                INSERT INTO "TripFlights" ("TripId", "UserId", "Direction", "FlightNumber", "Date", "Time")
                SELECT "Id", "UserId", 'Outbound', "OutboundFlightNumber", "OutboundFlightDate", "OutboundFlightTime"
                FROM "Trips"
                WHERE "OutboundFlightNumber" IS NOT NULL AND "OutboundFlightDate" IS NOT NULL AND "OutboundFlightTime" IS NOT NULL;
                INSERT INTO "TripFlights" ("TripId", "UserId", "Direction", "FlightNumber", "Date", "Time")
                SELECT "Id", "UserId", 'Return', "ReturnFlightNumber", "ReturnFlightDate", "ReturnFlightTime"
                FROM "Trips"
                WHERE "ReturnFlightNumber" IS NOT NULL AND "ReturnFlightDate" IS NOT NULL AND "ReturnFlightTime" IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "OutboundFlightDate",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "OutboundFlightNumber",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "OutboundFlightTime",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ReturnFlightDate",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ReturnFlightNumber",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ReturnFlightTime",
                table: "Trips");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "OutboundFlightDate",
                table: "Trips",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutboundFlightNumber",
                table: "Trips",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "OutboundFlightTime",
                table: "Trips",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReturnFlightDate",
                table: "Trips",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReturnFlightNumber",
                table: "Trips",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "ReturnFlightTime",
                table: "Trips",
                type: "time without time zone",
                nullable: true);

            // Back to one flight each way per trip: the owner's. Friends' flights have nowhere to go.
            migrationBuilder.Sql("""
                UPDATE "Trips" AS t
                SET "OutboundFlightNumber" = f."FlightNumber", "OutboundFlightDate" = f."Date", "OutboundFlightTime" = f."Time"
                FROM "TripFlights" AS f
                WHERE f."TripId" = t."Id" AND f."UserId" = t."UserId" AND f."Direction" = 'Outbound';
                UPDATE "Trips" AS t
                SET "ReturnFlightNumber" = f."FlightNumber", "ReturnFlightDate" = f."Date", "ReturnFlightTime" = f."Time"
                FROM "TripFlights" AS f
                WHERE f."TripId" = t."Id" AND f."UserId" = t."UserId" AND f."Direction" = 'Return';
                """);

            migrationBuilder.DropTable(
                name: "TripFlights");
        }
    }
}
