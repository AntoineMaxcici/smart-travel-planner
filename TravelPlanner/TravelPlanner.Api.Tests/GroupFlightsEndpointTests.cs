using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

// GET, POST /api/trips/{id}/flights and DELETE …/flights/{flightId}: everyone's flights on a shared trip.
public sealed class GroupFlightsEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static readonly DateOnly Start = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(1);
    private static readonly DateOnly End = Start.AddDays(3);

    private async Task<HttpClient> NewTraveller(string name)
    {
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.CreateAsync(new ApplicationUser { UserName = email, Email = email, DisplayName = name, EmailConfirmed = true },
                AuthApiFactory.Password)).Succeeded);
        }
        var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = AuthApiFactory.Password });
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    private static async Task<int> CreateTrip(HttpClient owner, TimeOnly? arrival = null, TimeOnly? departure = null)
    {
        using var response = await owner.PostAsJsonAsync("/api/trips", new TripRequest
        {
            DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = Start, EndDate = End,
            BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1], ArrivalTimeLocal = arrival, DepartureTimeLocal = departure
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
    }

    private static async Task Join(HttpClient owner, HttpClient friend, int tripId, TripRole role)
    {
        using var invite = await owner.PostAsJsonAsync($"/api/trips/{tripId}/invites", new CreateInviteRequest { Role = role });
        var code = (await invite.Content.ReadFromJsonAsync<TripInviteDto>())!.Code;
        using var accepted = await friend.PostAsJsonAsync("/api/trip-invites/accept", new AcceptInviteRequest { Code = code });
        Assert.True(accepted.IsSuccessStatusCode);
    }

    private static Task<HttpResponseMessage> Add(HttpClient client, int tripId, FlightDirection direction, string number, DateOnly date, int hour, int minute = 0) =>
        client.PostAsJsonAsync($"/api/trips/{tripId}/flights", new AddFlightRequest
            { Direction = direction, FlightNumber = number, Date = date, Time = new TimeOnly(hour, minute) });

    private static async Task<TripFlightsDto> Added(HttpClient client, int tripId, FlightDirection direction, string number, DateOnly date, int hour, int minute = 0)
    {
        using var response = await Add(client, tripId, direction, number, date, hour, minute);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TripFlightsDto>())!;
    }

    private static async Task<TripFlightsDto> List(HttpClient client, int tripId) =>
        (await client.GetFromJsonAsync<TripFlightsDto>($"/api/trips/{tripId}/flights"))!;

    private static async Task<TripDetailDto> Trip(HttpClient client, int tripId) =>
        (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{tripId}"))!;

    [Fact]
    public async Task AnEditorAddsTheirOwnFlightAndEveryoneSeesWhoAddedIt()
    {
        using var owner = await NewTraveller("Ricardo");
        using var editor = await NewTraveller("Antoine");
        using var viewer = await NewTraveller("Selim");
        var tripId = await CreateTrip(owner);
        await Join(owner, editor, tripId, TripRole.Editor);
        await Join(owner, viewer, tripId, TripRole.Viewer);

        await Added(owner, tripId, FlightDirection.Outbound, "tp 1234", Start, 12, 15);
        var answer = await Added(editor, tripId, FlightDirection.Outbound, "FR8350", Start, 14, 30);

        Assert.Equal([("TP1234", "Ricardo", false), ("FR8350", "Antoine", true)],
            answer.Flights.Select(f => (f.FlightNumber, f.AddedBy, f.IsMine)));
        Assert.True(answer.CanAdd);
        // The viewer sees both, can remove neither and can't add one.
        var seen = await List(viewer, tripId);
        Assert.Equal(["Ricardo", "Antoine"], seen.Flights.Select(f => f.AddedBy));
        Assert.All(seen.Flights, f => Assert.False(f.IsMine));
        Assert.False(seen.CanAdd);
        using var refused = await Add(viewer, tripId, FlightDirection.Outbound, "TP1000", Start, 9);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(2, (await List(owner, tripId)).Flights.Count);
    }

    [Fact]
    public async Task ThePlanStartsWhenTheLastPersonLandsAndEndsBeforeTheFirstLeaves()
    {
        using var owner = await NewTraveller("Ricardo");
        using var antoine = await NewTraveller("Antoine");
        using var selim = await NewTraveller("Selim");
        var tripId = await CreateTrip(owner);
        await Join(owner, antoine, tripId, TripRole.Editor);
        await Join(owner, selim, tripId, TripRole.Editor);

        await Added(owner, tripId, FlightDirection.Outbound, "TP1234", Start, 10);
        await Added(antoine, tripId, FlightDirection.Outbound, "FR8350", Start, 15, 45);
        // Selim lands the evening before: he doesn't hold the group up.
        await Added(selim, tripId, FlightDirection.Outbound, "U27711", Start.AddDays(-1), 23, 10);
        await Added(owner, tripId, FlightDirection.Return, "TP1235", End, 19);
        await Added(antoine, tripId, FlightDirection.Return, "FR8351", End, 13, 20);
        // Selim leaves just after midnight: the last day isn't cut short for him.
        var answer = await Added(selim, tripId, FlightDirection.Return, "U27712", End.AddDays(1), 0, 40);

        Assert.Equal(new TimeOnly(15, 45), answer.ArrivalTimeLocal);
        Assert.Equal(new TimeOnly(13, 20), answer.DepartureTimeLocal);
        var trip = await Trip(owner, tripId);
        Assert.Equal(new TimeOnly(15, 45), trip.ArrivalTimeLocal);
        Assert.Equal(new TimeOnly(13, 20), trip.DepartureTimeLocal);
        // Outbound flights first, each way by date and time.
        Assert.Equal(["U27711", "TP1234", "FR8350", "FR8351", "TP1235", "U27712"], answer.Flights.Select(f => f.FlightNumber));
        // The trip still shows the owner's own flights, for app versions from before group flights.
        Assert.Equal(new TripFlightDto("TP1234", Start, new TimeOnly(10, 0)), trip.OutboundFlight);
        Assert.Equal(new TripFlightDto("TP1235", End, new TimeOnly(19, 0)), trip.ReturnFlight);

        // When the last one to land removes their flight, the plan starts when the next one lands.
        var antoines = answer.Flights.Single(f => f.FlightNumber == "FR8350").Id;
        using var removed = await antoine.DeleteAsync($"/api/trips/{tripId}/flights/{antoines}");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(new TimeOnly(10, 0), (await removed.Content.ReadFromJsonAsync<TripFlightsDto>())!.ArrivalTimeLocal);
    }

    [Fact]
    public async Task TwoPeopleWithTheSameTimesAndAReplacedFlight()
    {
        using var owner = await NewTraveller("Ricardo");
        using var friend = await NewTraveller("Antoine");
        var tripId = await CreateTrip(owner);
        await Join(owner, friend, tripId, TripRole.Editor);

        await Added(owner, tripId, FlightDirection.Outbound, "TP1234", Start, 11);
        await Added(friend, tripId, FlightDirection.Outbound, "TP1234", Start, 11);
        // Adding a flight the same way again replaces your earlier one, and keeps its id.
        var first = (await List(friend, tripId)).Flights.Single(f => f.IsMine);
        var answer = await Added(friend, tripId, FlightDirection.Outbound, "TP1240", Start, 16);

        var mine = answer.Flights.Single(f => f.IsMine);
        Assert.Equal(("TP1240", new TimeOnly(16, 0), first.Id), (mine.FlightNumber, mine.Time, mine.Id));
        Assert.Equal(2, answer.Flights.Count);
        Assert.Equal(new TimeOnly(16, 0), answer.ArrivalTimeLocal);
    }

    [Fact]
    public async Task OnlyYourOwnFlightsCanBeRemoved()
    {
        using var owner = await NewTraveller("Ricardo");
        using var friend = await NewTraveller("Antoine");
        var tripId = await CreateTrip(owner);
        await Join(owner, friend, tripId, TripRole.Editor);
        var owners = (await Added(owner, tripId, FlightDirection.Outbound, "TP1234", Start, 11)).Flights.Single().Id;

        using var refused = await friend.DeleteAsync($"/api/trips/{tripId}/flights/{owners}");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        using var missing = await owner.DeleteAsync($"/api/trips/{tripId}/flights/{owners + 100000}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Single((await List(owner, tripId)).Flights);

        using var removed = await owner.DeleteAsync($"/api/trips/{tripId}/flights/{owners}");
        var answer = (await removed.Content.ReadFromJsonAsync<TripFlightsDto>())!;
        Assert.Empty(answer.Flights);
        Assert.Null(answer.ArrivalTimeLocal);
    }

    [Fact]
    public async Task AStrangerGets404AndASignedOutRequest401()
    {
        using var owner = await NewTraveller("Ricardo");
        using var stranger = await NewTraveller("Nadia");
        var tripId = await CreateTrip(owner);
        var flightId = (await Added(owner, tripId, FlightDirection.Outbound, "TP1234", Start, 11)).Flights.Single().Id;

        using var list = await stranger.GetAsync($"/api/trips/{tripId}/flights");
        using var add = await Add(stranger, tripId, FlightDirection.Outbound, "TP1000", Start, 9);
        using var remove = await stranger.DeleteAsync($"/api/trips/{tripId}/flights/{flightId}");
        Assert.All(new[] { list, add, remove }, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));

        using var signedOut = factory.CreateClient();
        using var anonymous = await signedOut.GetAsync($"/api/trips/{tripId}/flights");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task AnEditorCanUseTheOldSaveToo()
    {
        // Before group flights an editor got "Trip not found" here.
        using var owner = await NewTraveller("Ricardo");
        using var editor = await NewTraveller("Antoine");
        var tripId = await CreateTrip(owner);
        await Join(owner, editor, tripId, TripRole.Editor);

        using var response = await editor.PutAsJsonAsync($"/api/trips/{tripId}/flights",
            new TripFlightsRequest { OutboundFlight = new TripFlightDto("FR8350", Start, new TimeOnly(14, 30)) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var trip = (await response.Content.ReadFromJsonAsync<TripDetailDto>())!;
        Assert.Equal(TripRole.Editor, trip.Role);
        Assert.Null(trip.OutboundFlight); // the owner's, and the owner has none
        Assert.Equal(new TimeOnly(14, 30), trip.ArrivalTimeLocal);
        Assert.Equal(("FR8350", "Antoine"), (await List(owner, tripId)).Flights.Select(f => (f.FlightNumber, f.AddedBy)).Single());
    }

    [Theory]
    [InlineData("TAP1234", 0, FlightDirection.Outbound)]
    [InlineData("TP1234", 1, FlightDirection.Outbound)]   // lands on the second day
    [InlineData("TP1234", -2, FlightDirection.Outbound)]  // two days early
    [InlineData("TP1234", -1, FlightDirection.Return)]    // leaves the day before the last day
    public async Task AFlightThatDoesntFitIsRefused(string number, int offset, FlightDirection direction)
    {
        using var owner = await NewTraveller("Ricardo");
        var tripId = await CreateTrip(owner);
        var date = direction == FlightDirection.Outbound ? Start.AddDays(offset) : End.AddDays(offset);
        using var response = await Add(owner, tripId, direction, number, date, 12);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty((await List(owner, tripId)).Flights);
    }

    [Fact]
    public async Task YourReturnMustLeaveAfterYourOwnOutboundLands()
    {
        using var owner = await NewTraveller("Ricardo");
        using var friend = await NewTraveller("Antoine");
        var oneDay = await CreateTripOneDay(owner);
        await Join(owner, friend, oneDay, TripRole.Editor);
        await Added(owner, oneDay, FlightDirection.Outbound, "TP1234", Start, 15);

        using var early = await Add(owner, oneDay, FlightDirection.Return, "TP1235", Start, 14);
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        // Someone else's outbound doesn't limit your return.
        await Added(friend, oneDay, FlightDirection.Return, "FR8351", Start, 14);
    }

    private static async Task<int> CreateTripOneDay(HttpClient owner)
    {
        using var response = await owner.PostAsJsonAsync("/api/trips", new TripRequest
        {
            DestinationName = "Porto", DestinationCountryCode = "PT", StartDate = Start, EndDate = Start,
            BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1]
        });
        return (await response.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
    }

    [Fact]
    public async Task LeavingTheTripTakesYourFlightsWithYou()
    {
        using var owner = await NewTraveller("Ricardo");
        using var friend = await NewTraveller("Antoine");
        using var other = await NewTraveller("Selim");
        var tripId = await CreateTrip(owner);
        await Join(owner, friend, tripId, TripRole.Editor);
        await Join(owner, other, tripId, TripRole.Editor);
        await Added(owner, tripId, FlightDirection.Outbound, "TP1234", Start, 10);
        await Added(friend, tripId, FlightDirection.Outbound, "FR8350", Start, 15);
        await Added(other, tripId, FlightDirection.Return, "U27712", End, 12);

        Assert.Equal(HttpStatusCode.NoContent, (await friend.DeleteAsync($"/api/trips/{tripId}/members/me")).StatusCode);
        var left = await List(owner, tripId);
        Assert.Equal(["TP1234", "U27712"], left.Flights.Select(f => f.FlightNumber));
        Assert.Equal(new TimeOnly(10, 0), left.ArrivalTimeLocal);

        // The owner takes Selim off the trip: his flight goes, and so does the time only it had set.
        var members = await owner.GetFromJsonAsync<List<TripMemberDto>>($"/api/trips/{tripId}/members");
        var selim = members!.Single(m => m.Name == "Selim").UserId;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/trips/{tripId}/members/{selim}")).StatusCode);
        var after = await List(owner, tripId);
        Assert.Equal(["TP1234"], after.Flights.Select(f => f.FlightNumber));
        Assert.Null(after.DepartureTimeLocal);
    }

    [Fact]
    public async Task NewDatesRemoveEveryonesFlightsThatNoLongerFit()
    {
        using var owner = await NewTraveller("Ricardo");
        using var friend = await NewTraveller("Antoine");
        var tripId = await CreateTrip(owner);
        await Join(owner, friend, tripId, TripRole.Editor);
        await Added(owner, tripId, FlightDirection.Outbound, "TP1234", Start, 10);
        await Added(friend, tripId, FlightDirection.Outbound, "FR8350", Start, 15);
        await Added(friend, tripId, FlightDirection.Return, "FR8351", End, 18);

        using var moved = await owner.PutAsJsonAsync($"/api/trips/{tripId}?regenerate=false", new TripRequest
        {
            DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = Start, EndDate = End.AddDays(2),
            BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1], ArrivalTimeLocal = new TimeOnly(15, 0), DepartureTimeLocal = new TimeOnly(18, 0)
        });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var after = await List(owner, tripId);
        Assert.Equal(["TP1234", "FR8350"], after.Flights.Select(f => f.FlightNumber));
        Assert.Null(after.DepartureTimeLocal);
    }
}
