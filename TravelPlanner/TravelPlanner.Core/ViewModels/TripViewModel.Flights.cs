using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

// The Flights card in the Trip page's Travel tab, kept in its own file (and its own block in TripPage.xaml) so it stays
// apart from the rest of the Trip page. It lists everyone's flights with who added them; "Find flights" opens Google
// Flights with the destination and dates filled in; "Add my flight" saves your flight there and back, and the trip's
// arrival and departure follow everyone's flights: the plan starts once the last person lands and ends before the
// first one leaves.
public partial class TripViewModel
{
    /// <summary>The time the time pickers start at for a new flight.</summary>
    private static readonly TimeSpan DefaultFlightTime = new(12, 0, 0);

    /// <summary>Everyone's flights: outbound first, each way by date and time.</summary>
    public ObservableCollection<GroupFlightViewModel> GroupFlights { get; } = [];
    public bool HasGroupFlights => GroupFlights.Count > 0;
    /// <summary>Owners and editors add flights; viewers only see them.</summary>
    [ObservableProperty]
    private bool canAddFlights;
    /// <summary>Everyone's flights loading with the trip (tests wait for it).</summary>
    public Task FlightsLoad { get; private set; } = Task.CompletedTask;

    // The signed-in traveller's own flights, from the list.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOutboundFlight), nameof(OutboundFlightText), nameof(HasFlights),
         nameof(FlightsButtonText))]
    private GroupFlightDto? myOutboundFlight;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasReturnFlight), nameof(ReturnFlightText), nameof(HasFlights),
         nameof(FlightsButtonText))]
    private GroupFlightDto? myReturnFlight;
    public TripFlightDto? OutboundFlight => MyOutboundFlight?.Flight;
    public TripFlightDto? ReturnFlight => MyReturnFlight?.Flight;

    public bool HasOutboundFlight => OutboundFlight is not null;
    public bool HasReturnFlight => ReturnFlight is not null;
    public bool HasFlights => HasOutboundFlight || HasReturnFlight;
    public string FlightsButtonText => HasFlights ? "Change my flights" : "Add my flight";

    /// <summary>"TP1234 · lands Fri 1 Jan, 14:30".</summary>
    public string OutboundFlightText => OutboundFlight is { } f ? $"{f.FlightNumber} · lands {FormatWhen(f)}" : "";
    /// <summary>"TP1235 · leaves Mon 4 Jan, 18:00".</summary>
    public string ReturnFlightText => ReturnFlight is { } f ? $"{f.FlightNumber} · leaves {FormatWhen(f)}" : "";

    // The form: a flight with an empty number is left out (or removed).
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFlightSummary), nameof(ShowFlightsSummaryError))]
    private bool isEditingFlights;
    [ObservableProperty]
    private string outboundFlightNumber = "";
    [ObservableProperty]
    private DateTime outboundFlightDate = DateTime.Today;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OutboundFlightTimeChoice))]
    private TimeSpan outboundFlightTime = DefaultFlightTime;
    [ObservableProperty]
    private string returnFlightNumber = "";
    [ObservableProperty]
    private DateTime returnFlightDate = DateTime.Today;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReturnFlightTimeChoice))]
    private TimeSpan returnFlightTime = DefaultFlightTime;

    // The time dropdowns: "00:00" to "23:55" in 5-minute steps, plus a saved time between them (14:32). The lists are
    // set when the form opens, not on each pick, so the dropdown never loses its selection.
    [ObservableProperty]
    private IReadOnlyList<string> outboundFlightTimeChoices = FlightTimeChoicesWith(DefaultFlightTime);
    [ObservableProperty]
    private IReadOnlyList<string> returnFlightTimeChoices = FlightTimeChoicesWith(DefaultFlightTime);

    /// <summary>The outbound time as the dropdown shows it ("14:30").</summary>
    public string OutboundFlightTimeChoice
    {
        get => FormatFlightTime(OutboundFlightTime);
        set { if (TryParseFlightTime(value, out var time)) OutboundFlightTime = time; }
    }

    /// <summary>The return time as the dropdown shows it ("18:00").</summary>
    public string ReturnFlightTimeChoice
    {
        get => FormatFlightTime(ReturnFlightTime);
        set { if (TryParseFlightTime(value, out var time)) ReturnFlightTime = time; }
    }

    private static string FormatFlightTime(TimeSpan time) => TimeOnly.FromTimeSpan(time).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static bool TryParseFlightTime(string? text, out TimeSpan time)
    {
        var ok = TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at);
        time = at.ToTimeSpan();
        return ok;
    }

    private static IReadOnlyList<string> FlightTimeChoicesWith(TimeSpan time) =>
        Enumerable.Range(0, 24 * 12).Select(i => TimeSpan.FromMinutes(i * 5)).Append(time).Distinct().Order()
            .Select(FormatFlightTime).ToArray();
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveFlightsCommand), nameof(ClearFlightsCommand), nameof(RemoveFlightCommand))]
    private bool isSavingFlights;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFlightsError), nameof(ShowFlightsSummaryError))]
    private string? flightsError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFlightsMessage))]
    private string? flightsMessage;
    public bool HasFlightsError => !string.IsNullOrWhiteSpace(FlightsError);
    public bool HasFlightsMessage => !string.IsNullOrWhiteSpace(FlightsMessage);
    public bool ShowFlightSummary => !IsEditingFlights;
    public bool ShowFlightsSummaryError => HasFlightsError && !IsEditingFlights;

    /// <summary>Google Flights with this trip's destination and dates, or null before the trip has loaded.</summary>
    public Uri? FindFlightsUri => loadedTrip is { } trip
        ? FlightRules.GoogleFlightsLink(trip.DestinationName, trip.StartDate, trip.EndDate) : null;

    [RelayCommand]
    private async Task FindFlightsAsync()
    {
        FlightsError = null;
        if (FindFlightsUri is not { } uri) return;
        if (!await launcher.OpenAsync(uri)) FlightsError = "Google Flights couldn't be opened on this device.";
    }

    [RelayCommand]
    private void EditFlights()
    {
        if (loadedTrip is not { } trip) return;
        FlightsError = null;
        FlightsMessage = null;
        OutboundFlightNumber = OutboundFlight?.FlightNumber ?? "";
        OutboundFlightDate = (OutboundFlight?.Date ?? trip.StartDate).ToDateTime(TimeOnly.MinValue);
        OutboundFlightTime = OutboundFlight?.Time.ToTimeSpan() ?? DefaultFlightTime;
        OutboundFlightTimeChoices = FlightTimeChoicesWith(OutboundFlightTime);
        ReturnFlightNumber = ReturnFlight?.FlightNumber ?? "";
        ReturnFlightDate = (ReturnFlight?.Date ?? trip.EndDate).ToDateTime(TimeOnly.MinValue);
        ReturnFlightTime = ReturnFlight?.Time.ToTimeSpan() ?? DefaultFlightTime;
        ReturnFlightTimeChoices = FlightTimeChoicesWith(ReturnFlightTime);
        IsEditingFlights = true;
    }

    [RelayCommand]
    private void CancelFlights()
    {
        FlightsError = null;
        IsEditingFlights = false;
    }

    private bool CanSaveFlights() => !IsSavingFlights;

    [RelayCommand(CanExecute = nameof(CanSaveFlights))]
    private async Task SaveFlightsAsync(CancellationToken cancellationToken)
    {
        if (loadedTrip is not { } trip || !CanAddFlights) return;
        FlightsError = null;
        FlightsMessage = null;
        var outbound = FormFlight(OutboundFlightNumber, OutboundFlightDate, OutboundFlightTime);
        var back = FormFlight(ReturnFlightNumber, ReturnFlightDate, ReturnFlightTime);
        if (outbound is not null && !FlightRules.IsValidNumber(outbound.FlightNumber)
            || back is not null && !FlightRules.IsValidNumber(back.FlightNumber))
        {
            FlightsError = FlightRules.InvalidNumberMessage;
            return;
        }
        if (FlightRules.Check(trip.StartDate, trip.EndDate, outbound, back) is { } problem)
        {
            FlightsError = problem;
            return;
        }
        await ChangeFlightsAsync(outbound, back, cancellationToken);
    }

    /// <summary>Removes both of your flights, and the arrival and departure times only they had set.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveFlights))]
    private Task ClearFlightsAsync(CancellationToken cancellationToken) =>
        loadedTrip is null ? Task.CompletedTask : ChangeFlightsAsync(null, null, cancellationToken);

    /// <summary>The Remove link on one of your own flights in the list.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveFlights))]
    private Task RemoveFlightAsync(GroupFlightViewModel? flight, CancellationToken cancellationToken)
    {
        if (flight is null || !flight.IsMine || loadedTrip is null) return Task.CompletedTask;
        return ChangeFlightsAsync(flight.Direction == FlightDirection.Outbound ? null : OutboundFlight,
            flight.Direction == FlightDirection.Return ? null : ReturnFlight, cancellationToken);
    }

    // Sends only what changed: a flight one way is added (replacing yours that way) or removed.
    private async Task ChangeFlightsAsync(TripFlightDto? outbound, TripFlightDto? back, CancellationToken cancellationToken)
    {
        IsSavingFlights = true;
        try
        {
            foreach (var (direction, wanted, mine) in new[]
                     {
                         (FlightDirection.Outbound, outbound, MyOutboundFlight),
                         (FlightDirection.Return, back, MyReturnFlight)
                     })
            {
                if (wanted is not null && wanted != mine?.Flight)
                    ShowGroupFlights(await api.AddFlightAsync(TripId, new AddFlightRequest
                        { Direction = direction, FlightNumber = wanted.FlightNumber, Date = wanted.Date, Time = wanted.Time }, cancellationToken));
                else if (wanted is null && mine is not null)
                    ShowGroupFlights(await api.RemoveFlightAsync(TripId, mine.Id, cancellationToken));
            }
            IsEditingFlights = false;
            FlightsMessage = !HasFlights ? "Flights removed."
                : HasItinerary ? "Saved. Plan the trip again so the first and last days fit the flights."
                : "Saved. The plan will start after everyone lands and end before the first person leaves.";
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { FlightsError = Describe(ex, "Saving your flights"); }
        finally { IsSavingFlights = false; }
    }

    // Loads everyone's flights with the trip. A bonus like the weather: if it fails the card just lists none.
    private async Task LoadFlightsAsync(CancellationToken cancellationToken)
    {
        try { ShowGroupFlights(await api.GetFlightsAsync(TripId, cancellationToken)); }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex) || ex is NotSupportedException) { }
    }

    private void ShowGroupFlights(TripFlightsDto answer)
    {
        GroupFlights.Clear();
        foreach (var flight in answer.Flights) GroupFlights.Add(new GroupFlightViewModel(flight));
        OnPropertyChanged(nameof(HasGroupFlights));
        MyOutboundFlight = answer.Flights.FirstOrDefault(f => f.IsMine && f.Direction == FlightDirection.Outbound);
        MyReturnFlight = answer.Flights.FirstOrDefault(f => f.IsMine && f.Direction == FlightDirection.Return);
        CanAddFlights = answer.CanAdd;
        // The flights set the trip's arrival and departure: keep the trip in step, as Choose on a hotel sends them back.
        if (loadedTrip is { } trip)
        {
            loadedTrip = trip with { ArrivalTimeLocal = answer.ArrivalTimeLocal, DepartureTimeLocal = answer.DepartureTimeLocal };
            ShowTravelTimes(answer.ArrivalTimeLocal, answer.DepartureTimeLocal);
        }
        ShowFlightLabels();
    }

    // Called with every trip the page shows (ShowTravelDetails).
    private void ShowFlights(TripDetailDto trip)
    {
        // Until everyone's flights have loaded, the role decides (an editor or the owner adds flights).
        if (GroupFlights.Count == 0) CanAddFlights = trip.Role.CanEditPlan();
        OnPropertyChanged(nameof(FindFlightsUri));
        ShowFlightLabels();
    }

    // "✈ TP1234 lands 14:30" on day 1 and "✈ TP1235 leaves 18:00" on the last day, everyone's, with the name of who
    // flies when more than one person has a flight.
    private void ShowFlightLabels()
    {
        if (loadedTrip is not { } trip) return;
        var named = GroupFlights.Select(f => f.Flight.AddedBy).Distinct().Count() > 1;
        string Label(GroupFlightViewModel flight)
        {
            var text = flight.Direction == FlightDirection.Outbound
                ? FlightRules.OutboundLabel(trip.StartDate, flight.Flight.Flight)
                : FlightRules.ReturnLabel(trip.EndDate, flight.Flight.Flight);
            return named ? $"{text} ({flight.Flight.AddedBy})" : text;
        }
        foreach (var day in Days)
        {
            var labels = new List<string>();
            if (day.DayNumber == 1) labels.AddRange(GroupFlights.Where(f => f.Direction == FlightDirection.Outbound).Select(Label));
            if (day.DayNumber == Days.Count) labels.AddRange(GroupFlights.Where(f => f.Direction == FlightDirection.Return).Select(Label));
            day.FlightText = labels.Count == 0 ? null : string.Join("  ·  ", labels);
        }
    }

    private static TripFlightDto? FormFlight(string number, DateTime date, TimeSpan time)
    {
        var normalized = FlightRules.Normalize(number);
        return normalized.Length == 0 ? null
            : new TripFlightDto(normalized, DateOnly.FromDateTime(date), new TimeOnly(time.Hours, time.Minutes));
    }

    private static string FormatWhen(TripFlightDto flight) =>
        $"{flight.Date.ToString("ddd d MMM", CultureInfo.CurrentCulture)}, {flight.Time:HH\\:mm}";
}

/// <summary>One flight in the card's list: "✈ TP1234 · Antoine · lands Mon 4 Jan, 14:30", with Remove on your own.</summary>
public sealed class GroupFlightViewModel(GroupFlightDto flight)
{
    public GroupFlightDto Flight { get; } = flight;
    public FlightDirection Direction => Flight.Direction;
    public bool IsMine => Flight.IsMine;
    public string Text => FlightRules.GroupLabel(Flight);
}

public partial class TripDayViewModel
{
    /// <summary>"✈ TP1234 lands 14:30" on the first day, "✈ TP1235 leaves 18:00" on the last; null on other days.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFlight))]
    private string? flightText;
    public bool HasFlight => FlightText is not null;
}
