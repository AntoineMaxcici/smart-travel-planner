using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TravelPlanner.Api.Controllers;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Tests;

// GET /api/trips/{id}/itinerary and POST /api/trips/{id}/itinerary/save, used by the app's Trip page.
public sealed class TripItineraryEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const string OtherEmail = "itinerary-other@example.com";

    private WebApplicationFactory<Program> Host(FakeItineraryGenerator generator) => factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IItineraryGenerator>(generator));
            services.Replace(ServiceDescriptor.Scoped<IPlacesEnricher, NoOpPlacesEnricher>());
        }));

    private async Task<HttpClient> SignIn(WebApplicationFactory<Program> host, string email = AuthApiFactory.Email)
    {
        if (email != AuthApiFactory.Email)
        {
            using var scope = host.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.FindByEmailAsync(email) is null)
            {
                var created = await users.CreateAsync(new ApplicationUser
                { UserName = email, Email = email, DisplayName = "Other", EmailConfirmed = true }, AuthApiFactory.Password);
                Assert.True(created.Succeeded);
            }
        }
        var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = AuthApiFactory.Password });
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    private static async Task<int> CreateTrip(HttpClient client)
    {
        var input = ItineraryTestData.Trip();
        using var response = await client.PostAsJsonAsync("/api/trips", new TripRequest
        {
            DestinationName = input.DestinationName, DestinationCountryCode = input.DestinationCountryCode,
            StartDate = input.StartDate, EndDate = input.EndDate, BudgetLevel = input.BudgetLevel, InterestIds = [1, 3]
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
    }

    private static async Task<TripGenerationDto> Generate(HttpClient client, int id)
    {
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TripGenerationDto>())!;
    }

    private static async Task<string> Message(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiError>())!.Message;

    [Fact]
    public async Task GeneratedItineraryIsADraftWithDaysAndStopsInOrder()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var id = await CreateTrip(client);
        var generated = await Generate(client, id);

        using var response = await client.GetAsync($"/api/trips/{id}/itinerary");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var itinerary = (await response.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal(generated.ItineraryId, itinerary.ItineraryId);
        Assert.Equal(1, itinerary.RevisionNumber);
        Assert.False(itinerary.IsSaved);
        Assert.Equal([1, 2], itinerary.Days.Select(d => d.DayNumber));
        Assert.All(itinerary.Days, day =>
        {
            Assert.Equal(day.Stops.Select(s => s.SortOrder).Order(), day.Stops.Select(s => s.SortOrder));
            Assert.All(day.Stops, stop => Assert.False(string.IsNullOrWhiteSpace(stop.DisplayName)));
        });
        Assert.Equal(generated.Days.SelectMany(d => d.Stops).Select(s => s.DisplayName).Order(),
            itinerary.Days.SelectMany(d => d.Stops).Select(s => s.DisplayName).Order());
    }

    [Fact]
    public async Task SaveMarksTheCurrentItinerarySavedAndIsRepeatable()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var id = await CreateTrip(client);
        var generated = await Generate(client, id);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var save = await client.PostAsync($"/api/trips/{id}/itinerary/save", null);
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
            var saved = (await save.Content.ReadFromJsonAsync<TripItineraryDto>())!;
            Assert.True(saved.IsSaved);
            Assert.Equal(generated.ItineraryId, saved.ItineraryId);
        }
        using var get = await client.GetAsync($"/api/trips/{id}/itinerary");
        Assert.True((await get.Content.ReadFromJsonAsync<TripItineraryDto>())!.IsSaved);

        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(ItineraryStatus.Saved, (await database.Itineraries.SingleAsync(i => i.Id == generated.ItineraryId)).Status);
    }

    [Fact]
    public async Task RegeneratingReplacesTheSavedItineraryWithANewDraft()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var id = await CreateTrip(client);
        await Generate(client, id);
        using (var save = await client.PostAsync($"/api/trips/{id}/itinerary/save", null)) save.EnsureSuccessStatusCode();
        var second = await Generate(client, id);

        using var response = await client.GetAsync($"/api/trips/{id}/itinerary");
        var current = (await response.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal(second.ItineraryId, current.ItineraryId);
        Assert.Equal(2, current.RevisionNumber);
        Assert.False(current.IsSaved);
    }

    [Fact]
    public async Task TripWithoutItineraryReturns404WithAMessage()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var id = await CreateTrip(client);

        using var get = await client.GetAsync($"/api/trips/{id}/itinerary");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(TripsController.NoItineraryMessage, await Message(get));
        using var save = await client.PostAsync($"/api/trips/{id}/itinerary/save", null);
        Assert.Equal(HttpStatusCode.NotFound, save.StatusCode);
        Assert.Equal(TripsController.NoItineraryMessage, await Message(save));
    }

    [Fact]
    public async Task OtherUsersItinerariesAreInvisibleAndCannotBeSaved()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var owner = await SignIn(host);
        var id = await CreateTrip(owner);
        var generated = await Generate(owner, id);
        using var other = await SignIn(host, OtherEmail);

        using var get = await other.GetAsync($"/api/trips/{id}/itinerary");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal("Trip not found.", await Message(get));
        using var save = await other.PostAsync($"/api/trips/{id}/itinerary/save", null);
        Assert.Equal(HttpStatusCode.NotFound, save.StatusCode);

        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(ItineraryStatus.Draft, (await database.Itineraries.SingleAsync(i => i.Id == generated.ItineraryId)).Status);
    }

    [Fact]
    public async Task SavingWhileGeneratingIsAConflict()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var id = await CreateTrip(client);
        await Generate(client, id);
        using (var scope = host.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await database.Trips.Where(t => t.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TripStatus.Generating));
            // A generation that is really running has a recent Pending run; without one the trip counts as interrupted.
            database.GenerationRuns.Add(new GenerationRun { TripId = id, Provider = "Gemini", Model = "test", Status = GenerationStatus.Pending });
            await database.SaveChangesAsync();
        }
        using var save = await client.PostAsync($"/api/trips/{id}/itinerary/save", null);
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
    }

    [Fact]
    public async Task StopsCarryTheMatchedPlacesGoogleMapsLinkWhenItIsHttps()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var client = await SignIn(host);
        var id = await CreateTrip(client);
        var generated = await Generate(client, id);
        string[] names;
        using (var scope = host.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stops = await database.ItineraryStops
                .Where(s => s.ItineraryDay!.ItineraryId == generated.ItineraryId)
                .OrderBy(s => s.ItineraryDay!.DayNumber).ThenBy(s => s.SortOrder).Take(2).ToListAsync();
            stops[0].Place = new Place
            {
                Name = stops[0].DisplayName, GoogleMapsUri = "https://maps.google.com/?cid=123",
                OpeningHours = """["Monday: 9:00 AM – 6:00 PM", "Tuesday: Closed"]"""
            };
            // Hours that aren't a list of lines are left out instead of breaking the itinerary.
            stops[1].Place = new Place { Name = stops[1].DisplayName, GoogleMapsUri = "javascript:alert(1)", OpeningHours = """{"open": true}""" };
            await database.SaveChangesAsync();
            names = stops.Select(s => s.DisplayName).ToArray();
        }

        using var response = await client.GetAsync($"/api/trips/{id}/itinerary");
        var all = (await response.Content.ReadFromJsonAsync<TripItineraryDto>())!.Days.SelectMany(d => d.Stops).ToList();
        Assert.Equal("https://maps.google.com/?cid=123", all.First(s => s.DisplayName == names[0]).GoogleMapsUri);
        Assert.Null(all.First(s => s.DisplayName == names[1]).GoogleMapsUri);
        Assert.All(all.Where(s => !names.Contains(s.DisplayName)), s => Assert.Null(s.GoogleMapsUri));
        Assert.Equal(["Monday: 9:00 AM – 6:00 PM", "Tuesday: Closed"], all.First(s => s.DisplayName == names[0]).OpeningHours!);
        Assert.Null(all.First(s => s.DisplayName == names[1]).OpeningHours);
        Assert.All(all.Where(s => !names.Contains(s.DisplayName)), s => Assert.Null(s.OpeningHours));
    }

    [Fact]
    public void GeminiIsNeverAskedForAMapsLink()
    {
        var schema = ItineraryPrompt.CreateSchema(ItineraryTestData.Trip());
        var stop = schema["properties"]!["days"]!["items"]!["properties"]!["stops"]!["items"]!;
        Assert.False(stop["properties"]!.AsObject().ContainsKey("googleMapsUri"));
        Assert.True(stop["properties"]!.AsObject().ContainsKey("displayName"));
        Assert.DoesNotContain("googleMapsUri", schema.ToJsonString());
    }

    [Fact]
    public async Task ItineraryEndpointsNeedSignIn()
    {
        using var host = Host(new FakeItineraryGenerator());
        using var anonymous = host.CreateClient();
        using var get = await anonymous.GetAsync("/api/trips/1/itinerary");
        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        using var save = await anonymous.PostAsync("/api/trips/1/itinerary/save", null);
        Assert.Equal(HttpStatusCode.Unauthorized, save.StatusCode);
    }
}
