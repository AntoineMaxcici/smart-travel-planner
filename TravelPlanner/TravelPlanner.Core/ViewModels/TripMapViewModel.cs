using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>Where the API serves the map page (GET /trip-map).</summary>
public sealed record TripMapAddress(Uri Page);

/// <summary>One filter button above the map: "All days" (no day number) or one day, with its pins' colour.</summary>
public partial class MapDayViewModel(int? dayNumber, string color) : ObservableObject
{
    public int? DayNumber { get; } = dayNumber;
    public string Color { get; } = color;
    public string Label => DayNumber is { } day ? $"Day {day}" : "All days";
    public bool HasColor => DayNumber is not null;

    [ObservableProperty]
    private bool isSelected;
}

/// <summary>
/// The Trip map page: every stop of the trip on one Google map, coloured by day and numbered in visiting order, with a
/// button per day. The map itself is a web page from the API; <see cref="MapUrl"/> is its address with the stops.
/// </summary>
public partial class TripMapViewModel(ITripsApi api, INavigationService navigation, IUrlLauncher launcher, TripMapAddress address)
    : ObservableObject
{
    // One colour per day, dark enough for white numbers. A trip has at most 14 days.
    private static readonly string[] DayColors =
    [
        "#177A8F", "#C2410C", "#0F2454", "#7C3AED", "#15803D", "#BE185D", "#A16207",
        "#1D4ED8", "#B91C1C", "#4D7C0F", "#0E7490", "#86198F", "#57534E", "#4338CA"
    ];

    private IReadOnlyList<ItineraryDayDto> plan = [];

    /// <summary>Set by the page from the route's id before <see cref="LoadCommand"/> runs.</summary>
    public int TripId { get; set; }

    public ObservableCollection<MapDayViewModel> Days { get; } = [];

    [ObservableProperty]
    private string title = "Trip map";
    [ObservableProperty]
    private bool isLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError), nameof(ShowMap), nameof(ShowEmpty))]
    private string? error;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMap), nameof(ShowEmpty))]
    private string? mapUrl;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private string? emptyText;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMissingText))]
    private string missingText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLinkError))]
    private string? linkError;

    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool ShowMap => !HasError && MapUrl is not null;
    public bool ShowEmpty => !HasError && MapUrl is null && !string.IsNullOrWhiteSpace(EmptyText);
    public bool HasMissingText => MissingText.Length > 0;
    public bool HasLinkError => !string.IsNullOrWhiteSpace(LinkError);

    /// <summary>Loads the trip's current plan. Also the Retry button, after the trip or the map page failed to load.</summary>
    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoading) return;
        IsLoading = true;
        Error = null;
        EmptyText = null;
        MapUrl = null;
        try
        {
            var trip = await api.GetTripAsync(TripId, cancellationToken);
            var itinerary = await api.GetItineraryAsync(TripId, cancellationToken);
            Title = trip.DestinationName;
            plan = itinerary?.Days.OrderBy(day => day.DayNumber).ToArray() ?? [];
            var previous = Days.FirstOrDefault(day => day.IsSelected)?.DayNumber;
            Days.Clear();
            MissingText = "";
            if (plan.Count == 0)
            {
                EmptyText = "This trip has no plan yet, so there are no stops to show.";
                return;
            }
            Days.Add(new MapDayViewModel(null, ""));
            foreach (var day in plan) Days.Add(new MapDayViewModel(day.DayNumber, ColorOf(day.DayNumber)));
            SelectDay(Days.FirstOrDefault(day => day.DayNumber == previous) ?? Days[0]);
        }
        catch (UnauthorizedSessionException) { /* The session ended; the app is returning to sign-in. */ }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* The page closed. */ }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { Error = TripViewModel.Describe(ex, "Loading the map"); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private void SelectDay(MapDayViewModel? selected)
    {
        if (selected is null) return;
        foreach (var day in Days) day.IsSelected = ReferenceEquals(day, selected);
        LinkError = null;
        var stops = plan.Where(day => selected.DayNumber is null || day.DayNumber == selected.DayNumber)
            .SelectMany(day => day.Stops.OrderBy(stop => stop.SortOrder).Select(stop => (Day: day, Card: new StopCardViewModel(stop))))
            .ToArray();
        var pins = stops.Where(stop => stop.Card.HasLocation).Select(stop => Pin(stop.Day, stop.Card)).ToArray();
        var missing = stops.Length - pins.Length;
        MissingText = pins.Length == 0 || missing == 0 ? ""
            : missing == 1 ? "1 stop isn't on the map because its location isn't known."
            : $"{missing} stops aren't on the map because their locations aren't known.";
        EmptyText = pins.Length > 0 ? null : "The locations of these stops aren't known, so they can't be shown on the map.";
        MapUrl = pins.Length > 0 ? BuildUrl(pins) : null;
    }

    [RelayCommand]
    private Task BackAsync() => navigation.GoBackAsync();

    /// <summary>The web view couldn't open the map page (no connection, or the API doesn't have the page yet).</summary>
    public void ReportMapFailed()
    {
        if (MapUrl is null) return;
        Error = "The map couldn't be loaded. Check your connection and try again.";
    }

    /// <summary>True for the map page itself. Any other address is a link that belongs outside the app.</summary>
    public bool IsMapPage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        Uri.Compare(uri, address.Page, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.SafeUnescaped,
            StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>Opens a link from the map, such as a stop's "Open in Google Maps". Only HTTPS links are opened.</summary>
    public async Task OpenLinkAsync(string? url)
    {
        LinkError = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        bool opened;
        try { opened = await launcher.OpenAsync(uri); }
        catch (Exception) { opened = false; }
        if (!opened) LinkError = "Google Maps couldn't be opened on this device.";
    }

    private static string ColorOf(int dayNumber) => DayColors[(Math.Max(1, dayNumber) - 1) % DayColors.Length];

    private static MapPin Pin(ItineraryDayDto day, StopCardViewModel card) => new(
        day.DayNumber, card.Order, card.Name,
        $"Day {day.DayNumber}, {(card.HasTimeRange ? card.TimeRangeText : card.TimeSlotText)}",
        card.Stop.DisplayLatitude!.Value, card.Stop.DisplayLongitude!.Value, ColorOf(day.DayNumber), card.MapUri.AbsoluteUri);

    // The stops go after the # (base64url JSON), which is never sent to the server. The serializer escapes every
    // non-ASCII character, so the page can decode the text with atob alone.
    private string BuildUrl(IReadOnlyList<MapPin> pins)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(pins, JsonSerializerOptions.Web);
        var data = Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{address.Page.AbsoluteUri}#{data}";
    }

    private sealed record MapPin(int Day, int Order, string Name, string Detail, double Lat, double Lng, string Color, string Url);
}
