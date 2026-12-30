using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>
/// The New Trip page: the shared trip form, then Create trip creates the trip, plans it with generate and opens the
/// Trip page. If planning fails, Retry plans the same trip again.
/// </summary>
public partial class NewTripViewModel(ITripsApi api, INavigationService navigation, TimeProvider clock,
        IDestinationSearch? destinationSearch = null, IStaySearch? staySearch = null)
    : TripFormViewModel(api, navigation, clock, destinationSearch, staySearch)
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BusyText))]
    private bool isGenerating;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGenerationError))]
    private string? generationError;
    /// <summary>The trip, once created. Retry generates it again instead of creating a second trip.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit), nameof(ShowCreateButton))]
    private int? createdTripId;

    /// <summary>The form can change until the trip exists; after that only Retry (or leaving) is possible.</summary>
    public override bool CanEdit => !IsBusy && CreatedTripId is null;
    public bool ShowCreateButton => CreatedTripId is null;
    public bool HasGenerationError => !string.IsNullOrWhiteSpace(GenerationError);
    public string BusyText => IsGenerating
        ? $"Planning your days in {Destination.Trim()}… This usually takes 10 to 30 seconds."
        : "Creating your trip…";

    protected override void OnFormStateChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RetryGenerationCommand.NotifyCanExecuteChanged();
    }

    partial void OnCreatedTripIdChanged(int? value) => OnFormStateChanged();

    private bool CanSave() => !IsBusy && CreatedTripId is null && !string.IsNullOrWhiteSpace(Destination) && Interests.Count > 0;

    /// <summary>Creates the trip, then generates its itinerary and opens the Trip page.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (IsBusy || CreatedTripId is not null) return;
        ErrorMessage = null;
        var request = BuildRequest();
        var problem = Validate(request, checkPastStart: true);
        if (problem is not null)
        {
            ErrorMessage = problem;
            return;
        }
        IsBusy = true;
        try
        {
            var trip = await Api.CreateTripAsync(request, cancellationToken);
            CreatedTripId = trip.Id;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or OperationCanceledException)
        {
            ErrorMessage = Describe(ex, "Saving timed out. Please try again.");
        }
        finally { IsBusy = false; }
        if (CreatedTripId is { } id) await GenerateAsync(id, cancellationToken);
    }

    private bool CanRetryGeneration() => !IsBusy && CreatedTripId is not null;

    /// <summary>Generates the created trip's itinerary again after a failure.</summary>
    [RelayCommand(CanExecute = nameof(CanRetryGeneration))]
    private Task RetryGenerationAsync(CancellationToken cancellationToken) =>
        CreatedTripId is { } id && !IsBusy ? GenerateAsync(id, cancellationToken) : Task.CompletedTask;

    private async Task GenerateAsync(int tripId, CancellationToken cancellationToken)
    {
        IsBusy = true;
        IsGenerating = true;
        GenerationError = null;
        ErrorMessage = null;
        var generated = false;
        try
        {
            await Api.GenerateItineraryAsync(tripId, cancellationToken);
            generated = true;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or OperationCanceledException)
        {
            GenerationError = Describe(ex, "Planning your trip took too long. Please try again.");
        }
        finally
        {
            IsGenerating = false;
            IsBusy = false;
        }
        // Replace New Trip with the Trip page, so Back returns to My Trips.
        if (generated && !cancellationToken.IsCancellationRequested) await Navigation.GoToTripAsync(tripId, replaceCurrent: true);
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private Task CancelAsync() => Navigation.GoBackAsync();
}
