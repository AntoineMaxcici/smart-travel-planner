using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public class TripTabsTests
{
    private readonly StubTripsApi api = new();
    private readonly MemoryPreferences preferences = new();

    private async Task<int> SeedAsync(string destination)
    {
        var trip = api.Seed(destination, 10, 3, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        return trip.Id;
    }

    private async Task<TripViewModel> OpenAsync(int tripId)
    {
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), preferences: preferences)
            { TripId = tripId };
        await vm.LoadCommand.ExecuteAsync(null);
        return vm;
    }

    private static void AssertOnly(TripViewModel vm, TripTab tab)
    {
        Assert.Equal(tab, vm.SelectedTab);
        Assert.Equal(tab == TripTab.Plan, vm.IsPlanTab);
        Assert.Equal(tab == TripTab.Travel, vm.IsTravelTab);
        Assert.Equal(tab == TripTab.Budget, vm.IsBudgetTab);
        Assert.Equal(tab == TripTab.Friends, vm.IsFriendsTab);
    }

    [Fact]
    public async Task ATripOpensOnThePlanTab()
    {
        var vm = await OpenAsync(await SeedAsync("Lisbon"));
        AssertOnly(vm, TripTab.Plan);
    }

    [Theory]
    [InlineData(TripTab.Travel)]
    [InlineData(TripTab.Budget)]
    [InlineData(TripTab.Friends)]
    [InlineData(TripTab.Plan)]
    public async Task TappingATabShowsThatTabOnly(TripTab tab)
    {
        var vm = await OpenAsync(await SeedAsync("Lisbon"));
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.SelectTabCommand.Execute(TripTab.Budget);
        vm.SelectTabCommand.Execute(tab);
        AssertOnly(vm, tab);
        Assert.Contains(nameof(TripViewModel.IsBudgetTab), changed);
    }

    [Fact]
    public async Task TheTabIsRememberedForEachTrip()
    {
        var lisbon = await SeedAsync("Lisbon");
        var rome = await SeedAsync("Rome");
        var vm = await OpenAsync(lisbon);
        vm.SelectTabCommand.Execute(TripTab.Friends);

        AssertOnly(await OpenAsync(lisbon), TripTab.Friends);
        // Another trip keeps its own tab.
        var other = await OpenAsync(rome);
        AssertOnly(other, TripTab.Plan);
        other.SelectTabCommand.Execute(TripTab.Budget);
        AssertOnly(await OpenAsync(lisbon), TripTab.Friends);
        AssertOnly(await OpenAsync(rome), TripTab.Budget);

        // Back on Plan: nothing is kept, so the trip opens on Plan as it does by default.
        var again = await OpenAsync(lisbon);
        again.SelectTabCommand.Execute(TripTab.Plan);
        Assert.Null(preferences.Get($"trip_{lisbon}_tab"));
        AssertOnly(await OpenAsync(lisbon), TripTab.Plan);
    }

    [Theory]
    [InlineData("Packing")]
    [InlineData("travel")]
    [InlineData("7")]
    [InlineData("")]
    public async Task AnUnknownSavedTabOpensThePlan(string saved)
    {
        var tripId = await SeedAsync("Lisbon");
        preferences.Set($"trip_{tripId}_tab", saved);
        AssertOnly(await OpenAsync(tripId), TripTab.Plan);
    }

    [Fact]
    public async Task ADayTappedInTheBudgetOpensThatDaysPlan()
    {
        var vm = await OpenAsync(await SeedAsync("Lisbon"));
        vm.SelectTabCommand.Execute(TripTab.Budget);
        var last = vm.Days[^1];

        vm.OpenDayCommand.Execute(last);

        AssertOnly(vm, TripTab.Plan);
        Assert.Same(last, vm.SelectedDay);
        Assert.True(last.IsSelected);
        Assert.All(vm.Days.Where(d => !ReferenceEquals(d, last)), d => Assert.False(d.IsSelected));
    }

    [Fact]
    public async Task NoDayLeavesTheTabAsItIs()
    {
        var vm = await OpenAsync(await SeedAsync("Lisbon"));
        vm.SelectTabCommand.Execute(TripTab.Budget);
        var selected = vm.SelectedDay;
        vm.OpenDayCommand.Execute(null);
        AssertOnly(vm, TripTab.Budget);
        Assert.Same(selected, vm.SelectedDay);
    }
}
