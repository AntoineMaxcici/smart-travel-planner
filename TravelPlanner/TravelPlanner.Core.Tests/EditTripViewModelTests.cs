using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public sealed class EditTripViewModelTests
{
    private readonly StubTripsApi api = new();
    private readonly StubNavigation navigation = new();

    private async Task<EditTripViewModel> LoadedAsync(int startInDays = 10, int days = 3, params int[] interests)
    {
        var trip = api.Seed("Lisbon", startInDays, days, interests.Length == 0 ? [1, 3] : interests);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = new EditTripViewModel(api, navigation, TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task LoadFillsTheFormWithTheTrip()
    {
        var vm = await LoadedAsync(10, 3, 1, 3);
        Assert.True(vm.ShowForm);
        Assert.False(vm.ShowLoading);
        Assert.Equal("Lisbon", vm.Destination);
        Assert.Equal(TripTestData.Today.AddDays(10).ToDateTime(TimeOnly.MinValue), vm.StartDate);
        Assert.Equal(TripTestData.Today.AddDays(12).ToDateTime(TimeOnly.MinValue), vm.EndDate);
        Assert.Equal("3 days", vm.DurationText);
        Assert.Equal(new[] { 1, 3 }, vm.Interests.Where(c => c.IsSelected).Select(c => c.Id));
        Assert.Equal("2 selected", vm.SelectedInterestsText);
        Assert.Equal(TripBudgetLevel.Medium, vm.SelectedBudget!.Level);
        Assert.True(vm.CanEdit);
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task SavingAnUnchangedTripJustGoesBackWithoutPlanningAgain()
    {
        var vm = await LoadedAsync(10, 3, 1, 3);
        // Touching things and putting them back is still no change.
        vm.ToggleInterestCommand.Execute(vm.Interests.First(c => c.Id == 2));
        vm.ToggleInterestCommand.Execute(vm.Interests.First(c => c.Id == 2));
        vm.Destination = "lisbon";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(0, api.SaveTripCalls);
        Assert.Equal(1, navigation.BackCalls);
    }

    [Fact]
    public async Task AddingWhereYouStayIsAChangeThatPlansAgain()
    {
        var vm = await LoadedAsync(10, 3, 1, 3);
        Assert.Equal("", vm.StayAddress);
        Assert.Equal(TripFormViewModel.NoTime, vm.ArrivalChoice);
        vm.StayAddress = "  Hotel  Avenida Palace ";
        vm.ArrivalChoice = "14:30";
        await vm.SaveCommand.ExecuteAsync(null);
        var (request, regenerate) = Assert.Single(api.SavedTrips);
        Assert.True(regenerate);
        Assert.Equal("Hotel Avenida Palace", request.StayAddress);
        Assert.Equal(new TimeOnly(14, 30), request.ArrivalTimeLocal);
        Assert.Null(request.DepartureTimeLocal);

        // Opened again, the form shows what was saved.
        var again = new EditTripViewModel(api, navigation, TripTestData.Clock()) { TripId = vm.TripId };
        await again.LoadCommand.ExecuteAsync(null);
        Assert.Equal("Hotel Avenida Palace", again.StayAddress);
        Assert.Equal("14:30", again.ArrivalChoice);
        Assert.Equal(TripFormViewModel.NoTime, again.DepartureChoice);
    }

    [Fact]
    public async Task PlacesYouWantToGoAreSavedAndShownAgain()
    {
        var vm = await LoadedAsync(10, 3, 1, 3);
        vm.NewMustSee = "  Pastéis  de Belém ";
        vm.AddMustSeeCommand.Execute(null);
        vm.NewMustSee = "pastéis de belém";
        vm.AddMustSeeCommand.Execute(null);
        Assert.Equal(["Pastéis de Belém"], vm.MustSeePlaces);
        // Typed but not added: still sent.
        vm.NewMustSee = "LX Factory";
        await vm.SaveCommand.ExecuteAsync(null);
        var (request, regenerate) = Assert.Single(api.SavedTrips);
        Assert.True(regenerate);
        Assert.Equal(["Pastéis de Belém", "LX Factory"], request.MustSeePlaces);

        var again = new EditTripViewModel(api, navigation, TripTestData.Clock()) { TripId = vm.TripId };
        await again.LoadCommand.ExecuteAsync(null);
        Assert.Equal(["Pastéis de Belém", "LX Factory"], again.MustSeePlaces);
        again.RemoveMustSeeCommand.Execute("LX Factory");
        Assert.Equal(["Pastéis de Belém"], again.MustSeePlaces);
    }

    [Fact]
    public async Task LoadingTellsTheFieldsTheyCanBeEdited()
    {
        // The page binds IsEnabled to CanEdit: without this notification the fields stayed greyed out after loading.
        var trip = api.Seed("Lisbon", 10, 3, [1, 3]);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = new EditTripViewModel(api, navigation, TripTestData.Clock()) { TripId = trip.Id };
        Assert.False(vm.CanEdit);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.CanEdit);
        Assert.Contains(nameof(EditTripViewModel.CanEdit), changed);
    }

    [Fact]
    public async Task AnInterestOfYourOwnIsAddedSelectedAndKeptForLater()
    {
        var vm = await LoadedAsync(10, 3, 1, 3);
        vm.StartAddingInterestCommand.Execute(null);
        Assert.True(vm.IsAddingInterest);
        Assert.False(vm.AddInterestCommand.CanExecute(null));
        vm.NewInterestName = "  Street   food  tours ";
        await vm.AddInterestCommand.ExecuteAsync(null);
        var chip = vm.Interests.Last();
        Assert.Equal("Street food tours", chip.Name);
        Assert.True(chip.IsSelected);
        Assert.False(vm.IsAddingInterest);
        Assert.Equal("3 selected", vm.SelectedInterestsText);
        Assert.Contains(await api.Inner.GetInterestsAsync(), i => i.Name == "Street food tours");

        // The same name again (any case) selects the existing chip instead of adding a second one.
        chip.IsSelected = false;
        vm.StartAddingInterestCommand.Execute(null);
        vm.NewInterestName = "street FOOD tours";
        await vm.AddInterestCommand.ExecuteAsync(null);
        Assert.Single(vm.Interests, c => c.Name == "Street food tours");
        Assert.True(chip.IsSelected);
    }

    [Fact]
    public async Task LongTripLoadsItsFullDateRange()
    {
        // The end date is set before the start date, so loading never clamps a 14-day trip.
        var vm = await LoadedAsync(30, TripInput.MaximumDays, 2);
        Assert.Equal($"{TripInput.MaximumDays} days", vm.DurationText);
    }

    [Fact]
    public async Task SaveSendsTheEditsAndPlansAgainThenReturns()
    {
        var vm = await LoadedAsync();
        vm.Destination = "  Porto ";
        vm.ToggleInterestCommand.Execute(vm.Interests.Single(c => c.Id == 3));
        vm.ToggleInterestCommand.Execute(vm.Interests.Single(c => c.Id == 5));
        vm.SelectedBudget = TripFormViewModel.BudgetOptions[2];
        await vm.SaveCommand.ExecuteAsync(null);

        var (request, regenerate) = Assert.Single(api.SavedTrips);
        Assert.True(regenerate);
        Assert.Equal("Porto", request.DestinationName);
        Assert.Equal(new[] { 1, 5 }, request.InterestIds);
        Assert.Equal(TripBudgetLevel.High, request.BudgetLevel);
        Assert.Equal(1, navigation.BackCalls);
        var itinerary = await api.Inner.GetItineraryAsync(vm.TripId);
        Assert.Equal(2, itinerary!.RevisionNumber);
        Assert.False(itinerary.IsSaved);
        Assert.Contains("Porto", itinerary.Days[0].Stops[0].DisplayName + itinerary.Days[0].Theme);
    }

    [Fact]
    public async Task SaveWithoutPlanningKeepsTheItinerary()
    {
        var vm = await LoadedAsync();
        vm.Destination = "Porto";
        await vm.SaveWithoutPlanningCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(api.SavedTrips).Regenerate);
        Assert.Equal(1, navigation.BackCalls);
        Assert.Equal(1, (await api.Inner.GetItineraryAsync(vm.TripId))!.RevisionNumber);
        Assert.Equal("Porto", (await api.Inner.GetTripAsync(vm.TripId)).DestinationName);
    }

    [Fact]
    public async Task SavingShowsProgressAndLocksTheForm()
    {
        var vm = await LoadedAsync();
        vm.EndDate = vm.EndDate.AddDays(1);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.OnGenerate = () => pending.Task;
        var save = vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.True(vm.IsPlanning);
        Assert.False(vm.CanEdit);
        Assert.Contains("planning your days in Lisbon", vm.BusyText);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.CancelCommand.CanExecute(null));
        pending.SetResult();
        await save;
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task SavedEditsWhosePlanningFailedOfferRetry()
    {
        var vm = await LoadedAsync();
        vm.Destination = "Porto";
        api.Inner.FailNextGenerations = 1;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.HasPlanningError);
        Assert.StartsWith("Your changes were saved.", vm.PlanningError);
        Assert.False(vm.HasError);
        Assert.Equal(0, navigation.BackCalls);
        Assert.Equal("Porto", (await api.Inner.GetTripAsync(vm.TripId)).DestinationName);
        Assert.Equal(1, (await api.Inner.GetItineraryAsync(vm.TripId))!.RevisionNumber);
        Assert.False(vm.CanEdit);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.RetryPlanningCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null));

        await vm.RetryPlanningCommand.ExecuteAsync(null);
        Assert.False(vm.HasPlanningError);
        Assert.Equal(1, navigation.BackCalls);
        Assert.Equal(2, (await api.Inner.GetItineraryAsync(vm.TripId))!.RevisionNumber);
        Assert.Equal(1, api.SaveTripCalls);
    }

    [Fact]
    public async Task RetryThatFailsAgainKeepsRetryAvailable()
    {
        var vm = await LoadedAsync();
        vm.EndDate = vm.EndDate.AddDays(1);
        api.Inner.FailNextGenerations = 2;
        await vm.SaveCommand.ExecuteAsync(null);
        await vm.RetryPlanningCommand.ExecuteAsync(null);
        Assert.StartsWith("Your changes are saved, but planning failed again:", vm.PlanningError);
        Assert.True(vm.RetryPlanningCommand.CanExecute(null));
        Assert.Equal(0, navigation.BackCalls);
    }

    [Theory]
    [InlineData("api")]
    [InlineData("network")]
    [InlineData("timeout")]
    public async Task SaveErrorsKeepTheFormEditable(string failure)
    {
        var vm = await LoadedAsync();
        api.Error = failure switch
        {
            "api" => new TripsApiException("Wait for generation to finish before editing this trip."),
            "network" => new HttpRequestException(),
            _ => new TaskCanceledException()
        };
        vm.EndDate = vm.EndDate.AddDays(1);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.False(vm.HasPlanningError);
        Assert.True(vm.CanEdit);
        Assert.Equal(0, navigation.BackCalls);
    }

    [Fact]
    public async Task InvalidEditsAreRejectedLocally()
    {
        var vm = await LoadedAsync();
        foreach (var chip in vm.Interests.Where(c => c.IsSelected).ToList()) vm.ToggleInterestCommand.Execute(chip);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.Empty(api.SavedTrips);

        vm.ToggleInterestCommand.Execute(vm.Interests[0]);
        vm.StartDate = TripTestData.Today.AddDays(-1).ToDateTime(TimeOnly.MinValue);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(TripRules.PastStartMessage, vm.ErrorMessage);
        Assert.Empty(api.SavedTrips);
    }

    [Fact]
    public async Task StartedTripKeepsItsPastStartDateAndCanStillBeSaved()
    {
        var clock = TripTestData.Clock();
        var fake = new FakeTripsApi(clock, includeSampleTrips: false);
        var trip = await fake.CreateTripAsync(new TripRequest
        {
            DestinationName = "Rome", StartDate = TripTestData.Today.AddDays(1), EndDate = TripTestData.Today.AddDays(4), InterestIds = [2]
        });
        clock.Advance(TimeSpan.FromDays(2));
        var vm = new EditTripViewModel(fake, navigation, clock) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(TripTestData.Today.AddDays(1).ToDateTime(TimeOnly.MinValue), vm.MinimumDate);
        vm.Destination = "Rome and Ostia";
        await vm.SaveWithoutPlanningCommand.ExecuteAsync(null);
        Assert.False(vm.HasError);
        Assert.Equal(1, navigation.BackCalls);
        Assert.Equal("Rome and Ostia", (await fake.GetTripAsync(trip.Id)).DestinationName);
    }

    [Theory]
    [InlineData("api", "Trip not found.")]
    [InlineData("network", "Cannot reach Triply. Check your connection and try again.")]
    [InlineData("timeout", "Loading this trip took too long. Please try again.")]
    public async Task LoadErrorsAreVisibleAndRetryWorks(string failure, string message)
    {
        var trip = api.Seed("Lisbon", 10);
        var vm = new EditTripViewModel(api, navigation, TripTestData.Clock()) { TripId = trip.Id };
        api.Error = failure switch
        {
            "api" => new TripsApiException("Trip not found."),
            "network" => new HttpRequestException(),
            _ => new TaskCanceledException()
        };
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(message, vm.LoadError);
        Assert.False(vm.ShowForm);
        Assert.False(vm.CanEdit);
        api.Error = null;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.ShowForm);
        Assert.False(vm.HasLoadError);
    }

    [Fact]
    public async Task CancelGoesBackWithoutSaving()
    {
        var vm = await LoadedAsync();
        vm.Destination = "Porto";
        await vm.CancelCommand.ExecuteAsync(null);
        Assert.Equal(1, navigation.BackCalls);
        Assert.Empty(api.SavedTrips);
    }
}

public sealed class SaveTripApiTests
{
    private static readonly TripRequest Request = new()
    {
        DestinationName = "Porto", StartDate = new DateOnly(2026, 12, 20), EndDate = new DateOnly(2026, 12, 22), InterestIds = [1]
    };

    private static HttpClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new StubHttpHandler(send)) { BaseAddress = new Uri("https://api.example/") };

    private static HttpClient Returning(HttpStatusCode status, string body) =>
        Client(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    private static TripDetailDto Detail() => new()
    {
        Id = 5, DestinationName = "Porto", DestinationCountryCode = "PT", StartDate = Request.StartDate, EndDate = Request.EndDate,
        BudgetLevel = TripBudgetLevel.Medium, Status = TripStatusDto.Ready, Notes = null,
        Interests = [new InterestDto(1, "Food", null)], CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
    };

    [Theory]
    [InlineData(true, "/api/trips/5", "")]
    [InlineData(false, "/api/trips/5", "?regenerate=false")]
    public async Task SavePutsToTheTripWithOrWithoutRegeneration(bool regenerate, string path, string query)
    {
        using var client = Client(request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal(path, request.RequestUri!.AbsolutePath);
            Assert.Equal(query, request.RequestUri.Query);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Detail()) });
        });
        Assert.Equal(5, (await new TripsApi(client).SaveTripAsync(5, Request, regenerate)).Id);
    }

    [Theory]
    [InlineData(HttpStatusCode.GatewayTimeout, "{\"generationRunId\":8,\"code\":\"Timeout\",\"message\":\"Your changes were saved. Regeneration failed: it timed out.\"}", "Your changes were saved. Regeneration failed: it timed out.")]
    [InlineData(HttpStatusCode.TooManyRequests, "{\"generationRunId\":8,\"code\":\"RateLimited\",\"message\":\"Your changes were saved. Regeneration failed: quota.\"}", "Your changes were saved. Regeneration failed: quota.")]
    [InlineData(HttpStatusCode.BadGateway, "{\"generationRunId\":8,\"code\":\"InvalidResponse\"}", "Your changes were saved, but the trip couldn't be planned again. Please try again.")]
    public async Task FailedRegenerationMeansTheChangesWereSaved(HttpStatusCode status, string body, string expected)
    {
        using var client = Returning(status, body);
        var error = await Assert.ThrowsAsync<TripChangesSavedException>(() => new TripsApi(client).SaveTripAsync(5, Request));
        Assert.Equal(expected, error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"errors\":{\"StartDate\":[\"The trip cannot start in the past.\"]}}", "The trip cannot start in the past.")]
    [InlineData(HttpStatusCode.Conflict, "{\"message\":\"Wait for generation to finish before editing this trip.\"}", "Wait for generation to finish before editing this trip.")]
    [InlineData(HttpStatusCode.NotFound, "{\"message\":\"Trip not found.\"}", "Trip not found.")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "Too many requests. Please wait a moment and try again.")]
    public async Task OtherFailuresMeanNothingWasSaved(HttpStatusCode status, string body, string expected)
    {
        using var client = Returning(status, body);
        var error = await Assert.ThrowsAsync<TripsApiException>(() => new TripsApi(client).SaveTripAsync(5, Request));
        Assert.Equal(expected, error.Message);
    }
}

public sealed class FakeTripsApiEditTests
{
    [Fact]
    public async Task SaveWithRegenerationReturnsTheNewRevision()
    {
        var fake = new FakeTripsApi(TripTestData.Clock(), includeSampleTrips: false);
        var trip = await fake.CreateTripAsync(new TripRequest
        {
            DestinationName = "Rome", StartDate = TripTestData.Today.AddDays(5), EndDate = TripTestData.Today.AddDays(6), InterestIds = [1]
        });
        await fake.GenerateItineraryAsync(trip.Id);
        var saved = await fake.SaveTripAsync(trip.Id, new TripRequest
        {
            DestinationName = "Florence", StartDate = TripTestData.Today.AddDays(5), EndDate = TripTestData.Today.AddDays(7), InterestIds = [1, 4]
        });
        Assert.Equal("Florence", saved.DestinationName);
        Assert.Equal(2, saved.Generation!.RevisionNumber);
        Assert.Equal(3, saved.Generation.Days.Count);
    }

    [Fact]
    public async Task FailedRegenerationKeepsTheEditsAndTheOldItinerary()
    {
        var fake = new FakeTripsApi(TripTestData.Clock(), includeSampleTrips: false);
        var trip = await fake.CreateTripAsync(new TripRequest
        {
            DestinationName = "Rome", StartDate = TripTestData.Today.AddDays(5), EndDate = TripTestData.Today.AddDays(6), InterestIds = [1]
        });
        await fake.GenerateItineraryAsync(trip.Id);
        fake.FailNextGenerations = 1;
        var error = await Assert.ThrowsAsync<TripChangesSavedException>(() => fake.SaveTripAsync(trip.Id, new TripRequest
        {
            DestinationName = "Florence", StartDate = TripTestData.Today.AddDays(5), EndDate = TripTestData.Today.AddDays(6), InterestIds = [1]
        }));
        Assert.StartsWith("Your changes were saved.", error.Message);
        Assert.Equal("Florence", (await fake.GetTripAsync(trip.Id)).DestinationName);
        Assert.Equal(1, (await fake.GetItineraryAsync(trip.Id))!.RevisionNumber);
    }
}

public sealed class LocalDateTests
{
    [Fact]
    public void TodayIsTheDevicesLocalDate()
    {
        // 23:30 UTC on 20 December is already 21 December in Beirut (UTC+2).
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 23, 30, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2"));
        Assert.Equal(new DateOnly(2026, 12, 21), TripRules.LocalToday(clock));
        // The API still compares with the UTC date, so the local "today" is accepted.
        Assert.False(TripRules.StartsInThePast(new DateOnly(2026, 12, 21), clock));
    }

    [Fact]
    public void NewTripDefaultsAndMinimumUseTheLocalDate()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 23, 30, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2"));
        var vm = new NewTripViewModel(new StubTripsApi(), new StubNavigation(), clock);
        Assert.Equal(new DateTime(2026, 12, 21), vm.MinimumDate);
        Assert.Equal(new DateTime(2026, 12, 28), vm.StartDate);
    }
}
