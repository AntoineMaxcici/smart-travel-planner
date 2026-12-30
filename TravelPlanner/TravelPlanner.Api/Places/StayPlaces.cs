using Microsoft.Extensions.Caching.Memory;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Places;

/// <summary>
/// Hotels offered under "Where are you staying?" as the traveller types: Google's lodging autocomplete, only inside
/// the trip's destination. The destination's centre is looked up once and kept, and recent answers are kept too, so
/// typing back and forth or two people planning the same city don't repeat the requests.
/// </summary>
public sealed class StayPlaces(IStayAutocomplete autocomplete, IPlaceSearch places, PlacesAccess access, IMemoryCache cache,
    ILogger<StayPlaces> logger)
{
    public const int MinimumLength = 3;
    public const int MaximumLength = 100;
    public const int MaximumDestinationLength = 100;
    /// <summary>A city and its outskirts: only hotels within this distance of the destination's centre show.</summary>
    public const double RadiusMeters = 30_000;
    public static readonly TimeSpan CenterCacheFor = TimeSpan.FromDays(30);
    /// <summary>A destination Google doesn't know is asked again later, in case it was a passing failure.</summary>
    public static readonly TimeSpan UnknownCenterCacheFor = TimeSpan.FromHours(1);
    public static readonly TimeSpan AnswerCacheFor = TimeSpan.FromHours(6);

    private sealed record Center(double Latitude, double Longitude);

    /// <summary>Empty for fewer than three letters, without a destination Google knows, without a key or when Google can't be reached.</summary>
    public async Task<IReadOnlyList<StayPlaceDto>> SuggestAsync(string? text, string? destination, CancellationToken cancellationToken)
    {
        var query = Clean(text);
        var near = Clean(destination);
        if (query.Length is < MinimumLength or > MaximumLength || near.Length is 0 or > MaximumDestinationLength) return [];
        if (!autocomplete.IsConfigured || access.IsPaused) return [];

        var key = (nameof(StayPlaces), query.ToUpperInvariant(), near.ToUpperInvariant());
        if (cache.TryGetValue(key, out IReadOnlyList<StayPlaceDto>? known) && known is not null) return known;
        try
        {
            // No known place to search in: nothing is suggested rather than hotels from anywhere.
            if (await CenterAsync(near, cancellationToken) is not { } center) return [];
            var found = await autocomplete.SuggestAsync(query, center.Latitude, center.Longitude, RadiusMeters, cancellationToken);
            IReadOnlyList<StayPlaceDto> result = found
                .Select(p => new StayPlaceDto { Name = p.Name, Address = p.Address, PlaceId = p.PlaceId })
                .ToArray();
            if (result.Count > 0) cache.Set(key, result, AnswerCacheFor);
            return result;
        }
        catch (PlacesAccessDeniedException)
        {
            if (access.MarkRefused()) logger.LogWarning("Google Places refused the API key; hotel suggestions are paused.");
            return [];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    // The destination's position, from the same Text Search the stops use; null when Google has none.
    private async Task<Center?> CenterAsync(string destination, CancellationToken cancellationToken)
    {
        var key = (nameof(StayPlaces), "center", destination.ToUpperInvariant());
        if (cache.TryGetValue(key, out Center? known)) return known;
        if (!places.IsConfigured) return null;
        var match = await places.FindAsync(new PlaceQuery(destination, null, null, null), cancellationToken);
        var center = match is null ? null : new Center(match.Latitude, match.Longitude);
        cache.Set(key, center, center is null ? UnknownCenterCacheFor : CenterCacheFor);
        return center;
    }

    private static string Clean(string? text) => string.Join(' ', (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
