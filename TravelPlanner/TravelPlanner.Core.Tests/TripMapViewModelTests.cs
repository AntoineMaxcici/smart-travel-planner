using System.Text.Json;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public sealed class TripMapViewModelTests
{
    private const string Page = "https://api.example.com/trip-map";
    private readonly StubTripsApi api = new();
    private readonly StubNavigation navigation = new();
    private readonly StubLauncher launcher = new();

    private TripMapViewModel Create(int id, ITripsApi? trips = null) =>
        new(trips ?? api, navigation, launcher, new TripMapAddress(new Uri(Page))) { TripId = id };

    private async Task<(TripMapViewModel Vm, TripItineraryDto Plan)> LoadedAsync(string destination = "Lisbon", int days = 3)
    {
        var trip = api.Seed(destination, 10, days, 1, 3);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);
        return (vm, (await api.Inner.GetItineraryAsync(trip.Id))!);
    }

    // Decodes the stops the same way the map page does.
    private static JsonElement[] Pins(string? url)
    {
        Assert.NotNull(url);
        Assert.StartsWith(Page + "#", url);
        var data = url[(Page.Length + 1)..];
        Assert.Matches("^[A-Za-z0-9_-]+$", data);
        data = data.Replace('-', '+').Replace('_', '/');
        var json = Convert.FromBase64String(data.PadRight((data.Length + 3) / 4 * 4, '='));
        Assert.All(json, b => Assert.InRange(b, (byte)0x20, (byte)0x7E)); // atob alone must be enough.
        return JsonDocument.Parse(json).RootElement.EnumerateArray().ToArray();
    }

    [Fact]
    public async Task EveryStopOfTheTripIsOnTheMapInVisitingOrder()
    {
        var (vm, plan) = await LoadedAsync();
        Assert.True(vm.ShowMap);
        Assert.False(vm.ShowEmpty);
        Assert.False(vm.HasMissingText);
        Assert.Equal("Lisbon", vm.Title);
        Assert.Equal(new[] { "All days", "Day 1", "Day 2", "Day 3" }, vm.Days.Select(d => d.Label));
        Assert.True(vm.Days[0].IsSelected);

        var expected = plan.Days.SelectMany(d => d.Stops.Select(s => (d.DayNumber, s.SortOrder, s.DisplayName, s.DisplayLatitude, s.DisplayLongitude)));
        Assert.Equal(expected, Pins(vm.MapUrl).Select(p => (p.GetProperty("day").GetInt32(), p.GetProperty("order").GetInt32(),
            p.GetProperty("name").GetString()!, (double?)p.GetProperty("lat").GetDouble(), (double?)p.GetProperty("lng").GetDouble())));
    }

    [Fact]
    public async Task PinsUseTheirDaysColorAndCarryTheDetailsAndLink()
    {
        var (vm, plan) = await LoadedAsync();
        var pins = Pins(vm.MapUrl);
        foreach (var day in vm.Days.Skip(1))
            Assert.All(pins.Where(p => p.GetProperty("day").GetInt32() == day.DayNumber),
                p => Assert.Equal(day.Color, p.GetProperty("color").GetString()));
        Assert.Equal(3, vm.Days.Skip(1).Select(d => d.Color).Distinct().Count());
        Assert.Equal("Day 1, 09:00 – 10:30", pins[0].GetProperty("detail").GetString());
        Assert.Equal(new StopCardViewModel(plan.Days[0].Stops[0]).MapUri.AbsoluteUri, pins[0].GetProperty("url").GetString());
    }

    [Fact]
    public async Task SelectingADayShowsOnlyThatDay()
    {
        var (vm, plan) = await LoadedAsync();
        vm.SelectDayCommand.Execute(vm.Days[2]);
        Assert.False(vm.Days[0].IsSelected);
        Assert.True(vm.Days[2].IsSelected);
        var pins = Pins(vm.MapUrl);
        Assert.Equal(plan.Days[1].Stops.Count, pins.Length);
        Assert.All(pins, p => Assert.Equal(2, p.GetProperty("day").GetInt32()));
        vm.SelectDayCommand.Execute(vm.Days[0]);
        Assert.Equal(plan.Days.Sum(d => d.Stops.Count), Pins(vm.MapUrl).Length);
    }

    [Fact]
    public async Task StopsWithoutUsableCoordinatesAreCountedInsteadOfDrawn()
    {
        var trip = api.Seed("Lisbon", 10, 1, 1, 3);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var trips = new EditedPlan(api, stops =>
        [
            stops[0],
            stops[1] with { DisplayLatitude = null, DisplayLongitude = null },
            stops[2] with { DisplayLatitude = 200 },
            stops[3] with { DisplayName = "Café </script> \"日本\"" }
        ]);
        var vm = Create(trip.Id, trips);
        await vm.LoadCommand.ExecuteAsync(null);
        var pins = Pins(vm.MapUrl);
        Assert.Equal(new[] { 1, 4 }, pins.Select(p => p.GetProperty("order").GetInt32()));
        Assert.Equal("Café </script> \"日本\"", pins[1].GetProperty("name").GetString());
        Assert.Equal("2 stops aren't on the map because their locations aren't known.", vm.MissingText);
    }

    [Fact]
    public async Task TripWithNoKnownLocationsExplainsWhyThereIsNoMap()
    {
        var (vm, _) = await LoadedAsync("Atlantis");
        Assert.False(vm.ShowMap);
        Assert.True(vm.ShowEmpty);
        Assert.False(vm.HasMissingText);
        Assert.Contains("aren't known", vm.EmptyText);
    }

    [Fact]
    public async Task TripWithoutAPlanSaysSo()
    {
        var vm = Create(api.Seed("Lisbon", 10).Id);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.ShowMap);
        Assert.True(vm.ShowEmpty);
        Assert.Empty(vm.Days);
        Assert.Contains("no plan yet", vm.EmptyText);
    }

    [Fact]
    public async Task LoadErrorsAreVisibleAndRetryWorks()
    {
        var trip = api.Seed("Lisbon", 10);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = Create(trip.Id);
        api.Error = new HttpRequestException();
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("Cannot reach Triply. Check your connection and try again.", vm.Error);
        Assert.False(vm.ShowMap);
        Assert.False(vm.ShowEmpty);
        api.Error = null;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasError);
        Assert.True(vm.ShowMap);
    }

    [Fact]
    public async Task MapPageThatFailsToOpenCanBeRetriedOnTheSameDay()
    {
        var (vm, _) = await LoadedAsync();
        vm.SelectDayCommand.Execute(vm.Days[1]);
        var urls = new List<string?>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.MapUrl)) urls.Add(vm.MapUrl); };
        vm.ReportMapFailed();
        Assert.True(vm.HasError);
        Assert.False(vm.ShowMap);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.ShowMap);
        Assert.Equal("Day 1", vm.Days.Single(d => d.IsSelected).Label);
        // The address is cleared first, so setting the same one again reloads the page.
        Assert.Equal(new[] { null, vm.MapUrl }, urls);
    }

    [Theory]
    [InlineData(Page, true)]
    [InlineData(Page + "#abc", true)]
    [InlineData("https://api.example.com/other", false)]
    [InlineData("https://api.example.com.evil.test/trip-map", false)]
    [InlineData("http://api.example.com/trip-map", false)]
    [InlineData("https://maps.google.com/?cid=42", false)]
    [InlineData("not a link", false)]
    public void OnlyTheMapPageStaysInTheApp(string url, bool expected) => Assert.Equal(expected, Create(1).IsMapPage(url));

    [Fact]
    public async Task MapLinksOpenOutsideTheAppAndOnlyOverHttps()
    {
        var vm = Create(1);
        await vm.OpenLinkAsync("javascript:alert(1)");
        await vm.OpenLinkAsync("http://maps.google.com/");
        Assert.Empty(launcher.Opened);
        await vm.OpenLinkAsync("https://maps.google.com/?cid=42");
        Assert.Equal("https://maps.google.com/?cid=42", Assert.Single(launcher.Opened).AbsoluteUri);
        Assert.False(vm.HasLinkError);
        launcher.Result = false;
        await vm.OpenLinkAsync("https://maps.google.com/?cid=42");
        Assert.True(vm.HasLinkError);
    }

    [Fact]
    public async Task BackReturnsToTheTrip()
    {
        await Create(1).BackCommand.ExecuteAsync(null);
        Assert.Equal(1, navigation.BackCalls);
    }

    /// <summary>The stub API with the first day's stops changed.</summary>
    private sealed class EditedPlan(ITripsApi inner, Func<IReadOnlyList<ItineraryStopDto>, ItineraryStopDto[]> edit) : ITripsApi
    {
        public async Task<TripItineraryDto?> GetItineraryAsync(int id, CancellationToken cancellationToken = default)
        {
            var plan = (await inner.GetItineraryAsync(id, cancellationToken))!;
            return plan with { Days = [plan.Days[0] with { Stops = edit(plan.Days[0].Stops.ToArray()) }] };
        }
        public Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default) => inner.GetTripAsync(id, cancellationToken);
        public Task<StaySuggestionsDto> GetStaySuggestionsAsync(int id, CancellationToken cancellationToken = default) => inner.GetStaySuggestionsAsync(id, cancellationToken);
        public Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = TripsApi.DefaultPageSize, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, bool regenerate = true, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteTripAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InterestDto>> GetInterestsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripGenerationDto> GenerateItineraryAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripItineraryDto> SaveItineraryAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ItineraryRevisionDto>> GetItineraryVersionsAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripItineraryDto> RestoreItineraryAsync(int id, int itineraryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
