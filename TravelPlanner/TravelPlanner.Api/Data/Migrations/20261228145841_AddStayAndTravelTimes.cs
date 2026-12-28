using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelPlanner.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStayAndTravelTimes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "ArrivalTimeLocal",
                table: "Trips",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "DepartureTimeLocal",
                table: "Trips",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StayAddress",
                table: "Trips",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ArrivalTimeLocal",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "DepartureTimeLocal",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "StayAddress",
                table: "Trips");
        }
    }
}
