using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>
/// Calls /api/trips and /api/interests. Give it the app's authenticated HttpClient, whose BearerTokenHandler
/// adds the access token and signs the user out when the API answers 401.
/// </summary>
public sealed class TripsApi(HttpClient client) : ITripsApi
{
    public const int DefaultPageSize = 20;
    public const int MaximumPageSize = 50;

    public async Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaximumPageSize);
        using var response = await client.GetAsync($"api/trips?page={page}&pageSize={pageSize}", cancellationToken);
        await EnsureSuccessAsync(response, "Your trips couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<PagedResult<TripSummaryDto>>(response, cancellationToken);
    }

    public async Task<PagedResult<TripSummaryDto>> GetTripsAsync(TripListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, MaximumPageSize);
        var url = new System.Text.StringBuilder($"api/trips?page={query.Page}&pageSize={query.PageSize}");
        var search = query.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            if (search.Length > TripListFilter.MaximumSearchLength) search = search[..TripListFilter.MaximumSearchLength];
            url.Append("&search=").Append(Uri.EscapeDataString(search));
        }
        if (TripListFilter.ToQueryValue(query.When) is { } when) url.Append("&when=").Append(when);
        if (query.Today is { } today) url.Append("&today=").Append(today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        using var response = await client.GetAsync(url.ToString(), cancellationToken);
        await EnsureSuccessAsync(response, "Your trips couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<PagedResult<TripSummaryDto>>(response, cancellationToken);
    }

    public async Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}", cancellationToken);
        await EnsureSuccessAsync(response, "This trip couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<TripDetailDto>(response, cancellationToken);
    }

    public async Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync("api/trips", request, cancellationToken);
        await EnsureSuccessAsync(response, "Your trip couldn't be created. Please try again.", cancellationToken);
        return await ReadAsync<TripDetailDto>(response, cancellationToken);
    }

    public async Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, bool regenerate = true,
        CancellationToken cancellationToken = default)
    {
        var path = regenerate ? $"api/trips/{id}" : $"api/trips/{id}?regenerate=false";
        using var first = await client.PutAsJsonAsync(path, request, cancellationToken);
        using var response = await WaitForPlanAsync(first, id, cancellationToken);
        if (regenerate && !response.IsSuccessStatusCode && await ReadGenerationErrorAsync(response, cancellationToken) is { } saved)
            throw saved;
        await EnsureSuccessAsync(response, "Your changes couldn't be saved. Please try again.", cancellationToken);
        if (ReferenceEquals(response, first)) return await ReadAsync<TripDetailDto>(response, cancellationToken);
        // Planned in the background: the answer was the plan, so fetch the saved trip to go with it.
        var plan = await ReadAsync<TripGenerationDto>(response, cancellationToken);
        return await GetTripAsync(id, cancellationToken) with { Generation = plan };
    }

    public async Task<TripDetailDto> SaveFlightsAsync(int id, TripFlightsRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync($"api/trips/{id}/flights", request, cancellationToken);
        await EnsureSuccessAsync(response, "Your flights couldn't be saved. Please try again.", cancellationToken);
        return await ReadAsync<TripDetailDto>(response, cancellationToken);
    }

    public async Task<TripFlightsDto> GetFlightsAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}/flights", cancellationToken);
        await EnsureSuccessAsync(response, "Flights couldn't be loaded.", cancellationToken);
        return await ReadAsync<TripFlightsDto>(response, cancellationToken);
    }

    public async Task<TripFlightsDto> AddFlightAsync(int id, AddFlightRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync($"api/trips/{id}/flights", request, cancellationToken);
        await EnsureSuccessAsync(response, "Your flight couldn't be saved. Please try again.", cancellationToken);
        return await ReadAsync<TripFlightsDto>(response, cancellationToken);
    }

    public async Task<TripFlightsDto> RemoveFlightAsync(int id, int flightId, CancellationToken cancellationToken = default)
    {
        using var response = await client.DeleteAsync($"api/trips/{id}/flights/{flightId}", cancellationToken);
        await EnsureSuccessAsync(response, "Your flight couldn't be removed. Please try again.", cancellationToken);
        return await ReadAsync<TripFlightsDto>(response, cancellationToken);
    }

    // A failed regeneration answers with a generation run ({ "generationRunId", "code", "message" }): the run exists
    // only because the edits were saved first. Validation errors, 404 and 409 have no run.
    private static async Task<TripChangesSavedException?> ReadGenerationErrorAsync(HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("generationRunId", out _)) return null;
            var message = root.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(text.GetString())
                ? text.GetString()!
                : "Your changes were saved, but the trip couldn't be planned again. Please try again.";
            return new TripChangesSavedException(message);
        }
        catch (JsonException) { return null; }
    }

    public async Task DeleteTripAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.DeleteAsync($"api/trips/{id}", cancellationToken);
        await EnsureSuccessAsync(response, "This trip couldn't be deleted. Please try again.", cancellationToken);
    }

    public async Task<IReadOnlyList<InterestDto>> GetInterestsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync("api/interests", cancellationToken);
        await EnsureSuccessAsync(response, "Interests couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<List<InterestDto>>(response, cancellationToken);
    }

    public async Task<InterestDto> AddInterestAsync(string name, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync("api/interests", new InterestRequest { Name = name }, cancellationToken);
        await EnsureSuccessAsync(response, "This interest couldn't be added. Please try again.", cancellationToken);
        return await ReadAsync<InterestDto>(response, cancellationToken);
    }

    public async Task<TripGenerationDto> GenerateItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        using var first = await client.PostAsync($"api/trips/{id}/generate", content: null, cancellationToken);
        using var response = await WaitForPlanAsync(first, id, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.NotFound))
        {
            // 400 (past dates), 409 (already generating), 429 (quota or provider limit) and 502/503/504
            // (provider failure or timeout) carry a readable { "message": ... }. The rate limiter's own 429 has no body.
            var fallback = response.StatusCode == HttpStatusCode.TooManyRequests
                ? "You've generated a lot of itineraries recently. Please wait a while and try again."
                : "Your itinerary couldn't be generated. Please try again.";
            throw new TripsApiException(await ReadErrorAsync(response, fallback, cancellationToken));
        }
        await EnsureSuccessAsync(response, "Your itinerary couldn't be generated. Please try again.", cancellationToken);
        return await ReadAsync<TripGenerationDto>(response, cancellationToken);
    }

    public async Task<StaySuggestionsDto> GetStaySuggestionsAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}/stay-suggestions", cancellationToken);
        // An older server without suggestions answers 404 or 405: there's simply nothing to suggest.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) return new() { Hotels = [], StopCount = 0 };
        await EnsureSuccessAsync(response, "Places to stay couldn't be loaded.", cancellationToken);
        return await ReadAsync<StaySuggestionsDto>(response, cancellationToken);
    }

    public async Task<TripItineraryDto?> GetItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}/itinerary", cancellationToken);
        // 404 also means "trip not found"; callers load the trip first, so here it means "not planned yet".
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response, "This itinerary couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<TripItineraryDto>(response, cancellationToken);
    }

    public async Task<TripItineraryDto> SaveItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsync($"api/trips/{id}/itinerary/save", content: null, cancellationToken);
        await EnsureSuccessAsync(response, "Your trip couldn't be saved. Please try again.", cancellationToken);
        return await ReadAsync<TripItineraryDto>(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ItineraryRevisionDto>> GetItineraryVersionsAsync(int id,
        CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}/itineraries", cancellationToken);
        await EnsureSuccessAsync(response, "Earlier versions of this plan couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<List<ItineraryRevisionDto>>(response, cancellationToken);
    }

    public async Task<TripItineraryDto> RemoveStopAsync(int id, int dayNumber, int sortOrder, CancellationToken cancellationToken = default)
    {
        using var response = await client.DeleteAsync($"api/trips/{id}/itinerary/days/{dayNumber}/stops/{sortOrder}", cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            throw new TripsApiException(await ReadErrorAsync(response, "This stop couldn't be removed. Please try again.", cancellationToken));
        await EnsureSuccessAsync(response, "This stop couldn't be removed. Please try again.", cancellationToken);
        return await ReadAsync<TripItineraryDto>(response, cancellationToken);
    }

    public async Task<IReadOnlyList<TripExpenseDto>?> GetExpensesAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}/expenses", cancellationToken);
        // A server from before expense tracking answers 404 or 405; callers load the trip first, so 404 means that.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) return null;
        await EnsureSuccessAsync(response, "Your expenses couldn't be loaded.", cancellationToken);
        return await ReadAsync<List<TripExpenseDto>>(response, cancellationToken);
    }

    public async Task<TripExpenseDto> AddExpenseAsync(int id, AddExpenseRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync($"api/trips/{id}/expenses", request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            throw new TripsApiException(await ReadErrorAsync(response, "Check the amount and date, then try again.", cancellationToken));
        if (response.StatusCode == HttpStatusCode.MethodNotAllowed)
            throw new TripsApiException("The server doesn't support expenses yet. It needs the latest update.");
        await EnsureSuccessAsync(response, "This expense couldn't be added. Please try again.", cancellationToken);
        return await ReadAsync<TripExpenseDto>(response, cancellationToken);
    }

    public async Task DeleteExpenseAsync(int id, int expenseId, CancellationToken cancellationToken = default)
    {
        using var response = await client.DeleteAsync($"api/trips/{id}/expenses/{expenseId}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        await EnsureSuccessAsync(response, "This expense couldn't be deleted. Please try again.", cancellationToken);
    }

    public async Task<TripItineraryDto> MoveStopAsync(int id, int dayNumber, int sortOrder, int offset,
        CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync($"api/trips/{id}/itinerary/days/{dayNumber}/stops/{sortOrder}/move",
            new MoveStopRequest { Offset = offset }, cancellationToken);
        return await ReadPlanChangeAsync(response, "moving stops", "This stop couldn't be moved. Please try again.", cancellationToken);
    }

    public async Task<TripItineraryDto> AddStopAsync(int id, int dayNumber, AddStopRequest request,
        CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync($"api/trips/{id}/itinerary/days/{dayNumber}/stops", request, cancellationToken);
        return await ReadPlanChangeAsync(response, "adding stops", "This stop couldn't be added. Please try again.", cancellationToken);
    }

    public async Task<IReadOnlyList<TripMemberDto>?> GetMembersAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}/members", cancellationToken);
        // A server from before sharing answers 404 or 405; callers load the trip first, so 404 means that.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) return null;
        await EnsureSuccessAsync(response, "The people on this trip couldn't be loaded.", cancellationToken);
        return await ReadAsync<List<TripMemberDto>>(response, cancellationToken);
    }

    public async Task<TripInviteDto> CreateInviteAsync(int id, TripRole role, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync($"api/trips/{id}/invites", new CreateInviteRequest { Role = role }, cancellationToken);
        await EnsureSuccessAsync(response, "The invite couldn't be made. Please try again.", cancellationToken);
        return await ReadAsync<TripInviteDto>(response, cancellationToken);
    }

    public async Task StopInvitesAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.DeleteAsync($"api/trips/{id}/invites", cancellationToken);
        await EnsureSuccessAsync(response, "The invites couldn't be stopped. Please try again.", cancellationToken);
    }

    public async Task<TripMemberDto> ChangeMemberRoleAsync(int id, string userId, TripRole role, CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync($"api/trips/{id}/members/{Uri.EscapeDataString(userId)}",
            new ChangeMemberRequest { Role = role }, cancellationToken);
        await EnsureSuccessAsync(response, "This friend's rights couldn't be changed. Please try again.", cancellationToken);
        return await ReadAsync<TripMemberDto>(response, cancellationToken);
    }

    public async Task RemoveMemberAsync(int id, string userId, CancellationToken cancellationToken = default)
    {
        using var response = await client.DeleteAsync($"api/trips/{id}/members/{Uri.EscapeDataString(userId)}", cancellationToken);
        // Already off the trip counts as done.
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        await EnsureSuccessAsync(response, "This couldn't be done. Please try again.", cancellationToken);
    }

    public async Task<JoinedTripDto> AcceptInviteAsync(string code, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync("api/trip-invites/accept", new AcceptInviteRequest { Code = code }, cancellationToken);
        if (response.StatusCode == HttpStatusCode.MethodNotAllowed)
            throw new TripsApiException("The server doesn't support joining trips yet. It needs the latest update.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            throw new TripsApiException(await ReadErrorAsync(response, "This invite isn't valid any more. Ask your friend for a new one.", cancellationToken));
        await EnsureSuccessAsync(response, "You couldn't join this trip. Please try again.", cancellationToken);
        return await ReadAsync<JoinedTripDto>(response, cancellationToken);
    }

    // The answer to a change of the plan: the new version, or the server's own reason as a message.
    private async Task<TripItineraryDto> ReadPlanChangeAsync(HttpResponseMessage response, string feature, string fallback,
        CancellationToken cancellationToken)
    {
        // 405, or a 404 without a message of its own: a server from before this feature.
        if (response.StatusCode == HttpStatusCode.MethodNotAllowed)
            throw new TripsApiException($"The server doesn't support {feature} yet. It needs the latest update.");
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.NotFound)
            throw new TripsApiException(await ReadErrorAsync(response,
                response.StatusCode == HttpStatusCode.NotFound ? $"The server doesn't support {feature} yet. It needs the latest update." : fallback,
                cancellationToken));
        await EnsureSuccessAsync(response, fallback, cancellationToken);
        return await ReadAsync<TripItineraryDto>(response, cancellationToken);
    }

    public async Task<TripItineraryDto> EditStopAsync(int id, int dayNumber, int sortOrder, EditStopRequest request,
        CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync($"api/trips/{id}/itinerary/days/{dayNumber}/stops/{sortOrder}", request, cancellationToken);
        // A server without this endpoint answers 404 or 405 with no message of its own.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new TripsApiException(await ReadErrorAsync(response,
                "The server doesn't support editing stops yet. It needs the latest update.", cancellationToken));
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            throw new TripsApiException(await ReadErrorAsync(response, "Check the times and cost, then try again.", cancellationToken));
        await EnsureSuccessAsync(response, "This stop couldn't be changed. Please try again.", cancellationToken);
        return await ReadAsync<TripItineraryDto>(response, cancellationToken);
    }

    public Task<TripGenerationDto> ReplanDayAsync(int id, int dayNumber, string? note, CancellationToken cancellationToken = default) =>
        ReplanDayAsync(id, dayNumber, new ReplanDayRequest { Note = note }, cancellationToken);

    public async Task<TripGroupDto?> GetGroupAsync(int id, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync($"api/trips/{id}/group", cancellationToken);
        // A server from before group planning answers 404 or 405.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) return null;
        await EnsureSuccessAsync(response, "The group's wishes couldn't be loaded.", cancellationToken);
        return await ReadAsync<TripGroupDto>(response, cancellationToken);
    }

    public async Task<TripGroupDto> SaveGroupPreferenceAsync(int id, SaveGroupPreferenceRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync($"api/trips/{id}/group/preferences/me", request, cancellationToken);
        await EnsureSuccessAsync(response, "Your wishes couldn't be saved. Please try again.", cancellationToken);
        return await ReadAsync<TripGroupDto>(response, cancellationToken);
    }

    public async Task<TripGroupDto> VoteStopAsync(int id, string stopName, int vote, CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync($"api/trips/{id}/group/votes",
            new StopVoteRequest { StopName = stopName, Vote = vote }, cancellationToken);
        await EnsureSuccessAsync(response, "Your vote couldn't be saved. Please try again.", cancellationToken);
        return await ReadAsync<TripGroupDto>(response, cancellationToken);
    }

    public async Task<TravelHelpDto> GetTravelHelpAsync(int id, TravelHelpRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync($"api/trips/{id}/travel-help", request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new TripsApiException("You've asked a lot recently. Please wait a while and try again.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new TripsApiException("The server doesn't support travel help yet. It needs the latest update.");
        await EnsureSuccessAsync(response, "Travel help couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<TravelHelpDto>(response, cancellationToken);
    }

    public async Task<TripGenerationDto> ReplanDayAsync(int id, int dayNumber, ReplanDayRequest request, CancellationToken cancellationToken = default)
    {
        request = request with { Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim() };
        using var first = await client.PostAsJsonAsync($"api/trips/{id}/itinerary/days/{dayNumber}/replan",
            request, cancellationToken);
        using var response = await WaitForPlanAsync(first, id, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode is not HttpStatusCode.Unauthorized)
        {
            var fallback = response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "You've planned a lot recently. Please wait a while and try again.",
                // A server without this endpoint answers 404 or 405 with no message of its own.
                HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed =>
                    "The server doesn't support replanning a day yet. It needs the latest update.",
                _ => "This day couldn't be planned again. Your plan wasn't changed."
            };
            throw new TripsApiException(await ReadErrorAsync(response, fallback, cancellationToken));
        }
        await EnsureSuccessAsync(response, "This day couldn't be planned again. Your plan wasn't changed.", cancellationToken);
        return await ReadAsync<TripGenerationDto>(response, cancellationToken);
    }

    public async Task<TripItineraryDto> RestoreItineraryAsync(int id, int itineraryId, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsync($"api/trips/{id}/itineraries/{itineraryId}/restore", content: null, cancellationToken);
        await EnsureSuccessAsync(response, "This version couldn't be restored. Please try again.", cancellationToken);
        return await ReadAsync<TripItineraryDto>(response, cancellationToken);
    }

    /// <summary>How often the app asks again while the server is still planning in the background.</summary>
    public static TimeSpan PlanCheckInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The server plans for at most about two minutes; after this the app stops waiting.</summary>
    public static readonly TimeSpan LongestPlanWait = TimeSpan.FromMinutes(4);

    // 202 means the server is still planning in the background (the AI is busy). Quietly ask again every few seconds
    // until the plan is ready or has failed, and return that answer as if the first request had given it.
    private async Task<HttpResponseMessage> WaitForPlanAsync(HttpResponseMessage response, int id, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        var current = response;
        while (current.StatusCode == HttpStatusCode.Accepted)
        {
            if (DateTime.UtcNow - started > LongestPlanWait)
                throw new TripsApiException("Planning is taking longer than usual. Open the trip again in a minute to see the plan.");
            await Task.Delay(PlanCheckInterval, cancellationToken);
            try
            {
                var next = await client.GetAsync($"api/trips/{id}/generation", cancellationToken);
                if (!ReferenceEquals(current, response)) current.Dispose();
                current = next;
            }
            catch (HttpRequestException) { /* A dropped check: the server keeps planning, so just ask again. */ }
        }
        return current;
    }

    // 401 means the session ended: BearerTokenHandler has already signed the user out, so the app returns to login.
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new UnauthorizedSessionException(),
            HttpStatusCode.NotFound => new TripsApiException(await ReadErrorAsync(response, "Trip not found.", cancellationToken)),
            HttpStatusCode.BadRequest => new TripsApiException(await ReadErrorAsync(response, "Check the trip details and try again.", cancellationToken)),
            HttpStatusCode.Conflict => new TripsApiException(await ReadErrorAsync(response, "This trip is busy. Please try again in a moment.", cancellationToken)),
            HttpStatusCode.TooManyRequests => new TripsApiException("Too many requests. Please wait a moment and try again."),
            // A friend on the trip without the rights for this; the server says which.
            HttpStatusCode.Forbidden => new TripsApiException(await ReadErrorAsync(response, "You can view this trip but not change it.", cancellationToken)),
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                => new TripsApiException(await ReadErrorAsync(response, fallback, cancellationToken)),
            _ => new TripsApiException(fallback)
        };
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new TripsApiException("The server returned an invalid response.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new TripsApiException("The server returned an invalid response.");
        }
    }

    // Reads either the API's { "message": "..." } body or a validation problem's
    // { "errors": { "StartDate": ["..."] } }, falling back when the body is missing or another shape.
    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return fallback;
            if (TryGetString(root, "message", out var message)) return message;
            if (TryGetProperty(root, "errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                var messages = errors.EnumerateObject()
                    .Where(field => field.Value.ValueKind == JsonValueKind.Array)
                    .SelectMany(field => field.Value.EnumerateArray())
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!)
                    .Where(text => !string.IsNullOrWhiteSpace(text))
                    .Distinct()
                    .ToList();
                if (messages.Count > 0) return string.Join(" ", messages);
            }
            return TryGetString(root, "title", out var title) && !title.StartsWith("One or more validation errors", StringComparison.Ordinal)
                ? title : fallback;
        }
        catch (JsonException) { return fallback; }
    }

    private static bool TryGetProperty(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = TryGetProperty(root, name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? "" : "";
        return !string.IsNullOrWhiteSpace(value);
    }
}
