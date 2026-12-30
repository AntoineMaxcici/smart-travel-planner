using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

// AddTripFlightsTable runs on Azure when main deploys: the flights already saved on trips must come through it.
public sealed class TripFlightsMigrationTests : IAsyncLifetime
{
    private const string Before = "20261229200000_AddFlights";
    private const string Migration = "20261230140728_AddTripFlightsTable";
    private readonly string databaseName = "travelplanner_migration_tests_" + Guid.NewGuid().ToString("N");
    private readonly AppDbContext database;

    public TripFlightsMigrationTests()
    {
        var configuration = new ConfigurationBuilder().AddUserSecrets<Program>(optional: true).Build();
        var baseConnection = Environment.GetEnvironmentVariable("TRAVELPLANNER_TEST_DATABASE")
            ?? configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Set TRAVELPLANNER_TEST_DATABASE or the API's DefaultConnection user secret to a PostgreSQL connection with database creation permission.");
        var connection = new NpgsqlConnectionStringBuilder(baseConnection) { Database = databaseName }.ConnectionString;
        database = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
    }

    public Task InitializeAsync() => database.GetService<IMigrator>().MigrateAsync(Before);

    public async Task DisposeAsync()
    {
        try
        {
            // Never delete anything but this test's own database.
            Assert.StartsWith("travelplanner_migration_tests_", databaseName);
            Assert.Equal(databaseName, database.Database.GetDbConnection().Database);
            await database.Database.EnsureDeletedAsync();
        }
        finally { await database.DisposeAsync(); }
    }

    // Two owners; their trips have both flights, one flight, none, and a flight with a missing part.
    private async Task SeedOldTripsAsync()
    {
        await database.Database.ExecuteSqlRawAsync("""
            INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "CreatedAtUtc", "DisplayName")
            VALUES ('owner-1', 'ana@example.com', 'ANA@EXAMPLE.COM', 'ana@example.com', 'ANA@EXAMPLE.COM', true, false, false, true, 0, now(), 'Ana'),
                   ('owner-2', 'ben@example.com', 'BEN@EXAMPLE.COM', 'ben@example.com', 'BEN@EXAMPLE.COM', true, false, false, true, 0, now(), 'Ben');
            INSERT INTO "Trips" ("Id", "UserId", "DestinationName", "StartDate", "EndDate", "BudgetLevel", "Status", "CreatedAtUtc", "UpdatedAtUtc",
                "ArrivalTimeLocal", "DepartureTimeLocal",
                "OutboundFlightNumber", "OutboundFlightDate", "OutboundFlightTime", "ReturnFlightNumber", "ReturnFlightDate", "ReturnFlightTime")
            VALUES (1, 'owner-1', 'Lisbon', '2027-01-04', '2027-01-07', 'Medium', 'Ready', now(), now(), '14:30', '18:00',
                    'TP1234', '2027-01-04', '14:30', 'TP1235', '2027-01-07', '18:00'),
                   (2, 'owner-2', 'Rome', '2027-02-01', '2027-02-03', 'Low', 'Draft', now(), now(), NULL, NULL,
                    'AZ610', '2027-01-31', '22:10', NULL, NULL, NULL),
                   (3, 'owner-1', 'Paris', '2027-03-01', '2027-03-02', 'High', 'Draft', now(), now(), '09:00', NULL,
                    NULL, NULL, NULL, NULL, NULL, NULL),
                   (4, 'owner-2', 'Madrid', '2027-04-01', '2027-04-02', 'Medium', 'Draft', now(), now(), NULL, NULL,
                    'IB3100', '2027-04-01', NULL, NULL, NULL, NULL);
            SELECT setval(pg_get_serial_sequence('"Trips"', 'Id'), 4);
            """);
    }

    [Fact]
    public async Task EachTripsFlightsBecomeItsOwnersRows()
    {
        await SeedOldTripsAsync();

        await database.GetService<IMigrator>().MigrateAsync(Migration);

        var rows = await database.TripFlights.AsNoTracking().OrderBy(f => f.TripId).ThenBy(f => f.Direction).ToListAsync();
        Assert.Equal(
        [
            (1, "owner-1", FlightDirection.Outbound, "TP1234", new DateOnly(2027, 1, 4), new TimeOnly(14, 30)),
            (1, "owner-1", FlightDirection.Return, "TP1235", new DateOnly(2027, 1, 7), new TimeOnly(18, 0)),
            (2, "owner-2", FlightDirection.Outbound, "AZ610", new DateOnly(2027, 1, 31), new TimeOnly(22, 10))
        ], rows.Select(f => (f.TripId, f.UserId, f.Direction, f.FlightNumber, f.Date, f.Time)));
        // Nothing else about the trips changes: four trips, with the times they had.
        var trips = await database.Trips.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
        Assert.Equal([1, 2, 3, 4], trips.Select(t => t.Id));
        Assert.Equal(new TimeOnly(14, 30), trips[0].ArrivalTimeLocal);
        Assert.Equal(new TimeOnly(18, 0), trips[0].DepartureTimeLocal);
        Assert.Equal(new TimeOnly(9, 0), trips[2].ArrivalTimeLocal);

        // The new table works as the model expects: a friend's flight on the same trip is a row of its own.
        await database.Database.ExecuteSqlRawAsync("""
            INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount", "CreatedAtUtc")
            VALUES ('friend-1', 'cy@example.com', 'CY@EXAMPLE.COM', 'cy@example.com', 'CY@EXAMPLE.COM', true, false, false, true, 0, now());
            INSERT INTO "TripFlights" ("TripId", "UserId", "Direction", "FlightNumber", "Date", "Time")
            VALUES (1, 'friend-1', 'Outbound', 'FR8350', '2027-01-04', '16:05');
            """);
        Assert.Equal(3, await database.TripFlights.CountAsync(f => f.TripId == 1));
    }

    [Fact]
    public async Task GoingBackPutsTheOwnersFlightsOnTheTripsAgain()
    {
        await SeedOldTripsAsync();
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync(Migration);

        await migrator.MigrateAsync(Before);

        Assert.Equal(["TP1234", "AZ610", null, null], await Column("OutboundFlightNumber"));
        Assert.Equal(["14:30:00", "22:10:00", null, null], await Column("OutboundFlightTime"));
        Assert.Equal(["2027-01-07", null, null, null], await Column("ReturnFlightDate"));
        Assert.Equal(["18:00:00", null, null, null], await Column("ReturnFlightTime"));
        // A flight with a missing part was never a flight the app could show, so it isn't carried over.
    }

    // One of the old flight columns of every trip, as text, in trip order. The name is one of the fixed names above.
    private async Task<List<string?>> Column(string column) =>
        await database.Database.SqlQueryRaw<string?>("SELECT \"" + column + "\"::text AS \"Value\" FROM \"Trips\" ORDER BY \"Id\"").ToListAsync();
}
