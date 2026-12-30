using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Data.Entities;

/// <summary>
/// One person's flight on a trip: the owner's or a friend's. The outbound time is when it lands, the return time when it
/// leaves, both local at the destination. Each person has at most one flight each way. Deleted with the trip or the user.
/// </summary>
public class TripFlight
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public Trip Trip { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public FlightDirection Direction { get; set; }
    public string FlightNumber { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public TimeOnly Time { get; set; }

    public TripFlightDto ToFlightDto() => new(FlightNumber, Date, Time);
}
