using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Trips;

// Reads and changes everyone's flights on a trip (Trip.Flights, which must be loaded), and keeps the trip's arrival and
// departure times in step with them: the plan starts once the last person has landed on the first day and ends before
// the first person leaves on the last day (FlightRules). A time typed by hand stays until a flight sets one.
public static class TripFlights
{
    /// <summary>The owner's flight there, for app versions from before group flights.</summary>
    public static TripFlightDto? Outbound(Trip trip) => Own(trip, trip.UserId, FlightDirection.Outbound)?.ToFlightDto();

    /// <summary>The owner's flight back, for app versions from before group flights.</summary>
    public static TripFlightDto? Return(Trip trip) => Own(trip, trip.UserId, FlightDirection.Return)?.ToFlightDto();

    public static TripFlight? Own(Trip trip, string userId, FlightDirection direction) =>
        trip.Flights.FirstOrDefault(f => f.UserId == userId && f.Direction == direction);

    /// <summary>The arrival time everyone's flights set, or null when nobody lands on the first day.</summary>
    public static TimeOnly? ArrivalTime(Trip trip) =>
        FlightRules.GroupArrivalTime(trip.StartDate, Way(trip, FlightDirection.Outbound));

    /// <summary>The departure time everyone's flights set, or null when nobody leaves on the last day.</summary>
    public static TimeOnly? DepartureTime(Trip trip) =>
        FlightRules.GroupDepartureTime(trip.EndDate, Way(trip, FlightDirection.Return));

    /// <summary>Saves this person's flight one way, replacing their earlier one that way.</summary>
    public static void Add(Trip trip, string userId, FlightDirection direction, TripFlightDto flight) => Change(trip, direction, () =>
    {
        var row = Own(trip, userId, direction);
        if (row is null)
        {
            row = new TripFlight { UserId = userId, Direction = direction };
            trip.Flights.Add(row);
        }
        row.FlightNumber = FlightRules.Normalize(flight.FlightNumber);
        row.Date = flight.Date;
        row.Time = new TimeOnly(flight.Time.Hour, flight.Time.Minute);
    });

    public static void Remove(Trip trip, TripFlight flight) => Change(trip, flight.Direction, () => trip.Flights.Remove(flight));

    /// <summary>Takes a person's flights off the trip: they left it or were taken off it.</summary>
    public static void RemovePerson(Trip trip, string userId)
    {
        foreach (var flight in trip.Flights.Where(f => f.UserId == userId).ToList()) Remove(trip, flight);
    }

    /// <summary>Saves both of this person's flights (null removes one): PUT /api/trips/{id}/flights.</summary>
    public static void Set(Trip trip, string userId, TripFlightDto? outbound, TripFlightDto? back)
    {
        foreach (var (direction, flight) in new[] { (FlightDirection.Outbound, outbound), (FlightDirection.Return, back) })
        {
            if (flight is not null) Add(trip, userId, direction, flight);
            else if (Own(trip, userId, direction) is { } old) Remove(trip, old);
        }
    }

    /// <summary>After the trip's dates change: removes the flights that no longer fit, with the times only they had set.</summary>
    public static void DropFlightsOutsideDates(Trip trip)
    {
        var gone = trip.Flights.Where(f => !FlightRules.Fits(trip.StartDate, trip.EndDate, f.Direction, f.ToFlightDto())).ToList();
        if (gone.Count == 0) return;
        foreach (var flight in gone) trip.Flights.Remove(flight);
        // A time one of them had set is now whatever the flights left set (or none); any other time was typed and stays.
        if (gone.Any(f => f.Direction == FlightDirection.Outbound && f.Time == trip.ArrivalTimeLocal))
            trip.ArrivalTimeLocal = ArrivalTime(trip);
        if (gone.Any(f => f.Direction == FlightDirection.Return && f.Time == trip.DepartureTimeLocal))
            trip.DepartureTimeLocal = DepartureTime(trip);
    }

    /// <summary>Everyone's flights for the app: outbound first, each way by date and time.</summary>
    public static IReadOnlyList<GroupFlightDto> List(Trip trip, string userId) => trip.Flights
        .OrderBy(f => f.Direction).ThenBy(f => f.Date).ThenBy(f => f.Time).ThenBy(f => f.Id)
        .Select(f => new GroupFlightDto
        {
            Id = f.Id, Direction = f.Direction, FlightNumber = f.FlightNumber, Date = f.Date, Time = f.Time,
            AddedBy = f.User?.DisplayName ?? f.User?.UserName ?? "",
            IsMine = f.UserId == userId
        })
        .ToArray();

    // Only the way that changed is touched. While anyone flies that way, the flights decide its time (none when they all
    // land the evening before or leave after midnight). When the last flight that way goes, the time it had set goes
    // with it, and a time typed by hand stays.
    private static void Change(Trip trip, FlightDirection direction, Action change)
    {
        var outbound = direction == FlightDirection.Outbound;
        var before = outbound ? ArrivalTime(trip) : DepartureTime(trip);
        change();
        var current = outbound ? trip.ArrivalTimeLocal : trip.DepartureTimeLocal;
        var updated = Way(trip, direction).Any() ? ArrivalOrDeparture(trip, direction)
            : before is not null && current == before ? null
            : current;
        if (outbound) trip.ArrivalTimeLocal = updated;
        else trip.DepartureTimeLocal = updated;
    }

    private static TimeOnly? ArrivalOrDeparture(Trip trip, FlightDirection direction) =>
        direction == FlightDirection.Outbound ? ArrivalTime(trip) : DepartureTime(trip);

    private static IEnumerable<TripFlightDto> Way(Trip trip, FlightDirection direction) =>
        trip.Flights.Where(f => f.Direction == direction).Select(f => f.ToFlightDto());
}
