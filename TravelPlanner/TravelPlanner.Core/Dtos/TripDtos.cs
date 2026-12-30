using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace TravelPlanner.Core.Dtos;

// Same values as the database's TripStatus, sent as text ("Draft", "Ready", ...).
[JsonConverter(typeof(JsonStringEnumConverter<TripStatusDto>))]
public enum TripStatusDto { Draft, Generating, Ready, Failed }

public sealed record InterestDto(int Id, string Name, string? Description);

// POST /api/trips/{id}/itinerary/days/{dayNumber}/replan: plans one day again with AI, keeping the other days.
public sealed record ReplanDayRequest
{
    public const int MaximumNoteLength = 300;

    /// <summary>Optional wishes for the new day, such as "more relaxed" or "add a beach".</summary>
    [StringLength(MaximumNoteLength)]
    public string? Note { get; init; }

    /// <summary>
    /// Live replanning: why the rest of the day changes (rain, a full place, running late). Null plans the whole day.
    /// </summary>
    [EnumDataType(typeof(ReplanReason))]
    public ReplanReason? Reason { get; init; }

    /// <summary>
    /// Live replanning: local time to plan from (usually "now"). Stops that start before it are kept as they are and
    /// only the rest of the day is planned again.
    /// </summary>
    public TimeOnly? FromTimeLocal { get; init; }

    /// <summary>Live replanning: the stop that is full or closed, by its number on the day, so it is replaced.</summary>
    [Range(1, 50)]
    public int? SkipStopSortOrder { get; init; }
}

/// <summary>Why the rest of a day is planned again while travelling.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReplanReason>))]
public enum ReplanReason { Rain, PlaceFull, RunningLate, Other }

// PUT /api/trips/{id}/itinerary/days/{dayNumber}/stops/{sortOrder}: the traveller's own changes to one stop.
// Times are local wall-clock times; a cost is per person, in the stop's currency (or the plan's).
public sealed record EditStopRequest : IValidatableObject
{
    public const int MaximumNoteLength = 300;

    public TimeOnly? StartTimeLocal { get; init; }
    public TimeOnly? EndTimeLocal { get; init; }
    [Range(typeof(decimal), "0", "99999999.99", ErrorMessage = "Enter a cost of 0 or more.")]
    public decimal? EstimatedCost { get; init; }
    [StringLength(MaximumNoteLength, ErrorMessage = "Keep the note to 300 characters.")]
    public string? Note { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EndTimeLocal is not null && StartTimeLocal is null)
            yield return new("Add a start time before the end time.", [nameof(StartTimeLocal)]);
        if (StartTimeLocal is { } start && EndTimeLocal is { } end && end <= start)
            yield return new("The end time must be after the start time.", [nameof(EndTimeLocal)]);
    }
}

// POST /api/trips/{id}/itinerary/days/{dayNumber}/stops: a stop of the traveller's own, looked up on Google Places.
public sealed record AddStopRequest : IValidatableObject
{
    public const int MaximumNameLength = 200;
    /// <summary>A day can hold more of the traveller's own stops than the AI plans (6).</summary>
    public const int MaximumStopsPerDay = 10;

    [Required(ErrorMessage = "Enter the place's name."), StringLength(MaximumNameLength, ErrorMessage = "Keep the name to 200 characters.")]
    public string Name { get; init; } = "";
    public TimeOnly? StartTimeLocal { get; init; }
    public TimeOnly? EndTimeLocal { get; init; }
    [Range(typeof(decimal), "0", "99999999.99", ErrorMessage = "Enter a cost of 0 or more.")]
    public decimal? EstimatedCost { get; init; }
    [StringLength(EditStopRequest.MaximumNoteLength, ErrorMessage = "Keep the note to 300 characters.")]
    public string? Note { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Name))
            yield return new("Enter the place's name.", [nameof(Name)]);
        if (EndTimeLocal is not null && StartTimeLocal is null)
            yield return new("Add a start time before the end time.", [nameof(StartTimeLocal)]);
        if (StartTimeLocal is { } start && EndTimeLocal is { } end && end <= start)
            yield return new("The end time must be after the start time.", [nameof(EndTimeLocal)]);
    }
}

// POST /api/trips/{id}/itinerary/days/{dayNumber}/stops/{sortOrder}/move: one place earlier (-1) or later (+1).
public sealed record MoveStopRequest
{
    [Range(-1, 1, ErrorMessage = "A stop moves one place at a time.")]
    public int Offset { get; init; }
}

// POST /api/interests: an interest of the user's own, added with the + button on the trip form.
public sealed record InterestRequest
{
    public const int MaximumLength = 40;
    public const int MaximumPerUser = 20;

    [Required, StringLength(MaximumLength, MinimumLength = 2)]
    public string Name { get; init; } = "";
}

// One row of GET /api/trips.
public sealed record TripSummaryDto
{
    public required int Id { get; init; }
    public required string DestinationName { get; init; }
    public required string? DestinationCountryCode { get; init; }
    public required DateOnly StartDate { get; init; }
    public required DateOnly EndDate { get; init; }
    public required TripBudgetLevel BudgetLevel { get; init; }
    public required TripStatusDto Status { get; init; }
    public required IReadOnlyList<string> Interests { get; init; }
    public required DateTime UpdatedAtUtc { get; init; }
    /// <summary>The signed-in traveller's part in this trip; Owner for their own trips (and from older servers).</summary>
    public TripRole Role { get; init; } = TripRole.Owner;
    /// <summary>Who shared it, for a trip someone else owns.</summary>
    public string? OwnerName { get; init; }
}

// GET /api/trips/{id}, and the response of create and save.
public sealed record TripDetailDto
{
    // Present on successful PUT regeneration; GET and save-only responses leave this null.
    public TripGenerationDto? Generation { get; init; }
    public required int Id { get; init; }
    public required string DestinationName { get; init; }
    public required string? DestinationCountryCode { get; init; }
    public required DateOnly StartDate { get; init; }
    public required DateOnly EndDate { get; init; }
    public required TripBudgetLevel BudgetLevel { get; init; }
    public required TripStatusDto Status { get; init; }
    public required IReadOnlyList<InterestDto> Interests { get; init; }
    public required string? Notes { get; init; }
    public string? StayAddress { get; init; }
    public TimeOnly? ArrivalTimeLocal { get; init; }
    public TimeOnly? DepartureTimeLocal { get; init; }
    /// <summary>
    /// The owner's flight there (its landing time) and back (its departure time), for app versions from before group
    /// flights. Everyone's flights come from GET /api/trips/{id}/flights.
    /// </summary>
    public TripFlightDto? OutboundFlight { get; init; }
    public TripFlightDto? ReturnFlight { get; init; }

    public IReadOnlyList<string> MustSeePlaces { get; init; } = [];
    /// <summary>The signed-in traveller's part in this trip; Owner for their own trips (and from older servers).</summary>
    public TripRole Role { get; init; } = TripRole.Owner;
    /// <summary>Who shared it, for a trip someone else owns.</summary>
    public string? OwnerName { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
    public required DateTime UpdatedAtUtc { get; init; }

    // The generator's input for this trip, using the interest names.
    public TripInput ToTripInput() => new()
    {
        DestinationName = DestinationName,
        DestinationCountryCode = DestinationCountryCode,
        StartDate = StartDate,
        EndDate = EndDate,
        BudgetLevel = BudgetLevel,
        Interests = Interests.Select(interest => interest.Name).ToArray(),
        Notes = Notes,
        StayAddress = StayAddress,
        ArrivalTimeLocal = ArrivalTimeLocal,
        DepartureTimeLocal = DepartureTimeLocal,
        MustSeePlaces = MustSeePlaces.Count > 0 ? MustSeePlaces : null
    };
}

public sealed record PagedResult<T>
{
    public required IReadOnlyList<T> Items { get; init; }
    public required int Page { get; init; }
    public required int PageSize { get; init; }
    public required int TotalCount { get; init; }
    public int TotalPages => PageSize == 0 ? 0 : (TotalCount + PageSize - 1) / PageSize;
}

// GET /api/photos/destination?name=&country=: a free photo of the destination for the trip's card, with the credit its
// licence asks for. 204 No Content when there is none: the card keeps its stock picture.
public sealed record DestinationPhotoDto
{
    /// <summary>A Wikimedia thumbnail, https (WikimediaPhotos.IsAllowed).</summary>
    public required string PhotoUrl { get; init; }
    /// <summary>"Photo: Jane Doe, CC BY-SA 4.0".</summary>
    public required string Credit { get; init; }
    /// <summary>The photo's page on Wikipedia, which the credit opens.</summary>
    public required string SourceUrl { get; init; }
}
