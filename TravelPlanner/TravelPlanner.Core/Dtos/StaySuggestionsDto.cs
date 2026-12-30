namespace TravelPlanner.Core.Dtos;

// GET /api/trips/{id}/stay-suggestions: places to stay near the planned stops, for a trip with none chosen yet.
public sealed record StaySuggestionsDto
{
    public required IReadOnlyList<HotelSuggestionDto> Hotels { get; init; }
    /// <summary>How many of the plan's stops have a position, to read "close to 8 of your 12 stops".</summary>
    public required int StopCount { get; init; }
}

public sealed record HotelSuggestionDto
{
    public required string Name { get; init; }
    public required string? Address { get; init; }
    /// <summary>Google's rating out of 5, and how many reviews it comes from.</summary>
    public required double? Rating { get; init; }
    public required int? RatingCount { get; init; }
    /// <summary>"$" to "$$$$" from Google's price level, or null when Google has none.</summary>
    public required string? PriceText { get; init; }
    public required string? GoogleMapsUri { get; init; }
    /// <summary>Stops within walking distance (2 km).</summary>
    public required int StopsNearby { get; init; }
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }
}

// GET /api/places/stays?q=&destination=: hotels whose name starts like what is typed under "Where are you staying?".
public sealed record StayPlaceDto
{
    public required string Name { get; init; }
    /// <summary>The rest of Google's line: street and town, or null.</summary>
    public required string? Address { get; init; }
    public required string PlaceId { get; init; }
}
