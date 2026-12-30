using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

// The Flights card on the Trip page, kept in its own file (and its own block in TripPage.xaml) so it stays apart from
// the rest of the Trip page. "Find flights" opens Google Flights with the destination and dates filled in; "Add my
// flight" saves the flight there and back, which also sets the trip's arrival and departure times for the planner.
public partial class TripViewModel
{
    /// <summary>The time the time pickers start at for a new flight.</summary>
    private static readonly TimeSpan DefaultFlightTime = new(12, 0, 0);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOutboundFlight), nameof(OutboundFlightText), nameof(HasFlights),
         nameof(FlightsButtonText))]
    private TripFlightDto? outboundFlight;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasReturnFlight), nameof(ReturnFlightText), nameof(HasFlights),
         nameof(FlightsButtonText))]
    private TripFlightDto? returnFlight;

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
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveFlightsCommand), nameof(ClearFlightsCommand))]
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
        if (loadedTrip is not { } trip) return;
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
        await SendFlightsAsync(new TripFlightsRequest { OutboundFlight = outbound, ReturnFlight = back }, cancellationToken);
    }

    /// <summary>Removes both flights, and the arrival and departure times they had set.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveFlights))]
    private Task ClearFlightsAsync(CancellationToken cancellationToken) =>
        loadedTrip is null ? Task.CompletedTask : SendFlightsAsync(new TripFlightsRequest(), cancellationToken);

    private async Task SendFlightsAsync(TripFlightsRequest request, CancellationToken cancellationToken)
    {
        IsSavingFlights = true;
        try
        {
            var saved = await api.SaveFlightsAsync(TripId, request, cancellationToken);
            ShowTravelDetails(saved);
            IsEditingFlights = false;
            FlightsMessage = !HasFlights ? "Flights removed."
                : HasItinerary ? "Saved. Plan the trip again so the first and last days fit your flights."
                : "Saved. The plan will start after you land and end before you leave.";
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { FlightsError = Describe(ex, "Saving your flights"); }
        finally { IsSavingFlights = false; }
    }

    // Called with every trip the page shows (ShowTravelDetails).
    private void ShowFlights(TripDetailDto trip)
    {
        OutboundFlight = trip.OutboundFlight;
        ReturnFlight = trip.ReturnFlight;
        OnPropertyChanged(nameof(FindFlightsUri));
        ShowFlightLabels();
    }

    // "✈ TP1234 lands 14:30" on day 1 and "✈ TP1235 leaves 18:00" on the last day.
    private void ShowFlightLabels()
    {
        if (loadedTrip is not { } trip) return;
        foreach (var day in Days)
        {
            var labels = new List<string>();
            if (OutboundFlight is { } outbound && day.DayNumber == 1) labels.Add(FlightRules.OutboundLabel(trip.StartDate, outbound));
            if (ReturnFlight is { } back && day.DayNumber == Days.Count) labels.Add(FlightRules.ReturnLabel(trip.EndDate, back));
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

public partial class TripDayViewModel
{
    /// <summary>"✈ TP1234 lands 14:30" on the first day, "✈ TP1235 leaves 18:00" on the last; null on other days.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFlight))]
    private string? flightText;
    public bool HasFlight => FlightText is not null;
}
