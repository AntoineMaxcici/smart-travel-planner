using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace TravelPlanner.Api.Places;

/// <summary>A place to stay Google offers for what was typed: its name and the rest of the line (street, town).</summary>
public sealed record StayPrediction(string PlaceId, string Name, string? Address);

public interface IStayAutocomplete
{
    bool IsConfigured { get; }
    /// <summary>Up to five places to stay whose name matches <paramref name="input"/>, only inside the circle around the point.</summary>
    Task<IReadOnlyList<StayPrediction>> SuggestAsync(string input, double latitude, double longitude, double radiusMeters,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Places API (New) Autocomplete limited to lodging (https://developers.google.com/maps/documentation/places/web-service/place-autocomplete).
/// Only the prediction's id and text are asked for, which keeps it in the cheapest tier.
/// </summary>
public sealed class GoogleStayAutocomplete(HttpClient client, IOptions<GooglePlacesOptions> options) : IStayAutocomplete
{
    public const string Endpoint = "https://places.googleapis.com/v1/places:autocomplete";
    public const string FieldMask = "suggestions.placePrediction.placeId,suggestions.placePrediction.text," +
        "suggestions.placePrediction.structuredFormat";
    public const int MaximumResults = 5;
    private const int MaximumResponseBytes = 128 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.ApiKey) && !options.Value.ApiKey.Any(char.IsControl);

    public async Task<IReadOnlyList<StayPrediction>> SuggestAsync(string input, double latitude, double longitude, double radiusMeters,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return [];
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Add("X-Goog-Api-Key", options.Value.ApiKey);
        request.Headers.Add("X-Goog-FieldMask", FieldMask);
        // A restriction, not a bias: Google only answers with places inside the circle, so a well-known hotel name
        // doesn't bring up the same chain in other cities.
        request.Content = JsonContent.Create(new AutocompleteRequest(input, ["lodging"], "en",
            new LocationRestriction(new Circle(new LatLng(latitude, longitude), Math.Clamp(radiusMeters, 100, 50_000)))), options: Json);

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new PlacesAccessDeniedException();
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumResponseBytes) return [];
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (body.Length > MaximumResponseBytes) return [];

        AutocompleteResponse? found;
        try { found = JsonSerializer.Deserialize<AutocompleteResponse>(body, Json); }
        catch (JsonException) { return []; }
        return (found?.Suggestions ?? [])
            .Select(s => s.PlacePrediction is { PlaceId: { Length: > 0 } id } p
                ? new StayPrediction(id, (p.StructuredFormat?.MainText?.Text ?? p.Text?.Text ?? "").Trim(), Trimmed(p.StructuredFormat?.SecondaryText?.Text))
                : null)
            .OfType<StayPrediction>()
            .Where(p => p.Name.Length > 0)
            .DistinctBy(p => p.PlaceId)
            .Take(MaximumResults)
            .ToArray();
    }

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private sealed record AutocompleteRequest(string Input, string[] IncludedPrimaryTypes, string LanguageCode, LocationRestriction LocationRestriction);
    private sealed record LocationRestriction(Circle Circle);
    private sealed record Circle(LatLng Center, double Radius);
    private sealed record LatLng(double Latitude, double Longitude);
    private sealed record AutocompleteResponse(List<Suggestion>? Suggestions);
    private sealed record Suggestion(Prediction? PlacePrediction);
    private sealed record Prediction(string? PlaceId, FormattableText? Text, StructuredFormat? StructuredFormat);
    private sealed record StructuredFormat(FormattableText? MainText, FormattableText? SecondaryText);
    private sealed record FormattableText(string? Text);
}
