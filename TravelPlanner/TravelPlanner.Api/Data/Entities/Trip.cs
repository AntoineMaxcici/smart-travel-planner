namespace TravelPlanner.Api.Data.Entities;

public class Trip
{
    public int Id { get; set; }

    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    public string DestinationName { get; set; } = string.Empty;
    public string? DestinationCountryCode { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public BudgetLevel BudgetLevel { get; set; }
    public TripStatus Status { get; set; } = TripStatus.Draft;
    public string? Notes { get; set; }
    /// <summary>Where the traveller stays ("Hotel Avenida Palace" or an address); days start and end near it.</summary>
    public string? StayAddress { get; set; }
    /// <summary>Local arrival time on the first day (a flight or train); no stops are planned before it.</summary>
    public TimeOnly? ArrivalTimeLocal { get; set; }
    /// <summary>Local departure time on the last day; stops end well before it.</summary>
    public TimeOnly? DepartureTimeLocal { get; set; }
    // The traveller's flights (PUT /api/trips/{id}/flights). The outbound time is when it lands, the return time when
    // it leaves, both local at the destination. A flight is all three columns or none (TripFlights reads and writes them).
    public string? OutboundFlightNumber { get; set; }
    public DateOnly? OutboundFlightDate { get; set; }
    public TimeOnly? OutboundFlightTime { get; set; }
    public string? ReturnFlightNumber { get; set; }
    public DateOnly? ReturnFlightDate { get; set; }
    public TimeOnly? ReturnFlightTime { get; set; }

    /// <summary>Places the traveller wants to go ("Pastéis de Belém"); the planner puts each one on a day.</summary>
    public List<string> MustSeePlaces { get; set; } = new();
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<TripInterest> TripInterests { get; set; } = new();

    public List<GenerationRun> GenerationRuns { get; set; } = new();
    public List<Itinerary> Itineraries { get; set; } = new();
    public List<TripExpense> Expenses { get; set; } = new();
    public List<TripMember> Members { get; set; } = new();
    public List<TripInvite> Invites { get; set; } = new();
}