using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace TravelPlanner.Core.Services;

/// <summary>A place offered under "Where to?" as the traveller types: "Lisbon", with "Lisbon Region · Portugal" under it.</summary>
public sealed record DestinationSuggestion(string Name, string? Region, string Country, string? CountryCode)
{
    public string DetailText => string.IsNullOrWhiteSpace(Region) || Region == Name ? Country : $"{Region} · {Country}";
}

/// <summary>Places that match what the traveller has typed so far, best first.</summary>
public interface IDestinationSearch
{
    public const int MinimumLength = 2;
    public const int MaximumSuggestions = 5;

    /// <returns>Empty when nothing matches or the search isn't reachable: typing a destination by hand always works.</returns>
    Task<IReadOnlyList<DestinationSuggestion>> SuggestAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>
/// Open-Meteo's place search (https://open-meteo.com/en/docs/geocoding-api), the same free, keyless service the
/// weather uses. Only the typed text is sent. Recent answers are kept, so typing back and forth asks once.
/// </summary>
public sealed class OpenMeteoDestinationSearch(HttpClient client) : IDestinationSearch
{
    private const int CacheSize = 40;
    private readonly Lock gate = new();
    private readonly Dictionary<string, IReadOnlyList<DestinationSuggestion>> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> order = new();

    public async Task<IReadOnlyList<DestinationSuggestion>> SuggestAsync(string text, CancellationToken cancellationToken = default)
    {
        var query = string.Join(' ', (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (query.Length < IDestinationSearch.MinimumLength || query.Length > 100) return [];
        lock (gate) if (cache.TryGetValue(query, out var known)) return known;
        SearchResponse? found;
        try
        {
            // A few more than shown, since duplicates are dropped.
            found = await client.GetFromJsonAsync<SearchResponse>(
                "https://geocoding-api.open-meteo.com/v1/search?count=10&language=en&format=json&name=" + Uri.EscapeDataString(query),
                cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
                                       || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        var suggestions = (found?.Results ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Country))
            .Select(p => new DestinationSuggestion(p.Name!.Trim(), p.Admin1?.Trim(), p.Country!.Trim(),
                p.CountryCode is { Length: 2 } code && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : null))
            .DistinctBy(s => (s.Name.ToUpperInvariant(), s.Region?.ToUpperInvariant(), s.CountryCode))
            .Take(IDestinationSearch.MaximumSuggestions)
            .ToArray();
        lock (gate)
        {
            if (cache.TryAdd(query, suggestions))
            {
                order.Enqueue(query);
                if (order.Count > CacheSize) cache.Remove(order.Dequeue());
            }
        }
        return suggestions;
    }

    private sealed record SearchResponse([property: JsonPropertyName("results")] List<Place>? Results);
    private sealed record Place(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("admin1")] string? Admin1,
        [property: JsonPropertyName("country")] string? Country,
        [property: JsonPropertyName("country_code")] string? CountryCode);
}