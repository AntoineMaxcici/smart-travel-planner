using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>One stop card on the Trip page. <paramref name="date"/> is the day it is planned for, if known.</summary>
public sealed partial class StopCardViewModel(ItineraryStopDto stop, DateOnly? date = null) : ObservableObject
{
    /// <summary>The weather in this stop's part of the day (only for today and the next two days), once known.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SlotWeatherText), nameof(HasSlotWeather), nameof(SlotRainLikely))]
    private PartWeather? slotWeather;
    /// <summary>True while this card shows its edit panel (times, cost, note).</summary>
    [ObservableProperty]
    private bool isEditing;
    public string? UserNote => string.IsNullOrWhiteSpace(Stop.UserNote) ? null : Stop.UserNote.Trim();
    public bool HasUserNote => UserNote is not null;

    /// <summary>The place's free Wikipedia photo; only Wikimedia's own https image server is shown.</summary>
    public string? PhotoUrl => Uri.TryCreate(Stop.PhotoUrl, UriKind.Absolute, out var photo) && photo.Scheme == Uri.UriSchemeHttps
                               && WikimediaPhotos.IsAllowed(photo) ? photo.AbsoluteUri : null;
    public bool HasPhoto => PhotoUrl is not null && !string.IsNullOrWhiteSpace(Stop.PhotoCredit);
    public string PhotoCredit => Stop.PhotoCredit ?? "";
    public Uri? PhotoSourceUri => Uri.TryCreate(Stop.PhotoSourceUrl, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps
                                  && page.Host.EndsWith("wikipedia.org", StringComparison.Ordinal) ? page : null;

    /// <summary>
    /// Realistic days: how to get here from the previous stop, from both places' real positions:
    /// "12 min walk · 0.9 km" or "About 25 min by public transport · 6.1 km". Empty for the day's first stop.
    /// </summary>
    public string TravelText { get; internal set; } = "";
    public bool HasTravelText => TravelText.Length > 0;

    /// <summary>Group votes on this stop: how many want it, how many don't, and the signed-in person's own vote.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VoteText), nameof(HasVotes))]
    private int votesUp;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VoteText), nameof(HasVotes))]
    private int votesDown;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsVotedUp), nameof(IsVotedDown))]
    private int myVote;
    public bool IsVotedUp => MyVote > 0;
    public bool IsVotedDown => MyVote < 0;
    public bool HasVotes => VotesUp + VotesDown > 0;
    /// <summary>"👍 2 · 👎 1".</summary>
    public string VoteText => $"👍 {VotesUp} · 👎 {VotesDown}";

    public string SlotWeatherText => SlotWeather?.Text ?? "";
    public bool HasSlotWeather => SlotWeather is not null;
    public bool SlotRainLikely => SlotWeather?.RainLikely == true;

    public ItineraryStopDto Stop { get; } = stop;
    public DateOnly? Date { get; } = date;
    public int Order => Stop.SortOrder;
    /// <summary>The up and down arrows: not on the first and last stop of the day.</summary>
    public bool CanMoveUp { get; internal set; }
    public bool CanMoveDown { get; internal set; }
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

    /// <summary>
    /// The planned time against the opening hours that day: "Opens at 11:00, planned at 09:00" or
    /// "Closes at 18:00, planned until 19:00". Empty when it fits, or when there are no hours or times to compare.
    /// </summary>
    public string HoursWarning => IsClosedOnTheDay ? "" : CheckHours().Warning ?? "";
    public bool HasHoursWarning => HoursWarning.Length > 0;
    /// <summary>A start time that fits the hours, keeping the visit's length; offered as a one-tap fix.</summary>
    public TimeOnly? SuggestedStart => HasHoursWarning ? CheckHours().SuggestedStart : null;
    public bool HasHoursFix => SuggestedStart is not null;
    public string HoursFixText => SuggestedStart is { } time ? $"Move to {time:HH\\:mm}" : "";

    private HoursCheck? hoursCheck;
    private HoursCheck CheckHours() => hoursCheck ??= OpeningHours.Check(OpeningHours.Parse(HoursOnTheDay()),
        Stop.StartTimeLocal, Stop.EndTimeLocal, Stop.EstimatedVisitMinutes);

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

    /// <summary>"≈ $13" under the cost, in the traveller's own currency, while the trip's switch is on.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConvertedCost))]
    private string? convertedCostText;
    public bool HasConvertedCost => !string.IsNullOrEmpty(ConvertedCostText);

    /// <summary>"≈ $13", "≈ $4.60" or "≈ 1,120,000 LBP": whole numbers from 10 up, like the plan's own prices.</summary>
    public static string? FormatConverted(decimal? amount, string? fromCurrency, CurrencyConversion? conversion)
    {
        if (amount is not > 0 || conversion is null
            || !string.Equals(fromCurrency, conversion.From, StringComparison.OrdinalIgnoreCase)) return null;
        var converted = amount.Value * conversion.Rate;
        converted = decimal.Round(converted, converted >= 10 ? 0 : 2, MidpointRounding.AwayFromZero);
        return converted <= 0 ? null : "≈ " + FormatCost(converted, conversion.To);
    }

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

/// <summary>One suggested place to stay under "Where to stay".</summary>
public sealed class HotelCardViewModel(HotelSuggestionDto hotel, int stopCount)
{
    public HotelSuggestionDto Hotel { get; } = hotel;
    public string Name => Hotel.Name;
    public string Address => Hotel.Address?.Trim() ?? "";
    public bool HasAddress => Address.Length > 0;
    /// <summary>"★ 4.6 (1,840)", or empty.</summary>
    public string RatingText => Hotel.Rating is { } rating
        ? $"★ {rating.ToString("0.0", CultureInfo.CurrentCulture)}" + (Hotel.RatingCount is { } count ? $" ({count.ToString("#,0", CultureInfo.CurrentCulture)})" : "")
        : "";
    public bool HasRating => RatingText.Length > 0;
    public string PriceText => Hotel.PriceText ?? "";
    public bool HasPrice => PriceText.Length > 0;
    /// <summary>"Close to 8 of your 12 stops".</summary>
    public string NearbyText => Hotel.StopsNearby switch
    {
        0 => "A short ride to your stops",
        var n when n >= stopCount => $"Walking distance to all {stopCount} of your stops",
        var n => $"Close to {n} of your {stopCount} stops"
    };
    public Uri? MapUri => Uri.TryCreate(Hotel.GoogleMapsUri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        ? uri
        : new Uri("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(string.Join(", ", new[] { Name, Hotel.Address }.Where(p => !string.IsNullOrWhiteSpace(p)))));
    /// <summary>What is saved as the trip's place to stay: "Hotel Avenida Palace, Rua 1º de Dezembro 123, Lisbon".</summary>
    public string StayText => StayRules.StayText(Name, HasAddress ? Address : null);
}

/// <summary>One day button at the top of the Trip page, with that day's stops.</summary>
public partial class TripDayViewModel(ItineraryDayDto day, string? stay = null) : ObservableObject
{
    /// <summary>Where the traveller stays; the day's directions start there.</summary>
    public string? Stay { get; } = string.IsNullOrWhiteSpace(stay) ? null : stay.Trim();
    public ItineraryDayDto Day { get; } = day;
    public int DayNumber => Day.DayNumber;
    public string Label => $"Day {Day.DayNumber}";
    public string DateText => Day.ItineraryDate.ToString("ddd d MMM", CultureInfo.CurrentCulture);
    public string? Theme => string.IsNullOrWhiteSpace(Day.Theme) ? null : Day.Theme.Trim();
    public bool HasTheme => Theme is not null;
    public string? Notes => string.IsNullOrWhiteSpace(Day.Notes) ? null : Day.Notes.Trim();
    public bool HasNotes => Notes is not null;
    public IReadOnlyList<StopCardViewModel> Stops { get; } = Cards(day);

    private static StopCardViewModel[] Cards(ItineraryDayDto day)
    {
        var cards = day.Stops.OrderBy(stop => stop.SortOrder).Select(stop => new StopCardViewModel(stop, day.ItineraryDate)).ToArray();
        for (var i = 0; i < cards.Length; i++)
        {
            cards[i].CanMoveUp = i > 0;
            cards[i].CanMoveDown = i < cards.Length - 1;
            if (i == 0) continue;
            cards[i].TravelText = TravelEstimate.Between(cards[i - 1].Stop, cards[i].Stop)?.Label
                ?? (cards[i].Stop.TravelMinutesFromPrevious is > 0 and var minutes ? $"About {minutes} min from the previous stop" : "");
        }
        return cards;
    }
    /// <summary>Room for one more of the traveller's own stops.</summary>
    public bool CanAddStops => Stops.Count < AddStopRequest.MaximumStopsPerDay;
    public string StopCountText => Stops.Count == 1 ? "1 stop" : $"{Stops.Count} stops";
    /// <summary>A day keeps at least one stop, so its last one has no remove button.</summary>
    public bool CanRemoveStops => Stops.Count > 1;

    /// <summary>The stops' stored costs added up for this day (per currency).</summary>
    public CostTotals Budget { get; } = CostTotals.Of(day.Stops);

    // Mobile browsers support three intermediate waypoints. Adjacent legs share one stop.
    public IReadOnlyList<DirectionLeg> Directions => BuildDirections(Stops, Stay);
    public Uri? DirectionsUri => Directions.FirstOrDefault()?.Url;
    /// <summary>The route the Directions tile opens: the whole day, or its first part when it is split.</summary>
    public DirectionLeg? FirstDirections => Directions.FirstOrDefault();
    /// <summary>The other parts of a long day's route, listed under the tiles.</summary>
    public IReadOnlyList<DirectionLeg> MoreDirections => Directions.Skip(1).ToArray();
    public bool HasMoreDirections => Directions.Count > 1;
    public bool HasDirections => Directions.Count > 0;
    public bool RouteTooLong => Stops.Count >= 2 && !HasDirections;

    private static IReadOnlyList<DirectionLeg> BuildDirections(IReadOnlyList<StopCardViewModel> stops, string? stay)
    {
        // With a stay, the route starts there: "Hotel → stop 1 → stop 2 …".
        var places = (stay is null ? [] : new[] { stay }).Concat(stops.Select(StopCardViewModel.Locate))
            .Select(Uri.EscapeDataString).ToArray();
        var first = stay is null ? 1 : 0;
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
                        ? (stay is null ? "Directions for this day" : "Directions from where you stay") : $"Directions · stops {Math.Max(start + first, 1)}–{end + first}";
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

    /// <summary>"≈ $49" under the day's total, in the traveller's own currency, while the trip's switch is on.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConvertedBudget))]
    private string? convertedBudgetText;
    public bool HasConvertedBudget => !string.IsNullOrEmpty(ConvertedBudgetText);
    public string BudgetDetailText => Budget.UnpricedStops == 0 ? StopCountText : $"{StopCountText} · {Budget.UnpricedText}";

    /// <summary>This day's share of the most expensive day (0 to 1), for the bar. 0 when the trip mixes currencies.</summary>
    [ObservableProperty]
    private double budgetShare;

    [ObservableProperty]
    private bool isSelected;

    /// <summary>The day's forecast at the destination, once it is known (up to 16 days ahead).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WeatherText), nameof(HasWeather), nameof(WeatherShortText),
        nameof(WeatherIcon), nameof(WeatherSummary), nameof(WeatherTemperatureText), nameof(WeatherRainText),
        nameof(HasWeatherRain), nameof(RainLikely))]
    private DayWeather? weather;
    public string WeatherText => Weather?.Text ?? "";
    public bool HasWeather => Weather is not null;
    /// <summary>"☀️ 17°" under the date on the day button.</summary>
    public string WeatherShortText => Weather?.ShortText ?? "";
    public string WeatherIcon => Weather?.Icon ?? "";
    public string WeatherSummary => Weather?.Summary ?? "";
    public string WeatherTemperatureText => Weather?.TemperatureText ?? "";
    public string WeatherRainText => Weather?.RainText ?? "";
    public bool HasWeatherRain => WeatherRainText.Length > 0;
    /// <summary>True when rain is likely enough that the weather chip turns blue.</summary>
    public bool RainLikely => Weather?.RainLikely == true;

    partial void OnWeatherChanged(DayWeather? value)
    {
        foreach (var stop in Stops) stop.SlotWeather = value?.Part(stop.TimeSlot);
    }
}

/// <summary>
/// The Trip page: the trip's header, a button per day and a card per stop of the selected day, with Save.
/// A trip without an itinerary yet (or whose generation failed) can be planned from here, with Retry on failure.
/// </summary>
public partial class TripViewModel(ITripsApi api, INavigationService navigation, IUrlLauncher launcher, TimeProvider clock,
    IWeatherService? weather = null, IShareService? share = null, ICurrencyRates? rates = null, IAppPreferences? preferences = null,
    IReminderScheduler? reminders = null, TripInviteAddress? inviteAddress = null, IDialogService? dialogs = null)
    : ObservableObject
{
    /// <summary>"Friends": who is on the trip, invites, and leaving a shared trip.</summary>
    public TripFriendsViewModel Friends { get; } = new(api, navigation, share, inviteAddress, dialogs, reminders);
    /// <summary>The people on the trip being loaded after it shows, so tests can wait for them.</summary>
    public Task FriendsLoad { get; private set; } = Task.CompletedTask;

    // The traveller's part in this trip: friends it was shared with view it, or change the plan too.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsOwner), nameof(CanEditPlan), nameof(SharedText), nameof(HasSharedText),
        nameof(CanReplanSelectedDay), nameof(ShowReplanButton)),
     NotifyCanExecuteChangedFor(nameof(GenerateCommand), nameof(SaveCommand), nameof(EditCommand), nameof(RemoveStopCommand), nameof(ReplanDayCommand), nameof(UndoPlanChangeCommand), nameof(SaveStopEditCommand), nameof(FixStopHoursCommand), nameof(ChooseStayCommand), nameof(MoveStopUpCommand), nameof(MoveStopDownCommand), nameof(AddStopCommand))]
    private TripRole role = TripRole.Owner;
    private string? sharedBy;
    public bool IsOwner => Role == TripRole.Owner;
    public bool CanEditPlan => Role.CanEditPlan();
    public string SharedText => Role switch
    {
        TripRole.Owner => "",
        TripRole.Editor => $"Shared by {sharedBy ?? "a friend"} · you can change the plan",
        _ => $"Shared by {sharedBy ?? "a friend"} · view only"
    };
    public bool HasSharedText => SharedText.Length > 0;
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
     NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RemoveStopCommand), nameof(ReplanDayCommand), nameof(UndoPlanChangeCommand), nameof(SaveStopEditCommand), nameof(FixStopHoursCommand), nameof(ChooseStayCommand), nameof(MoveStopUpCommand), nameof(MoveStopDownCommand), nameof(AddStopCommand))]
    private TripItineraryDto? itinerary;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveButtonText), nameof(IsNotSaving)),
     NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(EditCommand), nameof(RemoveStopCommand), nameof(ReplanDayCommand), nameof(UndoPlanChangeCommand), nameof(SaveStopEditCommand), nameof(FixStopHoursCommand), nameof(ChooseStayCommand), nameof(MoveStopUpCommand), nameof(MoveStopDownCommand), nameof(AddStopCommand))]
    private bool isSaving;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSaveError))]
    private string? saveError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSaveMessage))]
    private string? saveMessage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowNoItinerary), nameof(ShowGenerateButton)),
     NotifyCanExecuteChangedFor(nameof(GenerateCommand), nameof(SaveCommand), nameof(EditCommand), nameof(RemoveStopCommand), nameof(ReplanDayCommand), nameof(UndoPlanChangeCommand), nameof(SaveStopEditCommand), nameof(FixStopHoursCommand), nameof(ChooseStayCommand), nameof(MoveStopUpCommand), nameof(MoveStopDownCommand), nameof(AddStopCommand))]
    private bool isGenerating;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGenerationError), nameof(ShowGenerateButton))]
    private string? generationError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMapError))]
    private string? mapError;
    // The user's own changes to the plan: removing a stop, replanning the selected day, and undoing the last one.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowReplanButton), nameof(ReplanBusyText), nameof(IsNotChangingPlan)),
     NotifyCanExecuteChangedFor(nameof(RemoveStopCommand), nameof(ReplanDayCommand), nameof(UndoPlanChangeCommand), nameof(SaveStopEditCommand), nameof(FixStopHoursCommand), nameof(ChooseStayCommand), nameof(MoveStopUpCommand), nameof(MoveStopDownCommand), nameof(AddStopCommand))]
    private bool isChangingPlan;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPlanChangeMessage))]
    private string? planChangeMessage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPlanChangeError))]
    private string? planChangeError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUndoPlanChange)), NotifyCanExecuteChangedFor(nameof(UndoPlanChangeCommand))]
    private int? undoItineraryId;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowReplanButton))]
    private bool isReplanOpen;
    [ObservableProperty]
    private string replanNote = "";
    private bool isReplanningDay;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBudget), nameof(TripBudgetText), nameof(TripBudgetDetailText), nameof(HasTripBudgetDetail),
     nameof(BudgetNoteText), nameof(HasBudgetNote), nameof(ShowBudgetBars))]
    private CostTotals tripBudget = CostTotals.Empty;

    /// <summary>"What you spent": the expenses card under the budget.</summary>
    public TripExpensesViewModel Expenses { get; } = new(api, clock);
    /// <summary>The expenses being loaded after the plan shows, so tests can wait for them.</summary>
    public Task ExpensesLoad { get; private set; } = Task.CompletedTask;

    partial void OnTripBudgetChanged(CostTotals value) => Expenses.UpdateEstimate(value);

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

    public bool HasPlanChangeMessage => !string.IsNullOrWhiteSpace(PlanChangeMessage);
    public bool IsNotChangingPlan => !IsChangingPlan;
    public bool HasPlanChangeError => !string.IsNullOrWhiteSpace(PlanChangeError);
    public bool CanUndoPlanChange => UndoItineraryId is not null;
    /// <summary>Days that have already passed can't be planned again.</summary>
    public bool CanReplanSelectedDay => CanEditPlan && SelectedDay is { } day && day.Day.ItineraryDate >= Today;
    public bool ShowReplanButton => CanReplanSelectedDay && !IsReplanOpen && !IsChangingPlan;
    public string ReplanBusyText => isReplanningDay
        ? $"Planning {SelectedDay?.Label ?? "this day"} again… This usually takes 10 to 30 seconds." : "Updating your plan…";

    partial void OnSelectedDayChanged(TripDayViewModel? value)
    {
        IsReplanOpen = false;
        OnPropertyChanged(nameof(CanReplanSelectedDay));
        OnPropertyChanged(nameof(ShowReplanButton));
        OnPropertyChanged(nameof(IsSelectedDayToday));
        OnPropertyChanged(nameof(CanLiveReplan));
    }

    private bool CanChangePlan() => CanEditPlan && HasItinerary && !IsChangingPlan && !IsGenerating && !IsSaving;
    // Choosing a hotel saves it as the trip's place to stay: the trip's details are the owner's.
    private bool CanChooseStay() => IsOwner && CanChangePlan();

    /// <summary>Takes a stop out of its day. The old version stays in Plan history, and Undo brings it straight back.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePlan))]
    private async Task RemoveStopAsync(StopCardViewModel? stop, CancellationToken cancellationToken)
    {
        var day = stop is null ? null : Days.FirstOrDefault(d => d.Stops.Contains(stop));
        if (stop is null || day is null || Itinerary is not { } before || !CanChangePlan()) return;
        if (!day.CanRemoveStops)
        {
            PlanChangeError = "A day needs at least one stop. Use Replan this day to change it.";
            return;
        }
        await ChangePlanAsync(before, $"Removed {stop.Name} from {day.Label}.",
            () => api.RemoveStopAsync(TripId, day.DayNumber, stop.Order, cancellationToken), cancellationToken);
    }

    /// <summary>The arrows on a stop card: one place earlier or later in its day, as a new version with Undo.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePlan))]
    private Task MoveStopUpAsync(StopCardViewModel? stop, CancellationToken cancellationToken) => MoveStopAsync(stop, -1, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanChangePlan))]
    private Task MoveStopDownAsync(StopCardViewModel? stop, CancellationToken cancellationToken) => MoveStopAsync(stop, 1, cancellationToken);

    private async Task MoveStopAsync(StopCardViewModel? stop, int offset, CancellationToken cancellationToken)
    {
        var day = stop is null ? null : Days.FirstOrDefault(d => d.Stops.Contains(stop));
        if (stop is null || day is null || Itinerary is not { } before || !CanChangePlan()) return;
        if (offset < 0 ? !stop.CanMoveUp : !stop.CanMoveDown) return;
        await ChangePlanAsync(before, $"Moved {stop.Name} {(offset < 0 ? "earlier" : "later")}.",
            () => api.MoveStopAsync(TripId, day.DayNumber, stop.Order, offset, cancellationToken), cancellationToken);
    }

    public const string NoStopTime = "No set time";
    /// <summary>"+ Add a stop" under the selected day's stops: a place of the traveller's own, by name.</summary>
    [ObservableProperty]
    private bool isAddingStop;
    [ObservableProperty]
    private string newStopName = "";
    [ObservableProperty]
    private string newStopTimeChoice = NoStopTime;
    [ObservableProperty]
    private string newStopNote = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAddStopError))]
    private string? addStopError;
    public bool HasAddStopError => !string.IsNullOrWhiteSpace(AddStopError);
    public IReadOnlyList<string> NewStopTimeChoices { get; } =
        [NoStopTime, .. Enumerable.Range(24, 72).Select(i => FormatTime(new TimeOnly(i / 4, i % 4 * 15)))];

    [RelayCommand]
    private void StartAddStop()
    {
        if (SelectedDay is null || !CanChangePlan()) return;
        NewStopName = "";
        NewStopTimeChoice = NoStopTime;
        NewStopNote = "";
        AddStopError = null;
        PlanChangeError = null;
        IsAddingStop = true;
    }

    [RelayCommand]
    private void CancelAddStop()
    {
        IsAddingStop = false;
        AddStopError = null;
    }

    /// <summary>Adds the typed place to the selected day; the server finds its address, map pin, hours and photo.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePlan))]
    private async Task AddStopAsync(CancellationToken cancellationToken)
    {
        if (SelectedDay is not { } day || Itinerary is not { } before || !CanChangePlan()) return;
        var name = string.Join(' ', NewStopName.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length < 2) { AddStopError = "Type the name of the place."; return; }
        if (name.Length > AddStopRequest.MaximumNameLength) { AddStopError = "Keep the name to 200 characters."; return; }
        if (!day.CanAddStops) { AddStopError = $"A day can have at most {AddStopRequest.MaximumStopsPerDay} stops."; return; }
        var note = string.IsNullOrWhiteSpace(NewStopNote) ? null : NewStopNote.Trim();
        if (note?.Length > EditStopRequest.MaximumNoteLength) { AddStopError = "Keep the note to 300 characters."; return; }
        TimeOnly? start = TimeOnly.TryParseExact(NewStopTimeChoice, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
        AddStopError = null;
        await ChangePlanAsync(before, $"Added {name} to {day.Label}.",
            () => api.AddStopAsync(TripId, day.DayNumber, new AddStopRequest { Name = name, StartTimeLocal = start, Note = note }, cancellationToken),
            cancellationToken);
        if (HasPlanChangeError)
        {
            AddStopError = PlanChangeError;
            PlanChangeError = null;
        }
        else IsAddingStop = false;
    }

    [RelayCommand]
    private void OpenReplan()
    {
        if (!CanReplanSelectedDay) return;
        ReplanNote = "";
        ReplanError = null;
        PlanChangeError = null;
        ResetLiveReplan();
        IsReplanOpen = true;
    }

    [RelayCommand]
    private void CloseReplan()
    {
        IsReplanOpen = false;
        ReplanError = null;
    }

    /// <summary>Plans the selected day again with AI and the optional wishes; the other days stay as they are.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePlan))]
    private async Task ReplanDayAsync(CancellationToken cancellationToken)
    {
        if (SelectedDay is not { } day || Itinerary is not { } before || !CanChangePlan() || !CanReplanSelectedDay) return;
        ReplanError = null;
        var note = string.IsNullOrWhiteSpace(ReplanNote) ? null : ReplanNote.Trim();
        if (note?.Length > ReplanDayRequest.MaximumNoteLength) note = note[..ReplanDayRequest.MaximumNoteLength];
        var request = LiveReplanRequest(day, note);
        isReplanningDay = true;
        try
        {
            var done = request.FromTimeLocal is not null ? $"The rest of {day.Label} was planned again." : $"{day.Label} was planned again.";
            await ChangePlanAsync(before, done, async () =>
            {
                await api.ReplanDayAsync(TripId, day.DayNumber, request, cancellationToken);
                return await api.GetItineraryAsync(TripId, cancellationToken)
                    ?? throw new TripsApiException("This trip has no itinerary yet. Generate one first.");
            }, cancellationToken);
            if (!HasPlanChangeError) IsReplanOpen = false;
            else
            {
                // Shown inside the box, next to the button that was pressed.
                ReplanError = PlanChangeError;
                PlanChangeError = null;
            }
        }
        finally
        {
            isReplanningDay = false;
            OnPropertyChanged(nameof(ReplanBusyText));
        }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasReplanError))]
    private string? replanError;
    public bool HasReplanError => !string.IsNullOrWhiteSpace(ReplanError);

    // The stop being edited, and the panel's fields as typed.
    private StopCardViewModel? editingStop;
    // Times are chosen from a dropdown of quarter hours ("09:30"), so they are always set: a stop without times
    // starts from its part of the day. A stop's own off-grid time ("10:20") is added to the list so it stays.
    [ObservableProperty]
    private IReadOnlyList<string> editTimeChoices = [];
    [ObservableProperty]
    private string? editStartChoice;
    [ObservableProperty]
    private string? editEndChoice;
    [ObservableProperty]
    private string editCostText = "";
    [ObservableProperty]
    private string editNote = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasStopEditError))]
    private string? stopEditError;
    public bool HasStopEditError => !string.IsNullOrWhiteSpace(StopEditError);
    public string EditCostCurrency => editingStop?.Stop.CurrencyCode
        ?? Itinerary?.Days.SelectMany(d => d.Stops).Select(s => s.CurrencyCode).FirstOrDefault(c => c is not null) ?? "";

    /// <summary>The pencil on a stop card: opens its panel filled with the stop's times, cost and note.</summary>
    [RelayCommand]
    private void StartEditStop(StopCardViewModel? stop)
    {
        if (stop is null || !CanChangePlan()) return;
        if (editingStop is not null) editingStop.IsEditing = false;
        editingStop = stop;
        var start = stop.Stop.StartTimeLocal ?? stop.TimeSlot switch
        {
            ItineraryTimeSlot.Morning => new TimeOnly(9, 0),
            ItineraryTimeSlot.Evening => new TimeOnly(19, 0),
            _ => new TimeOnly(13, 0)
        };
        var end = stop.Stop.EndTimeLocal ?? start.AddMinutes(stop.Stop.EstimatedVisitMinutes ?? 90);
        EditTimeChoices = Enumerable.Range(0, 96).Select(i => new TimeOnly(i / 4, i % 4 * 15))
            .Append(start).Append(end).Distinct().Order().Select(FormatTime).ToArray();
        EditStartChoice = FormatTime(start);
        EditEndChoice = FormatTime(end);
        EditCostText = stop.Stop.EstimatedCost?.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
        EditNote = stop.UserNote ?? "";
        StopEditError = null;
        OnPropertyChanged(nameof(EditCostCurrency));
        stop.IsEditing = true;
    }

    [RelayCommand]
    private void CancelEditStop()
    {
        if (editingStop is not null) editingStop.IsEditing = false;
        editingStop = null;
        StopEditError = null;
    }

    /// <summary>Saves the panel: the stop's new times, cost and note, as a new version with Undo.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePlan))]
    private async Task SaveStopEditAsync(CancellationToken cancellationToken)
    {
        var stop = editingStop;
        var day = stop is null ? null : Days.FirstOrDefault(d => d.Stops.Contains(stop));
        if (stop is null || day is null || Itinerary is not { } before || !CanChangePlan()) return;
        if (!TimeOnly.TryParseExact(EditStartChoice, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || !TimeOnly.TryParseExact(EditEndChoice, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            StopEditError = "Choose a start and an end time.";
            return;
        }
        if (!TryReadCost(EditCostText, out var cost)) { StopEditError = "Write the cost as a number, like 12 or 12.50, or leave it empty."; return; }
        var request = new EditStopRequest
        {
            StartTimeLocal = start, EndTimeLocal = end, EstimatedCost = cost,
            Note = string.IsNullOrWhiteSpace(EditNote) ? null : EditNote.Trim()
        };
        var problems = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
        if (!System.ComponentModel.DataAnnotations.Validator.TryValidateObject(request,
                new System.ComponentModel.DataAnnotations.ValidationContext(request), problems, true))
        {
            StopEditError = problems[0].ErrorMessage;
            return;
        }
        StopEditError = null;
        await ChangePlanAsync(before, $"Updated {stop.Name}.",
            () => api.EditStopAsync(TripId, day.DayNumber, stop.Order, request, cancellationToken), cancellationToken);
        if (HasPlanChangeError)
        {
            StopEditError = PlanChangeError;
            PlanChangeError = null;
        }
        else editingStop = null;
    }

    /// <summary>"Move to 11:00" on a stop planned outside its opening hours: same length, new start, as a new version.</summary>
    [RelayCommand(CanExecute = nameof(CanChangePlan))]
    private async Task FixStopHoursAsync(StopCardViewModel? stop, CancellationToken cancellationToken)
    {
        var day = stop is null ? null : Days.FirstOrDefault(d => d.Stops.Contains(stop));
        if (stop?.SuggestedStart is not { } start || day is null || Itinerary is not { } before || !CanChangePlan()) return;
        var length = stop.Stop.StartTimeLocal is { } from && stop.Stop.EndTimeLocal is { } to && to > from
            ? to - from : TimeSpan.FromMinutes(stop.Stop.EstimatedVisitMinutes is > 0 ? stop.Stop.EstimatedVisitMinutes.Value : 60);
        var end = start.Add(length);
        var request = new EditStopRequest
        {
            StartTimeLocal = start, EndTimeLocal = end > start ? end : null,
            EstimatedCost = stop.Stop.EstimatedCost, Note = stop.UserNote
        };
        await ChangePlanAsync(before, $"Moved {stop.Name} to {start:HH\\:mm}.",
            () => api.EditStopAsync(TripId, day.DayNumber, stop.Order, request, cancellationToken), cancellationToken);
    }

    private static string FormatTime(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static bool TryReadCost(string text, out decimal? cost)
    {
        cost = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var value = new string(text.Where(c => char.IsDigit(c) || c is '.' or ',').ToArray());
        // "12,50" and "12.50" both mean twelve and a half; "1,200" is read as 1200.
        if (value.Count(c => c == ',') == 1 && !value.Contains('.') && value.Length - value.IndexOf(',') - 1 is 1 or 2)
            value = value.Replace(',', '.');
        value = value.Replace(",", "");
        if (decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
        {
            cost = decimal.Round(parsed, 2);
            return true;
        }
        return false;
    }

    private bool CanUndo() => UndoItineraryId is not null && CanChangePlan();

    /// <summary>Brings back the plan from before the last removal or replan.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoPlanChangeAsync(CancellationToken cancellationToken)
    {
        if (UndoItineraryId is not { } previous || Itinerary is not { } before || !CanUndo()) return;
        await ChangePlanAsync(before, "Your last change was undone.",
            () => api.RestoreItineraryAsync(TripId, previous, cancellationToken), cancellationToken);
        if (!HasPlanChangeError) UndoItineraryId = null;
    }

    private async Task ChangePlanAsync(TripItineraryDto before, string done, Func<Task<TripItineraryDto>> change,
        CancellationToken cancellationToken)
    {
        IsChangingPlan = true;
        PlanChangeError = null;
        PlanChangeMessage = null;
        try
        {
            var changed = await change();
            ShowItinerary(changed);
            UndoItineraryId = before.ItineraryId;
            PlanChangeMessage = done;
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { PlanChangeError = Describe(ex, "Changing your plan"); }
        finally { IsChangingPlan = false; }
    }

    /// <summary>Loads the trip and its current itinerary. Also the Retry button when loading failed.</summary>
    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoading) return;
        RestoreTab();
        IsLoading = true;
        LoadError = null;
        try
        {
            var trip = await api.GetTripAsync(TripId, cancellationToken);
            Header = new TripCardViewModel(ToSummary(trip), Today);
            ShowTravelDetails(trip);
            ShowItinerary(await api.GetItineraryAsync(TripId, cancellationToken));
            FlightsLoad = LoadFlightsAsync(cancellationToken);
            await FlightsLoad;
            StayLoad = LoadStayChoicesAsync(cancellationToken);
            ExpensesLoad = Expenses.LoadAsync(TripId, trip.StartDate, trip.EndDate, TripBudget, cancellationToken);
            FriendsLoad = Friends.LoadAsync(TripId, trip.DestinationName, trip.Role, cancellationToken);
            GroupLoad = LoadGroupAsync(cancellationToken);
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (IsExpected(ex)) { LoadError = Describe(ex, "Loading this trip"); }
        finally { IsLoading = false; }
    }

    /// <summary>The hotel suggestions loading in the background (tests wait for it).</summary>
    public Task StayLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Where the traveller stays, shown under the trip's title; empty when not given.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTravelDetails))]
    private string? stayAddress;
    /// <summary>"Arrive 14:30 · Leave 18:00", or empty.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTravelDetails))]
    private string travelTimesText = "";
    public bool HasTravelDetails => !string.IsNullOrWhiteSpace(StayAddress) || TravelTimesText.Length > 0;
    public bool HasStay => !string.IsNullOrWhiteSpace(StayAddress);

    /// <summary>Suggested hotels near the plan, when the trip has no place to stay. Empty otherwise.</summary>
    public ObservableCollection<HotelCardViewModel> StayChoices { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasStayChoiceError))]
    private string? stayChoiceError;
    public bool HasStayChoiceError => !string.IsNullOrWhiteSpace(StayChoiceError);
    public bool HasStayChoices => StayChoices.Count > 0;
    private TripDetailDto? loadedTrip;

    // A bonus, like the weather: without Places or a connection there are just no suggestions.
    private async Task LoadStayChoicesAsync(CancellationToken cancellationToken)
    {
        StayChoices.Clear();
        OnPropertyChanged(nameof(HasStayChoices));
        if (HasStay || !HasItinerary || !IsOwner) return;
        try
        {
            var suggestions = await api.GetStaySuggestionsAsync(TripId, cancellationToken);
            if (HasStay) return;
            foreach (var hotel in suggestions.Hotels) StayChoices.Add(new HotelCardViewModel(hotel, suggestions.StopCount));
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { }
        finally { OnPropertyChanged(nameof(HasStayChoices)); }
    }

    /// <summary>"Choose": saves the hotel as the trip's place to stay and plans the trip again around it.</summary>
    [RelayCommand(CanExecute = nameof(CanChooseStay))]
    private async Task ChooseStayAsync(HotelCardViewModel? hotel, CancellationToken cancellationToken)
    {
        if (hotel is null || loadedTrip is not { } trip || !CanChooseStay()) return;
        IsGenerating = true;
        StayChoiceError = null;
        GenerationError = null;
        try
        {
            var request = new TripRequest
            {
                DestinationName = trip.DestinationName, DestinationCountryCode = trip.DestinationCountryCode,
                StartDate = trip.StartDate, EndDate = trip.EndDate, BudgetLevel = trip.BudgetLevel,
                InterestIds = trip.Interests.Select(i => i.Id).ToArray(), Notes = trip.Notes,
                StayAddress = hotel.StayText, ArrivalTimeLocal = trip.ArrivalTimeLocal, DepartureTimeLocal = trip.DepartureTimeLocal
            };
            await api.SaveTripAsync(TripId, request, regenerate: true, cancellationToken);
            var saved = await api.GetTripAsync(TripId, cancellationToken);
            Header = new TripCardViewModel(ToSummary(saved), Today);
            ShowTravelDetails(saved);
            ShowItinerary(await api.GetItineraryAsync(TripId, cancellationToken));
            StayChoices.Clear();
            OnPropertyChanged(nameof(HasStayChoices));
            PlanChangeMessage = $"Planned around {hotel.Name}.";
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { StayChoiceError = Describe(ex, "Planning around this hotel"); }
        finally { IsGenerating = false; }
    }

    /// <summary>Opens a suggested hotel in Google Maps, to see photos and book it wherever the traveller likes.</summary>
    [RelayCommand]
    private async Task OpenHotelMapAsync(HotelCardViewModel? hotel)
    {
        if (hotel?.MapUri is { } uri) await launcher.OpenAsync(uri);
    }

    private void ShowTravelDetails(TripDetailDto trip)
    {
        loadedTrip = trip;
        sharedBy = trip.OwnerName;
        Role = trip.Role;
        OnPropertyChanged(nameof(SharedText));
        OnPropertyChanged(nameof(HasSharedText));
        Expenses.CanEdit = CanEditPlan;
        StayAddress = string.IsNullOrWhiteSpace(trip.StayAddress) ? null : trip.StayAddress.Trim();
        OnPropertyChanged(nameof(HasStay));
        ShowTravelTimes(trip.ArrivalTimeLocal, trip.DepartureTimeLocal);
        ShowFlights(trip);
    }

    private void ShowTravelTimes(TimeOnly? arrival, TimeOnly? departure)
    {
        var parts = new List<string>();
        if (arrival is { } arrive) parts.Add($"Arrive {arrive:HH\\:mm}");
        if (departure is { } leave) parts.Add($"Leave {leave:HH\\:mm}");
        TravelTimesText = string.Join(" · ", parts);
    }
    [RelayCommand]
    private void SelectDay(TripDayViewModel? day)
    {
        if (day is null) return;
        foreach (var other in Days) other.IsSelected = ReferenceEquals(other, day);
        SelectedDay = day;
    }

    private bool CanSave() => CanEditPlan && HasItinerary && !IsSaved && !IsSaving && !IsGenerating;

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

    private bool CanGenerate() => CanEditPlan && !IsGenerating && Header is not null;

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
            ShowTravelDetails(trip);
            ShowItinerary(await api.GetItineraryAsync(TripId, cancellationToken));
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { GenerationError = Describe(ex, "Planning your trip"); }
        finally { IsGenerating = false; }
    }

    [RelayCommand]
    private Task BackAsync() => navigation.GoBackAsync();

    private bool CanEditTrip() => IsOwner && Header is not null && !IsGenerating && !IsSaving;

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

    /// <summary>Opens the photo's page on Wikipedia, with its author and licence.</summary>
    [RelayCommand]
    private async Task OpenPhotoSourceAsync(StopCardViewModel? stop)
    {
        if (stop?.PhotoSourceUri is not { } page) return;
        try { await launcher.OpenAsync(page); }
        catch (Exception) { /* the credit stays on the card */ }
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
                    if (stop.HasUserNote) text.AppendLine($"    Note: {stop.UserNote}");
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

    /// <summary>"Add to calendar": the plan as a .ics file, one event per stop, opened with the device's calendar.</summary>
    [RelayCommand]
    private async Task AddToCalendarAsync()
    {
        if (share is null || Itinerary is not { } plan) return;
        if (!MatchesCurrentTrip || Header is null)
        {
            MapError = "This plan may be out of date. Regenerate it before adding it to your calendar.";
            return;
        }
        MapError = null;
        var file = CalendarExport.Build(TripId, Header.Destination, plan, clock.GetUtcNow());
        bool opened;
        try { opened = await share.OpenFileAsync($"{Title} trip", CalendarExport.FileName(Header.Destination), CalendarExport.MediaType, file); }
        catch (Exception) { opened = false; }
        if (!opened) MapError = "Adding to a calendar isn't available on this device.";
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
        foreach (var day in value.Days.OrderBy(d => d.DayNumber)) Days.Add(new TripDayViewModel(day, StayAddress));
        UpdateBudget();
        ShowFlightLabels();
        SelectDay(Days.FirstOrDefault(d => d.DayNumber == previousDay) ?? Days.FirstOrDefault());
        WeatherLoad = LoadWeatherAsync(value, value.PlannedDestination ?? Header?.Destination);
        ConversionLoad = ConvertPricesAsync();
        ReminderUpdate = UpdateRemindersAsync(askPermission: false);
        ShowVotes();
    }

    // "Remind me before each stop": off until the traveller turns it on for this trip.
    public bool CanRemind => reminders is not null;
    [ObservableProperty]
    private bool remindersOn;
    [ObservableProperty]
    private string reminderLeadChoice = StopReminders.ChoiceText(StopReminders.DefaultLeadMinutes);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasReminderStatus))]
    private string reminderStatusText = "";
    public bool HasReminderStatus => ReminderStatusText.Length > 0;
    public IReadOnlyList<string> ReminderLeadChoices { get; } = StopReminders.LeadChoices.Select(StopReminders.ChoiceText).ToArray();
    /// <summary>The reminders being scheduled for the plan on screen, so tests can wait for them.</summary>
    public Task ReminderUpdate { get; private set; } = Task.CompletedTask;
    private bool loadingReminders;
    private int ReminderLead => StopReminders.LeadChoices.FirstOrDefault(m => StopReminders.ChoiceText(m) == ReminderLeadChoice,
        StopReminders.DefaultLeadMinutes);

    partial void OnRemindersOnChanged(bool value)
    {
        if (loadingReminders) return;
        settings.SetRemindsAbout(TripId, value);
        ReminderUpdate = UpdateRemindersAsync(askPermission: value);
    }

    partial void OnReminderLeadChoiceChanged(string value)
    {
        if (loadingReminders) return;
        settings.SetReminderLead(TripId, ReminderLead);
        ReminderUpdate = UpdateRemindersAsync(askPermission: false);
    }

    // Called when the plan changes and when the switch or lead time does: the trip's reminders always match the plan.
    private async Task UpdateRemindersAsync(bool askPermission)
    {
        if (reminders is null) return;
        if (!askPermission)
        {
            loadingReminders = true;
            try
            {
                RemindersOn = settings.RemindsAbout(TripId);
                ReminderLeadChoice = StopReminders.ChoiceText(settings.ReminderLead(TripId));
            }
            finally { loadingReminders = false; }
        }
        try
        {
            if (!RemindersOn || Itinerary is not { } plan || !MatchesCurrentTrip)
            {
                await reminders.CancelAsync(TripId);
                ReminderStatusText = RemindersOn && Itinerary is not null ? "Reminders are paused until the plan matches the trip again." : "";
                return;
            }
            if (askPermission && !await reminders.EnableAsync())
            {
                loadingReminders = true;
                try { RemindersOn = false; }
                finally { loadingReminders = false; }
                settings.SetRemindsAbout(TripId, false);
                ReminderStatusText = "Notifications are off for Triply. Turn them on in your device's settings, then try again.";
                return;
            }
            var planned = StopReminders.For(TripId, plan, ReminderLead, clock.GetLocalNow().DateTime);
            await reminders.ScheduleAsync(TripId, planned);
            ReminderStatusText = planned.Count == 0 ? "No stops left to remind you about."
                : $"Next reminder: {planned[0].At.ToString("ddd d MMM, HH:mm", CultureInfo.CurrentCulture)}, {planned[0].Title[6..]}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReminderStatusText = "Reminders couldn't be set on this device.";
        }
    }

    // Prices in the traveller's own currency too ("€12 ≈ $13"), with a switch on each trip that starts on.
    private readonly IAppPreferences settings = preferences ?? new MemoryPreferences();
    /// <summary>The rate being looked up for the plan on screen, so tests can wait for it.</summary>
    public Task ConversionLoad { get; private set; } = Task.CompletedTask;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConvertPrices), nameof(ConvertToggleText), nameof(ShowsConvertedPrices),
         nameof(TripBudgetConvertedText), nameof(HasTripBudgetConverted))]
    private CurrencyConversion? conversion;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsConvertedPrices), nameof(TripBudgetConvertedText), nameof(HasTripBudgetConverted))]
    private bool convertPrices = true;
    private bool loadingSwitch;

    public string PreferredCurrency => settings.PreferredCurrency();
    /// <summary>The switch shows only when the plan's prices are in another currency and its rate is known.</summary>
    public bool CanConvertPrices => Conversion is not null;
    public bool ShowsConvertedPrices => CanConvertPrices && ConvertPrices;
    public string ConvertToggleText => $"Also show prices in {Conversion?.To ?? PreferredCurrency}";
    public string RatesAttributionText => OpenExchangeRates.AttributionText;
    /// <summary>"≈ $250 per person" under the trip's total.</summary>
    public string TripBudgetConvertedText => ShowsConvertedPrices && TripBudget.SingleCurrency is { } total
        && StopCardViewModel.FormatConverted(total.Amount, total.CurrencyCode, Conversion) is { } text ? $"{text} per person" : "";
    public bool HasTripBudgetConverted => TripBudgetConvertedText.Length > 0;

    partial void OnConvertPricesChanged(bool value)
    {
        if (!loadingSwitch) settings.SetShowsConvertedPrices(TripId, value);
        ShowConvertedPrices();
    }

    partial void OnConversionChanged(CurrencyConversion? value) => ShowConvertedPrices();

    // The plan's currency is the one most of its prices use; stops in another one show no conversion.
    private async Task ConvertPricesAsync()
    {
        loadingSwitch = true;
        try { ConvertPrices = settings.ShowsConvertedPrices(TripId); }
        finally { loadingSwitch = false; }
        var plan = Itinerary;
        var from = plan?.Days.SelectMany(d => d.Stops).Where(s => s.EstimatedCost > 0 && s.CurrencyCode is { Length: 3 })
            .GroupBy(s => s.CurrencyCode!.ToUpperInvariant()).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var to = PreferredCurrency;
        if (rates is null || from is null || from == to) { Conversion = null; return; }
        decimal? rate = null;
        try { rate = await rates.RateAsync(from, to); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) { }
        // A newer plan may have replaced this one while the rate was on its way.
        if (!ReferenceEquals(plan, Itinerary)) return;
        Conversion = rate is > 0 ? new CurrencyConversion(from, to, rate.Value) : null;
        ShowConvertedPrices();
    }

    private void ShowConvertedPrices()
    {
        var shown = ShowsConvertedPrices ? Conversion : null;
        foreach (var day in Days)
        {
            day.ConvertedBudgetText = day.Budget.SingleCurrency is { } total
                ? StopCardViewModel.FormatConverted(total.Amount, total.CurrencyCode, shown) : null;
            foreach (var stop in day.Stops)
                stop.ConvertedCostText = StopCardViewModel.FormatConverted(stop.Stop.EstimatedCost, stop.Stop.CurrencyCode, shown);
        }
        OnPropertyChanged(nameof(TripBudgetConvertedText));
        OnPropertyChanged(nameof(HasTripBudgetConverted));
    }

    [RelayCommand]
    private async Task OpenRatesSourceAsync()
    {
        try { if (await launcher.OpenAsync(new Uri(OpenExchangeRates.AttributionUrl))) return; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        MapError = "Couldn't open the exchange rates page.";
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

/// <summary>One unit of <see cref="From"/> buys <see cref="Rate"/> of <see cref="To"/>.</summary>
public sealed record CurrencyConversion(string From, string To, decimal Rate);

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
