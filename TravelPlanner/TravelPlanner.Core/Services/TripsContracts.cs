using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>The trip endpoints of the API (/api/trips and /api/interests). Every call needs a signed-in user.</summary>
public interface ITripsApi
{
    Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = TripsApi.DefaultPageSize,
        CancellationToken cancellationToken = default);
    Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default);
    Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default);
    /// <summary>
    /// PUT /api/trips/{id}: saves the edited trip and, unless <paramref name="regenerate"/> is false, plans it again as a
    /// new draft revision (the result's Generation). If saving worked but planning failed, throws
    /// <see cref="TripChangesSavedException"/>: the old itinerary stays current and generate retries the edits.
    /// </summary>
    Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, bool regenerate = true, CancellationToken cancellationToken = default);
    Task DeleteTripAsync(int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InterestDto>> GetInterestsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /api/trips/{id}/generate: plans the trip's days with AI and saves them as a draft itinerary.
    /// Can take up to about 20 seconds. Failures throw <see cref="TripsApiException"/> with the server's message.
    /// </summary>
    Task<TripGenerationDto> GenerateItineraryAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>GET /api/trips/{id}/itinerary: the current itinerary, or null when the trip hasn't been planned yet.</summary>
    Task<TripItineraryDto?> GetItineraryAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>POST /api/trips/{id}/itinerary/save: keeps the current (draft) itinerary.</summary>
    Task<TripItineraryDto> SaveItineraryAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>GET /api/trips/{id}/itineraries: every version of the trip's plan, newest first.</summary>
    Task<IReadOnlyList<ItineraryRevisionDto>> GetItineraryVersionsAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>
    /// POST /api/trips/{id}/itineraries/{itineraryId}/restore: makes an older version the current plan again.
    /// Refused (with a readable message) while the trip is generating, or for a version planned for other dates.
    /// </summary>
    Task<TripItineraryDto> RestoreItineraryAsync(int id, int itineraryId, CancellationToken cancellationToken = default);
}

/// <summary>A trip request failed. The message is safe to show to the user.</summary>
public class TripsApiException(string message) : Exception(message);

/// <summary>An edit was saved, but planning the edited trip failed. Retry with generate.</summary>
public sealed class TripChangesSavedException(string message) : TripsApiException(message);
