using System.Globalization;
using System.Net;
using System.Text;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public sealed class WeatherTests
{
    private static HttpClient Answering(List<string> requests, string json) => new(new StubHttpHandler(request =>
    {
        requests.Add(request.RequestUri!.AbsoluteUri);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }));

    [Fact]
    public async Task ForecastIsReadFromOpenMeteoForTheTripDaysWithinSixteenDays()
    {
        var requests = new List<string>();
        var json = """
            {"daily":{"time":["2026-11-30","2026-12-01","2026-12-02"],"weather_code":[2,61,null],
              "temperature_2m_max":[16.8,14.2,15],"temperature_2m_min":[11.0,9.6,8],"precipitation_probability_max":[0,80,null]}}
            """;
        var service = new OpenMeteoWeatherService(Answering(requests, json), TripTestData.Clock());
        // Today is 21 Nov: the trip runs from 30 Nov to 10 Dec, so only days up to 6 Dec have forecasts.
        var days = await service.GetForecastAsync(38.71391, -9.13942, TripTestData.Today.AddDays(9), TripTestData.Today.AddDays(19));

        Assert.Equal("https://api.open-meteo.com/v1/forecast?latitude=38.7139&longitude=-9.1394"
            + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max"
            + "&hourly=weather_code,temperature_2m,precipitation_probability&timezone=auto"
            + "&forecast_days=16", Assert.Single(requests));
        // A day with a missing value is left out rather than shown wrong.
        Assert.Equal(2, days.Count);
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("Partly cloudy · 17° / 11°", days[0].Text);
            Assert.Equal("Rain · 14° / 10° · 80% chance of rain", days[1].Text);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task TheNextThreeDaysAlsoGetMorningAfternoonAndEveningForecasts()
    {
        // Four days of hourly data. Day 1 is dry until a rainy evening, day 2 misses an afternoon hour,
        // day 4 is too far ahead for part forecasts.
        var dates = new[] { "2026-11-21", "2026-11-22", "2026-11-23", "2026-11-24" };
        var times = new List<string>(); var codes = new List<string>(); var temps = new List<string>(); var rain = new List<string>();
        foreach (var date in dates)
            for (var hour = 0; hour < 24; hour++)
            {
                times.Add($"\"{date}T{hour:00}:00\"");
                var isEvening = hour >= 17;
                var missing = date == "2026-11-22" && hour == 14;
                codes.Add(missing ? "null" : date == "2026-11-21" && isEvening ? "61" : hour == 9 ? "2" : "0");
                temps.Add((10 + hour % 12).ToString(CultureInfo.InvariantCulture));
                rain.Add(date == "2026-11-21" && isEvening ? "70" : "5");
            }
        var json = $$$"""
            {"daily":{"time":["{{{string.Join("\",\"", dates)}}}"],"weather_code":[61,0,0,0],
              "temperature_2m_max":[21,21,21,21],"temperature_2m_min":[10,10,10,10],"precipitation_probability_max":[70,5,5,5]},
             "hourly":{"time":[{{{string.Join(",", times)}}}],"weather_code":[{{{string.Join(",", codes)}}}],
              "temperature_2m":[{{{string.Join(",", temps)}}}],"precipitation_probability":[{{{string.Join(",", rain)}}}]}}
            """;
        var service = new OpenMeteoWeatherService(Answering([], json), TripTestData.Clock());
        var days = await service.GetForecastAsync(1, 1, TripTestData.Today, TripTestData.Today.AddDays(3));

        Assert.Equal(4, days.Count);
        var morning = days[0].Part(TravelPlanner.Core.Dtos.ItineraryTimeSlot.Morning)!;
        // 8:00 to 11:00: the worst code (partly cloudy at 9) and the warmest hour (21° at 11).
        Assert.Equal(2, morning.WeatherCode);
        Assert.Equal(21, morning.HighCelsius);
        Assert.False(morning.RainLikely);
        var evening = days[0].Part(TravelPlanner.Core.Dtos.ItineraryTimeSlot.Evening)!;
        Assert.Equal(61, evening.WeatherCode);
        Assert.Equal(70, evening.RainChancePercent);
        Assert.True(evening.RainLikely);
        // A part with a missing hour is left out; the other parts of that day stay.
        Assert.Null(days[1].Part(TravelPlanner.Core.Dtos.ItineraryTimeSlot.Afternoon));
        Assert.NotNull(days[1].Part(TravelPlanner.Core.Dtos.ItineraryTimeSlot.Morning));
        Assert.Equal(3, days[2].Parts.Count);
        Assert.Empty(days[3].Parts);
        Assert.True(days[0].RainLikely);
    }

    [Fact]
    public void PartAndDayTextsAreShortAndReadable()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("🌧️ 15° · 70% rain", new PartWeather(TravelPlanner.Core.Dtos.ItineraryTimeSlot.Afternoon, 63, 14.6, 70).Text);
            Assert.Equal("☀️ 18°", new PartWeather(TravelPlanner.Core.Dtos.ItineraryTimeSlot.Morning, 0, 18.2, 0).Text);
            var day = new DayWeather(new DateOnly(2026, 11, 21), 45, 16.4, 7.6, 12);
            Assert.Equal("🌫️ 16°", day.ShortText);
            Assert.Equal("16° / 8°", day.TemperatureText);
            Assert.Equal("12% rain", day.RainText);
            Assert.Equal("", (day with { RainChancePercent = null }).RainText);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void AStopCardGetsTheWeatherOfItsPartOfTheDay()
    {
        var date = new DateOnly(2026, 11, 21);
        var dayDto = new TravelPlanner.Core.Dtos.ItineraryDayDto
        {
            DayNumber = 1, ItineraryDate = date, Theme = null, Notes = null,
            Stops =
            [
                CostTotalsTests.Stop(null, order: 1) with { TimeSlot = TravelPlanner.Core.Dtos.ItineraryTimeSlot.Morning },
                CostTotalsTests.Stop(null, order: 2) with { TimeSlot = TravelPlanner.Core.Dtos.ItineraryTimeSlot.Afternoon }
            ]
        };
        var day = new TripDayViewModel(dayDto);
        day.Weather = new DayWeather(date, 61, 15, 9, 70)
        {
            Parts = [new PartWeather(TravelPlanner.Core.Dtos.ItineraryTimeSlot.Afternoon, 61, 15, 70)]
        };
        Assert.False(day.Stops[0].HasSlotWeather);
        Assert.True(day.Stops[1].HasSlotWeather);
        Assert.True(day.Stops[1].SlotRainLikely);
        Assert.True(day.RainLikely);
        day.Weather = null;
        Assert.False(day.Stops[1].HasSlotWeather);
    }

    [Fact]
    public async Task NothingIsAskedForATripMoreThanSixteenDaysAwayOrAlreadyOver()
    {
        var requests = new List<string>();
        var service = new OpenMeteoWeatherService(Answering(requests, "{}"), TripTestData.Clock());
        Assert.Empty(await service.GetForecastAsync(1, 1, TripTestData.Today.AddDays(16), TripTestData.Today.AddDays(20)));
        Assert.Empty(await service.GetForecastAsync(1, 1, TripTestData.Today.AddDays(-5), TripTestData.Today.AddDays(-2)));
        Assert.Empty(requests);
    }

    [Fact]
    public async Task ADestinationIsFoundByName()
    {
        var requests = new List<string>();
        var service = new OpenMeteoWeatherService(
            Answering(requests, """{"results":[{"name":"Lisbon","latitude":38.72509,"longitude":-9.1498}]}"""), TripTestData.Clock());
        Assert.Equal((38.72509, -9.1498), await service.FindAsync(" São Paulo "));
        Assert.Equal("https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=S%C3%A3o%20Paulo",
            Assert.Single(requests));
        var none = new OpenMeteoWeatherService(Answering([], "{}"), TripTestData.Clock());
        Assert.Null(await none.FindAsync("Nowhere"));
    }

    [Fact]
    public async Task TheTripPageShowsEachDaysForecastAtItsStops()
    {
        var api = new StubTripsApi();
        var trip = api.Seed("Lisbon", 2, 3, 1, 3);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var weather = new StubWeather();
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), weather) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.WeatherLoad;

        // The sample Lisbon stops have coordinates, so no place search is needed.
        Assert.Equal(0, weather.Searches);
        Assert.NotEmpty(weather.Requests);
        var (latitude, longitude, first, last) = weather.Requests[0];
        Assert.InRange(latitude, 38.6, 38.8);
        Assert.InRange(longitude, -9.2, -9.1);
        Assert.Equal(trip.StartDate, first);
        foreach (var day in vm.Days)
        {
            var stop = day.Stops.First(s => s.HasLocation).Stop;
            Assert.Contains(weather.Requests, r => r.Latitude == stop.DisplayLatitude && r.Longitude == stop.DisplayLongitude
                && r.First <= day.Day.ItineraryDate && r.Last >= day.Day.ItineraryDate);
        }
        Assert.True(vm.SelectedDay!.HasWeather);
    }

    [Fact]
    public async Task WithoutStopCoordinatesTheDestinationIsSearchedAndFailuresShowNothing()
    {
        var api = new StubTripsApi();
        var trip = api.Seed("Atlantis", 2, 2, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var weather = new StubWeather();
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), weather) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.WeatherLoad;
        Assert.Equal(1, weather.Searches);
        Assert.Single(weather.Requests);

        weather.Error = new HttpRequestException("offline");
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.WeatherLoad;
        Assert.All(vm.Days, d => Assert.False(d.HasWeather));
        Assert.False(vm.HasLoadError);
    }

    [Fact]
    public async Task LocalMidnightCanStillBeYesterdayInUtcMinusTwelve()
    {
        var service = new OpenMeteoWeatherService(Answering([], """
            {"daily":{"time":["2026-11-20","2026-11-21"],"weather_code":[1,2],"temperature_2m_max":[20,21],"temperature_2m_min":[8,9]}}
            """), TripTestData.Clock());
        var date = TripTestData.Today.AddDays(-1);
        Assert.Equal(date, Assert.Single(await service.GetForecastAsync(0, -179, date, date)).Date);
    }

    private sealed class StubWeather : IWeatherService
    {
        public List<(double Latitude, double Longitude, DateOnly First, DateOnly Last)> Requests { get; } = [];
        public int Searches { get; private set; }
        public Exception? Error { get; set; }
        public List<DayWeather> Forecast { get; } = [];

        public Task<IReadOnlyList<DayWeather>> GetForecastAsync(double latitude, double longitude, DateOnly first, DateOnly last,
            CancellationToken cancellationToken = default)
        {
            if (Error is not null) throw Error;
            Requests.Add((latitude, longitude, first, last));
            Forecast.Clear();
            Forecast.Add(new DayWeather(first, 2, 18, 11, 10));
            Forecast.Add(new DayWeather(first.AddDays(1), 61, 15, 9, 70));
            return Task.FromResult<IReadOnlyList<DayWeather>>(Forecast.ToList());
        }

        public Task<(double Latitude, double Longitude)?> FindAsync(string destination, CancellationToken cancellationToken = default)
        {
            if (Error is not null) throw Error;
            Searches++;
            return Task.FromResult<(double, double)?>((10, 20));
        }
    }
}
