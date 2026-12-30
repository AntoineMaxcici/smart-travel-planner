using System.ComponentModel.DataAnnotations;

namespace TravelPlanner.Core.Dtos;

public static class TripGroupRules
{
    /// <summary>The owner and up to the trip's friends.</summary>
    public const int MaximumPeople = 21;
    public const int MaximumInterestsLength = 300;
    public const int MaximumStopNameLength = 200;
    /// <summary>How many voted stops are sent to the planner, so the prompt stays small.</summary>
    public const int MaximumVotedStops = 40;
}

/// <summary>One person's wishes on a group trip, for the Friends tab.</summary>
public sealed record GroupPreferenceDto(string UserId, string Name, string? Interests, TripBudgetLevel? BudgetLevel, bool IsYou);

/// <summary>The votes on one stop: how many people want it, how many don't, and the signed-in person's vote.</summary>
public sealed record StopVoteSummaryDto(string StopName, int Up, int Down, int MyVote);

/// <summary>GET /api/trips/{id}/group: everyone's wishes and the votes on stops.</summary>
public sealed record TripGroupDto(IReadOnlyList<GroupPreferenceDto> Preferences, IReadOnlyList<StopVoteSummaryDto> Votes);

/// <summary>PUT /api/trips/{id}/group/preferences/me.</summary>
public sealed record SaveGroupPreferenceRequest
{
    /// <summary>Free text, such as "street food, football, no museums".</summary>
    [StringLength(TripGroupRules.MaximumInterestsLength)]
    public string? Interests { get; init; }

    [EnumDataType(typeof(TripBudgetLevel))]
    public TripBudgetLevel? BudgetLevel { get; init; }
}

/// <summary>PUT /api/trips/{id}/group/votes: 1 wants the stop, -1 doesn't, 0 takes the vote back.</summary>
public sealed record StopVoteRequest
{
    [Required, StringLength(TripGroupRules.MaximumStopNameLength, MinimumLength = 1)]
    public string StopName { get; init; } = "";

    [Range(-1, 1)]
    public int Vote { get; init; }
}
