using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public sealed class TripViewModelTests
{
    private readonly StubTripsApi api = new();
    private readonly StubNavigation navigation = new();
    private readonly StubLauncher launcher = new();

    private TripViewModel Create(int id) => new(api, navigation, launcher, TripTestData.Clock()) { TripId = id };

    private async Task<(TripViewModel Vm, int Id)> PlannedTripAsync(int days = 3)
    {
        var trip = api.Seed("Lisbon", 10, days, 1, 3);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);
        return (vm, trip.Id);
    }

    [Fact]
    public async Task StopsMoveUpAndDownAndUndoPutsThemBack()
    {
        var (vm, _) = await PlannedTripAsync();
        var names = vm.Stops.Select(s => s.Name).ToArray();
        Assert.False(vm.Stops[0].CanMoveUp);
        Assert.True(vm.Stops[0].CanMoveDown);
        Assert.False(vm.Stops[^1].CanMoveDown);

        await vm.MoveStopDownCommand.ExecuteAsync(vm.Stops[0]);
        Assert.Equal([names[1], names[0], .. names[2..]], vm.Stops.Select(s => s.Name));
        Assert.Equal($"Moved {names[0]} later.", vm.PlanChangeMessage);
        await vm.MoveStopUpCommand.ExecuteAsync(vm.Stops[^1]);
        Assert.Equal(names[^1], vm.Stops[^2].Name);

        // Undo brings back the order from before the last move.
        await vm.UndoPlanChangeCommand.ExecuteAsync(null);
        Assert.Equal([names[1], names[0], .. names[2..]], vm.Stops.Select(s => s.Name));
    }

    [Fact]
    public async Task AddingAPlaceYouWantToGoPutsItInTheSelectedDay()
    {
        var (vm, _) = await PlannedTripAsync();
        var count = vm.Stops.Count;
        vm.StartAddStopCommand.Execute(null);
        Assert.True(vm.IsAddingStop);
        await vm.AddStopCommand.ExecuteAsync(null);
        Assert.Equal("Type the name of the place.", vm.AddStopError);

        vm.NewStopName = "  Time Out   Market ";
        vm.NewStopTimeChoice = "13:00";
        vm.NewStopNote = "Lunch";
        await vm.AddStopCommand.ExecuteAsync(null);
        var (day, request) = Assert.Single(api.AddedStops);
        Assert.Equal(1, day);
        Assert.Equal("Time Out Market", request.Name);
        Assert.Equal(new TimeOnly(13, 0), request.StartTimeLocal);
        Assert.Equal("Lunch", request.Note);
        Assert.False(vm.IsAddingStop);
        Assert.Equal(count + 1, vm.Stops.Count);
        Assert.Contains(vm.Stops, s => s.Name == "Time Out Market" && s.UserNote == "Lunch");
        Assert.Equal("Added Time Out Market to Day 1.", vm.PlanChangeMessage);

        // Without a time it goes at the end of the day.
        vm.StartAddStopCommand.Execute(null);
        vm.NewStopName = "LX Factory";
        await vm.AddStopCommand.ExecuteAsync(null);
        Assert.Equal("LX Factory", vm.Stops[^1].Name);
        Assert.Null(api.AddedStops[^1].Request.StartTimeLocal);
    }

    [Fact]
    public async Task RemovingAStopKeepsTheDayAndUndoBringsItBack()
    {
        var (vm, _) = await PlannedTripAsync(days: 3);
        vm.SelectDayCommand.Execute(vm.Days[1]);
        var names = vm.Stops.Select(s => s.Name).ToArray();
        var removed = vm.Stops[0];

        await vm.RemoveStopCommand.ExecuteAsync(removed);
        Assert.Equal(2, vm.SelectedDay!.DayNumber);
        Assert.Equal(names.Skip(1), vm.Stops.Select(s => s.Name));
        Assert.Equal($"Removed {removed.Name} from Day 2.", vm.PlanChangeMessage);
        Assert.True(vm.CanUndoPlanChange);

        await vm.UndoPlanChangeCommand.ExecuteAsync(null);
        Assert.Equal(names, vm.Stops.Select(s => s.Name));
        Assert.False(vm.CanUndoPlanChange);
    }

    [Fact]
    public async Task EditingAStopSavesItsTimesCostAndNoteWithUndo()
    {
        var (vm, _) = await PlannedTripAsync(days: 2);
        var stop = vm.Stops[0];
        vm.StartEditStopCommand.Execute(stop);
        Assert.True(stop.IsEditing);
        vm.EditStartChoice = "10:15";
        vm.EditEndChoice = "11:45";
        vm.EditCostText = "12,50";
        vm.EditNote = " Book a table ";
        await vm.SaveStopEditCommand.ExecuteAsync(null);

        Assert.False(vm.HasStopEditError);
        var edited = vm.Stops.Single(s => s.Name == stop.Name);
        Assert.False(edited.IsEditing);
        Assert.Equal(new TimeOnly(10, 15), edited.Stop.StartTimeLocal);
        Assert.Equal(new TimeOnly(11, 45), edited.Stop.EndTimeLocal);
        Assert.Equal(12.5m, edited.Stop.EstimatedCost);
        Assert.Equal("Book a table", edited.UserNote);
        Assert.Equal($"Updated {stop.Name}.", vm.PlanChangeMessage);
        Assert.Contains("Note: Book a table", vm.ShareText);

        await vm.UndoPlanChangeCommand.ExecuteAsync(null);
        Assert.Null(vm.Stops.Single(s => s.Name == stop.Name).UserNote);
    }

    [Theory]
    [InlineData(10, 9, "", "after the start")]
    [InlineData(10, 11, "free", "cost")]
    public async Task BadStopEditsAreExplainedAndNothingIsSaved(int start, int end, string cost, string expected)
    {
        var (vm, _) = await PlannedTripAsync(days: 1);
        var revision = vm.Itinerary!.RevisionNumber;
        vm.StartEditStopCommand.Execute(vm.Stops[0]);
        vm.EditStartChoice = $"{start:00}:00";
        vm.EditEndChoice = $"{end:00}:00";
        vm.EditCostText = cost;
        await vm.SaveStopEditCommand.ExecuteAsync(null);
        Assert.Contains(expected, vm.StopEditError);
        Assert.True(vm.Stops[0].IsEditing);
        Assert.Equal(revision, vm.Itinerary!.RevisionNumber);
    }

    [Fact]
    public void OnlyWikimediaPhotosWithACreditAreShown()
    {
        StopCardViewModel Card(string? url, string? credit = "Photo: Jane, CC BY-SA 4.0") =>
            new(new ItineraryStopDto
            {
                SortOrder = 1, TimeSlot = ItineraryTimeSlot.Morning, StartTimeLocal = null, EndTimeLocal = null,
                DisplayName = "Louvre", Category = null, ShortDescription = null, DisplayAddress = null,
                DisplayLatitude = null, DisplayLongitude = null, EstimatedCost = null, CurrencyCode = null,
                EstimatedVisitMinutes = null, TravelMinutesFromPrevious = null,
                PhotoUrl = url, PhotoCredit = credit, PhotoSourceUrl = "https://en.wikipedia.org/wiki/File:Louvre.jpg"
            });

        Assert.True(Card("https://upload.wikimedia.org/louvre.jpg").HasPhoto);
        // Wikipedia's API has given thumbnails on thumb.wikimedia.org since 2026.
        Assert.True(Card("https://thumb.wikimedia.org/wikipedia/commons/thumb/6/66/Louvre.jpg/960px-Louvre.jpg?utm_source=en.wikipedia.org").HasPhoto);
        Assert.False(Card("https://thumb.wikimedia.org.example.com/louvre.jpg").HasPhoto);
        Assert.False(Card("https://example.com/louvre.jpg").HasPhoto);
        Assert.False(Card("http://upload.wikimedia.org/louvre.jpg").HasPhoto);
        Assert.False(Card("https://upload.wikimedia.org/louvre.jpg", credit: null).HasPhoto);
        Assert.False(Card(null).HasPhoto);
        Assert.NotNull(Card(null).PhotoSourceUri);
    }

    [Fact]
    public async Task TheLastStopOfADayIsNotRemoved()
    {
        var (vm, _) = await PlannedTripAsync(days: 1);
        while (vm.SelectedDay!.CanRemoveStops) await vm.RemoveStopCommand.ExecuteAsync(vm.Stops[0]);
        await vm.RemoveStopCommand.ExecuteAsync(vm.Stops[0]);
        Assert.Single(vm.Stops);
        Assert.True(vm.HasPlanChangeError);
    }

    [Fact]
    public async Task ReplanningTheSelectedDayChangesOnlyThatDay()
    {
        var (vm, _) = await PlannedTripAsync(days: 3);
        var others = vm.Days.Where(d => d.DayNumber != 2).Select(d => d.Stops.Select(s => s.Name).ToArray()).ToArray();
        vm.SelectDayCommand.Execute(vm.Days[1]);
        var before = vm.Stops.Select(s => s.Name).ToArray();
        Assert.True(vm.ShowReplanButton);

        vm.OpenReplanCommand.Execute(null);
        Assert.True(vm.IsReplanOpen);
        Assert.False(vm.ShowReplanButton);
        vm.ReplanNote = "more relaxed";
        await vm.ReplanDayCommand.ExecuteAsync(null);

        Assert.False(vm.IsReplanOpen);
        Assert.Equal(2, vm.SelectedDay!.DayNumber);
        Assert.NotEqual(before, vm.Stops.Select(s => s.Name));
        Assert.Equal(others, vm.Days.Where(d => d.DayNumber != 2).Select(d => d.Stops.Select(s => s.Name).ToArray()));
        Assert.Equal("Day 2 was planned again.", vm.PlanChangeMessage);
    }

    [Fact]
    public async Task AFailedReplanKeepsTheBoxOpenAndThePlan()
    {
        var (vm, _) = await PlannedTripAsync(days: 2);
        var before = vm.Stops.Select(s => s.Name).ToArray();
        vm.OpenReplanCommand.Execute(null);
        // The buttons are enabled once the plan is loaded (they start disabled, before it is).
        Assert.True(vm.ReplanDayCommand.CanExecute(null));
        Assert.True(vm.RemoveStopCommand.CanExecute(vm.Stops[0]));
        Assert.True(vm.SaveStopEditCommand.CanExecute(null));
        api.Inner.FailNextGenerations = 1;
        await vm.ReplanDayCommand.ExecuteAsync(null);
        Assert.True(vm.HasReplanError);
        Assert.False(vm.HasPlanChangeError);
        Assert.True(vm.IsReplanOpen);
        vm.CloseReplanCommand.Execute(null);
        Assert.False(vm.HasReplanError);
        Assert.Equal(before, vm.Stops.Select(s => s.Name));
    }

    [Fact]
    public async Task LoadShowsOneButtonPerDayAndSelectsTheFirstDay()
    {
        var (vm, _) = await PlannedTripAsync(days: 3);
        Assert.True(vm.ShowContent);
        Assert.False(vm.ShowLoading);
        Assert.False(vm.ShowNoItinerary);
        Assert.Equal("Lisbon", vm.Title);
        Assert.Equal(new[] { "Day 1", "Day 2", "Day 3" }, vm.Days.Select(d => d.Label));
        Assert.Same(vm.Days[0], vm.SelectedDay);
        Assert.True(vm.Days[0].IsSelected);
        Assert.False(vm.Days[1].IsSelected);
        Assert.Same(vm.Days[0].Stops, vm.Stops);
        Assert.NotEmpty(vm.Stops);
    }

    [Fact]
    public async Task SelectingADayShowsItsStopsInOrder()
    {
        var (vm, _) = await PlannedTripAsync();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.SelectDayCommand.Execute(vm.Days[1]);
        Assert.Same(vm.Days[1], vm.SelectedDay);
        Assert.False(vm.Days[0].IsSelected);
        Assert.True(vm.Days[1].IsSelected);
        Assert.Contains(nameof(TripViewModel.Stops), changed);
        Assert.Equal(vm.Stops.Select(s => s.Order).Order(), vm.Stops.Select(s => s.Order));
        Assert.Equal(vm.Days[1].Day.Stops.Count, vm.Stops.Count);
    }

    [Fact]
    public async Task StopCardsShowTimeSlotNameCategoryAddressDescriptionAndCost()
    {
        var (vm, _) = await PlannedTripAsync();
        var card = vm.Stops[0];
        Assert.Equal("Morning", card.TimeSlotText);
        Assert.Equal("09:00 – 10:30", card.TimeRangeText);
        Assert.False(string.IsNullOrWhiteSpace(card.Name));
        Assert.False(string.IsNullOrWhiteSpace(card.Category));
        Assert.Equal("Lisbon city centre", card.Address);
        Assert.True(card.HasDescription);
        Assert.Matches(@"^(Free|\$[\d,.]+)$", card.CostText);
    }

    [Fact]
    public async Task NewItineraryIsADraftAndSaveKeepsIt()
    {
        var (vm, id) = await PlannedTripAsync();
        vm.SelectDayCommand.Execute(vm.Days[2]);
        Assert.False(vm.IsSaved);
        Assert.Equal("Save trip", vm.SaveButtonText);
        Assert.True(vm.SaveCommand.CanExecute(null));

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsSaved);
        Assert.Equal("Saved", vm.SaveButtonText);
        Assert.Equal("Saved to your trips", vm.SavedStateText);
        Assert.True(vm.HasSaveMessage);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Same(vm.Days[2], vm.SelectedDay);
        Assert.True((await api.Inner.GetItineraryAsync(id))!.IsSaved);
        Assert.Equal(1, api.SaveItineraryCalls);
    }

    [Fact]
    public async Task SavedItineraryOpensAsSaved()
    {
        var (first, id) = await PlannedTripAsync();
        await first.SaveCommand.ExecuteAsync(null);
        var vm = Create(id);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.IsSaved);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("api")]
    [InlineData("network")]
    [InlineData("timeout")]
    public async Task SaveErrorsAreVisibleAndSaveCanBeTriedAgain(string failure)
    {
        var (vm, _) = await PlannedTripAsync();
        api.Error = failure switch
        {
            "api" => new TripsApiException("Wait for generation to finish before saving this trip."),
            "network" => new HttpRequestException(),
            _ => new TaskCanceledException()
        };
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.HasSaveError);
        Assert.False(vm.IsSaved);
        Assert.False(vm.IsSaving);
        Assert.True(vm.SaveCommand.CanExecute(null));
        api.Error = null;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasSaveError);
        Assert.True(vm.IsSaved);
    }

    [Fact]
    public async Task SavingStateBlocksDuplicateSaves()
    {
        var (vm, _) = await PlannedTripAsync();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.OnCall = () => pending.Task;
        var save = vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsSaving);
        Assert.Equal("Saving…", vm.SaveButtonText);
        Assert.False(vm.SaveCommand.CanExecute(null));
        pending.SetResult();
        await save;
        Assert.Equal(1, api.SaveItineraryCalls);
    }

    [Fact]
    public async Task TripWithoutItineraryOffersToPlanItAndShowsTheResult()
    {
        var trip = api.Seed("Kyoto", 20, 2, 4);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.ShowNoItinerary);
        Assert.False(vm.ShowContent);
        Assert.True(vm.ShowGenerateButton);
        Assert.False(vm.SaveCommand.CanExecute(null));

        await vm.GenerateCommand.ExecuteAsync(null);
        Assert.True(vm.ShowContent);
        Assert.Equal(2, vm.Days.Count);
        Assert.False(vm.IsSaved);
        Assert.Equal("Itinerary ready", vm.Header!.StatusText);
    }

    [Fact]
    public async Task FailedPlanningShowsTheErrorAndRetryWorks()
    {
        var trip = api.Seed("Kyoto", 20, 2, 4);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);
        api.Inner.FailNextGenerations = 1;
        await vm.GenerateCommand.ExecuteAsync(null);
        Assert.True(vm.HasGenerationError);
        Assert.False(vm.ShowGenerateButton);
        Assert.True(vm.ShowNoItinerary);
        Assert.True(vm.GenerateCommand.CanExecute(null));

        await vm.GenerateCommand.ExecuteAsync(null);
        Assert.False(vm.HasGenerationError);
        Assert.True(vm.ShowContent);
        Assert.Equal(2, api.GenerateCalls);
    }

    [Fact]
    public async Task GeneratingShowsProgressAndBlocksSaveAndDuplicates()
    {
        var trip = api.Seed("Kyoto", 20, 2, 4);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.OnGenerate = () => pending.Task;
        var generate = vm.GenerateCommand.ExecuteAsync(null);
        Assert.True(vm.IsGenerating);
        Assert.False(vm.ShowGenerateButton);
        Assert.False(vm.GenerateCommand.CanExecute(null));
        pending.SetResult();
        await generate;
        Assert.False(vm.IsGenerating);
        Assert.Equal(1, api.GenerateCalls);
    }

    [Theory]
    [InlineData("api", "Trip not found.")]
    [InlineData("network", "Cannot reach Triply. Check your connection and try again.")]
    [InlineData("timeout", "Loading this trip took too long. Please try again.")]
    public async Task LoadErrorsAreVisibleAndRetryWorks(string failure, string message)
    {
        var trip = api.Seed("Lisbon", 10);
        var vm = Create(trip.Id);
        api.Error = failure switch
        {
            "api" => new TripsApiException("Trip not found."),
            "network" => new HttpRequestException(),
            _ => new TaskCanceledException()
        };
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(message, vm.LoadError);
        Assert.False(vm.ShowContent);
        Assert.False(vm.ShowNoItinerary);
        api.Error = null;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasLoadError);
        Assert.True(vm.ShowNoItinerary);
    }

    [Fact]
    public async Task ExpiredSessionShowsNoError()
    {
        var trip = api.Seed("Lisbon", 10);
        var vm = Create(trip.Id);
        api.Error = new UnauthorizedSessionException();
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasLoadError);
    }

    [Fact]
    public async Task LoadingShowsTheSpinnerUntilTheTripArrives()
    {
        var trip = api.Seed("Lisbon", 10);
        var vm = Create(trip.Id);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.OnCall = () => pending.Task;
        var load = vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.ShowLoading);
        pending.SetResult();
        await load;
        Assert.False(vm.ShowLoading);
    }

    [Fact]
    public async Task EditOpensEditTripForThisTrip()
    {
        var (vm, id) = await PlannedTripAsync();
        Assert.True(vm.EditCommand.CanExecute(null));
        await vm.EditCommand.ExecuteAsync(null);
        Assert.Equal(id, Assert.Single(navigation.EditsOpened));
    }

    [Fact]
    public async Task EditWaitsForTheTripToLoadAndForPlanningToFinish()
    {
        var trip = api.Seed("Kyoto", 20, 2, 4);
        var vm = Create(trip.Id);
        Assert.False(vm.EditCommand.CanExecute(null));
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.EditCommand.CanExecute(null));
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.OnGenerate = () => pending.Task;
        var generate = vm.GenerateCommand.ExecuteAsync(null);
        Assert.False(vm.EditCommand.CanExecute(null));
        pending.SetResult();
        await generate;
        Assert.True(vm.EditCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChoosingASuggestedHotelSavesItAndPlansAroundIt()
    {
        var (vm, _) = await PlannedTripAsync();
        await vm.StayLoad;
        Assert.True(vm.HasStayChoices);
        Assert.Equal(3, vm.StayChoices.Count);
        var hotel = vm.StayChoices[0];
        Assert.Equal("★ 4.6 (1,840)", hotel.RatingText);
        Assert.StartsWith("Walking distance to all", hotel.NearbyText);

        await vm.OpenHotelMapCommand.ExecuteAsync(hotel);
        Assert.Contains("google.com/maps/search", Assert.Single(launcher.Opened).AbsoluteUri);

        await vm.ChooseStayCommand.ExecuteAsync(hotel);
        var (request, regenerate) = Assert.Single(api.SavedTrips);
        Assert.True(regenerate);
        Assert.Equal(hotel.StayText, request.StayAddress);
        Assert.StartsWith(hotel.Name, request.StayAddress);
        Assert.True(vm.HasStay);
        Assert.False(vm.HasStayChoices);
        Assert.Equal($"Planned around {hotel.Name}.", vm.PlanChangeMessage);
        Assert.False(vm.IsGenerating);
        // Each day's directions now start at the hotel.
        Assert.StartsWith("Directions from where you stay", vm.SelectedDay!.FirstDirections!.Label);
    }

    [Fact]
    public async Task OpenMapOpensTheStopsGoogleMapsLink()
    {
        var (vm, _) = await PlannedTripAsync();
        var stop = vm.Stops[1];
        await vm.OpenMapCommand.ExecuteAsync(stop);
        Assert.Equal(stop.MapUri, Assert.Single(launcher.Opened));
        Assert.False(vm.HasMapError);
    }

    [Fact]
    public async Task TripMapOpensOnceThereIsAPlan()
    {
        var trip = api.Seed("Kyoto", 20, 2, 4);
        var vm = Create(trip.Id);
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.OpenTripMapCommand.ExecuteAsync(null);
        Assert.Empty(navigation.MapsOpened);
        await vm.GenerateCommand.ExecuteAsync(null);
        await vm.OpenTripMapCommand.ExecuteAsync(null);
        Assert.Equal(trip.Id, Assert.Single(navigation.MapsOpened));
    }

    [Fact]
    public async Task MapThatCannotOpenShowsAMessage()
    {
        var (vm, _) = await PlannedTripAsync();
        launcher.Result = false;
        await vm.OpenMapCommand.ExecuteAsync(vm.Stops[0]);
        Assert.True(vm.HasMapError);
        Assert.Contains(vm.Stops[0].Name, vm.MapError);
        launcher.Result = true;
        await vm.OpenMapCommand.ExecuteAsync(vm.Stops[0]);
        Assert.False(vm.HasMapError);
    }

    [Fact]
    public async Task ReloadingKeepsTheSelectedDayAndShowsEditedDetails()
    {
        var (vm, id) = await PlannedTripAsync(days: 3);
        vm.SelectDayCommand.Execute(vm.Days[2]);
        var trip = await api.Inner.GetTripAsync(id);
        await api.Inner.SaveTripAsync(id, new TripRequest
        {
            DestinationName = "Porto", StartDate = trip.StartDate, EndDate = trip.EndDate,
            BudgetLevel = trip.BudgetLevel, InterestIds = [1]
        }, regenerate: false);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("Porto", vm.Title);
        Assert.Equal(3, vm.SelectedDay!.DayNumber);
        Assert.False(vm.ShowLoading);
    }

    [Fact]
    public async Task BackGoesBack()
    {
        var vm = Create(1);
        await vm.BackCommand.ExecuteAsync(null);
        Assert.Equal(1, navigation.BackCalls);
    }

    [Fact]
    public void OpenTripFromMyTripsNavigatesToTheTripPage()
    {
        var trips = new MyTripsViewModel(api, new StubSession(), navigation, new StubDialogs(), TripTestData.Clock());
        trips.OpenTripCommand.Execute(new TripCardViewModel(TripTestData.Summary(7, "Rome", 5), TripTestData.Today));
        Assert.Equal((7, false), Assert.Single(navigation.TripsOpened));
    }
}

public sealed class StopCardViewModelTests
{
    private static ItineraryStopDto Stop(decimal? cost = 12m, string? currency = "EUR", TimeOnly? start = null, TimeOnly? end = null,
        string? category = "Museum", string? address = "Rua Augusta 1", string? description = "Tiles and history.") => new()
    {
        SortOrder = 1, TimeSlot = ItineraryTimeSlot.Afternoon, StartTimeLocal = start, EndTimeLocal = end,
        DisplayName = "Tile Museum", Category = category, ShortDescription = description, DisplayAddress = address,
        DisplayLatitude = null, DisplayLongitude = null, EstimatedCost = cost, CurrencyCode = currency,
        EstimatedVisitMinutes = 60, TravelMinutesFromPrevious = 0
    };

    [Theory]
    [InlineData(null, "EUR", "Cost not available")]
    [InlineData("0", "EUR", "Free")]
    [InlineData("12", "EUR", "€12")]
    [InlineData("12.5", "USD", "$12.50")]
    [InlineData("1500", "JPY", "¥1,500")]
    [InlineData("250000", "LBP", "250,000 LBP")]
    [InlineData("8", null, "8")]
    public void CostIsFormattedWithTheCurrency(string? amount, string? currency, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var cost = amount is null ? (decimal?)null : decimal.Parse(amount, CultureInfo.InvariantCulture);
            Assert.Equal(expected, new StopCardViewModel(Stop(cost, currency)).CostText);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void MapUsesThePlacesOwnGoogleMapsLink()
    {
        var card = new StopCardViewModel(Stop() with { GoogleMapsUri = "https://maps.google.com/?cid=42" });
        Assert.Equal("https://maps.google.com/?cid=42", card.MapUri.AbsoluteUri);
    }

    [Fact]
    public void MapFallsBackToCoordinatesThenToNameAndAddress()
    {
        var withCoordinates = new StopCardViewModel(Stop() with { DisplayLatitude = 38.7223, DisplayLongitude = -9.139337 });
        Assert.Equal("https://www.google.com/maps/search/?api=1&query=38.7223%2C-9.139337", withCoordinates.MapUri.AbsoluteUri);
        var byName = new StopCardViewModel(Stop());
        Assert.Equal("https://www.google.com/maps/search/?api=1&query=Tile%20Museum%2C%20Rua%20Augusta%201", byName.MapUri.AbsoluteUri);
        var nameOnly = new StopCardViewModel(Stop(address: null));
        Assert.Equal("https://www.google.com/maps/search/?api=1&query=Tile%20Museum", nameOnly.MapUri.AbsoluteUri);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://maps.google.com/?cid=1")]
    [InlineData("not a link")]
    public void UnsafeOrInvalidLinksAreReplacedByASearch(string link)
    {
        var card = new StopCardViewModel(Stop() with { GoogleMapsUri = link });
        Assert.StartsWith("https://www.google.com/maps/search/?api=1&query=", card.MapUri.AbsoluteUri);
    }

    [Fact]
    public void MissingDetailsHaveFriendlyText()
    {
        var card = new StopCardViewModel(Stop(category: " ", address: null, description: null));
        Assert.Equal("Place to visit", card.Category);
        Assert.Equal("Address not available", card.Address);
        Assert.False(card.HasAddress);
        Assert.False(card.HasDescription);
        Assert.False(card.HasTimeRange);
        Assert.Equal("Afternoon", card.TimeSlotText);
    }

    [Fact]
    public void TheBudgetBreakdownShowsTheBiggestKindsOfStop()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            ItineraryStopDto[] stops =
            [
                Stop(20m, "USD", category: "Museum"), Stop(35m, "USD", category: "Restaurant"), Stop(0m, "USD", category: "Park"),
                Stop(15m, "USD", category: "museum"), Stop(10m, "USD", category: "Bar"), Stop(5m, "USD", category: "Gallery"),
                Stop(5m, "USD", category: "Tour"), Stop(null, "USD", category: "Viewpoint")
            ];
            var lines = BudgetLineViewModel.ByCategory(stops, new CurrencyTotal("USD", 90m));
            // Categories are grouped regardless of case; past three, the rest is one line. Free and unpriced stops add nothing.
            Assert.Equal(["Museum", "Restaurant", "Bar", "Everything else"], lines.Select(l => l.Label));
            Assert.Equal(["$35", "$35", "$10", "$10"], lines.Select(l => l.AmountText));
            Assert.Equal(35d / 90, lines[0].Share, 6);
            Assert.Empty(BudgetLineViewModel.ByCategory([Stop(0m, "USD")], new CurrencyTotal("USD", 0m)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("Rome", 0)]
    [InlineData("Lisbon", 1)]
    public async Task SharingRefusesStalePlan(string destination, int offset)
    {
        var api = new StubTripsApi();
        var trip = api.Seed("Lisbon", 10, 2, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        await api.Inner.SaveTripAsync(trip.Id, new TripRequest
        {
            DestinationName = destination, StartDate = trip.StartDate.AddDays(offset),
            EndDate = trip.EndDate.AddDays(offset), BudgetLevel = trip.BudgetLevel, InterestIds = [1]
        }, regenerate: false);
        var share = new StubShare();
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), share: share) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.ShareCommand.ExecuteAsync(null);
        Assert.Empty(share.Shared);
        Assert.Empty(vm.ShareText);
        Assert.Contains("Regenerate", vm.MapError);
    }

    [Fact]
    public async Task AddToCalendarOpensTheTripAsAnIcsFile()
    {
        var api = new StubTripsApi();
        var trip = api.Seed("Lisbon", 10, 2, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var share = new StubShare();
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), share: share) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.AddToCalendarCommand.ExecuteAsync(null);
        var (title, fileName, type, content) = Assert.Single(share.Files);
        Assert.Equal("Lisbon trip", title);
        Assert.Equal("Lisbon trip.ics", fileName);
        Assert.Equal("text/calendar", type);
        var stops = vm.Days.Sum(d => d.Stops.Count);
        Assert.Equal(stops, content.Split("\r\n").Count(l => l == "BEGIN:VEVENT"));
        Assert.Null(vm.MapError);

        share.Result = false;
        await vm.AddToCalendarCommand.ExecuteAsync(null);
        Assert.Equal("Adding to a calendar isn't available on this device.", vm.MapError);
    }

    [Fact]
    public async Task FailedRegenerationBlocksSharingEvenIfDatesAreUnchanged()
    {
        var api = new StubTripsApi();
        var trip = api.Seed("Lisbon", 10, 2, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        api.Inner.FailNextGenerations = 1;
        await Assert.ThrowsAsync<TripsApiException>(() => api.Inner.GenerateItineraryAsync(trip.Id));
        var share = new StubShare();
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), share: share) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.ShareCommand.ExecuteAsync(null);
        Assert.Empty(share.Shared);
        Assert.Contains("Regenerate", vm.MapError);
    }

    [Fact]
    public async Task SharingSendsTheWholePlanAsText()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var api = new StubTripsApi();
            var trip = api.Seed("Lisbon", 10, 2, 1, 3);
            var share = new StubShare();
            var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), share: share) { TripId = trip.Id };
            await vm.LoadCommand.ExecuteAsync(null);
            Assert.Equal("", vm.ShareText);
            await vm.ShareCommand.ExecuteAsync(null);
            Assert.Empty(share.Shared);

            await vm.GenerateCommand.ExecuteAsync(null);
            await vm.ShareCommand.ExecuteAsync(null);
            var (title, text) = Assert.Single(share.Shared);
            Assert.Equal("Lisbon trip plan", title);
            var lines = text.Split(Environment.NewLine);
            Assert.StartsWith("Lisbon · ", lines[0]);
            Assert.EndsWith("(2 days · 1 night)", lines[0]);
            Assert.StartsWith("Day 1, ", lines[2]);
            Assert.Contains(": First look at Lisbon", lines[2]);
            var firstStop = vm.Days[0].Stops[0];
            Assert.Equal($"  {firstStop.TimeRangeText}  {firstStop.Name} ({firstStop.Category}), {firstStop.Address}. {firstStop.CostText}", lines[3]);
            Assert.Contains(lines, line => line.StartsWith("Day 2, "));
            Assert.Contains($"Budget: {vm.TripBudgetText}", lines);
            Assert.StartsWith("Planned with Triply.", lines[^1]);

            vm.Days[0].Weather = new DayWeather(trip.StartDate, 0, 18, 12, 10);
            Assert.Contains("https://open-meteo.com/en/licence", vm.ShareText);
            share.Result = false;
            await vm.ShareCommand.ExecuteAsync(null);
            Assert.Equal("Sharing isn't available on this device.", vm.MapError);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task TheBudgetCardShowsTheBreakdownOnlyForOneCurrency()
    {
        var api = new StubTripsApi();
        var trip = api.Seed("Lisbon", 10, 2, 1, 3);
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasBudgetCategories);
        await vm.GenerateCommand.ExecuteAsync(null);
        var single = vm.TripBudget.SingleCurrency;
        Assert.NotNull(single);
        Assert.Equal(single.Amount > 0 && vm.BudgetCategories.Count > 1, vm.HasBudgetCategories);
        Assert.Equal(1d, vm.BudgetCategories.Sum(l => l.Share), 6);
    }

    [Fact]
    public void DirectionsGoThroughTheDaysStopsInVisitingOrder()
    {
        ItineraryStopDto At(int order, string name, double? latitude = null, double? longitude = null, string? address = null) =>
            Stop(address: address) with { SortOrder = order, DisplayName = name, DisplayLatitude = latitude, DisplayLongitude = longitude };
        var day = new ItineraryDayDto
        {
            DayNumber = 1, ItineraryDate = new DateOnly(2026, 12, 22), Theme = null, Notes = null,
            // Out of order on purpose: directions follow SortOrder.
            Stops = [At(3, "Castle", 38.7139, -9.1334), At(1, "Market", 38.7071, -9.1456), At(2, "Tile Museum", address: "Rua Augusta 1")]
        };
        var uri = new TripDayViewModel(day).DirectionsUri!;
        Assert.Equal("https://www.google.com/maps/dir/?api=1&origin=38.7071%2C-9.1456&destination=38.7139%2C-9.1334"
            + "&waypoints=Tile%20Museum%2C%20Rua%20Augusta%201", uri.AbsoluteUri);

        var two = new TripDayViewModel(day with { Stops = [At(1, "Market", 38.7071, -9.1456), At(2, "Castle", 38.7139, -9.1334)] });
        Assert.DoesNotContain("waypoints", two.DirectionsUri!.AbsoluteUri);
        var one = new TripDayViewModel(day with { Stops = [At(1, "Market", 38.7071, -9.1456)] });
        Assert.Null(one.DirectionsUri);
        Assert.False(one.HasDirections);

        // With a place to stay, the day's route starts there, even with one stop.
        var fromHotel = new TripDayViewModel(day with { Stops = [At(1, "Market", 38.7071, -9.1456)] }, "Hotel Avenida Palace");
        Assert.Equal("https://www.google.com/maps/dir/?api=1&origin=Hotel%20Avenida%20Palace&destination=38.7071%2C-9.1456",
            fromHotel.DirectionsUri!.AbsoluteUri);
        Assert.Equal("Directions from where you stay", fromHotel.FirstDirections!.Label);
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(6, 2)]
    public void MobileDirectionsKeepEveryStopInOrder(int count, int segments)
    {
        var stops = Enumerable.Range(1, count).Select(i => Stop() with
        {
            SortOrder = i, DisplayName = $"Stop{i}", DisplayAddress = null,
            DisplayLatitude = null, DisplayLongitude = null
        }).ToArray();
        var day = new ItineraryDayDto { DayNumber = 1, ItineraryDate = default, Theme = null, Notes = null, Stops = stops };
        var legs = new TripDayViewModel(day).Directions;
        Assert.Equal(segments, legs.Count);
        Assert.EndsWith("origin=Stop1&destination=Stop5&waypoints=Stop2%7CStop3%7CStop4", legs[0].Url.AbsoluteUri);
        if (count == 6) Assert.EndsWith("origin=Stop5&destination=Stop6", legs[1].Url.AbsoluteUri);
        var longer = day with { Stops = stops.Select(s => s with { DisplayAddress = new string('é', 125) }).ToArray() };
        var split = new TripDayViewModel(longer).Directions;
        Assert.Equal(count - 1, split.Count);
        Assert.All(split, leg => Assert.True(leg.Url.AbsoluteUri.Length <= 2048));
        Assert.True(new TripDayViewModel(day with { Stops = stops.Select(s => s with { DisplayName = new string('é', 400) }).ToArray() }).RouteTooLong);
    }

    [Fact]
    public async Task DirectionsOpenInGoogleMapsOrExplainWhyNot()
    {
        var api = new StubTripsApi();
        var trip = api.Seed("Lisbon", 10, 2, 1, 3);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var launcher = new StubLauncher();
        var vm = new TripViewModel(api, new StubNavigation(), launcher, TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.OpenDirectionsCommand.ExecuteAsync(null);
        Assert.Equal([vm.SelectedDay!.DirectionsUri!], launcher.Opened);
        Assert.False(vm.HasMapError);
        launcher.Result = false;
        await vm.OpenDirectionsCommand.ExecuteAsync(null);
        Assert.Equal("Google Maps couldn't be opened for Day 1 on this device.", vm.MapError);
    }

    [Fact]
    public void OpeningHoursShowTheDayOfTheVisit()
    {
        string[] hours = ["Monday: Closed", "Tuesday: 9:00 AM – 6:00 PM", "Wednesday: 9:00 AM – 6:00 PM"];
        var tuesday = new DateOnly(2026, 12, 22);
        var open = new StopCardViewModel(Stop() with { OpeningHours = hours }, tuesday);
        Assert.Equal("Open Tuesday: 9:00 AM – 6:00 PM", open.OpeningHoursText);
        Assert.True(open.HasOpeningHours);
        Assert.False(open.IsClosedOnTheDay);

        var closed = new StopCardViewModel(Stop() with { OpeningHours = hours }, tuesday.AddDays(-1));
        Assert.Equal("Closed on Monday", closed.OpeningHoursText);
        Assert.True(closed.IsClosedOnTheDay);

        // No line for that weekday, no hours from Places, or no date: nothing is shown.
        Assert.False(new StopCardViewModel(Stop() with { OpeningHours = hours }, tuesday.AddDays(3)).HasOpeningHours);
        Assert.False(new StopCardViewModel(Stop(), tuesday).HasOpeningHours);
        Assert.False(new StopCardViewModel(Stop() with { OpeningHours = hours }).HasOpeningHours);
    }

    [Fact]
    public void TimeRangeUsesTwentyFourHourTimes()
    {
        Assert.Equal("14:00 – 15:30", new StopCardViewModel(Stop(start: new TimeOnly(14, 0), end: new TimeOnly(15, 30))).TimeRangeText);
        Assert.Equal("14:00", new StopCardViewModel(Stop(start: new TimeOnly(14, 0))).TimeRangeText);
    }

    [Fact]
    public void DayTotalsKnownCostsInOneCurrency()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var day = new ItineraryDayDto
            {
                DayNumber = 2, ItineraryDate = new DateOnly(2026, 12, 29), Theme = "Old town", Notes = null,
                Stops = [Stop(10m) with { SortOrder = 2 }, Stop(null) with { SortOrder = 1 }, Stop(5.5m) with { SortOrder = 3 }]
            };
            var vm = new TripDayViewModel(day);
            Assert.Equal("Day 2", vm.Label);
            Assert.Equal(new[] { 1, 2, 3 }, vm.Stops.Select(s => s.Order));
            Assert.Equal("About €15.50 per person", vm.CostSummaryText);
            Assert.Equal("3 stops", vm.StopCountText);
            var mixed = new TripDayViewModel(day with { Stops = [Stop(10m), Stop(5m, "USD") with { SortOrder = 2 }] });
            Assert.Equal("About €10 + $5 per person", mixed.CostSummaryText);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}

public sealed class FakeTripsApiItineraryTests
{
    [Fact]
    public async Task ReadySampleTripsAlreadyHaveSavedItineraries()
    {
        var fake = new FakeTripsApi(TripTestData.Clock());
        var trips = (await fake.GetTripsAsync()).Items;
        foreach (var trip in trips)
        {
            var itinerary = await fake.GetItineraryAsync(trip.Id);
            Assert.Equal(trip.Status == TripStatusDto.Ready, itinerary is not null);
            if (itinerary is not null)
            {
                Assert.True(itinerary.IsSaved);
                Assert.Equal(trip.EndDate.DayNumber - trip.StartDate.DayNumber + 1, itinerary.Days.Count);
            }
        }
    }

    [Fact]
    public async Task GenerateCreatesADraftRevisionPerDayAndSaveKeepsIt()
    {
        var fake = new FakeTripsApi(TripTestData.Clock(), includeSampleTrips: false);
        var trip = await fake.CreateTripAsync(new TripRequest
        {
            DestinationName = "Rome", StartDate = TripTestData.Today.AddDays(5), EndDate = TripTestData.Today.AddDays(7), InterestIds = [1, 3]
        });
        var first = await fake.GenerateItineraryAsync(trip.Id);
        Assert.Equal(1, first.RevisionNumber);
        Assert.Equal(3, first.Days.Count);
        Assert.All(first.Days, day => Assert.InRange(day.Stops.Count, 3, 6));
        Assert.False((await fake.GetItineraryAsync(trip.Id))!.IsSaved);
        Assert.Equal(TripStatusDto.Ready, (await fake.GetTripAsync(trip.Id)).Status);

        Assert.True((await fake.SaveItineraryAsync(trip.Id)).IsSaved);
        var second = await fake.GenerateItineraryAsync(trip.Id);
        Assert.Equal(2, second.RevisionNumber);
        Assert.False((await fake.GetItineraryAsync(trip.Id))!.IsSaved);
    }

    [Fact]
    public async Task SaveWithoutItineraryAndUnknownTripsFail()
    {
        var fake = new FakeTripsApi(TripTestData.Clock(), includeSampleTrips: false);
        var trip = await fake.CreateTripAsync(new TripRequest
        {
            DestinationName = "Rome", StartDate = TripTestData.Today.AddDays(5), EndDate = TripTestData.Today.AddDays(5), InterestIds = [1]
        });
        Assert.Null(await fake.GetItineraryAsync(trip.Id));
        var error = await Assert.ThrowsAsync<TripsApiException>(() => fake.SaveItineraryAsync(trip.Id));
        Assert.Equal("This trip has no itinerary yet. Generate one first.", error.Message);
        await Assert.ThrowsAsync<TripsApiException>(() => fake.GenerateItineraryAsync(999));
        await Assert.ThrowsAsync<TripsApiException>(() => fake.GetItineraryAsync(999));
    }

    [Fact]
    public async Task PastTripsCannotBeGenerated()
    {
        var fake = new FakeTripsApi(TripTestData.Clock());
        var past = (await fake.GetTripsAsync()).Items.Single(t => t.DestinationName == "Reykjavík");
        var error = await Assert.ThrowsAsync<TripsApiException>(() => fake.GenerateItineraryAsync(past.Id));
        Assert.Contains("must start today or later", error.Message);
    }
}

public sealed class TripsApiItineraryTests
{
    private static HttpClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new StubHttpHandler(send)) { BaseAddress = new Uri("https://api.example/") };

    private static HttpClient Returning(HttpStatusCode status, string body = "") =>
        Client(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    private static readonly ItineraryDayDto Day = new()
    {
        DayNumber = 1, ItineraryDate = new DateOnly(2026, 12, 1), Theme = null, Notes = null, Stops = []
    };

    [Fact]
    public async Task GeneratePostsToTheTripAndReadsTheResult()
    {
        var expected = new TripGenerationDto(4, 9, 2, TripStatusDto.Ready, [Day]);
        using var client = Client(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/trips/5/generate", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(expected) });
        });
        var result = await new TripsApi(client).GenerateItineraryAsync(5);
        Assert.Equal(9, result.ItineraryId);
        Assert.Equal(2, result.RevisionNumber);
    }

    [Theory]
    [InlineData(HttpStatusCode.GatewayTimeout, "{\"generationRunId\":3,\"code\":\"Timeout\",\"message\":\"The itinerary service timed out.\"}", "The itinerary service timed out.")]
    [InlineData(HttpStatusCode.BadGateway, "{\"generationRunId\":3,\"code\":\"InvalidResponse\",\"message\":\"The itinerary service returned an invalid response.\"}", "The itinerary service returned an invalid response.")]
    [InlineData(HttpStatusCode.Conflict, "{\"message\":\"This trip is already generating. Please wait for it to finish.\"}", "This trip is already generating. Please wait for it to finish.")]
    [InlineData(HttpStatusCode.BadRequest, "{\"message\":\"Check the trip dates and details before generating.\"}", "Check the trip dates and details before generating.")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "You've generated a lot of itineraries recently. Please wait a while and try again.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", "Your itinerary couldn't be generated. Please try again.")]
    [InlineData(HttpStatusCode.NotFound, "{\"message\":\"Trip not found.\"}", "Trip not found.")]
    public async Task GenerateErrorsUseTheServerMessage(HttpStatusCode status, string body, string expected)
    {
        using var client = Returning(status, body);
        var error = await Assert.ThrowsAsync<TripsApiException>(() => new TripsApi(client).GenerateItineraryAsync(5));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public async Task GenerateWithAnEndedSessionThrowsUnauthorized()
    {
        using var client = Returning(HttpStatusCode.Unauthorized);
        await Assert.ThrowsAsync<UnauthorizedSessionException>(() => new TripsApi(client).GenerateItineraryAsync(5));
    }

    [Fact]
    public async Task GetItineraryReadsItOrReturnsNullWhenNotPlanned()
    {
        var expected = new TripItineraryDto(9, 1, false, [Day]);
        using var client = Client(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(request.RequestUri!.AbsolutePath == "/api/trips/5/itinerary"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(expected) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new ApiError("This trip has no itinerary yet. Generate one first.")) });
        });
        var api = new TripsApi(client);
        Assert.Equal(9, (await api.GetItineraryAsync(5))!.ItineraryId);
        Assert.Null(await api.GetItineraryAsync(6));
    }

    [Fact]
    public async Task SavePostsAndReadsTheSavedItinerary()
    {
        using var client = Client(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/trips/5/itinerary/save", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TripItineraryDto(9, 1, true, [Day])) });
        });
        Assert.True((await new TripsApi(client).SaveItineraryAsync(5)).IsSaved);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "{\"message\":\"Wait for generation to finish before saving this trip.\"}", "Wait for generation to finish before saving this trip.")]
    [InlineData(HttpStatusCode.NotFound, "{\"message\":\"This trip has no itinerary yet. Generate one first.\"}", "This trip has no itinerary yet. Generate one first.")]
    [InlineData(HttpStatusCode.InternalServerError, "", "Your trip couldn't be saved. Please try again.")]
    public async Task SaveErrorsBecomeReadableMessages(HttpStatusCode status, string body, string expected)
    {
        using var client = Returning(status, body);
        var error = await Assert.ThrowsAsync<TripsApiException>(() => new TripsApi(client).SaveItineraryAsync(5));
        Assert.Equal(expected, error.Message);
    }
}
