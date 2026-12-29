using System.Globalization;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public sealed class FlightRulesTests : IDisposable
{
    private static readonly DateOnly Start = new(2027, 1, 1);
    private static readonly DateOnly End = new(2027, 1, 4);
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;
    public FlightRulesTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    public void Dispose() => CultureInfo.CurrentCulture = previous;

    [Theory]
    [InlineData("TP1234", true)]
    [InlineData("tp 1234", true)]
    [InlineData("TP-1234", true)]
    [InlineData("U21234", true)]
    [InlineData("9W12", true)]
    [InlineData("BA1A", true)]
    [InlineData("TP", false)]
    [InlineData("TP12345", false)]
    [InlineData("1234", false)]
    [InlineData("TAP123", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void FlightNumbersAreAnAirlineCodeAndUpToFourDigits(string? number, bool valid) =>
        Assert.Equal(valid, FlightRules.IsValidNumber(number));

    [Fact]
    public void NumbersAreWrittenTheUsualWay() => Assert.Equal("TP1234", FlightRules.Normalize(" tp-12 34 "));

    [Fact]
    public void FlightsOnTheFirstAndLastDaySetArrivalAndDeparture()
    {
        var outbound = new TripFlightDto("TP1234", Start, new TimeOnly(14, 30));
        var back = new TripFlightDto("TP1235", End, new TimeOnly(18, 0));
        Assert.Null(FlightRules.Check(Start, End, outbound, back));
        Assert.Equal(new TimeOnly(14, 30), FlightRules.ArrivalTime(Start, outbound));
        Assert.Equal(new TimeOnly(18, 0), FlightRules.DepartureTime(End, back));
        Assert.Equal("✈ TP1234 lands 14:30", FlightRules.OutboundLabel(Start, outbound));
        Assert.Equal("✈ TP1235 leaves 18:00", FlightRules.ReturnLabel(End, back));
    }

    [Fact]
    public void LandingTheEveningBeforeLeavesTheFirstDayFree()
    {
        var outbound = new TripFlightDto("TP1234", Start.AddDays(-1), new TimeOnly(22, 10));
        var back = new TripFlightDto("TP1235", End.AddDays(1), new TimeOnly(0, 40));
        Assert.Null(FlightRules.Check(Start, End, outbound, back));
        Assert.Null(FlightRules.ArrivalTime(Start, outbound));
        Assert.Null(FlightRules.DepartureTime(End, back));
        Assert.Equal("✈ TP1234 lands Thu 31 Dec 22:10", FlightRules.OutboundLabel(Start, outbound));
        Assert.Equal("✈ TP1235 leaves Tue 5 Jan 00:40", FlightRules.ReturnLabel(End, back));
    }

    [Fact]
    public void FlightsOutsideTheTripAreRefused()
    {
        Assert.Equal("The outbound flight should land on Fri 1 Jan, or the evening before.",
            FlightRules.Check(Start, End, new TripFlightDto("TP1", Start.AddDays(1), new TimeOnly(9, 0)), null));
        Assert.Equal("The return flight should leave on Mon 4 Jan, or just after midnight.",
            FlightRules.Check(Start, End, null, new TripFlightDto("TP2", End.AddDays(-1), new TimeOnly(9, 0))));
        // A one-day trip: leaving before landing.
        Assert.Equal("The return flight must leave after the outbound flight lands.",
            FlightRules.Check(Start, Start, new TripFlightDto("TP1", Start, new TimeOnly(15, 0)), new TripFlightDto("TP2", Start, new TimeOnly(9, 0))));
    }

    [Fact]
    public void GoogleFlightsGetsTheDestinationAndDates()
    {
        Assert.Equal("https://www.google.com/travel/flights?q=Flights%20to%20S%C3%A3o%20Paulo%20on%202027-01-01%20through%202027-01-04",
            FlightRules.GoogleFlightsLink(" São Paulo ", Start, End).AbsoluteUri);
        Assert.Equal("https://www.google.com/travel/flights?q=Flights%20to%20Rome%20on%202027-01-01",
            FlightRules.GoogleFlightsLink("Rome", Start, Start).AbsoluteUri);
    }
}

public sealed class TripFlightsViewModelTests : IDisposable
{
    private readonly StubTripsApi api = new();
    private readonly StubLauncher launcher = new();
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;
    public TripFlightsViewModelTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    public void Dispose() => CultureInfo.CurrentCulture = previous;

    // A 3-day trip to Lisbon starting in 10 days, already planned.
    private async Task<(TripViewModel Vm, TripDetailDto Trip)> PlannedAsync()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = new TripViewModel(api, new StubNavigation(), launcher, TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        return (vm, trip);
    }

    [Fact]
    public async Task FindFlightsOpensGoogleFlightsForTheDestinationAndDates()
    {
        var (vm, trip) = await PlannedAsync();
        await vm.FindFlightsCommand.ExecuteAsync(null);
        var opened = Assert.Single(launcher.Opened);
        Assert.Equal(FlightRules.GoogleFlightsLink("Lisbon", trip.StartDate, trip.EndDate), opened);
        Assert.Contains("Lisbon", Uri.UnescapeDataString(opened.Query));
        Assert.Contains(trip.StartDate.ToString("yyyy-MM-dd"), opened.Query);
        Assert.Contains(trip.EndDate.ToString("yyyy-MM-dd"), opened.Query);
    }

    [Fact]
    public async Task AddingFlightsSavesThemAndShowsThemOnTheFirstAndLastDay()
    {
        var (vm, trip) = await PlannedAsync();
        Assert.False(vm.HasFlights);
        Assert.Equal("Add my flight", vm.FlightsButtonText);

        vm.EditFlightsCommand.Execute(null);
        Assert.True(vm.IsEditingFlights);
        Assert.Equal(trip.StartDate.ToDateTime(TimeOnly.MinValue), vm.OutboundFlightDate);
        Assert.Equal(trip.EndDate.ToDateTime(TimeOnly.MinValue), vm.ReturnFlightDate);
        vm.OutboundFlightNumber = "tp 1234";
        vm.OutboundFlightTime = new TimeSpan(14, 30, 0);
        vm.ReturnFlightNumber = "TP1235";
        vm.ReturnFlightTime = new TimeSpan(18, 0, 0);
        await vm.SaveFlightsCommand.ExecuteAsync(null);

        var (tripId, request) = Assert.Single(api.FlightSaves);
        Assert.Equal(trip.Id, tripId);
        Assert.Equal(new TripFlightDto("TP1234", trip.StartDate, new TimeOnly(14, 30)), request.OutboundFlight);
        Assert.Equal(new TripFlightDto("TP1235", trip.EndDate, new TimeOnly(18, 0)), request.ReturnFlight);
        Assert.False(vm.IsEditingFlights);
        Assert.True(vm.HasFlights);
        Assert.Equal("Change my flights", vm.FlightsButtonText);
        Assert.Equal($"TP1234 · lands {trip.StartDate:ddd d MMM}, 14:30", vm.OutboundFlightText);
        Assert.Equal("Saved. Plan the trip again so the first and last days fit your flights.", vm.FlightsMessage);
        // The trip's arrival and departure follow the flights.
        Assert.Equal("Arrive 14:30 · Leave 18:00", vm.TravelTimesText);
        Assert.Equal("✈ TP1234 lands 14:30", vm.Days[0].FlightText);
        Assert.Null(vm.Days[1].FlightText);
        Assert.Equal("✈ TP1235 leaves 18:00", vm.Days[2].FlightText);
    }

    [Fact]
    public async Task FlightsShowWhenTheTripOpens()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        await api.Inner.SaveFlightsAsync(trip.Id, new TripFlightsRequest
        {
            OutboundFlight = new TripFlightDto("TP1234", trip.StartDate, new TimeOnly(9, 15))
        });
        var vm = new TripViewModel(api, new StubNavigation(), launcher, TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.HasOutboundFlight);
        Assert.False(vm.HasReturnFlight);
        Assert.Equal("✈ TP1234 lands 09:15", vm.Days[0].FlightText);
        Assert.True(vm.Days[0].HasFlight);
        Assert.False(vm.Days[2].HasFlight);
    }

    [Theory]
    [InlineData("TAP1234", 0, "Enter a flight number like TP1234: the airline's two-character code, then up to four digits.")]
    [InlineData("TP1234", 1, "should land on")]
    public async Task MistakesAreCaughtBeforeSaving(string number, int daysAfterStart, string error)
    {
        var (vm, trip) = await PlannedAsync();
        vm.EditFlightsCommand.Execute(null);
        vm.OutboundFlightNumber = number;
        vm.OutboundFlightDate = trip.StartDate.AddDays(daysAfterStart).ToDateTime(TimeOnly.MinValue);
        await vm.SaveFlightsCommand.ExecuteAsync(null);
        Assert.Empty(api.FlightSaves);
        Assert.Contains(error, vm.FlightsError);
        Assert.True(vm.IsEditingFlights);
    }

    [Fact]
    public async Task AnEmptyNumberLeavesThatFlightOut()
    {
        var (vm, _) = await PlannedAsync();
        vm.EditFlightsCommand.Execute(null);
        vm.ReturnFlightNumber = "TP1235";
        await vm.SaveFlightsCommand.ExecuteAsync(null);
        var request = Assert.Single(api.FlightSaves).Request;
        Assert.Null(request.OutboundFlight);
        Assert.NotNull(request.ReturnFlight);
        Assert.Equal("Leave 12:00", vm.TravelTimesText);
    }

    [Fact]
    public async Task RemovingTheFlightsClearsTheTimesTheySet()
    {
        var (vm, _) = await PlannedAsync();
        vm.EditFlightsCommand.Execute(null);
        vm.OutboundFlightNumber = "TP1234";
        vm.ReturnFlightNumber = "TP1235";
        await vm.SaveFlightsCommand.ExecuteAsync(null);

        await vm.ClearFlightsCommand.ExecuteAsync(null);

        Assert.False(vm.HasFlights);
        Assert.Equal("Flights removed.", vm.FlightsMessage);
        Assert.Equal("", vm.TravelTimesText);
        Assert.All(vm.Days, day => Assert.Null(day.FlightText));
        Assert.Equal(new TripFlightsRequest(), api.FlightSaves[^1].Request);
    }

    [Fact]
    public async Task CancelLeavesTheSavedFlightsAlone()
    {
        var (vm, _) = await PlannedAsync();
        vm.EditFlightsCommand.Execute(null);
        vm.OutboundFlightNumber = "TP1234";
        vm.CancelFlightsCommand.Execute(null);
        Assert.False(vm.IsEditingFlights);
        Assert.Empty(api.FlightSaves);
        Assert.False(vm.HasFlights);
    }

    [Fact]
    public async Task AServerErrorIsShownInTheForm()
    {
        var (vm, _) = await PlannedAsync();
        vm.EditFlightsCommand.Execute(null);
        vm.OutboundFlightNumber = "TP1234";
        api.Error = new TripsApiException("Wait for planning to finish before changing your flights.");
        await vm.SaveFlightsCommand.ExecuteAsync(null);
        Assert.Equal("Wait for planning to finish before changing your flights.", vm.FlightsError);
        Assert.True(vm.IsEditingFlights);
    }

    [Fact]
    public async Task EditingTheTripDatesDropsAFlightThatNoLongerFits()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1);
        await api.Inner.SaveFlightsAsync(trip.Id, new TripFlightsRequest
        {
            OutboundFlight = new TripFlightDto("TP1234", trip.StartDate, new TimeOnly(9, 15)),
            ReturnFlight = new TripFlightDto("TP1235", trip.EndDate, new TimeOnly(18, 0))
        });
        var request = new TripRequest
        {
            DestinationName = "Lisbon", StartDate = trip.StartDate, EndDate = trip.EndDate.AddDays(2), InterestIds = [1]
        };
        var saved = await api.Inner.SaveTripAsync(trip.Id, request, regenerate: false);
        Assert.NotNull(saved.OutboundFlight);
        Assert.Null(saved.ReturnFlight);
    }
}
