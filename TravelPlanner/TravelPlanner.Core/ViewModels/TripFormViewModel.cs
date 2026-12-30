using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>A choice in the budget picker.</summary>
public sealed record BudgetOption(TripBudgetLevel Level, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One selectable interest chip on the New Trip and Edit Trip pages.</summary>
public partial class InterestChipViewModel(InterestDto interest) : ObservableObject
{
    public InterestDto Interest { get; } = interest;
    public int Id => Interest.Id;
    public string Name => Interest.Name;
    public string? Description => Interest.Description;
    [ObservableProperty]
    private bool isSelected;
}

/// <summary>
/// The trip form shared by New Trip and Edit Trip: destination, dates, interest chips from /api/interests and budget,
/// with the API's rules checked before sending.
/// </summary>
public abstract partial class TripFormViewModel : ObservableObject
{
    public static readonly IReadOnlyList<BudgetOption> BudgetOptions =
    [
        new(TripBudgetLevel.Low, "$ Budget: hostels, street food, free sights"),
        new(TripBudgetLevel.Medium, "$$ Comfort: mid-range hotels and restaurants"),
        new(TripBudgetLevel.High, "$$$ Premium: top hotels and experiences")
    ];

    protected readonly ITripsApi Api;
    protected readonly INavigationService Navigation;
    protected readonly TimeProvider Clock;

    private readonly IDestinationSearch? destinationSearch;
    private readonly IStaySearch? staySearch;

    protected TripFormViewModel(ITripsApi api, INavigationService navigation, TimeProvider clock, IDestinationSearch? destinationSearch = null,
        IStaySearch? staySearch = null)
    {
        Api = api;
        Navigation = navigation;
        Clock = clock;
        this.destinationSearch = destinationSearch;
        this.staySearch = staySearch;
        var today = Today.ToDateTime(TimeOnly.MinValue);
        startDate = today.AddDays(7);
        endDate = today.AddDays(10);
        selectedBudget = BudgetOptions[1];
    }

    public ObservableCollection<InterestChipViewModel> Interests { get; } = [];
    public IReadOnlyList<BudgetOption> Budgets => BudgetOptions;
    protected DateOnly Today => TripRules.LocalToday(Clock);

    /// <summary>The earliest date the pickers allow: the API rejects trips that start in the past.</summary>
    public virtual DateTime MinimumDate => Today.ToDateTime(TimeOnly.MinValue);
    public DateTime MaximumEndDate => StartDate.Date.AddDays(TripInput.MaximumDays - 1);

    [ObservableProperty]
    private string destination = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DurationText), nameof(MaximumEndDate))]
    private DateTime startDate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DurationText))]
    private DateTime endDate;
    [ObservableProperty]
    private BudgetOption? selectedBudget;
    /// <summary>"Where are you staying?": a hotel's name or an address. Optional.</summary>
    [ObservableProperty]
    private string stayAddress = "";
    /// <summary>Arrival on the first day, as "14:30", or <see cref="NoTime"/>.</summary>
    [ObservableProperty]
    private string arrivalChoice = NoTime;
    /// <summary>Departure on the last day, as "18:00", or <see cref="NoTime"/>.</summary>
    [ObservableProperty]
    private string departureChoice = NoTime;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNotBusy), nameof(CanEdit)),
     NotifyCanExecuteChangedFor(nameof(LoadInterestsCommand))]
    private bool isBusy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowInterestsLoading))]
    private bool isLoadingInterests;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasInterestsError))]
    private string? interestsError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;
    // The + chip: a box to type an interest of the user's own.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowAddInterestButton))]
    private bool isAddingInterest;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddInterestCommand))]
    private string newInterestName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAddInterestError))]
    private string? addInterestError;

    public const string NoTime = "Not set";
    /// <summary>The arrival and departure dropdowns: "Not set", then every half hour.</summary>
    public static IReadOnlyList<string> TravelTimeChoices { get; } =
        [NoTime, .. Enumerable.Range(0, 48).Select(i => TimeOnly.MinValue.AddMinutes(i * 30).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture))];
    public IReadOnlyList<string> TimeChoices => TravelTimeChoices;

    protected static TimeOnly? ReadChoice(string? choice) =>
        TimeOnly.TryParseExact(choice, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time) ? time : null;
    protected static string ToChoice(TimeOnly? time) => time is { } t
        ? TimeOnly.MinValue.AddMinutes(Math.Round(t.ToTimeSpan().TotalMinutes / 30) * 30 % 1440).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
        : NoTime;

    /// <summary>"Places you want to go": the planner fits each one into a day.</summary>
    public ObservableCollection<string> MustSeePlaces { get; } = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddMustSeeCommand))]
    private string newMustSee = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMustSeeError))]
    private string? mustSeeError;
    public bool HasMustSeeError => !string.IsNullOrWhiteSpace(MustSeeError);
    public bool HasMustSeePlaces => MustSeePlaces.Count > 0;

    private bool CanAddMustSee() => NewMustSee.Trim().Length >= 2;

    [RelayCommand(CanExecute = nameof(CanAddMustSee))]
    private void AddMustSee()
    {
        if (!CanEdit) return;
        var place = string.Join(' ', NewMustSee.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (place.Length < 2) return;
        if (place.Length > StayRules.MaximumMustSeeLength) { MustSeeError = $"Keep each place to {StayRules.MaximumMustSeeLength} characters."; return; }
        if (MustSeePlaces.Count >= StayRules.MaximumMustSeePlaces) { MustSeeError = $"Add at most {StayRules.MaximumMustSeePlaces} places you want to go."; return; }
        MustSeeError = null;
        if (!MustSeePlaces.Contains(place, StringComparer.OrdinalIgnoreCase)) MustSeePlaces.Add(place);
        NewMustSee = "";
        OnPropertyChanged(nameof(HasMustSeePlaces));
    }

    [RelayCommand]
    private void RemoveMustSee(string? place)
    {
        if (place is null || !CanEdit) return;
        MustSeePlaces.Remove(place);
        MustSeeError = null;
        OnPropertyChanged(nameof(HasMustSeePlaces));
    }

    /// <summary>Fills the list from a saved trip (Edit Trip).</summary>
    protected void ShowMustSeePlaces(IEnumerable<string> places)
    {
        MustSeePlaces.Clear();
        foreach (var place in StayRules.CleanPlaces(places)) MustSeePlaces.Add(place);
        OnPropertyChanged(nameof(HasMustSeePlaces));
    }

    public bool IsNotBusy => !IsBusy;
    /// <summary>True while the inputs can change. Pages bind the inputs' IsEnabled to it.</summary>
    public virtual bool CanEdit => !IsBusy;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasInterestsError => !string.IsNullOrWhiteSpace(InterestsError);
    public bool ShowInterestsLoading => IsLoadingInterests && Interests.Count == 0;
    public bool ShowAddInterestButton => !IsAddingInterest;
    public bool HasAddInterestError => !string.IsNullOrWhiteSpace(AddInterestError);
    public int SelectedInterestCount => Interests.Count(chip => chip.IsSelected);
    public string SelectedInterestsText => SelectedInterestCount switch
    {
        0 => "Pick at least one",
        1 => "1 selected",
        var count => $"{count} selected"
    };

    public string DurationText
    {
        get
        {
            var days = (EndDate.Date - StartDate.Date).Days + 1;
            return days < 1 ? "End date is before the start date" : days == 1 ? "1 day" : $"{days} days";
        }
    }

    /// <summary>Called when anything that commands depend on changes (busy state, destination, interests).</summary>
    protected virtual void OnFormStateChanged() { }

    /// <summary>Called once the interest chips exist, e.g. to select the trip's current interests.</summary>
    protected virtual void OnInterestsLoaded() { }

    partial void OnDestinationChanged(string value)
    {
        OnFormStateChanged();
        if (isSettingDestination) return;
        // The country belongs to the place that was picked or loaded; typing another name drops it.
        if (!string.Equals(value.Trim(), countryCodeFor, StringComparison.OrdinalIgnoreCase)) destinationCountryCode = null;
        SuggestionsLoad = SuggestAsync(value);
    }

    // "Where to?" suggestions, from Open-Meteo's place search as the traveller types.
    public ObservableCollection<DestinationSuggestion> Suggestions { get; } = [];
    public bool HasSuggestions => Suggestions.Count > 0;
    /// <summary>The search running for the latest text, so tests can wait for it.</summary>
    public Task SuggestionsLoad { get; private set; } = Task.CompletedTask;
    /// <summary>How long typing has to pause before searching, so each key press doesn't send a request.</summary>
    public static readonly TimeSpan SuggestionDelay = TimeSpan.FromMilliseconds(250);
    private CancellationTokenSource? suggestionSearch;
    private bool isSettingDestination;
    private string? destinationCountryCode;
    private string? countryCodeFor;

    private async Task SuggestAsync(string text)
    {
        suggestionSearch?.Cancel();
        suggestionSearch?.Dispose();
        suggestionSearch = null;
        var query = text.Trim();
        if (destinationSearch is null || query.Length < IDestinationSearch.MinimumLength || !CanEdit)
        {
            ClearSuggestions();
            return;
        }
        var search = suggestionSearch = new CancellationTokenSource();
        try
        {
            await Task.Delay(SuggestionDelay, Clock, search.Token);
            var found = await destinationSearch.SuggestAsync(query, search.Token);
            if (search.IsCancellationRequested || Destination.Trim() != query) return;
            Suggestions.Clear();
            // A suggestion that is exactly what was typed (and already picked) has nothing to add.
            foreach (var place in found.Where(p => !(p.Name.Equals(query, StringComparison.OrdinalIgnoreCase)
                                                     && p.CountryCode == destinationCountryCode && destinationCountryCode is not null)))
                Suggestions.Add(place);
            OnPropertyChanged(nameof(HasSuggestions));
        }
        catch (OperationCanceledException) { /* Newer text replaced this search. */ }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException) { ClearSuggestions(); }
    }

    /// <summary>A tap on a suggestion, or Tab/Enter for the first one: fills in the place and its country.</summary>
    [RelayCommand]
    private void PickSuggestion(DestinationSuggestion? place)
    {
        if (place is null || !CanEdit) return;
        // "Paris" alone is the one in France; another Paris on the list keeps its region: "Paris, Texas".
        var name = Suggestions.FirstOrDefault(other => other.Name.Equals(place.Name, StringComparison.OrdinalIgnoreCase)) != place
                   && !string.IsNullOrWhiteSpace(place.Region)
            ? $"{place.Name}, {place.Region}" : place.Name;
        ShowDestination(name, place.CountryCode);
        ClearSuggestions();
    }

    /// <returns>True when there was a suggestion to take.</returns>
    public bool AcceptFirstSuggestion()
    {
        if (!HasSuggestions) return false;
        PickSuggestionCommand.Execute(Suggestions[0]);
        return true;
    }

    [RelayCommand]
    private void ClearSuggestions()
    {
        suggestionSearch?.Cancel();
        if (Suggestions.Count == 0) return;
        Suggestions.Clear();
        OnPropertyChanged(nameof(HasSuggestions));
    }

    /// <summary>Sets the destination without searching: a picked suggestion, or the trip being edited.</summary>
    protected void ShowDestination(string name, string? countryCode)
    {
        isSettingDestination = true;
        try { Destination = name; }
        finally { isSettingDestination = false; }
        destinationCountryCode = countryCode is { Length: 2 } ? countryCode.ToUpperInvariant() : null;
        countryCodeFor = destinationCountryCode is null ? null : name.Trim();
    }
    partial void OnIsBusyChanged(bool value) => OnFormStateChanged();

    // Keeps the range valid while the user moves the start date.
    partial void OnStartDateChanged(DateTime value)
    {
        if (EndDate.Date < value.Date) EndDate = value.Date;
        else if ((EndDate.Date - value.Date).Days >= TripInput.MaximumDays) EndDate = value.Date.AddDays(TripInput.MaximumDays - 1);
    }

    private bool CanLoadInterests() => !IsBusy && !IsLoadingInterests;

    /// <summary>Loads the interest chips from /api/interests. The page calls this when it appears; it is also the retry button.</summary>
    [RelayCommand(CanExecute = nameof(CanLoadInterests))]
    private async Task LoadInterestsAsync(CancellationToken cancellationToken)
    {
        if (IsLoadingInterests || Interests.Count > 0) return;
        IsLoadingInterests = true;
        InterestsError = null;
        LoadInterestsCommand.NotifyCanExecuteChanged();
        try
        {
            foreach (var interest in await Api.GetInterestsAsync(cancellationToken))
                Interests.Add(new InterestChipViewModel(interest));
            if (Interests.Count == 0) InterestsError = "No interests are available yet.";
            else OnInterestsLoaded();
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (TripsApiException ex) { InterestsError = ex.Message; }
        catch (HttpRequestException) { InterestsError = "Cannot reach Triply. Check your connection and try again."; }
        catch (OperationCanceledException) { InterestsError = "Loading interests timed out. Please try again."; }
        finally
        {
            IsLoadingInterests = false;
            LoadInterestsCommand.NotifyCanExecuteChanged();
            OnFormStateChanged();
            OnPropertyChanged(nameof(ShowInterestsLoading));
            OnPropertyChanged(nameof(SelectedInterestCount));
            OnPropertyChanged(nameof(SelectedInterestsText));
        }
    }

    [RelayCommand]
    private void ToggleInterest(InterestChipViewModel? chip)
    {
        if (chip is null || !CanEdit) return;
        if (!chip.IsSelected && SelectedInterestCount >= TripRequest.MaximumInterests)
        {
            ErrorMessage = $"Choose at most {TripRequest.MaximumInterests} interests.";
            return;
        }
        chip.IsSelected = !chip.IsSelected;
        if (ErrorMessage?.StartsWith("Choose ", StringComparison.Ordinal) == true) ErrorMessage = null;
        OnPropertyChanged(nameof(SelectedInterestCount));
        OnPropertyChanged(nameof(SelectedInterestsText));
    }

    /// <summary>The + chip: opens the box to type an interest of the user's own.</summary>
    [RelayCommand]
    private void StartAddingInterest()
    {
        if (!CanEdit) return;
        NewInterestName = "";
        AddInterestError = null;
        IsAddingInterest = true;
    }

    [RelayCommand]
    private void CancelAddingInterest()
    {
        IsAddingInterest = false;
        NewInterestName = "";
        AddInterestError = null;
    }

    private bool CanAddInterest() => NewInterestName.Trim().Length >= 2;

    /// <summary>
    /// Saves the typed interest to the user's own list (so it's there for the next trip too) and selects it.
    /// A name that already exists just selects that chip.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddInterest))]
    private async Task AddInterestAsync(CancellationToken cancellationToken)
    {
        var name = string.Join(' ', NewInterestName.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (!CanEdit || name.Length < 2) return;
        if (name.Length > InterestRequest.MaximumLength)
        {
            AddInterestError = $"Keep it to {InterestRequest.MaximumLength} characters.";
            return;
        }
        AddInterestError = null;
        try
        {
            var interest = await Api.AddInterestAsync(name, cancellationToken);
            var chip = Interests.FirstOrDefault(c => c.Id == interest.Id);
            if (chip is null)
            {
                chip = new InterestChipViewModel(interest);
                Interests.Add(chip);
            }
            if (!chip.IsSelected) ToggleInterest(chip);
            IsAddingInterest = false;
            NewInterestName = "";
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or OperationCanceledException)
        {
            AddInterestError = Describe(ex, "Adding the interest took too long. Please try again.");
        }
        finally { OnFormStateChanged(); }
    }

    /// <summary>The request the form describes now.</summary>
    protected TripRequest BuildRequest() => new()
    {
        DestinationName = Destination.Trim(),
        DestinationCountryCode = destinationCountryCode,
        StartDate = DateOnly.FromDateTime(StartDate),
        EndDate = DateOnly.FromDateTime(EndDate),
        BudgetLevel = SelectedBudget?.Level ?? TripBudgetLevel.Medium,
        InterestIds = Interests.Where(chip => chip.IsSelected).Select(chip => chip.Id).ToArray(),
        StayAddress = string.IsNullOrWhiteSpace(StayAddress) ? null : string.Join(' ', StayAddress.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
        ArrivalTimeLocal = ReadChoice(ArrivalChoice),
        DepartureTimeLocal = ReadChoice(DepartureChoice),
        // A name typed but not added with + still counts: nobody expects it to be dropped.
        MustSeePlaces = StayRules.CleanPlaces(MustSeePlaces.Append(NewMustSee))
    };

    /// <summary>
    /// The same rules the API applies, checked first so the user gets an answer without a round trip. Returns the
    /// first problem, or null. <paramref name="checkPastStart"/> is false when an edit keeps an already-started trip's date.
    /// </summary>
    protected string? Validate(TripRequest request, bool checkPastStart)
    {
        if (checkPastStart && TripRules.StartsInThePast(request.StartDate, Clock)) return TripRules.PastStartMessage;
        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true)) return null;
        return results.Select(result => result.ErrorMessage).FirstOrDefault(message => !string.IsNullOrWhiteSpace(message))
            ?? "Check the trip details and try again.";
    }

    /// <summary>A safe message for an expected failure.</summary>
    protected static string Describe(Exception ex, string timedOut) => ex switch
    {
        TripsApiException api => api.Message,
        HttpRequestException => "Cannot reach Triply. Check your connection and try again.",
        _ => timedOut
    };
}
