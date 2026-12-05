namespace TravelPlanner.Core.Dtos;

public sealed record TripGenerationDto(int GenerationRunId, int ItineraryId, int RevisionNumber,
    TripStatusDto Status, IReadOnlyList<ItineraryDayDto> Days);

public sealed record TripGenerationErrorDto(int GenerationRunId, string Code, string Message);

/// <summary>
/// GET /api/trips/{id}/itinerary and POST /api/trips/{id}/itinerary/save: the trip's current itinerary.
/// A new generation is a draft (<see cref="IsSaved"/> false) until the user saves it.
/// </summary>
public sealed record TripItineraryDto(int ItineraryId, int RevisionNumber, bool IsSaved, IReadOnlyList<ItineraryDayDto> Days);
