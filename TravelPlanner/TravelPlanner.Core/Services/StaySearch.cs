using System.Net.Http.Json;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>A hotel offered under "Where are you staying?": "Avenida Palace", with "Rua 1º de Dezembro 123, Lisbon" under it.</summary>
public sealed record StaySuggestion(string Name, string? Address)
{
    public bool HasAddress => !string.IsNullOrWhiteSpace(Address);
    /// <summary>What a tap puts in the field, the same way a suggested hotel card is saved.</summary>
    public string StayText => StayRules.StayText(Name, Address);
}

/// <summary>Places to stay that match what the traveller has typed so far, near the trip's destination.</summary>
public interface IStaySearch
{
    public const int MinimumLength = 3;

    /// <returns>Empty when nothing matches or the API isn't reachable: typing an address by hand always works.</returns>
    Task<IReadOnlyList<StaySuggestion>> SuggestAsync(string text, string destination, CancellationToken cancellationToken = default);
}

/// <summary>GET /api/places/stays through the signed-in client; the API asks Google, so the key never leaves the server.</summary>
public sealed class ApiStaySearch(HttpClient client) : IStaySearch
{
    public async Task<IReadOnlyList<StaySuggestion>> SuggestAsync(string text, string destination, CancellationToken cancellationToken = default)
    {
        var query = string.Join(' ', (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (query.Length < IStaySearch.MinimumLength) return [];
        try
        {
            using var response = await client.GetAsync(
                "api/places/stays?q=" + Uri.EscapeDataString(query) + "&destination=" + Uri.EscapeDataString((destination ?? "").Trim()),
                cancellationToken);
            // Signed out, rate limited, an older server without the endpoint: just no suggestions.
            if (!response.IsSuccessStatusCode) return [];
            var found = await response.Content.ReadFromJsonAsync<List<StayPlaceDto>>(cancellationToken) ?? [];
            return found.Where(p => !string.IsNullOrWhiteSpace(p.Name))
                .Select(p => new StaySuggestion(p.Name.Trim(), string.IsNullOrWhiteSpace(p.Address) ? null : p.Address.Trim()))
                .ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or NotSupportedException
                                       || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (UnauthorizedSessionException) { return []; }
    }
}
