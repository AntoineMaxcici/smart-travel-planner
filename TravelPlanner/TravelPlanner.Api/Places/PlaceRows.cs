using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;

namespace TravelPlanner.Api.Places;

/// <summary>Saving a Google Places match: one row per Google place, shared by every stop that uses it.</summary>
public static class PlaceRows
{
    /// <summary>Copies the real name, address and position onto the stop and links it to its place row.</summary>
    public static void Apply(ItineraryStop stop, PlaceMatch match, int placeId)
    {
        stop.PlaceId = placeId;
        stop.DisplayName = Truncate(match.Name, 200)!;
        stop.DisplayAddress = Truncate(match.FormattedAddress, 300) ?? stop.DisplayAddress;
        stop.DisplayLatitude = match.Latitude;
        stop.DisplayLongitude = match.Longitude;
        stop.Category ??= Truncate(match.PrimaryCategory, 100);
    }

    // Insert-or-update in one statement, so two trips generating at once can't both insert the same place.
    public static async Task<int> UpsertAsync(AppDbContext database, PlaceMatch match, TimeProvider clock, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var name = Truncate(match.Name, 200)!;
        var address = Truncate(match.FormattedAddress, 300);
        var category = Truncate(match.PrimaryCategory, 100);
        var mapsUri = Truncate(match.GoogleMapsUri, 500);
        var hours = match.OpeningHours is { Count: > 0 } lines ? JsonSerializer.Serialize(lines) : null;
        var ids = await database.Database.SqlQuery<int>($"""
            INSERT INTO "Places" ("GooglePlaceId", "Name", "FormattedAddress", "Latitude", "Longitude", "PrimaryCategory",
                                  "GoogleMapsUri", "OpeningHours", "LastEnrichedAtUtc", "CreatedAtUtc", "UpdatedAtUtc")
            VALUES ({match.GooglePlaceId}, {name}, {address}, {match.Latitude}, {match.Longitude}, {category},
                    {mapsUri}, CAST({hours} AS jsonb), {now}, {now}, {now})
            ON CONFLICT ("GooglePlaceId") DO UPDATE SET
                "Name" = EXCLUDED."Name", "FormattedAddress" = EXCLUDED."FormattedAddress",
                "Latitude" = EXCLUDED."Latitude", "Longitude" = EXCLUDED."Longitude",
                "PrimaryCategory" = EXCLUDED."PrimaryCategory", "GoogleMapsUri" = EXCLUDED."GoogleMapsUri",
                "OpeningHours" = EXCLUDED."OpeningHours", "LastEnrichedAtUtc" = EXCLUDED."LastEnrichedAtUtc",
                "UpdatedAtUtc" = EXCLUDED."UpdatedAtUtc"
            RETURNING "Id" AS "Value"
            """).ToListAsync(cancellationToken);
        return ids[0];
    }

    public static string? Truncate(string? value, int length)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        return value.Length <= length ? value : value[..length];
    }
}