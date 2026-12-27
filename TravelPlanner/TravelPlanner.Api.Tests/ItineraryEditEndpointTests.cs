using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Tests;

// The user's own changes to a plan: removing a stop and replanning one day. Each one is a new version.
public sealed class ItineraryEditEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static readonly string[] NewNames = ["Canal Saint-Martin", "Le Marais", "Place des Vosges"];

    private WebApplicationFactory<Program> Host(FakeItineraryGenerator generator) => factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IItineraryGenerator>(generator));
            services.Replace(ServiceDescriptor.Scoped<IPlacesEnricher, NoOpPlacesEnricher>());
        }));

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