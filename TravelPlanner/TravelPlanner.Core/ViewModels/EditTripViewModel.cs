using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>
/// The Edit Trip page: the shared trip form filled with the trip, saved with PUT /api/trips/{id}.
/// <list type="bullet">
/// <item>Save changes saves the edits and plans the trip again (a new draft revision), then returns to the Trip page.</item>
/// <item>Save without re-planning keeps the current itinerary (<c>?regenerate=false</c>).</item>
/// <item>If the edits were saved but planning failed, the old itinerary stays; Retry plans the edited trip again.</item>
/// </list>
/// </summary>
public partial class EditTripViewModel(ITripsApi api, INavigationService navigation, TimeProvider clock,
        IDestinationSearch? destinationSearch = null, IStaySearch? staySearch = null)
    : TripFormViewModel(api, navigation, clock, destinationSearch, staySearch)
{
    private DateOnly originalStart;
    private int[] originalInterestIds = [];
    // The trip as loaded, to spot a Save with nothing changed. Null while the trip has no plan to keep.
    private TripRequest? unchanged;

    /// <summary>Set by the page from the route's id before <see cref="LoadCommand"/> runs.</summary>
    public int TripId { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowForm), nameof(ShowLoading), nameof(CanEdit))]
    private bool isLoaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowLoading))]
    private bool isLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLoadError), nameof(ShowLoading))]
    private string? loadError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BusyText))]
    private bool isPlanning;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPlanningError), nameof(CanEdit), nameof(ShowSaveButtons))]
    private string? planningError;

    public bool ShowForm => IsLoaded;
    public bool ShowLoading => IsLoading && !IsLoaded && !HasLoadError;
    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);
    public bool HasPlanningError => !string.IsNullOrWhiteSpace(PlanningError);
    /// <summary>Save buttons show until saved edits fail to plan; then Retry replaces them.</summary>
    public bool ShowSaveButtons => !HasPlanningError;
    /// <summary>After saved edits failed to plan, the form waits for Retry (or leaving) so the plan matches what was saved.</summary>
    public override bool CanEdit => !IsBusy && IsLoaded && !HasPlanningError;
    public string BusyText => IsPlanning
        ? $"Saving your changes and planning your days in {Destination.Trim()}… This usually takes 10 to 30 seconds."
        : "Saving your changes…";

    /// <summary>A trip that has already started keeps its start date; other trips can't move into the past.</summary>
    public override DateTime MinimumDate =>
        (originalStart != default && originalStart < Today ? originalStart : Today).ToDateTime(TimeOnly.MinValue);

    protected override void OnFormStateChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        SaveWithoutPlanningCommand.NotifyCanExecuteChanged();
        RetryPlanningCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsLoadedChanged(bool value) => OnFormStateChanged();
    partial void OnPlanningErrorChanged(string? value) => OnFormStateChanged();

    /// <summary>Loads the trip and the interest chips. Also the Retry button when loading failed.</summary>
    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoading || IsLoaded) return;
        IsLoading = true;
        LoadError = null;
        try
        {
            var trip = await Api.GetTripAsync(TripId, cancellationToken);
            originalStart = trip.StartDate;
            originalInterestIds = trip.Interests.Select(i => i.Id).ToArray();
            OnPropertyChanged(nameof(MinimumDate));
            ShowDestination(trip.DestinationName, trip.DestinationCountryCode);
            // End first: setting the start date clamps the end date into the allowed range.
            EndDate = trip.EndDate.ToDateTime(TimeOnly.MinValue);
            StartDate = trip.StartDate.ToDateTime(TimeOnly.MinValue);
            EndDate = trip.EndDate.ToDateTime(TimeOnly.MinValue);
            SelectedBudget = BudgetOptions.FirstOrDefault(option => option.Level == trip.BudgetLevel) ?? BudgetOptions[1];
            ShowStay(trip.StayAddress ?? "");
            ArrivalChoice = ToChoice(trip.ArrivalTimeLocal);
            DepartureChoice = ToChoice(trip.DepartureTimeLocal);
            ShowMustSeePlaces(trip.MustSeePlaces);
            await LoadInterestsCommand.ExecuteAsync(null);
            if (Interests.Count == 0)
            {
                LoadError = InterestsError ?? "Interests couldn't be loaded. Please try again.";
                return;
            }
            // Also covers chips that were already loaded before the trip arrived.
            OnInterestsLoaded();
            OnPropertyChanged(nameof(SelectedInterestCount));
            OnPropertyChanged(nameof(SelectedInterestsText));
            unchanged = trip.Status == TripStatusDto.Ready ? BuildRequest() : null;
            IsLoaded = true;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or OperationCanceledException)
        {
            LoadError = Describe(ex, "Loading this trip took too long. Please try again.");
        }
        finally { IsLoading = false; }
    }

    // Selects the trip's current interests once the chips exist.
    protected override void OnInterestsLoaded()
    {
        foreach (var chip in Interests) chip.IsSelected = originalInterestIds.Contains(chip.Id);
    }

    private bool CanSave() => CanEdit && !string.IsNullOrWhiteSpace(Destination) && Interests.Count > 0;

    /// <summary>Saves the edits and plans the trip again with PUT /api/trips/{id}, then returns to the Trip page.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync(CancellationToken cancellationToken) => SaveCoreAsync(regenerate: true, cancellationToken);

    /// <summary>Saves the edits only (<c>?regenerate=false</c>); the current itinerary stays as it is.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveWithoutPlanningAsync(CancellationToken cancellationToken) => SaveCoreAsync(regenerate: false, cancellationToken);

    private async Task SaveCoreAsync(bool regenerate, CancellationToken cancellationToken)
    {
        if (!CanSave()) return;
        ErrorMessage = null;
        var request = BuildRequest();
        // Nothing changed: the plan already matches the trip, so there is nothing to save or plan again.
        if (IsSameTrip(request, unchanged))
        {
            await Navigation.GoBackAsync();
            return;
        }
        // The API only rejects a past start date when it moves; an already-started trip can keep its date.
        var problem = Validate(request, checkPastStart: request.StartDate != originalStart);
        if (problem is not null)
        {
            ErrorMessage = problem;
            return;
        }
        IsBusy = true;
        IsPlanning = regenerate;
        var saved = false;
        try
        {
            await Api.SaveTripAsync(TripId, request, regenerate, cancellationToken);
            saved = true;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (TripChangesSavedException ex) { PlanningError = ex.Message; }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or OperationCanceledException)
        {
            ErrorMessage = Describe(ex, regenerate
                ? "Saving and planning took too long. Your changes may have been saved; open the trip to check."
                : "Saving took too long. Please try again.");
        }
        finally
        {
            IsPlanning = false;
            IsBusy = false;
        }
        if (saved && !cancellationToken.IsCancellationRequested) await Navigation.GoBackAsync();
    }

    private static bool IsSameTrip(TripRequest edited, TripRequest? loaded) => loaded is not null
        && string.Equals(edited.DestinationName, loaded.DestinationName, StringComparison.OrdinalIgnoreCase)
        && edited.StartDate == loaded.StartDate && edited.EndDate == loaded.EndDate
        && edited.BudgetLevel == loaded.BudgetLevel
        && edited.InterestIds.Order().SequenceEqual(loaded.InterestIds.Order())
        && string.Equals(edited.StayAddress, loaded.StayAddress, StringComparison.OrdinalIgnoreCase)
        && edited.ArrivalTimeLocal == loaded.ArrivalTimeLocal && edited.DepartureTimeLocal == loaded.DepartureTimeLocal
        && (edited.MustSeePlaces ?? []).SequenceEqual(loaded.MustSeePlaces ?? [], StringComparer.OrdinalIgnoreCase);

    private bool CanRetryPlanning() => !IsBusy && HasPlanningError;

    /// <summary>The edits are saved; plans the edited trip again with POST /api/trips/{id}/generate.</summary>
    [RelayCommand(CanExecute = nameof(CanRetryPlanning))]
    private async Task RetryPlanningAsync(CancellationToken cancellationToken)
    {
        if (!CanRetryPlanning()) return;
        IsBusy = true;
        IsPlanning = true;
        var planned = false;
        try
        {
            await Api.GenerateItineraryAsync(TripId, cancellationToken);
            planned = true;
            PlanningError = null;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or OperationCanceledException)
        {
            PlanningError = $"Your changes are saved, but planning failed again: {Describe(ex, "it took too long.")}";
        }
        finally
        {
            IsPlanning = false;
            IsBusy = false;
        }
        if (planned && !cancellationToken.IsCancellationRequested) await Navigation.GoBackAsync();
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private Task CancelAsync() => Navigation.GoBackAsync();
}
