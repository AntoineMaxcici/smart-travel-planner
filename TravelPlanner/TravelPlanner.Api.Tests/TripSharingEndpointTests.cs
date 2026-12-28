using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

public sealed class TripSharingEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static readonly DateOnly Start = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(1);

    private static TripRequest Rome() => new()
    {
        DestinationName = "Rome", DestinationCountryCode = "IT",
        StartDate = Start, EndDate = Start.AddDays(2),
        BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1]
    };

    // A new account for each person in a test, so tests don't see each other's trips.
    private async Task<HttpClient> NewTraveller(string name)
    {
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var created = await users.CreateAsync(new ApplicationUser { UserName = email, Email = email, DisplayName = name, EmailConfirmed = true }, AuthApiFactory.Password);
            Assert.True(created.Succeeded);
        }
        var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = AuthApiFactory.Password });
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    private static async Task<TripDetailDto> CreateTrip(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/trips", Rome());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TripDetailDto>())!;
    }

    private static async Task<TripInviteDto> Invite(HttpClient owner, int tripId, TripRole role)
    {
        using var response = await owner.PostAsJsonAsync($"/api/trips/{tripId}/invites", new CreateInviteRequest { Role = role });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TripInviteDto>())!;
    }

    private static async Task<HttpResponseMessage> Accept(HttpClient friend, string code) =>
        await friend.PostAsJsonAsync("/api/trip-invites/accept", new AcceptInviteRequest { Code = code });

    private static AddExpenseRequest Coffee() => new()
        { Description = "Coffee", Amount = 3m, CurrencyCode = "EUR", Category = ExpenseCategory.Food, SpentOn = Start };

    [Fact]
    public async Task AFriendWithTheInviteSeesTheTripInTheirListAsAViewer()
    {
        using var owner = await NewTraveller("Antoine");
        using var friend = await NewTraveller("Ricardo");
        var trip = await CreateTrip(owner);
        var invite = await Invite(owner, trip.Id, TripRole.Viewer);
        Assert.Matches("^[A-Z2-9]{4}(-[A-Z2-9]{4}){3}$", invite.Code);
        Assert.True(invite.ExpiresAtUtc > DateTime.UtcNow.AddDays(6));

        // Before joining, the trip doesn't exist for the friend.
        Assert.Equal(HttpStatusCode.NotFound, (await friend.GetAsync($"/api/trips/{trip.Id}")).StatusCode);

        // The whole link works as well as the code, in any case.
        using (var joined = await Accept(friend, $"https://triply.example/join/{invite.Code.ToLowerInvariant()}"))
        {
            Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
            Assert.Equal(new JoinedTripDto(trip.Id, "Rome", TripRole.Viewer), await joined.Content.ReadFromJsonAsync<JoinedTripDto>());
        }
        var list = (await friend.GetFromJsonAsync<PagedResult<TripSummaryDto>>("/api/trips"))!;
        var shared = Assert.Single(list.Items);
        Assert.Equal((trip.Id, TripRole.Viewer, "Antoine"), (shared.Id, shared.Role, shared.OwnerName));
        var detail = (await friend.GetFromJsonAsync<TripDetailDto>($"/api/trips/{trip.Id}"))!;
        Assert.Equal((TripRole.Viewer, "Antoine"), (detail.Role, detail.OwnerName));

        // The owner's own view is unchanged.
        var mine = (await owner.GetFromJsonAsync<PagedResult<TripSummaryDto>>("/api/trips"))!;
        Assert.Equal((TripRole.Owner, (string?)null), (Assert.Single(mine.Items).Role, mine.Items[0].OwnerName));
        Assert.Equal(TripRole.Owner, (await owner.GetFromJsonAsync<TripDetailDto>($"/api/trips/{trip.Id}"))!.Role);

        var members = (await friend.GetFromJsonAsync<List<TripMemberDto>>($"/api/trips/{trip.Id}/members"))!;
        Assert.Equal([("Antoine", TripRole.Owner, false), ("Ricardo", TripRole.Viewer, true)],
            members.Select(m => (m.Name, m.Role, m.IsYou)));
    }

    [Fact]
    public async Task AViewerOnlyLooksAndAnEditorChangesThePlanButNotTheTrip()
    {
        using var owner = await NewTraveller("Antoine");
        using var viewer = await NewTraveller("Viewer");
        using var editor = await NewTraveller("Editor");
        var trip = await CreateTrip(owner);
        (await Accept(viewer, (await Invite(owner, trip.Id, TripRole.Viewer)).Code)).EnsureSuccessStatusCode();
        (await Accept(editor, (await Invite(owner, trip.Id, TripRole.Editor)).Code)).EnsureSuccessStatusCode();
        var expenses = $"/api/trips/{trip.Id}/expenses";

        // A viewer sees the expenses but can't add one, or change the plan.
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(expenses)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(expenses, Coffee())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/trips/{trip.Id}/itinerary/save", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"/api/trips/{trip.Id}/itinerary/days/1/stops/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/trips/{trip.Id}/generate", null)).StatusCode);

        // An editor adds expenses and gets as far as the plan (there is none yet) ...
        using (var added = await editor.PostAsJsonAsync(expenses, Coffee()))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
            var id = (await added.Content.ReadFromJsonAsync<TripExpenseDto>())!.Id;
            Assert.Single((await owner.GetFromJsonAsync<List<TripExpenseDto>>(expenses))!);
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"{expenses}/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await editor.DeleteAsync($"{expenses}/{id}")).StatusCode);
        }
        using (var save = await editor.PostAsync($"/api/trips/{trip.Id}/itinerary/save", null))
            Assert.Equal(HttpStatusCode.NotFound, save.StatusCode);

        // ... but the trip's details, sharing and deleting stay the owner's.
        foreach (var friend in new[] { editor, viewer })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await friend.PutAsJsonAsync($"/api/trips/{trip.Id}?regenerate=false", Rome())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await friend.DeleteAsync($"/api/trips/{trip.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await friend.PostAsJsonAsync($"/api/trips/{trip.Id}/invites", new CreateInviteRequest { Role = TripRole.Viewer })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/trips/{trip.Id}")).StatusCode);
    }

    [Fact]
    public async Task TheOwnerChangesRightsTakesFriendsOffAndStopsInvites()
    {
        using var owner = await NewTraveller("Antoine");
        using var friend = await NewTraveller("Selim");
        using var late = await NewTraveller("Late");
        var trip = await CreateTrip(owner);
        var invite = await Invite(owner, trip.Id, TripRole.Viewer);
        (await Accept(friend, invite.Code)).EnsureSuccessStatusCode();
        var friendId = (await friend.GetFromJsonAsync<List<TripMemberDto>>($"/api/trips/{trip.Id}/members"))!.Single(m => m.IsYou).UserId;

        // Viewer to editor: now they can add expenses.
        using (var changed = await owner.PutAsJsonAsync($"/api/trips/{trip.Id}/members/{friendId}", new ChangeMemberRequest { Role = TripRole.Editor }))
            Assert.Equal(TripRole.Editor, (await changed.Content.ReadFromJsonAsync<TripMemberDto>())!.Role);
        Assert.Equal(HttpStatusCode.Created, (await friend.PostAsJsonAsync($"/api/trips/{trip.Id}/expenses", Coffee())).StatusCode);
        // Using a viewer invite again never takes the edit rights away.
        using (var again = await Accept(friend, invite.Code))
            Assert.Equal(TripRole.Editor, (await again.Content.ReadFromJsonAsync<JoinedTripDto>())!.Role);
        // Nobody is made a second owner.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PutAsJsonAsync($"/api/trips/{trip.Id}/members/{friendId}", new ChangeMemberRequest { Role = TripRole.Owner })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsJsonAsync($"/api/trips/{trip.Id}/invites", new CreateInviteRequest { Role = TripRole.Owner })).StatusCode);

        // The owner opening their own invite stays the owner.
        using (var own = await Accept(owner, invite.Code))
            Assert.Equal(TripRole.Owner, (await own.Content.ReadFromJsonAsync<JoinedTripDto>())!.Role);

        // Stopped invites don't work any more; friends already on the trip stay.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/trips/{trip.Id}/invites")).StatusCode);
        using (var stopped = await Accept(late, invite.Code))
            Assert.Equal(HttpStatusCode.NotFound, stopped.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await friend.GetAsync($"/api/trips/{trip.Id}")).StatusCode);

        // Taken off the trip: it's gone from their list.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/trips/{trip.Id}/members/{friendId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await friend.GetAsync($"/api/trips/{trip.Id}")).StatusCode);
        Assert.Empty((await friend.GetFromJsonAsync<PagedResult<TripSummaryDto>>("/api/trips"))!.Items);
    }

    [Fact]
    public async Task AFriendCanLeaveButNotRemoveOthersAndTheOwnerCantLeave()
    {
        using var owner = await NewTraveller("Antoine");
        using var first = await NewTraveller("First");
        using var second = await NewTraveller("Second");
        var trip = await CreateTrip(owner);
        var code = (await Invite(owner, trip.Id, TripRole.Editor)).Code;
        (await Accept(first, code)).EnsureSuccessStatusCode();
        (await Accept(second, code)).EnsureSuccessStatusCode();
        var members = (await owner.GetFromJsonAsync<List<TripMemberDto>>($"/api/trips/{trip.Id}/members"))!;
        var ownerId = members.Single(m => m.Role == TripRole.Owner).UserId;
        var secondId = members.Single(m => m.Name == "Second").UserId;
        var firstId = members.Single(m => m.Name == "First").UserId;

        Assert.Equal(HttpStatusCode.Forbidden, (await first.DeleteAsync($"/api/trips/{trip.Id}/members/{secondId}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.DeleteAsync($"/api/trips/{trip.Id}/members/{ownerId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync($"/api/trips/{trip.Id}/members/{firstId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync($"/api/trips/{trip.Id}")).StatusCode);
        Assert.Equal(2, (await owner.GetFromJsonAsync<List<TripMemberDto>>($"/api/trips/{trip.Id}/members"))!.Count);

        // Deleting the trip takes everyone off it.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/trips/{trip.Id}")).StatusCode);
        Assert.Empty((await second.GetFromJsonAsync<PagedResult<TripSummaryDto>>("/api/trips"))!.Items);
    }

    [Theory]
    [InlineData("not a code")]
    [InlineData("ABCD-EFGH-JKLM")]
    public async Task AWrongCodeIsRefused(string code)
    {
        using var friend = await NewTraveller("Friend");
        using var response = await Accept(friend, code);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var unknown = await Accept(friend, "ABCD-EFGH-JKLM-NPQR");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task TheJoinPageShowsTheCodeWithoutSigningIn()
    {
        using var client = factory.CreateClient();
        using var page = await client.GetAsync("/join/abcd-efgh-jkmn-pqrs");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("ABCD-EFGH-JKMN-PQRS", html);
        Assert.Contains("Join a trip", html);
        using var broken = await client.GetAsync("/join/abc");
        Assert.Equal(HttpStatusCode.NotFound, broken.StatusCode);
    }
}