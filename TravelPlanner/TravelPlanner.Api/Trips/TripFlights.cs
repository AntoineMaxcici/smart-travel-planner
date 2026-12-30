using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Trips;

// Reads and writes a trip's two flights (three columns each), and keeps the trip's arrival and departure times in step
// with them so the planner starts after landing and ends before leaving (FlightRules).
public static class TripFlights
{
    public static TripFlightDto? Outbound(Trip trip) =>
        trip is { OutboundFlightNumber: { } number, OutboundFlightDate: { } date, OutboundFlightTime: { } time }
            ? new TripFlightDto(number, date, time) : null;

    public static TripFlightDto? Return(Trip trip) =>
        trip is { ReturnFlightNumber: { } number, ReturnFlightDate: { } date, ReturnFlightTime: { } time }
            ? new TripFlightDto(number, date, time) : null;

    /// <summary>Saves both flights. Arrival and departure follow them; removing a flight clears the time it had set.</summary>
    public static void Set(Trip trip, TripFlightDto? outbound, TripFlightDto? back)
    {
        var oldArrival = FlightRules.ArrivalTime(trip.StartDate, Outbound(trip));
        var oldDeparture = FlightRules.DepartureTime(trip.EndDate, Return(trip));
        outbound = Normalized(outbound);
        back = Normalized(back);

        trip.OutboundFlightNumber = outbound?.FlightNumber;
        trip.OutboundFlightDate = outbound?.Date;
        trip.OutboundFlightTime = outbound?.Time;
        trip.ReturnFlightNumber = back?.FlightNumber;
        trip.ReturnFlightDate = back?.Date;
        trip.ReturnFlightTime = back?.Time;

        if (outbound is not null) trip.ArrivalTimeLocal = FlightRules.ArrivalTime(trip.StartDate, outbound);
        else if (oldArrival is not null && trip.ArrivalTimeLocal == oldArrival) trip.ArrivalTimeLocal = null;
        if (back is not null) trip.DepartureTimeLocal = FlightRules.DepartureTime(trip.EndDate, back);
        else if (oldDeparture is not null && trip.DepartureTimeLocal == oldDeparture) trip.DepartureTimeLocal = null;
    }

    /// <summary>After the trip's dates change: removes a flight that no longer fits, with the time it had set.</summary>
    public static void DropFlightsOutsideDates(Trip trip)
    {
        var outbound = Outbound(trip);
        var back = Return(trip);
        var keepOutbound = outbound is not null && FlightRules.FitsOutbound(trip.StartDate, outbound);
        var keepReturn = back is not null && FlightRules.FitsReturn(trip.EndDate, back);
        if ((outbound is null || keepOutbound) && (back is null || keepReturn)) return;
        if (outbound is not null && !keepOutbound)
        {
            if (trip.ArrivalTimeLocal == outbound.Time) trip.ArrivalTimeLocal = null;
            trip.OutboundFlightNumber = null;
            trip.OutboundFlightDate = null;
            trip.OutboundFlightTime = null;
        }
        if (back is not null && !keepReturn)
        {
            if (trip.DepartureTimeLocal == back.Time) trip.DepartureTimeLocal = null;
            trip.ReturnFlightNumber = null;
            trip.ReturnFlightDate = null;
            trip.ReturnFlightTime = null;
        }
    }

    private static TripFlightDto? Normalized(TripFlightDto? flight) =>
        flight is null ? null : flight with { FlightNumber = FlightRules.Normalize(flight.FlightNumber), Time = new TimeOnly(flight.Time.Hour, flight.Time.Minute) };
}
