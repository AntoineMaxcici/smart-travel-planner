using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace TravelPlanner.Core.Services;

/// <summary>Exchange rates for showing a plan's prices in the traveller's own currency too.</summary>
public interface ICurrencyRates
{
    /// <summary>How many <paramref name="to"/> one <paramref name="from"/> buys, or null when it isn't known right now.</summary>
    Task<decimal?> RateAsync(string from, string to, CancellationToken cancellationToken = default);
}

/// <summary>
/// ExchangeRate-API's open access rates (https://www.exchangerate-api.com/docs/free): no key, about 160 currencies,
/// updated once a day. Its terms ask for the "Rates By Exchange Rate API" link wherever converted prices show, and
/// for answers to be cached: each currency is asked at most every 12 hours, and a failure waits 10 minutes.
/// </summary>
public sealed class OpenExchangeRates(HttpClient client, TimeProvider clock) : ICurrencyRates
{
    public const string AttributionText = "Rates By Exchange Rate API";
    public const string AttributionUrl = "https://www.exchangerate-api.com";
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(12);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyDictionary<string, decimal>? Rates)> cache = new();

    public async Task<decimal?> RateAsync(string from, string to, CancellationToken cancellationToken = default)
    {
        if (!IsCode(from) || !IsCode(to)) return null;
        from = from.ToUpperInvariant();
        to = to.ToUpperInvariant();
        if (from == to) return 1;
        var now = clock.GetUtcNow();
        if (!cache.TryGetValue(from, out var known) || now - known.At > (known.Rates is null ? RetryAfter : KeepFor))
        {
            known = (now, await FetchAsync(from, cancellationToken));
            cache[from] = known;
        }
        return known.Rates?.TryGetValue(to, out var rate) == true && rate > 0 ? rate : null;
    }

    private async Task<IReadOnlyDictionary<string, decimal>?> FetchAsync(string from, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await client.GetFromJsonAsync<RatesResponse>($"https://open.er-api.com/v6/latest/{from}", cancellationToken);
            return answer is { Result: "success", Rates: { Count: > 0 } rates } ? rates : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
                                       || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static bool IsCode(string? code) => code is { Length: 3 } && code.All(char.IsAsciiLetter);

    private sealed record RatesResponse(
        [property: JsonPropertyName("result")] string? Result,
        [property: JsonPropertyName("rates")] Dictionary<string, decimal>? Rates);
}

/// <summary>Small settings kept on this device. The MAUI app keeps them in Preferences.</summary>
public interface IAppPreferences
{
    string? Get(string key);
    void Set(string key, string? value);
}

/// <summary>Preferences kept in memory: the default when the app gives none, and for tests.</summary>
public sealed class MemoryPreferences : IAppPreferences
{
    private readonly ConcurrentDictionary<string, string> values = new();
    public string? Get(string key) => values.TryGetValue(key, out var value) ? value : null;
    public void Set(string key, string? value)
    {
        if (value is null) values.TryRemove(key, out _);
        else values[key] = value;
    }
}

/// <summary>The currency settings the trip page reads.</summary>
public static class CurrencyPreferences
{
    /// <summary>
    /// The traveller's own currency (ISO code). The account settings page writes it here; until it is set, US dollars.
    /// </summary>
    public const string PreferredCurrencyKey = "preferred_currency";
    public const string DefaultCurrency = "USD";

    public static string PreferredCurrency(this IAppPreferences preferences) =>
        preferences.Get(PreferredCurrencyKey) is { Length: 3 } code && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : DefaultCurrency;

    public static void SetPreferredCurrency(this IAppPreferences preferences, string? code) =>
        preferences.Set(PreferredCurrencyKey, code is { Length: 3 } && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : null);

    /// <summary>The switch on each trip: on unless the traveller turned it off for that trip.</summary>
    public static bool ShowsConvertedPrices(this IAppPreferences preferences, int tripId) =>
        preferences.Get(ShowKey(tripId)) != "false";

    public static void SetShowsConvertedPrices(this IAppPreferences preferences, int tripId, bool show) =>
        preferences.Set(ShowKey(tripId), show ? null : "false");

    private static string ShowKey(int tripId) => $"trip_{tripId}_show_converted";
}