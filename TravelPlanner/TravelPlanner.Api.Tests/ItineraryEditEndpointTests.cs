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

// The user's own changes to a plan: removing a stop and replanning one day. Each one is a new version.
public sealed class ItineraryEditEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static readonly string[] NewNames = ["Canal Saint-Martin", "Le Marais", "Place des Vosges"];

    private WebApplicationFactory<Program> Host(FakeItineraryGenerator generator, IPlaceSearch? places = null) => factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IItineraryGenerator>(generator));
            services.Replace(ServiceDescriptor.Scoped<IPlacesEnricher, NoOpPlacesEnricher>());
            // Never Google from tests, even when a developer's key is in user-secrets.
            services.Replace(ServiceDescriptor.Singleton(places ?? new FakePlaces(null)));
        }));

    private sealed class FakePlaces(PlaceMatch? match) : IPlaceSearch
    {
        public List<PlaceQuery> Queries { get; } = [];
        public bool IsConfigured => true;
        public Task<PlaceMatch?> FindAsync(PlaceQuery query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            return Task.FromResult(match);
        }
    }

    private static async Task<HttpClient> SignIn(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = AuthApiFactory.Email, Password = AuthApiFactory.Password });
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    // A 2-day trip with a generated, saved plan.
    private static async Task<(int Id, TripItineraryDto Plan)> PlannedTrip(HttpClient client)
    {
        var input = ItineraryTestData.Trip();
        using var created = await client.PostAsJsonAsync("/api/trips", new TripRequest
        {
            DestinationName = input.DestinationName, DestinationCountryCode = input.DestinationCountryCode,
            StartDate = input.StartDate, EndDate = input.EndDate, BudgetLevel = input.BudgetLevel, InterestIds = [1, 3]
        });
        var id = (await created.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
        using var generated = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
        using var saved = await client.PostAsync($"/api/trips/{id}/itinerary/save", null);
        return (id, (await saved.Content.ReadFromJsonAsync<TripItineraryDto>())!);
    }

    private static async Task<TripItineraryDto> Current(HttpClient client, int id) =>
        (await client.GetFromJsonAsync<TripItineraryDto>($"/api/trips/{id}/itinerary"))!;

    [Fact]
    public async Task RemovingAStopMakesANewSavedVersionWithoutIt()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);
        var removed = plan.Days[0].Stops[0];

        using var response = await client.DeleteAsync($"/api/trips/{id}/itinerary/days/1/stops/1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = (await response.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal(plan.RevisionNumber + 1, changed.RevisionNumber);
        Assert.True(changed.IsSaved);
        Assert.Equal(plan.Days[0].Stops.Skip(1).Select(s => s.DisplayName), changed.Days[0].Stops.Select(s => s.DisplayName));
        Assert.Equal([1, 2], changed.Days[0].Stops.Select(s => s.SortOrder));
        Assert.Equal(0, changed.Days[0].Stops[0].TravelMinutesFromPrevious);
        Assert.Equal(plan.Days[1].Stops.Select(s => s.DisplayName), changed.Days[1].Stops.Select(s => s.DisplayName));
        Assert.DoesNotContain(changed.Days[0].Stops, s => s.DisplayName == removed.DisplayName && s.SortOrder == 1);

        // The old version is still in Plan history.
        var versions = await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{id}/itineraries");
        Assert.Equal(2, versions!.Count);
    }

    [Fact]
    public async Task MovingAStopSwapsItWithItsNeighbourAndKeepsTheDaysShape()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);
        var names = plan.Days[0].Stops.Select(s => s.DisplayName).ToArray();

        using var response = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/1/move", new MoveStopRequest { Offset = 1 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = (await response.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal(plan.RevisionNumber + 1, changed.RevisionNumber);
        var day = changed.Days[0].Stops;
        Assert.Equal([names[1], names[0], names[2]], day.Select(s => s.DisplayName));
        Assert.Equal([1, 2, 3], day.Select(s => s.SortOrder));
        // Each keeps its own length; the positions keep their start times.
        Assert.Equal([new TimeOnly(9, 0), new TimeOnly(12, 0), new TimeOnly(15, 0)], day.Select(s => s.StartTimeLocal!.Value));
        Assert.Equal([new TimeOnly(10, 0), new TimeOnly(13, 0), new TimeOnly(16, 0)], day.Select(s => s.EndTimeLocal!.Value));
        Assert.Equal(ItineraryTimeSlot.Morning, day[0].TimeSlot);
        Assert.Equal(ItineraryTimeSlot.Afternoon, day[1].TimeSlot);
        Assert.Equal(0, day[0].TravelMinutesFromPrevious);
        Assert.Equal(plan.Days[1].Stops.Select(s => s.DisplayName), changed.Days[1].Stops.Select(s => s.DisplayName));

        using var first = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/1/move", new MoveStopRequest { Offset = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        using var last = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/3/move", new MoveStopRequest { Offset = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, last.StatusCode);
        using var far = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/2/move", new MoveStopRequest { Offset = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, far.StatusCode);
        using var missing = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/9/move", new MoveStopRequest { Offset = 1 });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task AddingAStopPutsItByItsTimeOrAtTheEndOfTheDay()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);

        using var timed = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops", new AddStopRequest
        {
            Name = "  Pastéis   de Belém ", StartTimeLocal = new TimeOnly(13, 30), EstimatedCost = 6, Note = "Get the custard tarts"
        });
        Assert.Equal(HttpStatusCode.OK, timed.StatusCode);
        var withTimed = (await timed.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal(plan.RevisionNumber + 1, withTimed.RevisionNumber);
        var added = withTimed.Days[0].Stops[2];
        Assert.Equal("Pastéis de Belém", added.DisplayName);
        Assert.Equal(3, added.SortOrder);
        Assert.Equal(new TimeOnly(13, 30), added.StartTimeLocal);
        Assert.Equal(new TimeOnly(14, 30), added.EndTimeLocal);
        Assert.Equal(ItineraryTimeSlot.Afternoon, added.TimeSlot);
        Assert.Equal(6, added.EstimatedCost);
        Assert.Equal("Get the custard tarts", added.UserNote);
        Assert.Equal([1, 2, 3, 4], withTimed.Days[0].Stops.Select(s => s.SortOrder));

        using var untimed = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/2/stops", new AddStopRequest { Name = "Shakespeare and Company" });
        Assert.Equal(HttpStatusCode.OK, untimed.StatusCode);
        var withUntimed = (await untimed.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal("Shakespeare and Company", withUntimed.Days[1].Stops[^1].DisplayName);
        Assert.Equal(4, withUntimed.Days[1].Stops[^1].SortOrder);
        Assert.Null(withUntimed.Days[1].Stops[^1].StartTimeLocal);
        // Day 1 kept the stop added before.
        Assert.Contains(withUntimed.Days[0].Stops, s => s.DisplayName == "Pastéis de Belém");
    }

    [Fact]
    public async Task AnAddedStopGetsTheRealPlaceFromGoogle()
    {
        var places = new FakePlaces(new PlaceMatch("g-belem", "Pastéis de Belém", "R. de Belém 84, Lisboa", 38.6975, -9.2032,
            "Bakery", "https://maps.google.com/?cid=1", ["Monday: 8:00 AM – 9:00 PM"]));
        using var host = Host(new FakeItineraryGenerator(), places);
        using var client = await SignIn(host);
        var (id, _) = await PlannedTrip(client);

        using var response = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops", new AddStopRequest { Name = "pasteis de belem" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stop = (await response.Content.ReadFromJsonAsync<TripItineraryDto>())!.Days[0].Stops[^1];
        Assert.Equal("pasteis de belem, Paris", Assert.Single(places.Queries).Text);
        Assert.Equal("Pastéis de Belém", stop.DisplayName);
        Assert.Equal("R. de Belém 84, Lisboa", stop.DisplayAddress);
        Assert.Equal(38.6975, stop.DisplayLatitude);
        Assert.Equal("Bakery", stop.Category);
        Assert.Equal("https://maps.google.com/?cid=1", stop.GoogleMapsUri);
        Assert.Equal(["Monday: 8:00 AM – 9:00 PM"], stop.OpeningHours);
    }

    [Fact]
    public async Task AddingAStopNeedsANameAndRoomInTheDay()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, _) = await PlannedTrip(client);
        using var blank = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops", new AddStopRequest { Name = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        using var backwards = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops", new AddStopRequest
        {
            Name = "Café", StartTimeLocal = new TimeOnly(15, 0), EndTimeLocal = new TimeOnly(14, 0)
        });
        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        for (var i = 3; i < AddStopRequest.MaximumStopsPerDay; i++)
        {
            using var ok = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops", new AddStopRequest { Name = $"Place {i}" });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
        using var full = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops", new AddStopRequest { Name = "One more" });
        Assert.Equal(HttpStatusCode.BadRequest, full.StatusCode);
        using var noDay = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/9/stops", new AddStopRequest { Name = "Café" });
        Assert.Equal(HttpStatusCode.NotFound, noDay.StatusCode);
    }

    [Fact]
    public async Task TheLastStopOfADayCantBeRemovedAndUnknownStopsAreNotFound()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, _) = await PlannedTrip(client);
        using (var first = await client.DeleteAsync($"/api/trips/{id}/itinerary/days/1/stops/3")) Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using (var second = await client.DeleteAsync($"/api/trips/{id}/itinerary/days/1/stops/2")) Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var last = await client.DeleteAsync($"/api/trips/{id}/itinerary/days/1/stops/1");
        Assert.Equal(HttpStatusCode.BadRequest, last.StatusCode);
        using var missing = await client.DeleteAsync($"/api/trips/{id}/itinerary/days/1/stops/9");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var otherDay = await client.DeleteAsync($"/api/trips/{id}/itinerary/days/7/stops/1");
        Assert.Equal(HttpStatusCode.NotFound, otherDay.StatusCode);
        Assert.Single((await Current(client, id)).Days[0].Stops);
    }

    [Fact]
    public async Task ReplanningADayOnlyAsksForThePlacesYouWantThatNoOtherDayHas()
    {
        var generator = new FakeItineraryGenerator();
        using var host = Host(generator);
        using var client = await SignIn(host);
        var input = ItineraryTestData.Trip();
        using var created = await client.PostAsJsonAsync("/api/trips", new TripRequest
        {
            DestinationName = input.DestinationName, DestinationCountryCode = input.DestinationCountryCode,
            StartDate = input.StartDate, EndDate = input.EndDate, BudgetLevel = input.BudgetLevel, InterestIds = [1, 3],
            // Day 1 of the test plan visits the Eiffel Tower; Sainte-Chapelle is on no day yet.
            MustSeePlaces = ["Eiffel Tower", "Sainte-Chapelle"], ArrivalTimeLocal = new TimeOnly(10, 0)
        });
        var id = (await created.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
        using (var generated = await client.PostAsync($"/api/trips/{id}/generate", null)) Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
        Assert.Equal(["Eiffel Tower", "Sainte-Chapelle"], generator.Calls.Last().MustSeePlaces);

        using var response = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/2/replan", new ReplanDayRequest());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var asked = generator.Calls.Last();
        Assert.Equal(["Sainte-Chapelle"], asked.MustSeePlaces);
        // Day 2 isn't the arrival day, so it isn't planned as one.
        Assert.Null(asked.ArrivalTimeLocal);
    }

    [Fact]
    public async Task ReplanningADayChangesOnlyThatDayAndPassesTheWishes()
    {
        var generator = new FakeItineraryGenerator();
        using var host = Host(generator);
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);
        generator.Generate = input => ItineraryTestData.Days(input).Select(day => day with
        {
            Theme = "Old Paris", Stops = day.Stops.Select((s, i) => s with { DisplayName = NewNames[i] }).ToArray()
        }).ToArray();

        using var response = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/2/replan",
            new ReplanDayRequest { Note = "more relaxed" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var asked = generator.Calls.Last();
        Assert.Equal(plan.Days[1].ItineraryDate, asked.StartDate);
        Assert.Equal(asked.StartDate, asked.EndDate);
        Assert.Contains("more relaxed", asked.Notes);
        Assert.Contains(plan.Days[0].Stops[0].DisplayName, asked.Notes);

        var changed = await Current(client, id);
        Assert.Equal(plan.RevisionNumber + 1, changed.RevisionNumber);
        Assert.True(changed.IsSaved);
        Assert.Equal(plan.Days[0].Stops.Select(s => s.DisplayName), changed.Days[0].Stops.Select(s => s.DisplayName));
        Assert.Equal(NewNames, changed.Days[1].Stops.Select(s => s.DisplayName));
        Assert.Equal("Old Paris", changed.Days[1].Theme);
        Assert.Equal(plan.Days[1].ItineraryDate, changed.Days[1].ItineraryDate);
        Assert.Equal(2, changed.Days[1].DayNumber);
    }

    [Fact]
    public async Task AFailedReplanLeavesThePlanAndTheTripAsTheyWere()
    {
        var generator = new FakeItineraryGenerator();
        using var host = Host(generator);
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);
        generator.Generate = _ => throw new ItineraryGenerationException(GenerationFailure.Blocked);

        using var response = await client.PostAsync($"/api/trips/{id}/itinerary/days/1/replan", null);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<TripGenerationErrorDto>())!;
        Assert.StartsWith("Your plan wasn't changed.", error.Message);
        Assert.Equal(plan.RevisionNumber, (await Current(client, id)).RevisionNumber);
        Assert.Equal(TripStatusDto.Ready, (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{id}"))!.Status);
    }

    [Fact]
    public async Task EditingAStopChangesItsTimeCostAndNoteAsANewVersion()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);
        var first = plan.Days[0].Stops[0];

        // Stop 1 moves to the evening, after the others, so it becomes stop 3.
        using var response = await client.PutAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/1", new EditStopRequest
        {
            StartTimeLocal = new TimeOnly(19, 0), EndTimeLocal = new TimeOnly(20, 30), EstimatedCost = 12.5m, Note = "  Book a table  "
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = (await response.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal(plan.RevisionNumber + 1, changed.RevisionNumber);
        Assert.True(changed.IsSaved);
        var edited = changed.Days[0].Stops.Single(s => s.DisplayName == first.DisplayName);
        Assert.Equal(3, edited.SortOrder);
        Assert.Equal(ItineraryTimeSlot.Evening, edited.TimeSlot);
        Assert.Equal(new TimeOnly(19, 0), edited.StartTimeLocal);
        Assert.Equal(12.5m, edited.EstimatedCost);
        Assert.Equal("Book a table", edited.UserNote);
        Assert.Equal(plan.Days[1].Stops.Select(s => s.DisplayName), changed.Days[1].Stops.Select(s => s.DisplayName));

        // The note is kept when another stop is removed.
        using var removed = await client.DeleteAsync($"/api/trips/{id}/itinerary/days/1/stops/1");
        var after = (await removed.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal("Book a table", after.Days[0].Stops.Single(s => s.DisplayName == first.DisplayName).UserNote);
    }

    [Fact]
    public async Task StopEditsAreChecked()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, _) = await PlannedTrip(client);
        using var backwards = await client.PutAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/1",
            new EditStopRequest { StartTimeLocal = new TimeOnly(15, 0), EndTimeLocal = new TimeOnly(14, 0) });
        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        using var negative = await client.PutAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/1", new EditStopRequest { EstimatedCost = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        using var missing = await client.PutAsJsonAsync($"/api/trips/{id}/itinerary/days/1/stops/9", new EditStopRequest());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ReplanningAMissingDayIsNotFound()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var (id, _) = await PlannedTrip(client);
        using var response = await client.PostAsync($"/api/trips/{id}/itinerary/days/9/replan", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}