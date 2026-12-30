using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

// PUT /api/trips/{id}/flights: the flight there and back, which also set the trip's arrival and departure times.
public sealed class TripFlightsEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static readonly DateOnly Start = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(1);
    private static readonly DateOnly End = Start.AddDays(3);

    private async Task<HttpClient> SignInAsync()
    {
        var email = $"flights-{Guid.NewGuid():N}@example.com";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, AuthApiFactory.Password)).Succeeded);
        }
        var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = AuthApiFactory.Password });
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    private static TripRequest Lisbon(TimeOnly? arrival = null, TimeOnly? departure = null) => new()
    {
        DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = Start, EndDate = End,
        BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1], ArrivalTimeLocal = arrival, DepartureTimeLocal = departure
    };

    private static async Task<TripDetailDto> CreateAsync(HttpClient client, TripRequest? request = null)
    {
        using var response = await client.PostAsJsonAsync("/api/trips", request ?? Lisbon());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TripDetailDto>())!;
    }

    private static Task<HttpResponseMessage> SaveFlightsAsync(HttpClient client, int tripId, TripFlightDto? outbound, TripFlightDto? back) =>
        client.PutAsJsonAsync($"/api/trips/{tripId}/flights", new TripFlightsRequest { OutboundFlight = outbound, ReturnFlight = back });

    [Fact]
    public async Task SavingFlightsSetsTheArrivalAndDepartureTimes()
    {
        using var client = await SignInAsync();
        var trip = await CreateAsync(client);

        using var response = await SaveFlightsAsync(client, trip.Id,
            new TripFlightDto("tp 1234", Start, new TimeOnly(14, 30)), new TripFlightDto("TP1235", End, new TimeOnly(18, 0)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await response.Content.ReadFromJsonAsync<TripDetailDto>())!;
        Assert.Equal(new TripFlightDto("TP1234", Start, new TimeOnly(14, 30)), saved.OutboundFlight);
        Assert.Equal(new TripFlightDto("TP1235", End, new TimeOnly(18, 0)), saved.ReturnFlight);
        Assert.Equal(new TimeOnly(14, 30), saved.ArrivalTimeLocal);
        Assert.Equal(new TimeOnly(18, 0), saved.DepartureTimeLocal);

        // They are stored: the trip comes back with them.
        var reloaded = await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{trip.Id}");
        Assert.Equal(saved.OutboundFlight, reloaded!.OutboundFlight);
        Assert.Equal(saved.ReturnFlight, reloaded.ReturnFlight);
        Assert.Equal(new TimeOnly(14, 30), reloaded.ArrivalTimeLocal);
    }

    [Fact]
    public async Task FlightsTheEveningBeforeOrAfterMidnightLeaveTheDaysFree()
    {
        using var client = await SignInAsync();
        var trip = await CreateAsync(client, Lisbon(arrival: new TimeOnly(10, 0), departure: new TimeOnly(16, 0)));
        using var response = await SaveFlightsAsync(client, trip.Id,
            new TripFlightDto("TP1234", Start.AddDays(-1), new TimeOnly(22, 10)), new TripFlightDto("TP1235", End.AddDays(1), new TimeOnly(0, 40)));
        var saved = (await response.Content.ReadFromJsonAsync<TripDetailDto>())!;
        Assert.Null(saved.ArrivalTimeLocal);
        Assert.Null(saved.DepartureTimeLocal);
    }

    [Fact]
    public async Task ClearingFlightsRemovesTheTimesTheySetButKeepsTimesTypedByHand()
    {
        using var client = await SignInAsync();
        var trip = await CreateAsync(client);
        await SaveFlightsAsync(client, trip.Id,
            new TripFlightDto("TP1234", Start, new TimeOnly(14, 30)), new TripFlightDto("TP1235", End, new TimeOnly(18, 0)));

        // The departure time is then changed by hand on Edit trip.
        var edited = Lisbon(arrival: new TimeOnly(14, 30), departure: new TimeOnly(17, 0));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/trips/{trip.Id}?regenerate=false", edited)).StatusCode);

        using var response = await SaveFlightsAsync(client, trip.Id, null, null);
        var cleared = (await response.Content.ReadFromJsonAsync<TripDetailDto>())!;
        Assert.Null(cleared.OutboundFlight);
        Assert.Null(cleared.ReturnFlight);
        Assert.Null(cleared.ArrivalTimeLocal);                    // came from the flight
        Assert.Equal(new TimeOnly(17, 0), cleared.DepartureTimeLocal); // typed by hand
    }

    [Fact]
    public async Task EditingTheTripKeepsTheFlightsUnlessTheNewDatesLeaveThemOut()
    {
        using var client = await SignInAsync();
        var trip = await CreateAsync(client);
        await SaveFlightsAsync(client, trip.Id,
            new TripFlightDto("TP1234", Start, new TimeOnly(14, 30)), new TripFlightDto("TP1235", End, new TimeOnly(18, 0)));

        var sameDates = Lisbon(arrival: new TimeOnly(14, 30), departure: new TimeOnly(18, 0)) with { Notes = "Window seat" };
        using var kept = await client.PutAsJsonAsync($"/api/trips/{trip.Id}?regenerate=false", sameDates);
        Assert.NotNull((await kept.Content.ReadFromJsonAsync<TripDetailDto>())!.ReturnFlight);

        var longer = sameDates with { EndDate = End.AddDays(2) };
        using var moved = await client.PutAsJsonAsync($"/api/trips/{trip.Id}?regenerate=false", longer);
        var saved = (await moved.Content.ReadFromJsonAsync<TripDetailDto>())!;
        Assert.NotNull(saved.OutboundFlight);
        Assert.Null(saved.ReturnFlight);
        Assert.Null(saved.DepartureTimeLocal);
        Assert.Equal(new TimeOnly(14, 30), saved.ArrivalTimeLocal);
    }

    [Theory]
    [InlineData("TAP1234", 0, 0)]
    [InlineData("TP", 0, 0)]
    [InlineData("TP1234", 1, 0)]   // lands on the second day
    [InlineData("TP1234", -2, 0)]  // two days early
    [InlineData("TP1234", 0, -1)]  // leaves the day before the last day
    public async Task WrongFlightsReturn400AndChangeNothing(string number, int outboundOffset, int returnOffset)
    {
        using var client = await SignInAsync();
        var trip = await CreateAsync(client);
        using var response = await SaveFlightsAsync(client, trip.Id,
            new TripFlightDto(number, Start.AddDays(outboundOffset), new TimeOnly(14, 30)),
            new TripFlightDto("TP1235", End.AddDays(returnOffset), new TimeOnly(18, 0)));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var unchanged = await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{trip.Id}");
        Assert.Null(unchanged!.OutboundFlight);
        Assert.Null(unchanged.ArrivalTimeLocal);
    }

    [Fact]
    public async Task AnotherUsersTripReturns404()
    {
        using var owner = await SignInAsync();
        var trip = await CreateAsync(owner);
        using var other = await SignInAsync();
        using var response = await SaveFlightsAsync(other, trip.Id, new TripFlightDto("TP1234", Start, new TimeOnly(14, 30)), null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null((await owner.GetFromJsonAsync<TripDetailDto>($"/api/trips/{trip.Id}"))!.OutboundFlight);
    }

    [Fact]
    public async Task SignedOutRequestsReturn401()
    {
        using var client = factory.CreateClient();
        using var response = await SaveFlightsAsync(client, 1, null, null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
