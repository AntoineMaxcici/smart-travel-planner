using System.Net;
using System.Net.Http.Json;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

// Search and filter on My Trips: the search box narrows by destination as you type, the chips pick Upcoming, Past or All.
public sealed class MyTripsSearchTests
{
    private readonly StubTripsApi api = new();
    private readonly StubSession session = new() { User = TestTokens.User, Token = "token" };

    // "Today" for the page is 20 days after the fake's today, so a trip starting in 10 days has already ended.
    private MyTripsViewModel Create(int daysLater = 0)
    {
        var clock = TripTestData.Clock();
        clock.Advance(TimeSpan.FromDays(daysLater));
        return new MyTripsViewModel(api, session, new StubNavigation(), new StubDialogs(), clock) { SearchDelay = TimeSpan.FromHours(1) };
    }

    private static string[] Shown(MyTripsViewModel vm) => vm.Trips.Select(t => t.Destination).ToArray();

    [Fact]
    public async Task SearchKeepsTheDestinationsContainingTheTextIgnoringCase()
    {
        api.Seed("Lisbon", 10);
        api.Seed("Rome", 20);
        api.Seed("Roskilde", 30);
        var vm = Create();
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = "  rO ";
        await vm.ApplyFiltersAsync();

        Assert.Equal(new[] { "Roskilde", "Rome" }, Shown(vm));
        Assert.Equal("rO", api.Queries[^1].Search);
        Assert.Equal(TripTimeFilter.All, api.Queries[^1].When);
        Assert.False(vm.ShowNoMatches);
        // The header still counts every trip.
        Assert.Equal("3 trips", vm.TripCountText);
        Assert.Equal(3, vm.UpcomingCount);
    }

    [Fact]
    public async Task TypingSearchesOnceThePauseIsOver()
    {
        api.Seed("Lisbon", 10);
        api.Seed("Rome", 20);
        var clock = TripTestData.Clock();
        var vm = new MyTripsViewModel(api, session, new StubNavigation(), new StubDialogs(), clock) { SearchDelay = TimeSpan.FromMilliseconds(350) };
        await vm.LoadCommand.ExecuteAsync(null);
        var calls = api.ListCalls;

        vm.SearchText = "L";
        vm.SearchText = "Li";
        vm.SearchText = "Lis";
        clock.Advance(TimeSpan.FromMilliseconds(200));
        Assert.Equal(calls, api.ListCalls);

        clock.Advance(TimeSpan.FromMilliseconds(200));
        for (var wait = 0; api.ListCalls == calls && wait < 200; wait++) await Task.Delay(10);
        for (var wait = 0; vm.IsBusy && wait < 200; wait++) await Task.Delay(10);

        // One search for what was typed last, not one per key.
        Assert.Equal(calls + 1, api.ListCalls);
        Assert.Equal("Lis", api.Queries[^1].Search);
        Assert.Equal(new[] { "Lisbon" }, Shown(vm));
    }

    [Fact]
    public async Task ChipsShowUpcomingPastOrAllTrips()
    {
        api.Seed("Lisbon", 10);   // ends in 12 days: past by day 20
        api.Seed("Kyoto", 40);    // still ahead
        api.Seed("Oslo", 18);     // ends on day 20 itself: still upcoming
        var vm = Create(daysLater: 20);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.IsAllSelected);
        Assert.Equal(2, vm.UpcomingCount);

        await vm.SelectFilterCommand.ExecuteAsync(TripTimeFilter.Past);
        Assert.True(vm.IsPastSelected);
        Assert.Equal(new[] { "Lisbon" }, Shown(vm));
        Assert.Equal(TripTimeFilter.Past, api.Queries[^1].When);
        Assert.Equal(TripTestData.Today.AddDays(20), api.Queries[^1].Today);

        await vm.SelectFilterCommand.ExecuteAsync(TripTimeFilter.Upcoming);
        Assert.True(vm.IsUpcomingSelected);
        Assert.Equal(new[] { "Kyoto", "Oslo" }, Shown(vm));

        await vm.SelectFilterCommand.ExecuteAsync(TripTimeFilter.All);
        Assert.Equal(new[] { "Kyoto", "Oslo", "Lisbon" }, Shown(vm));
    }

    [Fact]
    public async Task SearchAndChipCombine()
    {
        api.Seed("Rome", 10);
        api.Seed("Roskilde", 40);
        var vm = Create(daysLater: 20);
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SearchText = "ro";
        await vm.SelectFilterCommand.ExecuteAsync(TripTimeFilter.Upcoming);
        Assert.Equal(new[] { "Roskilde" }, Shown(vm));
    }

    [Fact]
    public async Task ASearchThatFindsNothingSaysSoInsteadOfNoTripsYet()
    {
        api.Seed("Lisbon", 10);
        var vm = Create();
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = "Rome";
        await vm.ApplyFiltersAsync();

        Assert.Empty(vm.Trips);
        Assert.True(vm.ShowNoMatches);
        Assert.False(vm.ShowEmptyState);
        Assert.Equal("No trips match 'Rome'", vm.NoMatchesText);
        Assert.Equal("Check the spelling, or search for another destination.", vm.NoMatchesHint);
        Assert.True(vm.ShowFilters);
    }

    [Theory]
    [InlineData(TripTimeFilter.Past, "", "No past trips yet")]
    [InlineData(TripTimeFilter.Upcoming, "", "No upcoming trips")]
    [InlineData(TripTimeFilter.Past, "Rome", "No past trips match 'Rome'")]
    [InlineData(TripTimeFilter.Upcoming, "Rome", "No upcoming trips match 'Rome'")]
    public async Task TheEmptyMessageNamesTheChipAndSearch(TripTimeFilter filter, string search, string expected)
    {
        api.Seed("Lisbon", 10);
        var vm = Create(daysLater: filter == TripTimeFilter.Upcoming ? 30 : 0);
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SearchText = search;
        await vm.SelectFilterCommand.ExecuteAsync(filter);
        Assert.True(vm.ShowNoMatches);
        Assert.Equal(expected, vm.NoMatchesText);
    }

    [Fact]
    public async Task ClearingBringsBackEveryTrip()
    {
        api.Seed("Lisbon", 10);
        api.Seed("Kyoto", 40);
        var vm = Create(daysLater: 20);
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SearchText = "nowhere";
        await vm.SelectFilterCommand.ExecuteAsync(TripTimeFilter.Past);
        Assert.True(vm.ShowNoMatches);

        await vm.ClearFiltersCommand.ExecuteAsync(null);

        Assert.Equal("", vm.SearchText);
        Assert.True(vm.IsAllSelected);
        Assert.Equal(new[] { "Kyoto", "Lisbon" }, Shown(vm));
        Assert.False(vm.ShowNoMatches);
        Assert.Null(api.Queries[^1].Search);
    }

    [Fact]
    public async Task ASearchTypedDuringALoadRunsWhenTheLoadEnds()
    {
        api.Seed("Lisbon", 10);
        api.Seed("Rome", 20);
        var vm = Create();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.OnCall = () => pending.Task;
        var load = vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = "Rome";
        await vm.ApplyFiltersAsync();
        api.OnCall = () => Task.CompletedTask;
        pending.SetResult();
        await load;

        Assert.Equal(new[] { "Rome" }, Shown(vm));
        Assert.Equal("Rome", api.Queries[^1].Search);
    }

    [Fact]
    public async Task LoadMoreKeepsTheSearch()
    {
        for (var i = 0; i < MyTripsViewModel.PageSize + 3; i++) api.Seed($"Rome {i:00}", 10 + i);
        api.Seed("Lisbon", 5);
        var vm = Create();
        vm.SearchText = "rome";
        await vm.ApplyFiltersAsync();
        Assert.True(vm.HasMore);

        await vm.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(MyTripsViewModel.PageSize + 3, vm.Trips.Count);
        Assert.All(vm.Trips, t => Assert.StartsWith("Rome", t.Destination));
        Assert.Equal(("rome", 2), (api.Queries[^1].Search, api.Queries[^1].Page));
    }

    [Fact]
    public async Task DeletingAFoundTripUpdatesTheHeaderCounts()
    {
        api.Seed("Lisbon", 10);
        api.Seed("Rome", 20);
        var dialogs = new StubDialogs();
        var vm = new MyTripsViewModel(api, session, new StubNavigation(), dialogs, TripTestData.Clock()) { SearchDelay = TimeSpan.FromHours(1) };
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SearchText = "rome";
        await vm.ApplyFiltersAsync();

        await vm.DeleteTripCommand.ExecuteAsync(vm.Trips.Single());

        Assert.Equal("1 trip", vm.TripCountText);
        Assert.Equal(1, vm.UpcomingCount);
        Assert.True(vm.ShowNoMatches);
    }
}

public sealed class TripListFilterTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);

    private static TripSummaryDto Trip(string destination, int startInDays, int days = 3) => new()
    {
        Id = 1, DestinationName = destination, DestinationCountryCode = null,
        StartDate = Today.AddDays(startInDays), EndDate = Today.AddDays(startInDays + days - 1),
        BudgetLevel = TripBudgetLevel.Medium, Status = TripStatusDto.Draft, Interests = [], UpdatedAtUtc = DateTime.UtcNow
    };

    [Theory]
    [InlineData("rome", true)]
    [InlineData("ROM", true)]
    [InlineData("  me ", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("Paris", false)]
    public void SearchMatchesPartOfTheDestinationIgnoringCase(string? search, bool expected) =>
        Assert.Equal(expected, TripListFilter.Matches(Trip("Rome", 5), search, TripTimeFilter.All, Today));

    [Theory]
    [InlineData(-5, 3, TripTimeFilter.Past, true)]       // ended 3 days ago
    [InlineData(-2, 3, TripTimeFilter.Past, false)]      // ends today
    [InlineData(-2, 3, TripTimeFilter.Upcoming, true)]   // ends today: still upcoming
    [InlineData(-5, 3, TripTimeFilter.Upcoming, false)]
    [InlineData(10, 3, TripTimeFilter.Upcoming, true)]
    [InlineData(-5, 3, TripTimeFilter.All, true)]
    public void PastMeansTheEndDateIsBeforeToday(int startInDays, int days, TripTimeFilter when, bool expected) =>
        Assert.Equal(expected, TripListFilter.Matches(Trip("Rome", startInDays, days), null, when, Today));
}

public sealed class TripsApiSearchTests
{
    [Fact]
    public async Task TheQueryCarriesTheSearchTheChipAndTheLocalDate()
    {
        string? requested = null;
        var page = new PagedResult<TripSummaryDto> { Items = [], Page = 1, PageSize = 20, TotalCount = 0 };
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            requested = request.RequestUri!.PathAndQuery;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page) });
        })) { BaseAddress = new Uri("https://api.example/") };

        await new TripsApi(client).GetTripsAsync(new TripListQuery(1, 20, " São Paulo & co ", TripTimeFilter.Past, new DateOnly(2026, 12, 29)));

        Assert.Equal("/api/trips?page=1&pageSize=20&search=S%C3%A3o%20Paulo%20%26%20co&when=past&today=2026-12-29", requested);
    }

    [Fact]
    public async Task WithoutFiltersTheQueryIsThePlainList()
    {
        string? requested = null;
        var page = new PagedResult<TripSummaryDto> { Items = [], Page = 2, PageSize = 10, TotalCount = 0 };
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            requested = request.RequestUri!.PathAndQuery;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page) });
        })) { BaseAddress = new Uri("https://api.example/") };

        await new TripsApi(client).GetTripsAsync(new TripListQuery(2, 10, "  ", TripTimeFilter.All));

        Assert.Equal("/api/trips?page=2&pageSize=10", requested);
    }
}
