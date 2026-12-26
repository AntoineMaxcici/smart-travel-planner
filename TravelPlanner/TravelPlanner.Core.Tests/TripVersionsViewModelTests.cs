using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public sealed class TripVersionsViewModelTests
{
    private readonly StubTripsApi api = new();
    private readonly StubNavigation navigation = new();

    private TripVersionsViewModel Create(int id) => new(api, navigation, TripTestData.Clock()) { TripId = id };

    [Fact]
    public async Task ListsVersionsNewestFirstAndRestoresAnOlderOne()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1, 3);
        var first = await api.Inner.GenerateItineraryAsync(trip.Id);
        await api.Inner.SaveItineraryAsync(trip.Id);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal("Lisbon", vm.Title);
        Assert.False(vm.ShowEmpty);
        Assert.Equal(["Version 2", "Version 1"], vm.Versions.Select(v => v.Title));
        Assert.Equal("Current plan · Draft", vm.Versions[0].StateText);
        Assert.False(vm.Versions[0].CanRestore);
        Assert.False(vm.RestoreCommand.CanExecute(vm.Versions[0]));
        var older = vm.Versions[1];
        Assert.Equal("Saved", older.StateText);
        Assert.True(older.CanRestore);
        Assert.False(older.HasRestoreNote);
        Assert.StartsWith("3 days · 11 stops · ", older.SummaryText);
        Assert.StartsWith("Made ", older.MadeText);

        await vm.RestoreCommand.ExecuteAsync(older);
        Assert.Equal(1, api.RestoreCalls);
        Assert.Equal(1, navigation.BackCalls);
        Assert.Equal(first.ItineraryId, (await api.Inner.GetItineraryAsync(trip.Id))!.ItineraryId);
        Assert.True((await api.Inner.GetItineraryAsync(trip.Id))!.IsSaved);
    }

    [Fact]
    public async Task AVersionForOtherDatesExplainsWhyItCannotBeRestored()
    {
        var trip = api.Seed("Kyoto", 10, 2, 4);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var moved = new TripRequest
        {
            DestinationName = "Kyoto", StartDate = trip.StartDate.AddDays(7), EndDate = trip.EndDate.AddDays(7),
            BudgetLevel = trip.BudgetLevel, InterestIds = [4]
        };
        await api.Inner.SaveTripAsync(trip.Id, moved);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);

        var older = vm.Versions.Single(v => v.Version.RevisionNumber == 1);
        Assert.False(older.CanRestore);
        Assert.True(older.HasRestoreNote);
        Assert.False(vm.RestoreCommand.CanExecute(older));
        await vm.RestoreCommand.ExecuteAsync(older);
        Assert.Equal(0, api.RestoreCalls);
    }

    [Fact]
    public async Task ARefusedRestoreShowsTheServersMessageAndStaysOnThePage()
    {
        var trip = api.Seed("Porto", 10, 2, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);
        api.Error = new TripsApiException("Wait for generation to finish before restoring a version.");

        await vm.RestoreCommand.ExecuteAsync(vm.Versions[1]);
        Assert.Equal("Wait for generation to finish before restoring a version.", vm.RestoreError);
        Assert.Equal(0, navigation.BackCalls);
        Assert.False(vm.IsRestoring);
    }

    [Fact]
    public async Task ATripNeverPlannedShowsTheEmptyMessageAndLoadErrorsCanBeRetried()
    {
        var trip = api.Seed("Oslo", 10, 2, 4);
        var vm = Create(trip.Id);
        api.Error = new HttpRequestException("offline");
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.HasLoadError);
        Assert.False(vm.ShowEmpty);

        api.Error = null;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasLoadError);
        Assert.True(vm.ShowEmpty);
        Assert.Empty(vm.Versions);
    }

    [Fact]
    public async Task TheTripPageOpensPlanHistoryOnlyWhenThereIsAPlan()
    {
        var trip = api.Seed("Lisbon", 10, 2, 1);
        var page = new TripViewModel(api, navigation, new StubLauncher(), TripTestData.Clock()) { TripId = trip.Id };
        await page.LoadCommand.ExecuteAsync(null);
        await page.OpenVersionsCommand.ExecuteAsync(null);
        Assert.Empty(navigation.VersionsOpened);

        await api.Inner.GenerateItineraryAsync(trip.Id);
        await page.LoadCommand.ExecuteAsync(null);
        await page.OpenVersionsCommand.ExecuteAsync(null);
        Assert.Equal([trip.Id], navigation.VersionsOpened);
    }
}
