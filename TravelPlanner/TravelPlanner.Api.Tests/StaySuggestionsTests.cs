using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Api.Places;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Tests;

// GET /api/trips/{id}/stay-suggestions: hotels near the plan, for a trip with no place to stay.
public sealed class StaySuggestionsTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    // Lisbon: three stops downtown and one day trip to Sintra, 25 km away.
    private static readonly (double Lat, double Lng)[] Stops = [(38.7107, -9.1366), (38.7115, -9.1395), (38.7139, -9.1334), (38.7876, -9.3906)];

    private sealed class FakeHotels : IHotelSearch
    {
        public List<(string Text, double Lat, double Lng)> Calls { get; } = [];
        public bool IsConfigured => true;
        public IReadOnlyList<HotelMatch> Results { get; set; } = [];
        public Task<IReadOnlyList<HotelMatch>> FindAsync(string text, double latitude, double longitude, double radiusMeters,
            string? regionCode, int count, CancellationToken cancellationToken = default)
        {
            Calls.Add((text, latitude, longitude));
            return Task.FromResult(Results);
        }
    }

    private static HotelMatch Hotel(string name, double lat, double lng, double? rating = 4.5, int? reviews = 500, string? price = "PRICE_LEVEL_MODERATE") =>
        new("id-" + name, name, $"{name} street, Lisbon", lat, lng, rating, reviews, price, "https://maps.google.com/?cid=" + name.Length);

    private (WebApplicationFactory<Program> Host, FakeHotels Hotels) Create()
    {
        var hotels = new FakeHotels();
        var generator = new FakeItineraryGenerator
        {
            Generate = trip => ItineraryTestData.Days(trip).Select(day => day with
            {
                Stops = day.Stops.Select((stop, i) => stop with
                {
                    DisplayLatitude = Stops[(day.DayNumber - 1 + i) % Stops.Length].Lat,
                    DisplayLongitude = Stops[(day.DayNumber - 1 + i) % Stops.Length].Lng
                }).ToArray()
            }).ToArray()
        };
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IItineraryGenerator>(generator));
            services.Replace(ServiceDescriptor.Scoped<IPlacesEnricher, NoOpPlacesEnricher>());
            services.Replace(ServiceDescriptor.Singleton<IHotelSearch>(hotels));
        }));
        return (host, hotels);
    }

    private static async Task<(HttpClient Client, int TripId)> PlannedTrip(WebApplicationFactory<Program> host, string? stay = null,
        TripBudgetLevel budget = TripBudgetLevel.Medium)
    {
        var client = host.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = AuthApiFactory.Email, Password = AuthApiFactory.Password });
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        var input = ItineraryTestData.Trip("Lisbon");
        using var created = await client.PostAsJsonAsync("/api/trips", new TripRequest
        {
            DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = input.StartDate, EndDate = input.EndDate,
            BudgetLevel = budget, InterestIds = [1, 3], StayAddress = stay
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
        using var generated = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
        return (client, id);
    }

    [Fact]
    public async Task ThreeHotelsNearTheMostStopsComeFirstAndTheDayTripDoesNotPullTheSearchAway()
    {
        var (host, hotels) = Create();
        hotels.Results =
        [
            Hotel("Far Away Inn", 38.80, -9.35),                    // more than 5 km from the middle: dropped
            Hotel("Poorly Rated", 38.7110, -9.1370, rating: 3.1),    // below 3.8: dropped
            Hotel("Few Reviews", 38.7110, -9.1370, reviews: 4),      // too few reviews to trust: dropped
            Hotel("Alfama Rooms", 38.7130, -9.1300, rating: 4.9),
            Hotel("Baixa House", 38.7110, -9.1370, rating: 4.4),
            Hotel("Chiado Suites", 38.7105, -9.1420, rating: 4.6, price: null),
            Hotel("Avenida Hotel", 38.7320, -9.1500, rating: 4.8)    // highly rated, but no stop within walking distance
        ];
        var (client, id) = await PlannedTrip(host);

        var result = (await client.GetFromJsonAsync<StaySuggestionsDto>($"/api/trips/{id}/stay-suggestions"))!;
        var call = Assert.Single(hotels.Calls);
        Assert.Equal("well rated 3 and 4 star hotels in Lisbon", call.Text);
        // The median of the stops stays downtown, not halfway to Sintra.
        Assert.True(StopOrdering.DistanceKm(call.Lat, call.Lng, 38.7115, -9.1366) < 1.5);

        Assert.Equal(3, result.Hotels.Count);
        Assert.All(result.Hotels, h => Assert.InRange(h.StopsNearby, 1, result.StopCount - 1));
        Assert.Equal(["Alfama Rooms", "Chiado Suites", "Baixa House"], result.Hotels.Select(h => h.Name));
        Assert.Equal("$$", result.Hotels[0].PriceText);
        Assert.Null(result.Hotels[1].PriceText);
        Assert.True(result.StopCount >= 4);

        // Asked again: the cached answer, no second (paid) search.
        await client.GetFromJsonAsync<StaySuggestionsDto>($"/api/trips/{id}/stay-suggestions");
        Assert.Single(hotels.Calls);
    }

    [Theory]
    [InlineData(TripBudgetLevel.Low, "hostels and budget hotels in Lisbon")]
    [InlineData(TripBudgetLevel.High, "5 star luxury hotels in Lisbon")]
    public async Task TheSearchMatchesTheBudget(TripBudgetLevel budget, string query)
    {
        var (host, hotels) = Create();
        hotels.Results = [Hotel("Baixa House", 38.7110, -9.1370)];
        var (client, id) = await PlannedTrip(host, budget: budget);
        await client.GetFromJsonAsync<StaySuggestionsDto>($"/api/trips/{id}/stay-suggestions");
        Assert.Equal(query, Assert.Single(hotels.Calls).Text);
    }

    [Fact]
    public async Task ATripThatAlreadyHasAPlaceToStayGetsNoSuggestions()
    {
        var (host, hotels) = Create();
        hotels.Results = [Hotel("Baixa House", 38.7110, -9.1370)];
        var (client, id) = await PlannedTrip(host, stay: "Hotel Avenida Palace");
        var result = (await client.GetFromJsonAsync<StaySuggestionsDto>($"/api/trips/{id}/stay-suggestions"))!;
        Assert.Empty(result.Hotels);
        Assert.Empty(hotels.Calls);
    }

    [Fact]
    public async Task AnotherUsersTripIsNotFound()
    {
        var (host, _) = Create();
        var (client, _) = await PlannedTrip(host);
        using var response = await client.GetAsync("/api/trips/987654/stay-suggestions");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
