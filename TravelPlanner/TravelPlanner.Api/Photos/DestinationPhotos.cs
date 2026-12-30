using Microsoft.Extensions.Caching.Memory;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Photos;

/// <summary>
/// The photo on a trip's card in My Trips: Wikipedia's free lead image of the destination, looked up once per
/// destination and kept, so everyone going to Lisbon shares one lookup. A destination with no photo is asked again a
/// day later; a lookup that failed is not kept at all.
/// </summary>
public sealed class DestinationPhotos(IDestinationPhotoFinder finder, IMemoryCache cache, ILogger<DestinationPhotos> logger)
{
    public const int MaximumNameLength = 200;
    public static readonly TimeSpan FoundCacheFor = TimeSpan.FromDays(30);
    public static readonly TimeSpan NoneCacheFor = TimeSpan.FromDays(1);

    private sealed record Answer(DestinationPhotoDto? Photo);

    public async Task<DestinationPhotoDto?> FindAsync(string? name, string? countryCode, CancellationToken cancellationToken)
    {
        var destination = string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (destination.Length is 0 or > MaximumNameLength) return null;
        var country = countryCode is { Length: 2 } code && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : "";
        var key = (nameof(DestinationPhotos), destination.ToUpperInvariant(), country);
        if (cache.TryGetValue(key, out Answer? known) && known is not null) return known.Photo;
        try
        {
            var photo = await finder.FindAsync(destination, cancellationToken);
            cache.Set(key, new Answer(photo), photo is null ? NoneCacheFor : FoundCacheFor);
            return photo;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
                                   || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Destination photo lookup failed.");
            return null;
        }
    }
}
