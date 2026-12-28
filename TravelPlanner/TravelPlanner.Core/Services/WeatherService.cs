using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>Icons and names for the WMO weather codes Open-Meteo uses.</summary>
public static class WeatherCodes
{
    /// <summary>A rain chance from this percentage up counts as "rain likely" and is highlighted.</summary>
    public const int RainLikelyPercent = 50;

    /// <summary>One emoji per kind of weather, so it reads at a glance on a day button.</summary>
    public static string Icon(int code) => code switch
    {
        0 or 1 => "☀️",
        2 => "⛅",
        3 => "☁️",
        45 or 48 => "🌫️",
        51 or 53 or 55 or 56 or 57 or 80 or 81 => "🌦️",
        61 or 63 or 65 or 66 or 67 or 82 => "🌧️",
        71 or 73 or 75 or 77 or 85 or 86 => "🌨️",
        95 or 96 or 99 => "⛈️",
        _ => "🌡️"
    };
}

/// <summary>
/// The forecast for one part of a day (the hours of Morning, Afternoon or Evening), only for the next few days, when
/// hour-by-hour forecasts are reliable. <see cref="WeatherCode"/> is the worst weather in those hours.
/// </summary>
public sealed record PartWeather(ItineraryTimeSlot Slot, int WeatherCode, double HighCelsius, int? RainChancePercent)
{
    /// <summary>Local hours of each part, start included and end excluded: 8-12, 12-17, 17-22.</summary>
    public static (int Start, int End) Hours(ItineraryTimeSlot slot) => slot switch
    {
        ItineraryTimeSlot.Morning => (8, 12),
        ItineraryTimeSlot.Afternoon => (12, 17),
        _ => (17, 22)
    };

    public string Icon => WeatherCodes.Icon(WeatherCode);
    public bool RainLikely => RainChancePercent >= WeatherCodes.RainLikelyPercent;

    /// <summary>"☀️ 18° · 5% rain", or "☀️ 18°" when there is no chance of rain.</summary>
    public string Text
    {
        get
        {
            var text = string.Create(CultureInfo.CurrentCulture, $"{Icon} {Math.Round(HighCelsius):0}°");
            return RainChancePercent is > 0 ? $"{text} · {RainChancePercent}% rain" : text;
        }
    }
}

/// <summary>The forecast for one day of a trip, at the trip's destination.</summary>
public sealed record DayWeather(DateOnly Date, int WeatherCode, double HighCelsius, double LowCelsius, int? RainChancePercent)
{
    /// <summary>Morning, afternoon and evening forecasts. Only filled for today and the next two days.</summary>
    public IReadOnlyList<PartWeather> Parts { get; init; } = [];

    public PartWeather? Part(ItineraryTimeSlot slot) => Parts.FirstOrDefault(part => part.Slot == slot);

    public string Icon => WeatherCodes.Icon(WeatherCode);
    public bool RainLikely => RainChancePercent >= WeatherCodes.RainLikelyPercent;

    /// <summary>"☀️ 17°", for the day buttons.</summary>
    public string ShortText => string.Create(CultureInfo.CurrentCulture, $"{Icon} {Math.Round(HighCelsius):0}°");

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

    /// <summary>"16° / 8°", for the weather chip.</summary>
    public string TemperatureText => string.Create(CultureInfo.CurrentCulture, $"{Math.Round(HighCelsius):0}° / {Math.Round(LowCelsius):0}°");

    /// <summary>"12% rain", or empty when there is no chance of rain.</summary>
    public string RainText => RainChancePercent is > 0 ? $"{RainChancePercent}% rain" : "";
}

/// <summary>Daily weather forecasts for a place.</summary>
public interface IWeatherService
{
    /// <summary>How many days ahead forecasts exist. Days further away get none.</summary>
    const int ForecastDays = 16;

    /// <summary>
    /// How many days, from today at the destination, also get morning, afternoon and evening forecasts.
    /// Hour-by-hour forecasts further ahead change too much to be worth showing.
    /// </summary>
    const int PartForecastDays = 3;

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
            $"&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
            $"&hourly=weather_code,temperature_2m,precipitation_probability&timezone=auto" +
            $"&forecast_days={IWeatherService.ForecastDays}");
        var forecast = await client.GetFromJsonAsync<ForecastResponse>(url, cancellationToken);
        var daily = forecast?.Daily;
        if (daily?.Time is null || daily.WeatherCode is null || daily.High is null || daily.Low is null) return [];
        // Open-Meteo's first day is today at the destination, so the part forecasts cover today and the next two days.
        var parts = Parts(forecast!.Hourly, daily.Time.Take(IWeatherService.PartForecastDays).ToHashSet());
        var days = new List<DayWeather>();
        for (var i = 0; i < daily.Time.Count; i++)
        {
            if (i >= daily.WeatherCode.Count || i >= daily.High.Count || i >= daily.Low.Count) break;
            if (daily.WeatherCode[i] is not { } code || daily.High[i] is not { } high || daily.Low[i] is not { } low) continue;
            if (!DateOnly.TryParseExact(daily.Time[i], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            if (date < first || date > last) continue;
            var rain = daily.RainChance is { } chances && i < chances.Count ? chances[i] : null;
            days.Add(new DayWeather(date, code, high, low, rain) { Parts = parts.GetValueOrDefault(daily.Time[i]) ?? [] });
        }
        return days;
    }

    // Sums up the hours of each part of the day: the worst weather (WMO codes grow with severity), the warmest
    // temperature and the highest rain chance. A part with a missing hour is left out rather than shown half-known.
    private static Dictionary<string, IReadOnlyList<PartWeather>> Parts(Hourly? hourly, HashSet<string> dates)
    {
        var result = new Dictionary<string, IReadOnlyList<PartWeather>>();
        if (hourly?.Time is null || hourly.WeatherCode is null || hourly.Temperature is null) return result;
        var hours = new Dictionary<(string Date, int Hour), (int Code, double Temperature, int? Rain)>();
        for (var i = 0; i < hourly.Time.Count && i < hourly.WeatherCode.Count && i < hourly.Temperature.Count; i++)
        {
            // "2026-12-27T08:00"
            if (hourly.Time[i] is not { Length: 16 } time || !dates.Contains(time[..10])) continue;
            if (!int.TryParse(time.AsSpan(11, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hour)) continue;
            if (hourly.WeatherCode[i] is not { } code || hourly.Temperature[i] is not { } temperature) continue;
            var rain = hourly.RainChance is { } chances && i < chances.Count ? chances[i] : null;
            hours[(time[..10], hour)] = (code, temperature, rain);
        }
        foreach (var date in dates)
        {
            var parts = new List<PartWeather>();
            foreach (var slot in Enum.GetValues<ItineraryTimeSlot>())
            {
                var (start, end) = PartWeather.Hours(slot);
                var known = Enumerable.Range(start, end - start)
                    .Select(hour => hours.TryGetValue((date, hour), out var value)
                        ? value : ((int Code, double Temperature, int? Rain)?)null).ToList();
                if (known.Any(value => value is null)) continue;
                var values = known.Select(value => value!.Value).ToList();
                var rains = values.Where(v => v.Rain is not null).Select(v => v.Rain!.Value).ToList();
                parts.Add(new PartWeather(slot, values.Max(v => v.Code), values.Max(v => v.Temperature),
                    rains.Count > 0 ? rains.Max() : null));
            }
            if (parts.Count > 0) result[date] = parts;
        }
        return result;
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

    private sealed record ForecastResponse([property: JsonPropertyName("daily")] Daily? Daily,
        [property: JsonPropertyName("hourly")] Hourly? Hourly);
    private sealed record Hourly(
        [property: JsonPropertyName("time")] List<string>? Time,
        [property: JsonPropertyName("weather_code")] List<int?>? WeatherCode,
        [property: JsonPropertyName("temperature_2m")] List<double?>? Temperature,
        [property: JsonPropertyName("precipitation_probability")] List<int?>? RainChance);
    private sealed record Daily(
        [property: JsonPropertyName("time")] List<string>? Time,
        [property: JsonPropertyName("weather_code")] List<int?>? WeatherCode,
        [property: JsonPropertyName("temperature_2m_max")] List<double?>? High,
        [property: JsonPropertyName("temperature_2m_min")] List<double?>? Low,
        [property: JsonPropertyName("precipitation_probability_max")] List<int?>? RainChance);
    private sealed record SearchResponse([property: JsonPropertyName("results")] List<Place>? Results);
    private sealed record Place([property: JsonPropertyName("latitude")] double? Latitude, [property: JsonPropertyName("longitude")] double? Longitude);
}
