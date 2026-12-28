using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Places;

/// <summary>
/// Suggests three places to stay for a planned trip that has none: hotels matching the budget, near the middle of the
/// plan's stops, ranked by how many stops are within walking distance and then by rating.
/// </summary>
public sealed class StaySuggestions(AppDbContext database, IHotelSearch search, PlacesAccess access, IMemoryCache cache,
    ILogger<StaySuggestions> logger)
{
    public const int Count = 3;
    public const double WalkingKm = 2;
    private const double SearchRadiusMeters = 1500;
    private const double MaximumFromCenterKm = 5;
    private const double MinimumRating = 3.8;
    private const int MinimumReviews = 30;
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(6);

    /// <summary>Null when the trip isn't the user's; an empty list when there is nothing to suggest.</summary>
    public async Task<StaySuggestionsDto?> SuggestAsync(int tripId, string userId, CancellationToken cancellationToken)
    {
        var trip = await database.Trips.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tripId && t.UserId == userId, cancellationToken);
        if (trip is null) return null;
        var points = await database.ItineraryStops.AsNoTracking()
            .Where(s => s.ItineraryDay.Itinerary.TripId == tripId && s.ItineraryDay.Itinerary.IsCurrent && s.DisplayLatitude != null && s.DisplayLongitude != null)
            .Select(s => new { Itinerary = s.ItineraryDay.ItineraryId, Latitude = s.DisplayLatitude!.Value, Longitude = s.DisplayLongitude!.Value })
            .ToListAsync(cancellationToken);
        var none = new StaySuggestionsDto { Hotels = [], StopCount = points.Count };
        if (!string.IsNullOrWhiteSpace(trip.StayAddress) || points.Count < 2 || !search.IsConfigured || access.IsPaused) return none;

        var key = (nameof(StaySuggestions), points[0].Itinerary, trip.BudgetLevel);
        if (cache.TryGetValue(key, out StaySuggestionsDto? cached) && cached is not null) return cached;

        // The median, not the mean: a day trip to another town shouldn't pull the hotel out of the city.
        var center = (Latitude: Median(points.Select(p => p.Latitude)), Longitude: Median(points.Select(p => p.Longitude)));
        IReadOnlyList<HotelMatch> found;
        try
        {
            found = await search.FindAsync(Query(trip), center.Latitude, center.Longitude, SearchRadiusMeters,
                trip.DestinationCountryCode, 12, cancellationToken);
        }
        catch (PlacesAccessDeniedException)
        {
            if (access.MarkRefused()) logger.LogWarning("Google Places refused the API key; hotel suggestions are paused.");
            return none;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return none;
        }

        var hotels = found
            .Where(h => StopOrdering.DistanceKm(h.Latitude, h.Longitude, center.Latitude, center.Longitude) <= MaximumFromCenterKm)
            .Where(h => h.Rating is not { } rating || (rating >= MinimumRating && h.RatingCount is not < MinimumReviews))
            .Select(h => (Hotel: h, Nearby: points.Count(p => StopOrdering.DistanceKm(h.Latitude, h.Longitude, p.Latitude, p.Longitude) <= WalkingKm)))
            .OrderByDescending(h => h.Nearby).ThenByDescending(h => h.Hotel.Rating ?? 0).ThenByDescending(h => h.Hotel.RatingCount ?? 0)
            .DistinctBy(h => h.Hotel.PlaceId)
            .Take(Count)
            .Select(h => new HotelSuggestionDto
            {
                Name = h.Hotel.Name, Address = h.Hotel.Address, Rating = h.Hotel.Rating, RatingCount = h.Hotel.RatingCount,
                PriceText = PriceText(h.Hotel.PriceLevel), StopsNearby = h.Nearby,
                GoogleMapsUri = Uri.TryCreate(h.Hotel.GoogleMapsUri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null,
                Latitude = h.Hotel.Latitude, Longitude = h.Hotel.Longitude
            })
            .ToArray();
        var result = new StaySuggestionsDto { Hotels = hotels, StopCount = points.Count };
        if (hotels.Length > 0) cache.Set(key, result, CacheFor);
        return result;
    }

    /// <summary>What to search for, by budget: "hostels and budget hotels in Lisbon".</summary>
    public static string Query(Trip trip) => trip.BudgetLevel switch
    {
        BudgetLevel.Low => "hostels and budget hotels",
        BudgetLevel.High => "5 star luxury hotels",
        _ => "well rated 3 and 4 star hotels"
    } + " in " + trip.DestinationName;

    public static string? PriceText(string? level) => level switch
    {
        "PRICE_LEVEL_INEXPENSIVE" => "$",
        "PRICE_LEVEL_MODERATE" => "$$",
        "PRICE_LEVEL_EXPENSIVE" => "$$$",
        "PRICE_LEVEL_VERY_EXPENSIVE" => "$$$$",
        _ => null
    };

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}