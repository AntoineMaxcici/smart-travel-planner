using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace TravelPlanner.Api.Places;

/// <summary>A hotel Google found near a point.</summary>
public sealed record HotelMatch(string PlaceId, string Name, string? Address, double Latitude, double Longitude,
    double? Rating, int? RatingCount, string? PriceLevel, string? GoogleMapsUri);

public interface IHotelSearch
{
    bool IsConfigured { get; }
    /// <summary>Up to <paramref name="count"/> places to stay matching <paramref name="text"/>, near the point.</summary>
    Task<IReadOnlyList<HotelMatch>> FindAsync(string text, double latitude, double longitude, double radiusMeters,
        string? regionCode, int count, CancellationToken cancellationToken = default);
}

/// <summary>
/// Places API (New) Text Search limited to lodging (https://developers.google.com/maps/documentation/places/web-service/text-search).
/// Rating and price level put this request in a higher price tier than the stop lookups, so it runs only when the
/// traveller opens a planned trip without a place to stay, and its answer is cached.
/// </summary>
public sealed class GoogleHotelSearch(HttpClient client, IOptions<GooglePlacesOptions> options) : IHotelSearch
{
    public const string FieldMask = "places.id,places.displayName,places.formattedAddress,places.location," +
        "places.rating,places.userRatingCount,places.priceLevel,places.googleMapsUri";
    private const int MaximumResponseBytes = 512 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.ApiKey) && !options.Value.ApiKey.Any(char.IsControl);

    public async Task<IReadOnlyList<HotelMatch>> FindAsync(string text, double latitude, double longitude, double radiusMeters,
        string? regionCode, int count, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return [];
        using var request = new HttpRequestMessage(HttpMethod.Post, GooglePlaceSearch.Endpoint);
        request.Headers.Add("X-Goog-Api-Key", options.Value.ApiKey);
        request.Headers.Add("X-Goog-FieldMask", FieldMask);
        request.Content = JsonContent.Create(new SearchTextRequest(text, Math.Clamp(count, 1, 20), "en", regionCode,
            "lodging", StrictTypeFiltering: true,
            new LocationBias(new Circle(new LatLng(latitude, longitude), Math.Clamp(radiusMeters, 100, 50_000)))), options: Json);

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new PlacesAccessDeniedException();
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumResponseBytes) return [];
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (body.Length > MaximumResponseBytes) return [];

        var places = JsonSerializer.Deserialize<SearchTextResponse>(body, Json)?.Places ?? [];
        return places
            .Where(p => p.Id is { Length: > 0 } && !string.IsNullOrWhiteSpace(p.DisplayName?.Text) && p.Location is { } l
                && double.IsFinite(l.Latitude) && double.IsFinite(l.Longitude) && l.Latitude is >= -90 and <= 90 && l.Longitude is >= -180 and <= 180)
            .Select(p => new HotelMatch(p.Id!, p.DisplayName!.Text!.Trim(), p.FormattedAddress, p.Location!.Latitude, p.Location.Longitude,
                p.Rating is >= 0 and <= 5 ? p.Rating : null, p.UserRatingCount is >= 0 ? p.UserRatingCount : null, p.PriceLevel, p.GoogleMapsUri))
            .ToArray();
    }

    private sealed record SearchTextRequest(string TextQuery, int PageSize, string LanguageCode, string? RegionCode,
        string IncludedType, bool StrictTypeFiltering, LocationBias LocationBias);
    private sealed record LocationBias(Circle Circle);
    private sealed record Circle(LatLng Center, double Radius);
    private sealed record LatLng(double Latitude, double Longitude);
    private sealed record SearchTextResponse(List<GooglePlace>? Places);
    private sealed record GooglePlace(string? Id, LocalizedText? DisplayName, string? FormattedAddress, LatLng? Location,
        double? Rating, int? UserRatingCount, string? PriceLevel, string? GoogleMapsUri);
    private sealed record LocalizedText(string? Text);
}
