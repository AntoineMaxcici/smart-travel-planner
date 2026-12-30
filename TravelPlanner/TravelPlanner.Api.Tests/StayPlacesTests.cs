using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TravelPlanner.Api.Places;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

// GET /api/places/stays?q=&destination=: hotels under "Where are you staying?" as the traveller types.
public sealed class StayPlacesTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private sealed class FakeAutocomplete : IStayAutocomplete
    {
        public List<(string Input, double Lat, double Lng, double Radius)> Calls { get; } = [];
        public bool IsConfigured { get; set; } = true;
        public Func<string, IReadOnlyList<StayPrediction>> Answer { get; set; } = input =>
            [new("ChIJAvenida", "Avenida Palace", "Rua 1º de Dezembro 123, Lisbon"), new("ChIJMemmo", "Memmo Alfama", null)];
        public Exception? Fail { get; set; }
        public Task<IReadOnlyList<StayPrediction>> SuggestAsync(string input, double latitude, double longitude, double radiusMeters,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((input, latitude, longitude, radiusMeters));
            return Fail is { } error ? Task.FromException<IReadOnlyList<StayPrediction>>(error) : Task.FromResult(Answer(input));
        }
    }

    private sealed class FakePlaces : IPlaceSearch
    {
        public List<PlaceQuery> Calls { get; } = [];
        public bool IsConfigured => true;
        public Dictionary<string, (double Lat, double Lng)> Known { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Lisbon"] = (38.7223, -9.1393)
        };
        public Task<PlaceMatch?> FindAsync(PlaceQuery query, CancellationToken cancellationToken = default)
        {
            Calls.Add(query);
            return Task.FromResult(Known.TryGetValue(query.Text, out var point)
                ? new PlaceMatch("id-" + query.Text, query.Text, null, point.Lat, point.Lng, "City", null, null)
                : null);
        }
    }

    private (WebApplicationFactory<Program> Host, FakeAutocomplete Autocomplete, FakePlaces Places) Create()
    {
        var autocomplete = new FakeAutocomplete();
        var places = new FakePlaces();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IStayAutocomplete>(autocomplete));
            services.Replace(ServiceDescriptor.Singleton<IPlaceSearch>(places));
        }));
        return (host, autocomplete, places);
    }

    private static async Task<HttpClient> SignedIn(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = AuthApiFactory.Email, Password = AuthApiFactory.Password });
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    private static async Task<List<StayPlaceDto>> Get(HttpClient client, string q, string? destination = "Lisbon")
    {
        var url = "/api/places/stays?q=" + Uri.EscapeDataString(q) + (destination is null ? "" : "&destination=" + Uri.EscapeDataString(destination));
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<StayPlaceDto>>())!;
    }

    [Fact]
    public async Task OffersHotelsNearTheDestination()
    {
        var (host, autocomplete, places) = Create();
        var client = await SignedIn(host);

        var found = await Get(client, "Aven");

        Assert.Equal(
        [
            new StayPlaceDto { Name = "Avenida Palace", Address = "Rua 1º de Dezembro 123, Lisbon", PlaceId = "ChIJAvenida" },
            new StayPlaceDto { Name = "Memmo Alfama", Address = null, PlaceId = "ChIJMemmo" }
        ], found);
        Assert.Equal("Lisbon", Assert.Single(places.Calls).Text);
        Assert.Equal<(string, double, double, double)>(("Aven", 38.7223, -9.1393, StayPlaces.RadiusMeters), Assert.Single(autocomplete.Calls));
    }

    [Fact]
    public async Task NeedsSignIn()
    {
        var (host, autocomplete, _) = Create();
        using var response = await host.CreateClient().GetAsync("/api/places/stays?q=Avenida&destination=Lisbon");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(autocomplete.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("Av")]
    [InlineData("  Av  ")]
    public async Task FewerThanThreeLettersAsksNobody(string q)
    {
        var (host, autocomplete, places) = Create();
        Assert.Empty(await Get(await SignedIn(host), q));
        Assert.Empty(autocomplete.Calls);
        Assert.Empty(places.Calls);
    }

    [Fact]
    public async Task TheDestinationIsLookedUpOnceAndAnswersAreKept()
    {
        var (host, autocomplete, places) = Create();
        var client = await SignedIn(host);

        await Get(client, "Aven");
        await Get(client, "Avenida");
        await Get(client, "aven ", " lisbon");

        Assert.Single(places.Calls);
        // "aven" and "Aven" in "Lisbon" and " lisbon" are the same question.
        Assert.Equal(["Aven", "Avenida"], autocomplete.Calls.Select(c => c.Input));
    }

    [Fact]
    public async Task AnUnknownDestinationOrNoneSuggestsNothing()
    {
        var (host, autocomplete, places) = Create();
        var client = await SignedIn(host);

        Assert.Empty(await Get(client, "Hilton", "Atlantis"));
        Assert.Empty(await Get(client, "Hilton", null));
        Assert.Empty(await Get(client, "Hilton", "   "));
        Assert.Empty(await Get(client, "Marriott", "Atlantis"));

        // Hotels from anywhere are never offered. An unknown destination is remembered, and no destination asks nothing.
        Assert.Equal("Atlantis", Assert.Single(places.Calls).Text);
        Assert.Empty(autocomplete.Calls);
    }

    [Fact]
    public async Task NoAnswerIsNotKept()
    {
        var (host, autocomplete, _) = Create();
        var client = await SignedIn(host);
        autocomplete.Answer = _ => [];
        Assert.Empty(await Get(client, "Aven"));
        autocomplete.Answer = _ => [new("ChIJNew", "Avenue Hotel", null)];
        Assert.Equal("Avenue Hotel", Assert.Single(await Get(client, "Aven")).Name);
        Assert.Equal(2, autocomplete.Calls.Count);
    }

    [Fact]
    public async Task WithoutAKeyNothingIsAsked()
    {
        var (host, autocomplete, places) = Create();
        autocomplete.IsConfigured = false;
        Assert.Empty(await Get(await SignedIn(host), "Avenida"));
        Assert.Empty(autocomplete.Calls);
        Assert.Empty(places.Calls);
    }

    [Fact]
    public async Task GoogleDownGivesAnEmptyList()
    {
        var (host, autocomplete, _) = Create();
        autocomplete.Fail = new HttpRequestException("down");
        Assert.Empty(await Get(await SignedIn(host), "Avenida"));
    }

    [Fact]
    public async Task ARefusedKeyPausesTheSuggestions()
    {
        var (host, autocomplete, _) = Create();
        var client = await SignedIn(host);
        autocomplete.Fail = new PlacesAccessDeniedException();

        Assert.Empty(await Get(client, "Avenida"));
        autocomplete.Fail = null;
        Assert.Empty(await Get(client, "Memmo"));

        Assert.Single(autocomplete.Calls);
        Assert.True(host.Services.GetRequiredService<PlacesAccess>().IsPaused);
    }

    [Fact]
    public async Task TooLongTextOrDestinationAsksNobody()
    {
        var (host, autocomplete, _) = Create();
        var client = await SignedIn(host);
        Assert.Empty(await Get(client, new string('a', StayPlaces.MaximumLength + 1)));
        Assert.Empty(await Get(client, "Avenida", new string('b', StayPlaces.MaximumDestinationLength + 1)));
        Assert.Empty(autocomplete.Calls);
    }
}
