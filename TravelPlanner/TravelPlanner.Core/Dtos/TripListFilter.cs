namespace TravelPlanner.Core.Dtos;

/// <summary>Which trips My Trips shows: <see cref="Upcoming"/> ends today or later, <see cref="Past"/> ended before today.</summary>
public enum TripTimeFilter { All, Upcoming, Past }

/// <summary>The search and time rules the API applies, for the fake API and for trusting a server's answer.</summary>
public static class TripListFilter
{
    public const int MaximumSearchLength = 200;

    /// <summary>The destination contains the search text, ignoring case; and the trip is upcoming or past as asked.</summary>
    public static bool Matches(TripSummaryDto trip, string? search, TripTimeFilter when, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(trip);
        var text = search?.Trim();
        if (!string.IsNullOrEmpty(text) && !trip.DestinationName.Contains(text, StringComparison.OrdinalIgnoreCase)) return false;
        return when switch
        {
            TripTimeFilter.Upcoming => trip.EndDate >= today,
            TripTimeFilter.Past => trip.EndDate < today,
            _ => true
        };
    }

    /// <summary>"upcoming", "past", or null for all trips (the API's when= values).</summary>
    public static string? ToQueryValue(TripTimeFilter when) => when switch
    {
        TripTimeFilter.Upcoming => "upcoming",
        TripTimeFilter.Past => "past",
        _ => null
    };
}
