using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>
/// The page users see after signing in: their trips, newest start date first. A search box narrows the list to the
/// destinations containing its text as the user types, and Upcoming · Past · All chips filter by date (past means the
/// trip's end date is before today). The API does the filtering, so trips beyond the first page are found too.
/// </summary>
public partial class MyTripsViewModel(ITripsApi api, ISessionService session, INavigationService navigation,
    IDialogService dialogs, TimeProvider clock, IReminderScheduler? reminders = null, IAccountApi? account = null,
    IAppPreferences? preferences = null, IDestinationPhotos? photos = null, IUrlLauncher? launcher = null) : ObservableObject
{
    private bool currencySynced;

    public const int PageSize = 20;
    private int loadedPages;
    private int totalCount;
    // The header's "N trips · N upcoming", from the last load without a search or filter.
    private int allTripsCount;
    private int upcomingCount;
    // What the list on screen was loaded with, so the empty message names the search that found nothing.
    private TripListQuery shownQuery = new();
    private CancellationTokenSource? searchDelay;
    private bool reloadPending;

    /// <summary>How long typing must pause before the list is searched again.</summary>
    public TimeSpan SearchDelay { get; set; } = TimeSpan.FromMilliseconds(350);

    public ObservableCollection<TripCardViewModel> Trips { get; } = [];

    public string Greeting => $"Hi, {FirstName(session.User?.DisplayName) ?? "traveler"}";
    public string? Email => session.User?.Email;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNotBusy), nameof(ShowEmptyState), nameof(ShowNoMatches), nameof(ShowInitialLoading)),
     NotifyCanExecuteChangedFor(nameof(LoadCommand), nameof(LoadMoreCommand), nameof(NewTripCommand),
        nameof(DeleteTripCommand), nameof(SignOutCommand), nameof(OpenSettingsCommand))]
    private bool isBusy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowInitialLoading))]
    private bool isRefreshing;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError), nameof(ShowEmptyState), nameof(ShowNoMatches))]
    private string? errorMessage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEmptyState), nameof(ShowNoMatches))]
    private bool hasLoaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSearchText))]
    private string searchText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsAllSelected), nameof(IsUpcomingSelected), nameof(IsPastSelected))]
    private TripTimeFilter selectedFilter = TripTimeFilter.All;

    public bool IsNotBusy => !IsBusy;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasMore => Trips.Count < totalCount;
    /// <summary>The full-page spinner, shown only while the list is still empty (pull-to-refresh has its own).</summary>
    public bool ShowInitialLoading => IsBusy && !IsRefreshing && Trips.Count == 0;
    /// <summary>"No trips yet": the user has no trips at all.</summary>
    public bool ShowEmptyState => HasLoaded && !IsBusy && !HasError && Trips.Count == 0 && !shownQuery.IsFiltered;
    /// <summary>"No trips match 'Rome'": a search or filter found nothing.</summary>
    public bool ShowNoMatches => HasLoaded && !IsBusy && !HasError && Trips.Count == 0 && shownQuery.IsFiltered;
    public string TripCountText => allTripsCount == 1 ? "1 trip" : $"{allTripsCount} trips";
    public int UpcomingCount => upcomingCount;
    /// <summary>The search box and chips, once there is something to search (or a search is showing).</summary>
    public bool ShowFilters => allTripsCount > 0 || shownQuery.IsFiltered;
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
    public bool IsAllSelected => SelectedFilter == TripTimeFilter.All;
    public bool IsUpcomingSelected => SelectedFilter == TripTimeFilter.Upcoming;
    public bool IsPastSelected => SelectedFilter == TripTimeFilter.Past;

    public string NoMatchesText
    {
        get
        {
            var search = shownQuery.Search?.Trim();
            var kind = shownQuery.When switch { TripTimeFilter.Upcoming => "upcoming trips", TripTimeFilter.Past => "past trips", _ => "trips" };
            if (!string.IsNullOrEmpty(search)) return $"No {kind} match '{search}'";
            return shownQuery.When == TripTimeFilter.Past ? "No past trips yet" : "No upcoming trips";
        }
    }

    public string NoMatchesHint => !string.IsNullOrWhiteSpace(shownQuery.Search)
        ? "Check the spelling, or search for another destination."
        : shownQuery.When == TripTimeFilter.Past
            ? "Trips show up here once their last day has passed."
            : "Plan a new trip, or look at your past ones.";

    private bool CanRun() => !IsBusy;
    private bool CanLoadMore() => !IsBusy && HasMore;

    // Prices on a trip are converted into the currency this device keeps. It comes from the signed-in account, so on a
    // shared trip each traveller sees their own (Antoine USD, Ricardo LBP), also on a new device or after switching account.
    private async Task SyncPreferredCurrencyAsync()
    {
        if (account is null || preferences is null) return;
        currencySynced = true;
        try { preferences.SetPreferredCurrency((await account.GetAsync()).PreferredCurrency); }
        catch (Exception ex) when (ex is AccountApiException or AuthException or HttpRequestException
            or OperationCanceledException or UnauthorizedSessionException) { currencySynced = false; }
    }

    /// <summary>Loads (or reloads) the first page. The page calls this each time it appears.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) { IsRefreshing = false; return; }
        if (!currencySynced) _ = SyncPreferredCurrencyAsync();
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var query = CurrentQuery(1);
            var page = await api.GetTripsAsync(query, cancellationToken);
            Trips.Clear();
            Append(page.Items, query);
            loadedPages = 1;
            totalCount = page.TotalCount;
            shownQuery = query;
            if (!query.IsFiltered)
            {
                allTripsCount = page.TotalCount;
                upcomingCount = Trips.Count(trip => trip.IsUpcoming);
            }
            HasLoaded = true;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (Exception ex) when (IsExpected(ex)) { ErrorMessage = Describe(ex, "Your trips couldn't be loaded."); }
        finally
        {
            IsBusy = false;
            IsRefreshing = false;
            NotifyListChanged();
        }
        // The search or filter changed while this load was running: show the newest one.
        if (reloadPending)
        {
            reloadPending = false;
            await LoadAsync(cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private async Task LoadMoreAsync(CancellationToken cancellationToken)
    {
        if (IsBusy || !HasMore) return;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var query = shownQuery with { Page = loadedPages + 1 };
            var page = await api.GetTripsAsync(query, cancellationToken);
            // Skip trips already shown, in case one was added since the first page loaded.
            Append(page.Items.Where(item => Trips.All(shown => shown.Id != item.Id)), query);
            loadedPages = page.Page;
            totalCount = page.TotalCount;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (Exception ex) when (IsExpected(ex)) { ErrorMessage = Describe(ex, "More trips couldn't be loaded."); }
        finally
        {
            IsBusy = false;
            NotifyListChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task NewTripAsync()
    {
        if (IsBusy) return;
        await navigation.GoToNewTripAsync();
    }

    /// <summary>The gear in the header: Settings.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task OpenSettingsAsync()
    {
        if (IsBusy) return;
        await navigation.GoToSettingsAsync();
    }

    /// <summary>Opens the Trip page with the trip's days and stops.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task OpenTripAsync(TripCardViewModel? trip)
    {
        if (IsBusy || trip is null) return;
        await navigation.GoToTripAsync(trip.Id);
    }

    // "Join a trip": paste a friend's invite code or link.
    [ObservableProperty]
    private bool isJoinOpen;
    [ObservableProperty]
    private string joinCode = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasJoinError))]
    private string? joinError;
    public bool HasJoinError => !string.IsNullOrWhiteSpace(JoinError);

    [RelayCommand]
    private void OpenJoin()
    {
        JoinCode = "";
        JoinError = null;
        IsJoinOpen = true;
    }

    [RelayCommand]
    private void CloseJoin()
    {
        IsJoinOpen = false;
        JoinError = null;
    }

    /// <summary>Joins the trip of the pasted code and opens it.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task JoinAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        if (TripSharing.ReadCode(JoinCode) is null)
        {
            JoinError = "Paste the invite code (16 letters and numbers) or the whole link your friend sent.";
            return;
        }
        IsBusy = true;
        JoinError = null;
        JoinedTripDto? joined = null;
        try { joined = await api.AcceptInviteAsync(JoinCode, cancellationToken); }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (Exception ex) when (IsExpected(ex)) { JoinError = Describe(ex, "Joining the trip."); }
        finally { IsBusy = false; }
        if (joined is null) return;
        IsJoinOpen = false;
        JoinCode = "";
        await navigation.GoToTripAsync(joined.TripId);
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task DeleteTripAsync(TripCardViewModel? trip)
    {
        if (IsBusy || trip is null) return;
        var confirmed = trip.IsShared
            ? await dialogs.ConfirmAsync("Leave trip?",
                $"You won't see {trip.Destination} ({trip.DateRangeText}) any more. Its owner can invite you again.", "Leave", "Stay")
            : await dialogs.ConfirmAsync("Delete trip?",
                $"{trip.Destination} ({trip.DateRangeText}) and its itinerary will be deleted. This can't be undone.",
                "Delete", "Keep trip");
        if (!confirmed) return;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            // A friend's trip is only left: the owner and the others keep it.
            if (trip.IsShared) await api.RemoveMemberAsync(trip.Id, "me");
            else await api.DeleteTripAsync(trip.Id);
            // A deleted trip reminds about nothing.
            if (reminders is not null)
            {
                try { await reminders.CancelAsync(trip.Id); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
            Trips.Remove(trip);
            totalCount = Math.Max(0, totalCount - 1);
            allTripsCount = Math.Max(0, allTripsCount - 1);
            if (trip.IsUpcoming) upcomingCount = Math.Max(0, upcomingCount - 1);
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (Exception ex) when (IsExpected(ex)) { ErrorMessage = Describe(ex, trip.IsShared ? "You couldn't leave this trip." : "This trip couldn't be deleted."); }
        finally
        {
            IsBusy = false;
            NotifyListChanged();
        }
    }

    /// <summary>Upcoming, Past or All; the list reloads at once.</summary>
    // Concurrent so the chips stay enabled while a list loads: on Windows a disabled Button does not repaint
    // its selected colour. ApplyFiltersAsync already queues a reload when one is running.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectFilterAsync(TripTimeFilter filter)
    {
        if (filter == SelectedFilter) return Task.CompletedTask;
        SelectedFilter = filter;
        return ApplyFiltersAsync();
    }

    /// <summary>Empties the search box and goes back to All trips.</summary>
    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        SelectedFilter = TripTimeFilter.All;
        SearchText = "";
        return ApplyFiltersAsync();
    }

    /// <summary>Reloads the list for the current search and filter now, without waiting for typing to pause.</summary>
    public Task ApplyFiltersAsync()
    {
        searchDelay?.Cancel();
        if (IsBusy)
        {
            reloadPending = true;
            return Task.CompletedTask;
        }
        return LoadAsync(CancellationToken.None);
    }

    // Typing searches again once the user pauses for SearchDelay.
    partial void OnSearchTextChanged(string value) => _ = SearchAfterPauseAsync();

    private async Task SearchAfterPauseAsync()
    {
        searchDelay?.Cancel();
        var pause = searchDelay = new CancellationTokenSource();
        try { await Task.Delay(SearchDelay, clock, pause.Token); }
        catch (OperationCanceledException) { return; }
        if (pause.IsCancellationRequested || (SearchText.Trim() == (shownQuery.Search ?? "").Trim() && HasLoaded)) return;
        await ApplyFiltersAsync();
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SignOutAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = null;
        try { await session.SignOutAsync(); }
        catch (AuthException ex) { ErrorMessage = ex.Message; }
        finally { IsBusy = false; }
    }

    private TripListQuery CurrentQuery(int page)
    {
        var search = SearchText.Trim();
        if (search.Length > TripListFilter.MaximumSearchLength) search = search[..TripListFilter.MaximumSearchLength];
        return new TripListQuery(page, PageSize, search.Length == 0 ? null : search, SelectedFilter, TripRules.LocalToday(clock));
    }

    // Applies the filter here too, so a server that ignores search= still shows only matching trips.
    private void Append(IEnumerable<TripSummaryDto> items, TripListQuery query)
    {
        var today = query.Today ?? TripRules.LocalToday(clock);
        var added = new List<TripCardViewModel>();
        foreach (var item in items.Where(item => TripListFilter.Matches(item, query.Search, query.When, today)))
        {
            var card = new TripCardViewModel(item, today);
            Trips.Add(card);
            added.Add(card);
        }
        PhotosLoad = ShowPhotosAsync(added);
    }

    /// <summary>The destination photos loading for the cards just shown (tests wait for it).</summary>
    public Task PhotosLoad { get; private set; } = Task.CompletedTask;
    private const int PhotoLookupsAtOnce = 4;

    // Each card gets a photo of its destination when there is one; until then, and otherwise, it keeps its stock photo.
    private async Task ShowPhotosAsync(IReadOnlyList<TripCardViewModel> cards)
    {
        if (photos is null || cards.Count == 0) return;
        using var gate = new SemaphoreSlim(PhotoLookupsAtOnce);
        await Task.WhenAll(cards.Select(async card =>
        {
            await gate.WaitAsync();
            try { card.Photo = await photos.FindAsync(card.Destination, card.CountryCode); }
            catch (Exception) { /* A bonus: the stock photo stays. */ }
            finally { gate.Release(); }
        }));
    }

    /// <summary>The photo's credit on a card: opens the photo's page on Wikipedia, as its licence asks.</summary>
    [RelayCommand]
    private async Task OpenPhotoSourceAsync(TripCardViewModel? card)
    {
        if (card?.PhotoSourceUri is not { } page || launcher is null) return;
        try { await launcher.OpenAsync(page); }
        catch (Exception) { /* the credit stays on the card */ }
    }

    private void NotifyListChanged()
    {
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoMatches));
        OnPropertyChanged(nameof(NoMatchesText));
        OnPropertyChanged(nameof(NoMatchesHint));
        OnPropertyChanged(nameof(ShowFilters));
        // A name changed in Settings shows when the page loads again.
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(ShowInitialLoading));
        OnPropertyChanged(nameof(TripCountText));
        OnPropertyChanged(nameof(UpcomingCount));
        LoadMoreCommand.NotifyCanExecuteChanged();
    }

    private static bool IsExpected(Exception ex) =>
        ex is TripsApiException or AuthException or HttpRequestException or OperationCanceledException;

    private static string Describe(Exception ex, string action) => ex switch
    {
        HttpRequestException => "Cannot reach Triply. Check your connection and try again.",
        OperationCanceledException => $"{action} The request timed out. Please try again.",
        _ => ex.Message
    };

    private static string? FirstName(string? displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim().Split(' ', 2)[0];
}
