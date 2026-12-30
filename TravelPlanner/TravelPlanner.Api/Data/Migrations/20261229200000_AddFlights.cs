using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelPlanner.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFlights : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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
    }
}
