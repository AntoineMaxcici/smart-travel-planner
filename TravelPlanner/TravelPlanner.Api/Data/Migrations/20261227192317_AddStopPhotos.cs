using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelPlanner.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStopPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PhotoCheckedAtUtc",
                table: "ItineraryStops",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoCredit",
                table: "ItineraryStops",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoSourceUrl",
                table: "ItineraryStops",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoUrl",
                table: "ItineraryStops",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PhotoCheckedAtUtc",
                table: "ItineraryStops");

            migrationBuilder.DropColumn(
                name: "PhotoCredit",
                table: "ItineraryStops");

            migrationBuilder.DropColumn(
                name: "PhotoSourceUrl",
                table: "ItineraryStops");

            migrationBuilder.DropColumn(
                name: "PhotoUrl",
                table: "ItineraryStops");
        }
    }
}
