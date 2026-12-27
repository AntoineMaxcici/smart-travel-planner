using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>One stop card on the Trip page. <paramref name="date"/> is the day it is planned for, if known.</summary>
public sealed class StopCardViewModel(ItineraryStopDto stop, DateOnly? date = null)
{
    public ItineraryStopDto Stop { get; } = stop;
    public DateOnly? Date { get; } = date;
    public int Order => Stop.SortOrder;
    public string Name => Stop.DisplayName;
    public ItineraryTimeSlot TimeSlot => Stop.TimeSlot;
    public string TimeSlotText => Stop.TimeSlot.ToString();

    /// <summary>"09:00 – 10:30", or just the start time, or empty when the plan has no times.</summary>
    public string TimeRangeText => (Stop.StartTimeLocal, Stop.EndTimeLocal) switch
    {
        ({ } start, { } end) => $"{start:HH\\:mm} – {end:HH\\:mm}",
        ({ } start, null) => start.ToString("HH\\:mm", CultureInfo.InvariantCulture),
        _ => ""
    };
    public bool HasTimeRange => TimeRangeText.Length > 0;
    public string Category => string.IsNullOrWhiteSpace(Stop.Category) ? "Place to visit" : Stop.Category.Trim();
    public string Address => string.IsNullOrWhiteSpace(Stop.DisplayAddress) ? "Address not available" : Stop.DisplayAddress.Trim();
    public bool HasAddress => !string.IsNullOrWhiteSpace(Stop.DisplayAddress);
    public string Description => Stop.ShortDescription?.Trim() ?? "";
    public bool HasDescription => !string.IsNullOrWhiteSpace(Stop.ShortDescription);

    /// <summary>
    /// The place's opening hours on the day of the visit, e.g. "Open Tuesday: 9:00 AM – 6:00 PM" or "Closed on Tuesday",
    /// from Google Places. Empty when Places has no hours for it.
    /// </summary>
    public string OpeningHoursText
    {
        get
        {
            var hours = HoursOnTheDay();
            if (hours is null) return "";
            var day = Date!.Value.DayOfWeek;
            return IsClosedOnTheDay ? $"Closed on {day}" : $"Open {day}: {hours}";
        }
    }
    public bool HasOpeningHours => OpeningHoursText.Length > 0;
    /// <summary>True when Google says the place is closed all day on the day of the visit.</summary>
    public bool IsClosedOnTheDay => HoursOnTheDay() is { } hours && hours.Equals("Closed", StringComparison.OrdinalIgnoreCase);

    // Google writes one line per weekday in English: "Tuesday: 9:00 AM – 6:00 PM", "Tuesday: Closed".
    private string? HoursOnTheDay()
    {
        if (Date is not { } date || Stop.OpeningHours is not { Count: > 0 } lines) return null;
        var prefix = date.DayOfWeek + ":";
        var line = lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var hours = line?[prefix.Length..].Trim();
        return string.IsNullOrEmpty(hours) ? null : hours;
    }

    /// <summary>True when the stop has coordinates, so it can be a pin on the trip map.</summary>
    public bool HasLocation => Stop.DisplayLatitude is >= -90 and <= 90 && Stop.DisplayLongitude is >= -180 and <= 180;

    /// <summary>
    /// The stop on Google Maps: the matched place's own link when Places enrichment found one, otherwise a Maps search
    /// (https://developers.google.com/maps/documentation/urls/get-started) for its coordinates, or its name and address.
    /// </summary>
    public Uri MapUri
    {
        get
        {
            if (Uri.TryCreate(Stop.GoogleMapsUri, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps) return link;
            return new Uri("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(Locate(this)));
        }
    }

    /// <summary>How Google Maps finds the stop: "38.7139,-9.1394", or its name and address.</summary>
    internal static string Locate(StopCardViewModel card) => card.HasLocation
        ? string.Create(CultureInfo.InvariantCulture, $"{card.Stop.DisplayLatitude:0.######},{card.Stop.DisplayLongitude:0.######}")
        : string.Join(", ", new[] { card.Stop.DisplayName, card.Stop.DisplayAddress }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>"Free", "$15", "€12.50", "1,500 LBP", or "Cost not available".</summary>
    public string CostText => FormatCost(Stop.EstimatedCost, Stop.CurrencyCode);

    public static string FormatCost(decimal? amount, string? currency)
    {
        if (amount is null) return "Cost not available";
        if (amount == 0) return "Free";
        var number = amount.Value == decimal.Truncate(amount.Value)
            ? amount.Value.ToString("#,0", CultureInfo.CurrentCulture)
            : amount.Value.ToString("#,0.00", CultureInfo.CurrentCulture);
        return currency?.ToUpperInvariant() switch
        {
            null or "" => number,
            "USD" => $"${number}",
            "EUR" => $"€{number}",
            "GBP" => $"£{number}",
            "JPY" => $"¥{number}",
            var code => $"{number} {code}"
        };
    }
}

public sealed record DirectionLeg(string Label, Uri Url);

/// <summary>One day button at the top of the Trip page, with that day's stops.</summary>
public partial class TripDayViewModel(ItineraryDayDto day) : ObservableObject
{
    public ItineraryDayDto Day { get; } = day;
    public int DayNumber => Day.DayNumber;
    public string Label => $"Day {Day.DayNumber}";
    public string DateText => Day.ItineraryDate.ToString("ddd d MMM", CultureInfo.CurrentCulture);
    public string? Theme => string.IsNullOrWhiteSpace(Day.Theme) ? null : Day.Theme.Trim();
    public bool HasTheme => Theme is not null;
    public string? Notes => string.IsNullOrWhiteSpace(Day.Notes) ? null : Day.Notes.Trim();
    public bool HasNotes => Notes is not null;
    public IReadOnlyList<StopCardViewModel> Stops { get; } =
        day.Stops.OrderBy(stop => stop.SortOrder).Select(stop => new StopCardViewModel(stop, day.ItineraryDate)).ToArray();
    public string StopCountText => Stops.Count == 1 ? "1 stop" : $"{Stops.Count} stops";

    /// <summary>The stops' stored costs added up for this day (per currency).</summary>
    public CostTotals Budget { get; } = CostTotals.Of(day.Stops);

    // Mobile browsers support three intermediate waypoints. Adjacent legs share one stop.
    public IReadOnlyList<DirectionLeg> Directions => BuildDirections(Stops);
    public Uri? DirectionsUri => Directions.FirstOrDefault()?.Url;
    public bool HasDirections => Directions.Count > 0;
    public bool RouteTooLong => Stops.Count >= 2 && !HasDirections;

    private static IReadOnlyList<DirectionLeg> BuildDirections(IReadOnlyList<StopCardViewModel> stops)
    {
        var places = stops.Select(StopCardViewModel.Locate).Select(Uri.EscapeDataString).ToArray();
        var legs = new List<DirectionLeg>();
        for (int start = 0, end; start < places.Length - 1; start = end)
        {
            end = Math.Min(start + 4, places.Length - 1);
            while (true)
            {
                var url = $"https://www.google.com/maps/dir/?api=1&origin={places[start]}&destination={places[end]}";
                if (end > start + 1) url += "&waypoints=" + string.Join("%7C", places[(start + 1)..end]);
                if (url.Length <= 2048)
                {
                    var label = start == 0 && end == places.Length - 1
                        ? "Directions for this day" : $"Directions · stops {start + 1}–{end + 1}";
                    legs.Add(new DirectionLeg(label, new Uri(url)));
                    break;
                }
                if (--end == start) return [];
            }
        }
        return legs;
    }

    /// <summary>Total of the stops' known costs, e.g. "About $60 per person". Empty when no stop has a cost.</summary>
    public string CostSummaryText => !Budget.HasPrices ? "" : Budget.IsFree ? "Free day" : $"About {Budget.AmountText} per person";

    /// <summary>The day's line in the budget view: "€45", "$40 + 1,500 LBP", "Free" or "No prices yet".</summary>
    public string BudgetText => Budget.AmountText;
    public string BudgetDetailText => Budget.UnpricedStops == 0 ? StopCountText : $"{StopCountText} · {Budget.UnpricedText}";

    /// <summary>This day's share of the most expensive day (0 to 1), for the bar. 0 when the trip mixes currencies.</summary>
    [ObservableProperty]
    private double budgetShare;

    [ObservableProperty]
    private bool isSelected;

    /// <summary>The day's forecast at the destination, once it is known (up to 16 days ahead).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WeatherText), nameof(HasWeather))]
    private DayWeather? weather;
    public string WeatherText => Weather?.Text ?? "";
    public bool HasWeather => Weather is not null;
}

/// <summary>
/// The Trip page: the trip's header, a button per day and a card per stop of the selected day, with Save.
/// A trip without an itinerary yet (or whose generation failed) can be planned from here, with Retry on failure.
/// </summary>
public partial class TripViewModel(ITripsApi api, INavigationService navigation, IUrlLauncher launcher, TimeProvider clock,
    IWeatherService? weather = null, IShareService? share = null) : ObservableObject
{
    /// <summary>The forecast being loaded for the plan on screen (finished when there is none), so tests can wait for it.</summary>
    public Task WeatherLoad { get; private set; } = Task.CompletedTask;

    public ObservableCollection<TripDayViewModel> Days { get; } = [];

    /// <summary>Set by the page from the route's id before <see cref="LoadCommand"/> runs.</summary>
    public int TripId { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title), nameof(ShowLoading), nameof(ShowNoItinerary)),
     NotifyCanExecuteChangedFor(nameof(GenerateCommand), nameof(EditCommand))]
    private TripCardViewModel? header;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Stops), nameof(HasSelectedDay))]
    private TripDayViewModel? selectedDay;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowLoading), nameof(ShowContent), nameof(ShowNoItinerary))]
    private bool isLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLoadError), nameof(ShowContent), nameof(ShowNoItinerary), nameof(ShowLoading))]
    private string? loadError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasItinerary), nameof(ShowContent), nameof(ShowNoItinerary), nameof(SaveButtonText), nameof(SavedStateText), nameof(IsSaved)),
     NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private TripItineraryDto? itinerary;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveButtonText), nameof(IsNotSaving)),
     NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(EditCommand))]
    private bool isSaving;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSaveError))]
    private string? saveError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSaveMessage))]
    private string? saveMessage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowNoItinerary), nameof(ShowGenerateButton)),
     NotifyCanExecuteChangedFor(nameof(GenerateCommand), nameof(SaveCommand), nameof(EditCommand))]
    private bool isGenerating;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGenerationError), nameof(ShowGenerateButton))]
    private string? generationError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMapError))]
    private string? mapError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBudget), nameof(TripBudgetText), nameof(TripBudgetDetailText), nameof(HasTripBudgetDetail),
     nameof(BudgetNoteText), nameof(HasBudgetNote), nameof(ShowBudgetBars))]
    private CostTotals tripBudget = CostTotals.Empty;

    public string Title => Header?.Destination ?? "Trip";
    public IReadOnlyList<StopCardViewModel> Stops => SelectedDay?.Stops ?? [];
    public bool HasSelectedDay => SelectedDay is not null;
    public bool HasItinerary => Itinerary is not null;
    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);
    public bool ShowLoading => IsLoading && Header is null && !HasLoadError;
    public bool ShowContent => !IsLoading && !HasLoadError && HasItinerary;
    public bool ShowNoItinerary => !IsLoading && !HasLoadError && Header is not null && !HasItinerary;
    public bool ShowGenerateButton => !IsGenerating && !HasGenerationError;
    public bool HasGenerationError => !string.IsNullOrWhiteSpace(GenerationError);
    public bool HasSaveError => !string.IsNullOrWhiteSpace(SaveError);
    public bool HasSaveMessage => !string.IsNullOrWhiteSpace(SaveMessage);
    public bool HasMapError => !string.IsNullOrWhiteSpace(MapError);
    public bool IsNotSaving => !IsSaving;
    public bool IsSaved => Itinerary?.IsSaved == true;
    public string SaveButtonText => IsSaving ? "Saving…" : IsSaved ? "Saved" : "Save trip";
    public string SavedStateText => IsSaved ? "Saved to your trips" : "Draft: save it to keep this plan";

    // Per-day budget view: the costs already stored on each stop, added up per day and for the whole trip.
    public bool HasBudget => TripBudget.HasPrices;
    public string TripBudgetText => !HasBudget ? "No prices in this plan yet"
        : TripBudget.IsFree ? "Free trip" : $"About {TripBudget.AmountText} per person";
    public string TripBudgetDetailText
    {
        get
        {
            if (!HasBudget || TripBudget.IsFree || Days.Count == 0) return "";
            if (TripBudget.SingleCurrency is not { } total) return "Prices use more than one currency, so they are added up separately.";
            var average = decimal.Round(total.Amount / Days.Count, total.Amount / Days.Count >= 10 ? 0 : 2);
            return Days.Count == 1 ? "" : $"Around {StopCardViewModel.FormatCost(average, total.CurrencyCode)} a day on average";
        }
    }
    public bool HasTripBudgetDetail => TripBudgetDetailText.Length > 0;
    public string BudgetNoteText => TripBudget.UnpricedStops switch
    {
        0 => "",
        1 => "1 stop in this trip has no price, so the real total may be higher.",
        var count => $"{count} stops in this trip have no price, so the real total may be higher."
    };
    public bool HasBudgetNote => BudgetNoteText.Length > 0;
    public bool ShowBudgetBars => TripBudget.SingleCurrency is { Amount: > 0 };

    private DateOnly Today => TripRules.LocalToday(clock);

    /// <summary>Loads the trip and its current itinerary. Also the Retry button when loading failed.</summary>
    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoading) return;
        IsLoading = true;
        LoadError = null;
        try
        {
            var trip = await api.GetTripAsync(TripId, cancellationToken);
            Header = new TripCardViewModel(ToSummary(trip), Today);
            ShowItinerary(await api.GetItineraryAsync(TripId, cancellationToken));
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (IsExpected(ex)) { LoadError = Describe(ex, "Loading this trip"); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private void SelectDay(TripDayViewModel? day)
    {
        if (day is null) return;
        foreach (var other in Days) other.IsSelected = ReferenceEquals(other, day);
        SelectedDay = day;
    }

    private bool CanSave() => HasItinerary && !IsSaved && !IsSaving && !IsGenerating;

    /// <summary>Keeps the generated plan: the draft becomes a saved itinerary.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (!CanSave()) return;
        IsSaving = true;
        SaveError = null;
        SaveMessage = null;
        try
        {
            var saved = await api.SaveItineraryAsync(TripId, cancellationToken);
            // Keep the selected day: saving doesn't change the plan.
            Itinerary = saved;
            OnPropertyChanged(nameof(IsSaved));
            SaveMessage = "Trip saved. You'll find it in My Trips.";
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { SaveError = Describe(ex, "Saving"); }
        finally
        {
            IsSaving = false;
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanGenerate() => !IsGenerating && Header is not null;

    /// <summary>Plans a trip that has no itinerary yet. Also the Retry button after a failed generation.</summary>
    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task GenerateAsync(CancellationToken cancellationToken)
    {
        if (!CanGenerate()) return;
        IsGenerating = true;
        GenerationError = null;
        try
        {
            await api.GenerateItineraryAsync(TripId, cancellationToken);
            // Reload so the header status and the draft come from the server.
            var trip = await api.GetTripAsync(TripId, cancellationToken);
            Header = new TripCardViewModel(ToSummary(trip), Today);
            ShowItinerary(await api.GetItineraryAsync(TripId, cancellationToken));
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { GenerationError = Describe(ex, "Planning your trip"); }
        finally { IsGenerating = false; }
    }

    [RelayCommand]
    private Task BackAsync() => navigation.GoBackAsync();

    private bool CanEditTrip() => Header is not null && !IsGenerating && !IsSaving;

    /// <summary>Opens Edit Trip. The page reloads this trip when it appears again.</summary>
    [RelayCommand(CanExecute = nameof(CanEditTrip))]
    private Task EditAsync() => CanEditTrip() ? navigation.GoToEditTripAsync(TripId) : Task.CompletedTask;

    /// <summary>Opens the stop in Google Maps (the Maps app or the browser).</summary>
    [RelayCommand]
    private async Task OpenMapAsync(StopCardViewModel? stop)
    {
        if (stop is null) return;
        MapError = null;
        bool opened;
        try { opened = await launcher.OpenAsync(stop.MapUri); }
        catch (Exception) { opened = false; }
        if (!opened) MapError = $"Google Maps couldn't be opened for {stop.Name} on this device.";
    }

    /// <summary>Opens the map with every stop of the trip.</summary>
    [RelayCommand]
    private Task OpenTripMapAsync() => HasItinerary ? navigation.GoToTripMapAsync(TripId) : Task.CompletedTask;

    /// <summary>Opens Google Maps with directions through the selected day's stops.</summary>
    [RelayCommand]
    private async Task OpenDirectionsAsync(DirectionLeg? leg)
    {
        var day = SelectedDay;
        if (day is null || (leg is not null && !day.Directions.Contains(leg))) return;
        if ((leg?.Url ?? day.DirectionsUri) is not { } directions) return;
        MapError = null;
        bool opened;
        try { opened = await launcher.OpenAsync(directions); }
        catch (Exception) { opened = false; }
        if (!opened) MapError = $"Google Maps couldn't be opened for {day.Label} on this device.";
    }

    private bool MatchesCurrentTrip => Header is { Trip: var trip } && Itinerary is { } plan
        && trip.Status is not (TripStatusDto.Failed or TripStatusDto.Generating)
        && string.Equals(plan.PlannedDestination, trip.DestinationName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(plan.PlannedCountryCode, trip.DestinationCountryCode, StringComparison.OrdinalIgnoreCase)
        && plan.Days.Count == Header.Days && Days.Count == Header.Days
        && Days.Select(d => d.Day.ItineraryDate).SequenceEqual(
            Enumerable.Range(0, Header.Days).Select(offset => trip.StartDate.AddDays(offset)));

    /// <summary>The whole plan as plain text, for the share sheet. Empty without a plan.</summary>
    public string ShareText
    {
        get
        {
            if (!MatchesCurrentTrip || Header is null) return "";
            var text = new System.Text.StringBuilder();
            text.AppendLine($"{Header.Destination} · {Header.DateRangeText} ({Header.DurationText})");
            foreach (var day in Days)
            {
                text.AppendLine();
                text.AppendLine(day.HasTheme ? $"{day.Label}, {day.DateText}: {day.Theme}" : $"{day.Label}, {day.DateText}");
                if (day.HasWeather) text.AppendLine($"  Weather: {day.WeatherText}");
                foreach (var stop in day.Stops)
                {
                    var line = new System.Text.StringBuilder("  ");
                    if (stop.HasTimeRange) line.Append(stop.TimeRangeText).Append("  ");
                    line.Append(stop.Name).Append(" (").Append(stop.Category).Append(')');
                    if (stop.HasAddress) line.Append(", ").Append(stop.Address);
                    if (stop.Stop.EstimatedCost is not null) line.Append(". ").Append(stop.CostText);
                    text.AppendLine(line.ToString());
                }
                if (day.CostSummaryText.Length > 0) text.AppendLine($"  {day.CostSummaryText}");
            }
            if (HasBudget)
            {
                text.AppendLine();
                text.AppendLine($"Budget: {TripBudgetText}");
                if (HasTripBudgetDetail) text.AppendLine(TripBudgetDetailText);
            }
            text.AppendLine();
            if (Days.Any(day => day.HasWeather))
                text.AppendLine("Weather by Open-Meteo (rounded, CC BY 4.0) https://open-meteo.com/en/licence");
            text.Append("Planned with Triply. AI suggestions: check opening hours, prices and bookings before you go.");
            return text.ToString();
        }
    }

    /// <summary>Opens the device's share sheet with the plan as text.</summary>
    [RelayCommand]
    private async Task ShareAsync()
    {
        if (share is null || Itinerary is null) return;
        if (ShareText is not { Length: > 0 } text)
        {
            MapError = "This plan may be out of date. Regenerate it before sharing.";
            return;
        }
        MapError = null;
        bool shared;
        try { shared = await share.ShareTextAsync($"{Title} trip plan", text); }
        catch (Exception) { shared = false; }
        if (!shared) MapError = "Sharing isn't available on this device.";
    }

    /// <summary>Opens Plan history, where an earlier version of the plan can be restored.</summary>
    [RelayCommand]
    private Task OpenVersionsAsync() => HasItinerary ? navigation.GoToTripVersionsAsync(TripId) : Task.CompletedTask;

    private void ShowItinerary(TripItineraryDto? value)
    {
        var previousDay = SelectedDay?.DayNumber;
        Days.Clear();
        SelectedDay = null;
        Itinerary = value;
        OnPropertyChanged(nameof(IsSaved));
        SaveCommand.NotifyCanExecuteChanged();
        if (value is null) { TripBudget = CostTotals.Empty; BudgetCategories = []; return; }
        foreach (var day in value.Days.OrderBy(d => d.DayNumber)) Days.Add(new TripDayViewModel(day));
        UpdateBudget();
        SelectDay(Days.FirstOrDefault(d => d.DayNumber == previousDay) ?? Days.FirstOrDefault());
        WeatherLoad = LoadWeatherAsync(value, value.PlannedDestination ?? Header?.Destination);
    }

    // The forecast is a bonus: without a connection, or for a trip more than 16 days away, the days simply show none.
    private async Task LoadWeatherAsync(TripItineraryDto plan, string? destination)
    {
        if (weather is null || plan.Days.Count == 0) return;
        // Forecast at the first located stop of each day, never between two distant cities.
        var groups = Days.GroupBy(day => day.Stops.FirstOrDefault(s => s.HasLocation)?.Stop is { } stop
            ? (stop.DisplayLatitude!.Value, stop.DisplayLongitude!.Value) : ((double, double)?)null).ToArray();
        foreach (var group in groups)
        {
            if (!ReferenceEquals(Itinerary, plan)) return;
            try
            {
                var location = group.Key ?? (destination is null ? null : await weather.FindAsync(destination));
                if (location is not { } where) continue;
                var forecast = await weather.GetForecastAsync(where.Item1, where.Item2,
                    group.Min(d => d.Day.ItineraryDate), group.Max(d => d.Day.ItineraryDate));
                if (!ReferenceEquals(Itinerary, plan)) return;
                foreach (var day in group) day.Weather = forecast.FirstOrDefault(f => f.Date == day.Day.ItineraryDate);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or NotSupportedException)
            {
                // A missing forecast for one city shouldn't hide another city's weather.
            }
        }
    }

    [RelayCommand]
    private async Task OpenWeatherSourceAsync()
    {
        try { if (await launcher.OpenAsync(new Uri("https://open-meteo.com/en/licence"))) return; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        MapError = "Couldn't open the Open-Meteo licence.";
    }

    private void UpdateBudget()
    {
        TripBudget = CostTotals.Sum(Days.Select(day => day.Budget));
        // Bars compare days only when every price is in one currency; amounts in different currencies can't be compared.
        var max = TripBudget.SingleCurrency is not null ? Days.Max(day => day.Budget.SingleCurrency?.Amount ?? 0) : 0;
        foreach (var day in Days)
            day.BudgetShare = max > 0 ? (double)((day.Budget.SingleCurrency?.Amount ?? 0) / max) : 0;
        BudgetCategories = TripBudget.SingleCurrency is { Amount: > 0 } single
            ? BudgetLineViewModel.ByCategory(Days.SelectMany(day => day.Day.Stops), single) : [];
    }

    /// <summary>The trip's biggest kinds of stop, shown under the days in the budget card. Empty for mixed currencies.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBudgetCategories))]
    private IReadOnlyList<BudgetLineViewModel> budgetCategories = [];
    public bool HasBudgetCategories => BudgetCategories.Count > 1;

    private static TripSummaryDto ToSummary(TripDetailDto trip) => new()
    {
        Id = trip.Id,
        DestinationName = trip.DestinationName,
        DestinationCountryCode = trip.DestinationCountryCode,
        StartDate = trip.StartDate,
        EndDate = trip.EndDate,
        BudgetLevel = trip.BudgetLevel,
        Status = trip.Status,
        Interests = trip.Interests.Select(i => i.Name).ToList(),
        UpdatedAtUtc = trip.UpdatedAtUtc
    };

    internal static bool IsExpected(Exception ex) =>
        ex is TripsApiException or HttpRequestException or OperationCanceledException;

    internal static string Describe(Exception ex, string action) => ex switch
    {
        TripsApiException api => api.Message,
        HttpRequestException => "Cannot reach Triply. Check your connection and try again.",
        _ => $"{action} took too long. Please try again."
    };
}

/// <summary>One line of the budget's breakdown: a kind of stop and what it adds up to, e.g. "Museum", "$36".</summary>
public sealed record BudgetLineViewModel(string Label, string AmountText, double Share)
{
    private const int MostLines = 4;

    /// <summary>
    /// The three biggest kinds of stop (by the stop's category, ignoring case) and "Everything else", for a trip whose
    /// prices all use one currency. Free and unpriced stops add nothing.
    /// </summary>
    public static IReadOnlyList<BudgetLineViewModel> ByCategory(IEnumerable<ItineraryStopDto> stops, CurrencyTotal total)
    {
        if (total.Amount <= 0) return [];
        var groups = stops.Where(s => s.EstimatedCost > 0)
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Category) ? "Other" : s.Category.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Label: g.First().Category?.Trim() is { Length: > 0 } name ? name : "Other", Amount: g.Sum(s => s.EstimatedCost!.Value)))
            .OrderByDescending(g => g.Amount).ThenBy(g => g.Label, StringComparer.CurrentCulture).ToList();
        if (groups.Count > MostLines)
        {
            var rest = groups.Skip(MostLines - 1).Sum(g => g.Amount);
            groups = [.. groups.Take(MostLines - 1), ("Everything else", rest)];
        }
        return groups.Select(g => new BudgetLineViewModel(g.Label, StopCardViewModel.FormatCost(g.Amount, total.CurrencyCode),
            (double)(g.Amount / total.Amount))).ToList();
    }
}
