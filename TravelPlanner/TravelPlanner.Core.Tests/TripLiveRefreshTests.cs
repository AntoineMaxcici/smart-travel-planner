using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

// The open trip page checks the people and the flights again (TripViewModel.LiveRefresh.cs), so a friend who joins or
// adds a flight shows without opening the trip again.
public class TripLiveRefreshTests
{
    private readonly StubTripsApi api = new();

    private async Task<(TripViewModel Vm, int TripId)> OpenAsync()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.FriendsLoad;
        return (vm, trip.Id);
    }

    [Fact]
    public async Task AFriendWhoJoinedAndTheirFlightShowAfterARefresh()
    {
        var (vm, id) = await OpenAsync();
        Assert.Single(vm.Friends.Members);
        Assert.Empty(vm.GroupFlights);

        api.Inner.AddMember(id, new TripMemberDto("ana", "Ana", TripRole.Editor, false));
        var trip = await api.Inner.GetTripAsync(id);
        api.Inner.AddFriendFlight(id, "Ana", FlightDirection.Outbound, new TripFlightDto("FR8350", trip.StartDate, new TimeOnly(15, 45)));
        await vm.RefreshPeopleCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Friends.Members.Count);
        Assert.Contains(vm.Friends.Members, m => m.Name == "Ana");
        Assert.Equal("FR8350", Assert.Single(vm.GroupFlights).Flight.FlightNumber);
    }

    [Fact]
    public async Task OfflineKeepsWhatIsShownAndSaysNothing()
    {
        var (vm, id) = await OpenAsync();
        api.Inner.AddMember(id, new TripMemberDto("ana", "Ana", TripRole.Viewer, false));
        await vm.RefreshPeopleCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Friends.Members.Count);

        api.MembersError = new HttpRequestException("offline");
        api.FlightsError = new HttpRequestException("offline");
        await vm.RefreshPeopleCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Friends.Members.Count);
        Assert.Null(vm.Friends.Error);
        Assert.Null(vm.LoadError);
    }

    [Fact]
    public async Task NothingIsAskedBeforeTheTripHasLoaded()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1);
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = trip.Id };
        api.MembersError = new InvalidOperationException("must not be asked");
        await vm.RefreshPeopleCommand.ExecuteAsync(null);
        Assert.Empty(vm.Friends.Members);
    }

    [Fact]
    public void ThePageChecksEveryTwentySeconds() => Assert.Equal(TimeSpan.FromSeconds(20), TripViewModel.PeopleRefreshInterval);
}
