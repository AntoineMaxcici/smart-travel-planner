using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Data.Entities;

/// <summary>One person's wishes on a group trip (the owner or a friend): the plan tries to suit everyone.</summary>
public class TripPreference
{
    public int TripId { get; set; }
    public Trip Trip { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public string? Interests { get; set; }
    public TripBudgetLevel? BudgetLevel { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// A vote for (+1) or against (-1) a stop, by its name, so it carries over to new versions of the plan.
/// </summary>
public class StopVote
{
    public int TripId { get; set; }
    public Trip Trip { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public string StopName { get; set; } = string.Empty;
    public int Vote { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
