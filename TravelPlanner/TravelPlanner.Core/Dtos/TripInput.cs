using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace TravelPlanner.Core.Dtos;

[JsonConverter(typeof(JsonStringEnumConverter<TripBudgetLevel>))]
public enum TripBudgetLevel { Low, Medium, High }

public sealed record TripInput : IValidatableObject
{
    public const int MaximumDays = 14;

    [Required, StringLength(200)]
    public string DestinationName { get; init; } = "";

    [RegularExpression("^[A-Z]{2}$")]
    public string? DestinationCountryCode { get; init; }

    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }

    [EnumDataType(typeof(TripBudgetLevel))]
    public TripBudgetLevel BudgetLevel { get; init; } = TripBudgetLevel.Medium;

    [Required, MaxLength(10)]
    public IReadOnlyList<string> Interests { get; init; } = [];

    [StringLength(2000)]
    public string? Notes { get; init; }

    /// <summary>Where the traveller stays; each day starts and ends near it.</summary>
    [StringLength(StayRules.MaximumAddressLength)]
    public string? StayAddress { get; init; }

    /// <summary>Local arrival time on the first day; nothing is planned before it.</summary>
    public TimeOnly? ArrivalTimeLocal { get; init; }

    /// <summary>Local departure time on the last day; stops end well before it.</summary>
    public TimeOnly? DepartureTimeLocal { get; init; }

    /// <summary>Places the traveller wants to go; each one is planned as a stop on a fitting day.</summary>
    [MaxLength(StayRules.MaximumMustSeePlaces)]
    public IReadOnlyList<string>? MustSeePlaces { get; init; }

    /// <summary>
    /// Group trips: what each person on the trip asked for (their interests and budget). The plan balances them.
    /// </summary>
    [MaxLength(TripGroupRules.MaximumPeople)]
    public IReadOnlyList<GroupMemberInput>? Group { get; init; }

    /// <summary>Stops the group voted for: keep them in the plan.</summary>
    [MaxLength(TripGroupRules.MaximumVotedStops)]
    public IReadOnlyList<string>? LikedStops { get; init; }

    /// <summary>Stops the group voted against: leave them out.</summary>
    [MaxLength(TripGroupRules.MaximumVotedStops)]
    public IReadOnlyList<string>? DislikedStops { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var error in TripRules.ValidateDates(StartDate, EndDate, TripRules.Clock(validationContext)))
            yield return error;
        if (Interests is not null && Interests.Any(interest => string.IsNullOrWhiteSpace(interest) || interest.Length > 100))
            yield return new("Each interest must contain between 1 and 100 characters.", [nameof(Interests)]);
    }
}

/// <summary>One traveller's wishes for a group trip, as the planner sees them (no names or ids).</summary>
public sealed record GroupMemberInput
{
    [StringLength(TripGroupRules.MaximumInterestsLength)]
    public string? Interests { get; init; }

    [EnumDataType(typeof(TripBudgetLevel))]
    public TripBudgetLevel? BudgetLevel { get; init; }
}
