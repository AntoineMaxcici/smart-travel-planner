using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Api.Places;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Tests;

// Live replanning, group preferences and votes, and realistic travel times.
public sealed class SmarterPlanningTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static readonly string[] NewNames = ["Musée d'Orsay", "Galeries Lafayette", "Passage des Panoramas"];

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

    [Fact]
    public async Task LiveReplanningKeepsTheStopsThatStartedAndPlansTheRestForTheRain()
    {
        var generator = new FakeItineraryGenerator();
        using var host = Host(generator);
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);
        generator.Generate = input => ItineraryTestData.Days(input).Select(day => day with
        {
            Stops = day.Stops.Select((s, i) => s with { DisplayName = NewNames[i] }).ToArray()
        }).ToArray();

        // Stop 1 is 09:00-10:00, stop 2 is 12:00: at 11:00 only stop 1 has started.
        using var response = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/1/replan",
            new ReplanDayRequest { Reason = ReplanReason.Rain, FromTimeLocal = new TimeOnly(11, 0), SkipStopSortOrder = 2 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var asked = generator.Calls.Last();
        Assert.Contains("raining", asked.Notes);
        Assert.Contains("11:00", asked.Notes);
        Assert.Contains($"Do not include \"{plan.Days[0].Stops[1].DisplayName}\"", asked.Notes);
        // New stops start at 11:00 or later (the arrival rule adds 90 minutes).
        Assert.Equal(new TimeOnly(9, 30), asked.ArrivalTimeLocal);

        var changed = (await client.GetFromJsonAsync<TripItineraryDto>($"/api/trips/{id}/itinerary"))!;
        Assert.Equal(new[] { plan.Days[0].Stops[0].DisplayName }.Concat(NewNames), changed.Days[0].Stops.Select(s => s.DisplayName));
        Assert.Equal([1, 2, 3, 4], changed.Days[0].Stops.Select(s => s.SortOrder));
        Assert.Equal(plan.Days[1].Stops.Select(s => s.DisplayName), changed.Days[1].Stops.Select(s => s.DisplayName));
    }

    [Fact]
    public async Task GroupWishesAndVotesReachThePlanner()
    {
        var generator = new FakeItineraryGenerator();
        using var host = Host(generator);
        using var client = await SignIn(host);
        var (id, plan) = await PlannedTrip(client);

        using var saved = await client.PutAsJsonAsync($"/api/trips/{id}/group/preferences/me",
            new SaveGroupPreferenceRequest { Interests = "street food, jazz", BudgetLevel = TripBudgetLevel.Low });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var liked = plan.Days[0].Stops[0].DisplayName;
        var disliked = plan.Days[0].Stops[1].DisplayName;
        (await client.PutAsJsonAsync($"/api/trips/{id}/group/votes", new StopVoteRequest { StopName = liked, Vote = 1 })).EnsureSuccessStatusCode();
        using var voted = await client.PutAsJsonAsync($"/api/trips/{id}/group/votes", new StopVoteRequest { StopName = disliked, Vote = -1 });
        var group = (await voted.Content.ReadFromJsonAsync<TripGroupDto>())!;
        Assert.Equal("street food, jazz", Assert.Single(group.Preferences).Interests);
        Assert.Equal(1, group.Votes.Single(v => v.StopName == liked).MyVote);
        Assert.Equal(1, group.Votes.Single(v => v.StopName == disliked).Down);

        using var replanned = await client.PostAsJsonAsync($"/api/trips/{id}/itinerary/days/2/replan", new ReplanDayRequest());
        Assert.Equal(HttpStatusCode.OK, replanned.StatusCode);
        var asked = generator.Calls.Last();
        var wishes = Assert.Single(asked.Group!);
        Assert.Equal("street food, jazz", wishes.Interests);
        Assert.Equal(TripBudgetLevel.Low, wishes.BudgetLevel);
        Assert.Equal([liked], asked.LikedStops);
        Assert.Equal([disliked], asked.DislikedStops);

        // Taking the vote back removes it.
        using var undone = await client.PutAsJsonAsync($"/api/trips/{id}/group/votes", new StopVoteRequest { StopName = liked, Vote = 0 });
        Assert.DoesNotContain((await undone.Content.ReadFromJsonAsync<TripGroupDto>())!.Votes, v => v.StopName == liked);
    }

    [Fact]
    public void RealisticDaysUseRealDistancesAndMoveStopsThatNoLongerFit()
    {
        // Louvre to Eiffel Tower is about 3.3 km in a straight line: public transport, not a 20-minute walk.
        var day = new ItineraryDay
        {
            Stops =
            [
                new() { SortOrder = 1, StartTimeLocal = new(9, 0), EndTimeLocal = new(12, 0), DisplayLatitude = 48.8606, DisplayLongitude = 2.3376 },
                new() { SortOrder = 2, StartTimeLocal = new(12, 10), EndTimeLocal = new(13, 0), TravelMinutesFromPrevious = 10,
                    DisplayLatitude = 48.8584, DisplayLongitude = 2.2945 },
                new() { SortOrder = 3, StartTimeLocal = new(13, 5), EndTimeLocal = new(14, 0), TravelMinutesFromPrevious = 5,
                    DisplayLatitude = 48.8590, DisplayLongitude = 2.2950 }
            ]
        };
        RealisticDays.Apply(day);
        var stops = day.Stops.OrderBy(s => s.SortOrder).ToArray();
        Assert.InRange(stops[1].TravelMinutesFromPrevious!.Value, 18, 40);
        Assert.True(stops[1].StartTimeLocal >= stops[0].EndTimeLocal!.Value.AddMinutes(stops[1].TravelMinutesFromPrevious!.Value));
        Assert.Equal(TimeSlot.Afternoon, stops[1].TimeSlot);
        // A few steps away: walked.
        Assert.InRange(stops[2].TravelMinutesFromPrevious!.Value, 1, 3);
        // After three hours of sightseeing in a row, a rest break is left before the next stop.
        Assert.Contains("rest break", day.Notes);
        Assert.True(stops[2].StartTimeLocal >= stops[1].EndTimeLocal!.Value.AddMinutes(stops[2].TravelMinutesFromPrevious!.Value));
    }
}
