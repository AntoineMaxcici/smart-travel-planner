using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>The trip endpoints of the API (/api/trips and /api/interests). Every call needs a signed-in user.</summary>
public interface ITripsApi
{
    Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = TripsApi.DefaultPageSize,
        CancellationToken cancellationToken = default);
    /// <summary>
    /// GET /api/trips?search=&amp;when=&amp;today=: one page of the trips whose destination contains the search text, and that
    /// are upcoming, past or either (see <see cref="TripListFilter"/>). Without a search or a time filter this is the plain list.
    /// </summary>
    Task<PagedResult<TripSummaryDto>> GetTripsAsync(TripListQuery query, CancellationToken cancellationToken = default) =>
        GetTripsAsync(query.Page, query.PageSize, cancellationToken);
    Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default);
    Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default);
    /// <summary>
    /// PUT /api/trips/{id}: saves the edited trip and, unless <paramref name="regenerate"/> is false, plans it again as a
    /// new draft revision (the result's Generation). If saving worked but planning failed, throws
    /// <see cref="TripChangesSavedException"/>: the old itinerary stays current and generate retries the edits.
    /// </summary>
    Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, bool regenerate = true, CancellationToken cancellationToken = default);
    Task DeleteTripAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>
    /// PUT /api/trips/{id}/flights: saves the flight there and back (null removes one). The trip's arrival and departure
    /// times follow them; the plan itself changes only when the trip is planned again.
    /// </summary>
    Task<TripDetailDto> SaveFlightsAsync(int id, TripFlightsRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>GET /api/trips/{id}/flights: everyone's flights, with who added each one.</summary>
    Task<TripFlightsDto> GetFlightsAsync(int id, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>
    /// POST /api/trips/{id}/flights: the signed-in user's flight one way, replacing their earlier one that way. The trip's
    /// arrival and departure follow everyone's flights; the plan changes only when the trip is planned again.
    /// </summary>
    Task<TripFlightsDto> AddFlightAsync(int id, AddFlightRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>DELETE /api/trips/{id}/flights/{flightId}: removes one of the signed-in user's own flights.</summary>
    Task<TripFlightsDto> RemoveFlightAsync(int id, int flightId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<InterestDto>> GetInterestsAsync(CancellationToken cancellationToken = default);
    /// <summary>
    /// POST /api/interests: adds an interest of the user's own (the + button), or returns the existing one with that name.
    /// </summary>
    Task<InterestDto> AddInterestAsync(string name, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>
    /// POST /api/trips/{id}/generate: plans the trip's days with AI and saves them as a draft itinerary.
    /// Can take up to about 45 seconds. Failures throw <see cref="TripsApiException"/> with the server's message.
    /// </summary>
    Task<TripGenerationDto> GenerateItineraryAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>GET /api/trips/{id}/itinerary: the current itinerary, or null when the trip hasn't been planned yet.</summary>
    Task<TripItineraryDto?> GetItineraryAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>Up to three hotels near the plan's stops, for a trip with no place to stay. Empty when there are none.</summary>
    Task<StaySuggestionsDto> GetStaySuggestionsAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>POST /api/trips/{id}/itinerary/save: keeps the current (draft) itinerary.</summary>
    Task<TripItineraryDto> SaveItineraryAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>GET /api/trips/{id}/itineraries: every version of the trip's plan, newest first.</summary>
    Task<IReadOnlyList<ItineraryRevisionDto>> GetItineraryVersionsAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>
    /// POST /api/trips/{id}/itineraries/{itineraryId}/restore: makes an older version the current plan again.
    /// Refused (with a readable message) while the trip is generating, or for a version planned for other dates.
    /// </summary>
    Task<TripItineraryDto> RestoreItineraryAsync(int id, int itineraryId, CancellationToken cancellationToken = default);
    /// <summary>DELETE /api/trips/{id}/itinerary/days/{day}/stops/{order}: the plan without that stop, as a new version.</summary>
    Task<TripItineraryDto> RemoveStopAsync(int id, int dayNumber, int sortOrder, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>PUT /api/trips/{id}/itinerary/days/{day}/stops/{order}: the stop's new times, cost and note, as a new version.</summary>
    Task<TripItineraryDto> EditStopAsync(int id, int dayNumber, int sortOrder, EditStopRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>GET /api/trips/{id}/expenses: what was really spent, oldest first. Null when the server can't track expenses yet.</summary>
    Task<IReadOnlyList<TripExpenseDto>?> GetExpensesAsync(int id, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>POST /api/trips/{id}/expenses.</summary>
    Task<TripExpenseDto> AddExpenseAsync(int id, AddExpenseRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>DELETE /api/trips/{id}/expenses/{expenseId}. An expense already gone counts as deleted.</summary>
    Task DeleteExpenseAsync(int id, int expenseId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>GET /api/trips/{id}/members: the owner first, then friends. Null when the server can't share trips yet.</summary>
    Task<IReadOnlyList<TripMemberDto>?> GetMembersAsync(int id, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>POST /api/trips/{id}/invites: a code friends paste into "Join a trip" (owner only).</summary>
    Task<TripInviteDto> CreateInviteAsync(int id, TripRole role, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>DELETE /api/trips/{id}/invites: every invite of the trip stops working; friends on it stay.</summary>
    Task StopInvitesAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>PUT /api/trips/{id}/members/{userId}: editor or viewer (owner only).</summary>
    Task<TripMemberDto> ChangeMemberRoleAsync(int id, string userId, TripRole role, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>DELETE /api/trips/{id}/members/{userId}: the owner takes a friend off; "me" leaves the trip.</summary>
    Task RemoveMemberAsync(int id, string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>POST /api/trip-invites/accept: joins the trip of an invite code or link.</summary>
    Task<JoinedTripDto> AcceptInviteAsync(string code, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>POST …/stops/{order}/move: one place earlier (-1) or later (+1) in its day, as a new version.</summary>
    Task<TripItineraryDto> MoveStopAsync(int id, int dayNumber, int sortOrder, int offset,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>POST …/days/{day}/stops: a stop of the traveller's own, found on Google Places, as a new version.</summary>
    Task<TripItineraryDto> AddStopAsync(int id, int dayNumber, AddStopRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>
    /// POST /api/trips/{id}/itinerary/days/{day}/replan: plans that day again with AI and the optional wishes, as a new
    /// version. Takes as long as planning. Failures throw <see cref="TripsApiException"/> and leave the plan unchanged.
    /// </summary>
    Task<TripGenerationDto> ReplanDayAsync(int id, int dayNumber, string? note, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>
    /// Live replanning: the same call with a reason (rain, a full place, running late), the time to plan from and the
    /// stop to drop. Stops before that time stay. Servers or fakes without it plan the whole day with the note.
    /// </summary>
    Task<TripGenerationDto> ReplanDayAsync(int id, int dayNumber, ReplanDayRequest request, CancellationToken cancellationToken = default) =>
        ReplanDayAsync(id, dayNumber, request.Note, cancellationToken);
    /// <summary>GET /api/trips/{id}/group: everyone's wishes and the votes on stops. Null when the server has no group planning yet.</summary>
    Task<TripGroupDto?> GetGroupAsync(int id, CancellationToken cancellationToken = default) => Task.FromResult<TripGroupDto?>(null);
    /// <summary>PUT /api/trips/{id}/group/preferences/me: the signed-in person's interests and budget for this trip.</summary>
    Task<TripGroupDto> SaveGroupPreferenceAsync(int id, SaveGroupPreferenceRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>PUT /api/trips/{id}/group/votes: 1 for, -1 against, 0 takes the vote back.</summary>
    Task<TripGroupDto> VoteStopAsync(int id, string stopName, int vote, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    /// <summary>POST /api/trips/{id}/travel-help: visa, packing, customs, safety and accessibility advice.</summary>
    Task<TravelHelpDto> GetTravelHelpAsync(int id, TravelHelpRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>A trip request failed. The message is safe to show to the user.</summary>
public class TripsApiException(string message) : Exception(message);

/// <summary>An edit was saved, but planning the edited trip failed. Retry with generate.</summary>
public sealed class TripChangesSavedException(string message) : TripsApiException(message);

/// <summary>A page of the trip list, narrowed by destination text and by time. <see cref="Today"/> is the user's local date.</summary>
public sealed record TripListQuery(int Page = 1, int PageSize = TripsApi.DefaultPageSize, string? Search = null,
    TripTimeFilter When = TripTimeFilter.All, DateOnly? Today = null)
{
    public bool IsFiltered => !string.IsNullOrWhiteSpace(Search) || When != TripTimeFilter.All;
}
