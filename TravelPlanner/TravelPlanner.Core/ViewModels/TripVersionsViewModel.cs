using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>One version of a trip's plan on the Plan history page.</summary>
public sealed class TripVersionViewModel(ItineraryRevisionDto version, TimeZoneInfo timeZone, bool canEdit = true)
{
    public ItineraryRevisionDto Version { get; } = version;
    public string Title => $"Version {Version.RevisionNumber}";
    public bool IsCurrent => Version.IsCurrent;
    public bool CanRestore => canEdit && Version.CanRestore;

    /// <summary>"Current plan · Saved", "Saved" or "Draft".</summary>
    public string StateText => (Version.IsCurrent ? "Current plan · " : "") + (Version.IsSaved ? "Saved" : "Draft");

    /// <summary>"Made Mon 21 Dec at 14:05", in the device's time zone.</summary>
    public string MadeText
    {
        get
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(Version.CreatedAtUtc, DateTimeKind.Utc), timeZone);
            return string.Create(CultureInfo.CurrentCulture, $"Made {local:ddd d MMM} at {local:HH:mm}");
        }
    }

    /// <summary>"3 days · 11 stops · 24 – 26 Dec".</summary>
    public string SummaryText
    {
        get
        {
            var parts = new List<string>
            {
                Version.DayCount == 1 ? "1 day" : $"{Version.DayCount} days",
                Version.StopCount == 1 ? "1 stop" : $"{Version.StopCount} stops"
            };
            if (Version is { FirstDate: { } first, LastDate: { } last })
                parts.Add(first == last
                    ? first.ToString("d MMM", CultureInfo.CurrentCulture)
                    : $"{first.ToString("d MMM", CultureInfo.CurrentCulture)} – {last.ToString("d MMM", CultureInfo.CurrentCulture)}");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Why an older version can't be restored: its days are for other dates than the trip's.</summary>
    public string? RestoreNote => canEdit && !Version.IsCurrent && !Version.CanRestore
        ? "The dates or destination differ, or the original destination is unknown."
        : null;
    public bool HasRestoreNote => RestoreNote is not null;
}

/// <summary>
/// The Plan history page: every version of the trip's plan, newest first. Each generation (and each regeneration after
/// an edit) makes a version; an older one can be made the current plan again, and nothing is deleted.
/// </summary>
public partial class TripVersionsViewModel(ITripsApi api, INavigationService navigation, TimeProvider clock) : ObservableObject
{
    public ObservableCollection<TripVersionViewModel> Versions { get; } = [];

    /// <summary>Set by the page from the route's id before <see cref="LoadCommand"/> runs.</summary>
    public int TripId { get; set; }

    [ObservableProperty]
    private string title = "Plan history";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool isLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLoadError), nameof(ShowEmpty))]
    private string? loadError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRestoreError))]
    private string? restoreError;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private bool isRestoring;

    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);
    public bool HasRestoreError => !string.IsNullOrWhiteSpace(RestoreError);
    /// <summary>A friend who can only view the trip sees its history but restores nothing.</summary>
    [ObservableProperty]
    private bool isViewOnly;
    public bool ShowEmpty => !IsLoading && !HasLoadError && Versions.Count == 0;

    /// <summary>Loads the trip's versions. Also the Retry button.</summary>
    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoading) return;
        IsLoading = true;
        LoadError = null;
        try
        {
            var trip = await api.GetTripAsync(TripId, cancellationToken);
            var versions = await api.GetItineraryVersionsAsync(TripId, cancellationToken);
            Title = trip.DestinationName;
            IsViewOnly = !trip.Role.CanEditPlan();
            Versions.Clear();
            foreach (var version in versions) Versions.Add(new TripVersionViewModel(version, clock.LocalTimeZone, !IsViewOnly));
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { LoadError = TripViewModel.Describe(ex, "Loading the plan history"); }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(ShowEmpty));
        }
    }

    private bool CanRestore(TripVersionViewModel? version) => version is { CanRestore: true } && !IsRestoring;

    /// <summary>Makes the version the current plan, then returns to the Trip page, which shows it.</summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync(TripVersionViewModel? version, CancellationToken cancellationToken)
    {
        if (!CanRestore(version)) return;
        IsRestoring = true;
        RestoreError = null;
        try
        {
            await api.RestoreItineraryAsync(TripId, version!.Version.ItineraryId, cancellationToken);
            await navigation.GoBackAsync();
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { RestoreError = TripViewModel.Describe(ex, "Restoring"); }
        finally { IsRestoring = false; }
    }

    [RelayCommand]
    private Task BackAsync() => navigation.GoBackAsync();
}
