namespace TravelPlanner.Core.Dtos;

public sealed record TripGenerationDto(int GenerationRunId, int ItineraryId, int RevisionNumber,
    TripStatusDto Status, IReadOnlyList<ItineraryDayDto> Days);

public sealed record TripGenerationErrorDto(int GenerationRunId, string Code, string Message);

/// <summary>
/// GET /api/trips/{id}/itinerary and POST /api/trips/{id}/itinerary/save: the trip's current itinerary.
/// A new generation is a draft (<see cref="IsSaved"/> false) until the user saves it.
/// </summary>
public sealed record TripItineraryDto(int ItineraryId, int RevisionNumber, bool IsSaved, IReadOnlyList<ItineraryDayDto> Days,
    string? PlannedDestination = null, string? PlannedCountryCode = null);

/// <summary>
/// One row of GET /api/trips/{id}/itineraries: a version of the trip's plan, newest first. Every generation (and every
/// regeneration after an edit) makes a new version; the older ones are kept and can be restored.
/// <see cref="CanRestore"/> is false for the current version, and for a version planned for a different destination or other dates than the trip's
/// current ones (after an edit), because its days wouldn't match the trip.
/// </summary>
public sealed record ItineraryRevisionDto(int ItineraryId, int RevisionNumber, bool IsCurrent, bool IsSaved,
    DateTime CreatedAtUtc, DateOnly? FirstDate, DateOnly? LastDate, int DayCount, int StopCount, bool CanRestore);
