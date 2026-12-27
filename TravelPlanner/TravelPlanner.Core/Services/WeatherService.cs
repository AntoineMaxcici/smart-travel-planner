using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace TravelPlanner.Core.Services;

/// <summary>The forecast for one day of a trip, at the trip's destination.</summary>
public sealed record DayWeather(DateOnly Date, int WeatherCode, double HighCelsius, double LowCelsius, int? RainChancePercent)
{
    /// <summary>"Partly cloudy", "Rain showers", ... from the WMO weather code Open-Meteo uses.</summary>
    public string Summary => WeatherCode switch
    {
        0 => "Clear sky",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 or 56 or 57 => "Drizzle",
        61 or 63 or 66 => "Rain",
        65 or 67 => "Heavy rain",
        71 or 73 or 77 => "Snow",
        75 => "Heavy snow",
        80 or 81 => "Rain showers",
        82 => "Heavy showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorms",
        96 or 99 => "Thunderstorms with hail",
        _ => "Mixed weather"
    };

    /// <summary>"Partly cloudy · 18° / 11° · 20% chance of rain".</summary>
    public string Text
    {
        get
        {
            var text = string.Create(CultureInfo.CurrentCulture, $"{Summary} · {Math.Round(HighCelsius):0}° / {Math.Round(LowCelsius):0}°");
            return RainChancePercent is > 0 ? $"{text} · {RainChancePercent}% chance of rain" : text;
        }
    }
}

/// <summary>Daily weather forecasts for a place.</summary>
public interface IWeatherService
{
    /// <summary>How many days ahead forecasts exist. Days further away get none.</summary>
    const int ForecastDays = 16;

    /// <summary>
    /// The forecast for the days from <paramref name="first"/> to <paramref name="last"/> that are within the next
    /// <see cref="ForecastDays"/> days. Empty when none are. Throws <see cref="HttpRequestException"/> when offline.
    /// </summary>
    Task<IReadOnlyList<DayWeather>> GetForecastAsync(double latitude, double longitude, DateOnly first, DateOnly last,
        CancellationToken cancellationToken = default);

    /// <summary>Where a destination is, by name ("Lisbon"), or null when it isn't found.</summary>
    Task<(double Latitude, double Longitude)?> FindAsync(string destination, CancellationToken cancellationToken = default);
}

/// <summary>
/// Open-Meteo (https://open-meteo.com): free forecasts and place search with no API key, for non-commercial use.
/// Only the destination's coordinates or name are sent, never anything about the user.
/// </summary>
public sealed class OpenMeteoWeatherService(HttpClient client, TimeProvider clock) : IWeatherService
{
    public async Task<IReadOnlyList<DayWeather>> GetForecastAsync(double latitude, double longitude, DateOnly first, DateOnly last,
        CancellationToken cancellationToken = default)
    {
        // Skip only dates impossible in every time zone. Open-Meteo determines local
        // midnight and the 16-day window at the requested coordinates, including DST.
        var now = clock.GetUtcNow().UtcDateTime;
        if (first > last || last < DateOnly.FromDateTime(now.AddHours(-12)) ||
            first > DateOnly.FromDateTime(now.AddHours(14)).AddDays(IWeatherService.ForecastDays - 1)) return [];
        var url = string.Create(CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={latitude:0.####}&longitude={longitude:0.####}" +
            $"&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto" +
            $"&forecast_days={IWeatherService.ForecastDays}");
        var forecast = await client.GetFromJsonAsync<ForecastResponse>(url, cancellationToken);
        var daily = forecast?.Daily;
        if (daily?.Time is null || daily.WeatherCode is null || daily.High is null || daily.Low is null) return [];
        var days = new List<DayWeather>();
        for (var i = 0; i < daily.Time.Count; i++)
        {
            if (i >= daily.WeatherCode.Count || i >= daily.High.Count || i >= daily.Low.Count) break;
            if (daily.WeatherCode[i] is not { } code || daily.High[i] is not { } high || daily.Low[i] is not { } low) continue;
            if (!DateOnly.TryParseExact(daily.Time[i], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            if (date < first || date > last) continue;
            var rain = daily.RainChance is { } chances && i < chances.Count ? chances[i] : null;
            days.Add(new DayWeather(date, code, high, low, rain));
        }
        return days;
    }

    public async Task<(double Latitude, double Longitude)?> FindAsync(string destination, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destination)) return null;
        var url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name="
            + Uri.EscapeDataString(destination.Trim());
        var found = await client.GetFromJsonAsync<SearchResponse>(url, cancellationToken);
        return found?.Results is [{ } place, ..] && place.Latitude is { } latitude && place.Longitude is { } longitude
            ? (latitude, longitude) : null;
    }

    private sealed record ForecastResponse([property: JsonPropertyName("daily")] Daily? Daily);
    private sealed record Daily(
        [property: JsonPropertyName("time")] List<string>? Time,
        [property: JsonPropertyName("weather_code")] List<int?>? WeatherCode,
        [property: JsonPropertyName("temperature_2m_max")] List<double?>? High,
        [property: JsonPropertyName("temperature_2m_min")] List<double?>? Low,
        [property: JsonPropertyName("precipitation_probability_max")] List<int?>? RainChance);
    private sealed record SearchResponse([property: JsonPropertyName("results")] List<Place>? Results);
    private sealed record Place([property: JsonPropertyName("latitude")] double? Latitude, [property: JsonPropertyName("longitude")] double? Longitude);
}
