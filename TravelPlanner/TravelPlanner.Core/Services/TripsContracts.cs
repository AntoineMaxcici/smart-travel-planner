using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>The trip endpoints of the API (/api/trips and /api/interests). Every call needs a signed-in user.</summary>
public interface ITripsApi
{
    Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = TripsApi.DefaultPageSize,
        CancellationToken cancellationToken = default);
    Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default);
    Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default);
    // Saves and regenerates. Success includes Generation; failure may leave edits saved with the old current itinerary.
    Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, CancellationToken cancellationToken = default);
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
}

/// <summary>A trip request failed. The message is safe to show to the user.</summary>
public sealed class TripsApiException(string message) : Exception(message);
