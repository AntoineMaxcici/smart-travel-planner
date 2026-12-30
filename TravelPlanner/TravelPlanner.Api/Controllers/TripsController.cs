using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using TravelPlanner.Api.Auth;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Trips;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

// Every query is filtered by the signed-in user's ID. Another user's trip returns 404, not 403,
// so the API never reveals which trip IDs exist.
[ApiController, Authorize, Route("api/trips")]
public sealed class TripsController(AppDbContext database, TimeProvider clock) : ControllerBase
{
    public const int DefaultPageSize = 20;
    public const int MaximumPageSize = 50;

    private string UserId => User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("The access token has no subject claim.");

    // The trip's owner once an action has checked access (a shared trip's queries run as its owner), else the user.
    private TripAccess? access;
    private string OwnerId => access?.OwnerId ?? UserId;
    private IQueryable<Trip> MyTrips => database.Trips.Where(t => t.UserId == OwnerId);

    /// <summary>Checks the user's part in the trip; null means go ahead, anything else is the answer to give.</summary>
    private async Task<ActionResult?> DenyAsync(int id, TripRole needed, CancellationToken cancellationToken)
    {
        access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        return TripAccess.Deny(access, needed);
    }

    [HttpPost("{id:int}/generate")]
    [EnableRateLimiting(RateLimitPolicies.ItineraryGeneration)]
    public async Task<IActionResult> Generate(int id, [FromServices] BackgroundGeneration generation,
        CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        var owner = OwnerId;
        var result = await generation.RunAsync((service, token) => service.GenerateAsync(id, owner, token), cancellationToken);
        return result is null ? StillPlanning() : StatusCode(result.StatusCode, result.Body);
    }

    // 202: the plan is still being made in the background (see BackgroundGeneration); ask GET .../generation.
    private ObjectResult StillPlanning() => StatusCode(StatusCodes.Status202Accepted, new ApiError(BackgroundGeneration.StillPlanningMessage));

    // The latest planning of this trip: 202 while it runs, 200 with the plan when it worked, or its error.
    [HttpGet("{id:int}/generation")]
    public async Task<IActionResult> LatestGeneration(int id, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Viewer, cancellationToken) is { } denied) return denied;
        await RecoverInterruptedAsync(cancellationToken);
        var run = await database.GenerationRuns.AsNoTracking().Where(r => r.TripId == id).OrderByDescending(r => r.Id)
            .Select(r => new { r.Id, r.Status, r.ErrorCode, r.ErrorMessage }).FirstOrDefaultAsync(cancellationToken);
        if (run is null) return NotFound(new ApiError(NoItineraryMessage));
        if (run.Status == GenerationStatus.Pending) return StillPlanning();
        if (run.Status == GenerationStatus.Failed)
        {
            var status = Enum.TryParse<GenerationFailure>(run.ErrorCode, out var failure) ? failure switch
            {
                GenerationFailure.Timeout => 504, GenerationFailure.InvalidResponse or GenerationFailure.Blocked => 502,
                GenerationFailure.RateLimited => 429, _ => 503
            } : 503;
            return StatusCode(status, new TripGenerationErrorDto(run.Id, run.ErrorCode ?? "Unavailable",
                run.ErrorMessage ?? InterruptedGenerations.Message));
        }
        var plan = await database.Itineraries.AsNoTracking().Where(i => i.TripId == id && i.IsCurrent)
            .Include(i => i.Days).ThenInclude(d => d.Stops).ThenInclude(s => s.Place).AsSplitQuery().SingleOrDefaultAsync(cancellationToken);
        if (plan is null) return NotFound(new ApiError(NoItineraryMessage));
        var current = plan.ToDto();
        return Ok(new TripGenerationDto(run.Id, current.ItineraryId, current.RevisionNumber, TripStatusDto.Ready, current.Days));
    }

    // Plans one day of the current plan again with AI (and the user's optional wishes), as a new version.
    // Counts against the same limit as planning a whole trip.
    [HttpPost("{id:int}/itinerary/days/{dayNumber:int}/replan")]
    [EnableRateLimiting(RateLimitPolicies.ItineraryGeneration)]
    public async Task<IActionResult> ReplanDay(int id, int dayNumber, ReplanDayRequest? request,
        [FromServices] BackgroundGeneration generation, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        var owner = OwnerId;
        var replan = new DayReplan(dayNumber, request?.Note, request?.Reason, request?.FromTimeLocal, request?.SkipStopSortOrder);
        var result = await generation.RunAsync((service, token) => service.GenerateAsync(id, owner, token, replan: replan), cancellationToken);
        return result is null ? StillPlanning() : StatusCode(result.StatusCode, result.Body);
    }

    // Practical travel help for this trip (visa, packing, customs, safety, accessibility), written by AI on request.
    // Anyone on the trip may ask; it counts against the same limit as planning.
    [HttpPost("{id:int}/travel-help")]
    [EnableRateLimiting(RateLimitPolicies.ItineraryGeneration)]
    public async Task<IActionResult> TravelHelp(int id, TravelHelpRequest request,
        [FromServices] TravelHelpService help, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Viewer, cancellationToken) is { } denied) return denied;
        var trip = await database.Trips.AsNoTracking().Where(t => t.Id == id)
            .Include(t => t.TripInterests).ThenInclude(ti => ti.Interest).Include(t => t.Flights).SingleAsync(cancellationToken);
        try
        {
            return Ok(await help.GetAsync(id, trip.ToDetailDto().ToTripInput(), request, cancellationToken));
        }
        catch (ItineraryGenerationException error)
        {
            var status = error.Failure switch
            {
                GenerationFailure.RateLimited => StatusCodes.Status429TooManyRequests,
                GenerationFailure.Timeout => StatusCodes.Status504GatewayTimeout,
                GenerationFailure.InvalidResponse or GenerationFailure.Blocked => StatusCodes.Status502BadGateway,
                _ => StatusCodes.Status503ServiceUnavailable
            };
            return StatusCode(status, new ApiError(error.Message));
        }
    }

    // Up to three hotels near the planned stops, matching the budget, for a trip with no place to stay yet.
    [HttpGet("{id:int}/stay-suggestions")]
    public async Task<ActionResult<StaySuggestionsDto>> StaySuggestions(int id, [FromServices] Places.StaySuggestions suggestions,
        CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Viewer, cancellationToken) is { } denied) return denied;
        return await suggestions.SuggestAsync(id, OwnerId, cancellationToken) is { } result ? result : TripNotFound();
    }

    // Removes one stop from the current plan, as a new version (Plan history can bring it back).
    [HttpDelete("{id:int}/itinerary/days/{dayNumber:int}/stops/{sortOrder:int}")]
    public async Task<ActionResult<TripItineraryDto>> RemoveStop(int id, int dayNumber, int sortOrder,
        CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        await RecoverInterruptedAsync(cancellationToken);
        // The trip row lock (also taken by generation, saving and restoring) keeps the current version from changing meanwhile.
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: true, cancellationToken);
        if (trip is null) return TripNotFound();
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for planning to finish before changing the plan."));
        var current = await CurrentItinerary(id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (current is null) return NotFound(new ApiError(NoItineraryMessage));
        var day = current.Days.SingleOrDefault(d => d.DayNumber == dayNumber);
        var stop = day?.Stops.SingleOrDefault(s => s.SortOrder == sortOrder);
        if (day is null || stop is null) return NotFound(new ApiError("This stop isn't in the plan any more."));
        if (day.Stops.Count == 1)
            return BadRequest(new ApiError("A day needs at least one stop. Use Replan this day to change it."));

        var revision = await database.Itineraries.Where(i => i.TripId == id).MaxAsync(i => i.RevisionNumber, cancellationToken) + 1;
        var changed = ItineraryCopy.NewRevision(current, revision, UtcNow(),
            d => d.DayNumber == dayNumber ? d.Stops.Where(s => s.SortOrder != sortOrder) : d.Stops);
        await database.Itineraries.Where(i => i.TripId == id && i.IsCurrent)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCurrent, false), cancellationToken);
        database.Itineraries.Add(changed);
        trip.UpdatedAtUtc = UtcNow();
        await database.SaveChangesAsync(cancellationToken);
        var result = await CurrentItinerary(id).AsNoTracking().SingleAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        return result.ToDto();
    }

    // Changes one stop's times, cost and the traveller's note, as a new version (Plan history can undo it).
    // A new start time also moves the stop to its part of the day, and to its place in the day when every stop has a time.
    [HttpPut("{id:int}/itinerary/days/{dayNumber:int}/stops/{sortOrder:int}")]
    public async Task<ActionResult<TripItineraryDto>> EditStop(int id, int dayNumber, int sortOrder, EditStopRequest request,
        CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        await RecoverInterruptedAsync(cancellationToken);
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: true, cancellationToken);
        if (trip is null) return TripNotFound();
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for planning to finish before changing the plan."));
        var current = await CurrentItinerary(id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (current is null) return NotFound(new ApiError(NoItineraryMessage));
        var day = current.Days.SingleOrDefault(d => d.DayNumber == dayNumber);
        if (day?.Stops.SingleOrDefault(s => s.SortOrder == sortOrder) is null)
            return NotFound(new ApiError("This stop isn't in the plan any more."));
        // A cost without a currency uses the one the rest of the plan is priced in.
        var planCurrency = current.Days.SelectMany(d => d.Stops).Select(s => s.CurrencyCode).FirstOrDefault(c => c is not null);

        var revision = await database.Itineraries.Where(i => i.TripId == id).MaxAsync(i => i.RevisionNumber, cancellationToken) + 1;
        var changed = ItineraryCopy.NewRevision(current, revision, UtcNow());
        var stops = changed.Days.Single(d => d.DayNumber == dayNumber).Stops;
        var stop = stops.Single(s => s.SortOrder == sortOrder);
        stop.StartTimeLocal = request.StartTimeLocal;
        stop.EndTimeLocal = request.EndTimeLocal;
        if (request.StartTimeLocal is { } start)
            stop.TimeSlot = start.Hour < 12 ? TimeSlot.Morning : start.Hour < 18 ? TimeSlot.Afternoon : TimeSlot.Evening;
        stop.EstimatedCost = request.EstimatedCost;
        if (request.EstimatedCost is > 0) stop.CurrencyCode ??= planCurrency;
        stop.UserNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (stops.All(s => s.StartTimeLocal is not null))
        {
            var ordered = stops.OrderBy(s => s.StartTimeLocal).ThenBy(s => s.SortOrder).ToList();
            for (var i = 0; i < ordered.Count; i++) ordered[i].SortOrder = i + 1;
        }

        await database.Itineraries.Where(i => i.TripId == id && i.IsCurrent)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCurrent, false), cancellationToken);
        database.Itineraries.Add(changed);
        trip.UpdatedAtUtc = UtcNow();
        await database.SaveChangesAsync(cancellationToken);
        var result = await CurrentItinerary(id).AsNoTracking().SingleAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        return result.ToDto();
    }

    // Moves one stop a place earlier or later in its day, as a new version. When the day has times, the stops keep
    // their lengths and the day keeps its shape: each position starts no earlier than before, after the stop before it.
    [HttpPost("{id:int}/itinerary/days/{dayNumber:int}/stops/{sortOrder:int}/move")]
    public async Task<ActionResult<TripItineraryDto>> MoveStop(int id, int dayNumber, int sortOrder, MoveStopRequest request,
        CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        if (request.Offset is not (-1 or 1)) return BadRequest(new ApiError("A stop moves one place at a time."));
        await RecoverInterruptedAsync(cancellationToken);
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: true, cancellationToken);
        if (trip is null) return TripNotFound();
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for planning to finish before changing the plan."));
        var current = await CurrentItinerary(id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (current is null) return NotFound(new ApiError(NoItineraryMessage));
        var day = current.Days.SingleOrDefault(d => d.DayNumber == dayNumber);
        if (day?.Stops.SingleOrDefault(s => s.SortOrder == sortOrder) is null)
            return NotFound(new ApiError("This stop isn't in the plan any more."));

        var revision = await database.Itineraries.Where(i => i.TripId == id).MaxAsync(i => i.RevisionNumber, cancellationToken) + 1;
        var changed = ItineraryCopy.NewRevision(current, revision, UtcNow());
        var ordered = changed.Days.Single(d => d.DayNumber == dayNumber).Stops.OrderBy(s => s.SortOrder).ToList();
        var from = ordered.FindIndex(s => s.SortOrder == sortOrder);
        var to = from + request.Offset;
        if (to < 0 || to >= ordered.Count)
            return BadRequest(new ApiError(request.Offset < 0 ? "This is already the first stop of the day." : "This is already the last stop of the day."));

        var slots = ordered.Select(s => s.TimeSlot).ToArray();
        var starts = ordered.Select(s => s.StartTimeLocal).ToArray();
        (ordered[from], ordered[to]) = (ordered[to], ordered[from]);
        if (starts.All(s => s is not null) && ordered.All(s => s.EndTimeLocal is not null))
        {
            if (!StopTimes.Retime(ordered, starts.Select(s => s!.Value).ToArray()))
                return BadRequest(new ApiError("The day doesn't fit before midnight in this order."));
        }
        else
        {
            // Without times, each position keeps its part of the day, so the day still reads morning to evening.
            for (var i = 0; i < ordered.Count; i++)
            {
                ordered[i].TimeSlot = slots[i];
                ordered[i].TravelMinutesFromPrevious = StopTimes.Travel(i == 0 ? null : ordered[i - 1], ordered[i]);
            }
        }
        for (var i = 0; i < ordered.Count; i++) ordered[i].SortOrder = i + 1;

        await database.Itineraries.Where(i => i.TripId == id && i.IsCurrent)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCurrent, false), cancellationToken);
        database.Itineraries.Add(changed);
        trip.UpdatedAtUtc = UtcNow();
        await database.SaveChangesAsync(cancellationToken);
        var result = await CurrentItinerary(id).AsNoTracking().SingleAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        return result.ToDto();
    }

    // Adds a stop of the traveller's own to one day, as a new version: looked up on Google Places near the day's other
    // stops (address, map pin, opening hours, photo), and placed by its start time, or at the end of the day.
    [HttpPost("{id:int}/itinerary/days/{dayNumber:int}/stops")]
    public async Task<ActionResult<TripItineraryDto>> AddStop(int id, int dayNumber, AddStopRequest request,
        [FromServices] Places.StopLookup lookup, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        await RecoverInterruptedAsync(cancellationToken);
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: true, cancellationToken);
        if (trip is null) return TripNotFound();
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for planning to finish before changing the plan."));
        var current = await CurrentItinerary(id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (current is null) return NotFound(new ApiError(NoItineraryMessage));
        if (current.Days.SingleOrDefault(d => d.DayNumber == dayNumber) is not { } day)
            return NotFound(new ApiError("This day isn't in the plan any more."));
        if (day.Stops.Count >= AddStopRequest.MaximumStopsPerDay)
            return BadRequest(new ApiError($"A day can have at most {AddStopRequest.MaximumStopsPerDay} stops."));
        var planCurrency = current.Days.SelectMany(d => d.Stops).Select(s => s.CurrencyCode).FirstOrDefault(c => c is not null);

        var revision = await database.Itineraries.Where(i => i.TripId == id).MaxAsync(i => i.RevisionNumber, cancellationToken) + 1;
        var changed = ItineraryCopy.NewRevision(current, revision, UtcNow());
        var stops = changed.Days.Single(d => d.DayNumber == dayNumber).Stops;
        var ordered = stops.OrderBy(s => s.SortOrder).ToList();

        var start = request.StartTimeLocal;
        var end = request.EndTimeLocal ?? (start is { } s && s < new TimeOnly(23, 0) ? s.AddHours(1) : null);
        var added = new ItineraryStop
        {
            DisplayName = string.Join(' ', request.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            StartTimeLocal = start,
            EndTimeLocal = start is null ? null : end,
            TimeSlot = start is { } at ? StopTimes.SlotFor(at) : ordered.LastOrDefault()?.TimeSlot ?? TimeSlot.Afternoon,
            EstimatedVisitMinutes = start is { } a && end is { } b ? (int)(b - a).TotalMinutes : 60,
            EstimatedCost = request.EstimatedCost,
            CurrencyCode = request.EstimatedCost is > 0 ? planCurrency : null,
            UserNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()
        };
        await lookup.FillAsync(added, trip, ordered, cancellationToken);

        // By time when it has one, otherwise after the stops of its part of the day (the end of the day).
        var index = start is { } time
            ? ordered.FindLastIndex(o => o.StartTimeLocal is { } other ? other <= time : o.TimeSlot <= added.TimeSlot) + 1
            : ordered.Count;
        ordered.Insert(index, added);
        stops.Add(added);
        for (var i = 0; i < ordered.Count; i++) ordered[i].SortOrder = i + 1;
        added.TravelMinutesFromPrevious = StopTimes.Travel(index == 0 ? null : ordered[index - 1], added);
        if (index + 1 < ordered.Count) ordered[index + 1].TravelMinutesFromPrevious = StopTimes.Travel(added, ordered[index + 1]);

        await database.Itineraries.Where(i => i.TripId == id && i.IsCurrent)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCurrent, false), cancellationToken);
        database.Itineraries.Add(changed);
        trip.UpdatedAtUtc = UtcNow();
        await database.SaveChangesAsync(cancellationToken);
        var result = await CurrentItinerary(id).AsNoTracking().SingleAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        return result.ToDto();
    }

    public const string NoItineraryMessage = "This trip has no itinerary yet. Generate one first.";

    // The trip's current itinerary (the newest successful generation), days and stops in order.
    [HttpGet("{id:int}/itinerary")]
    public async Task<ActionResult<TripItineraryDto>> GetItinerary(int id, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Viewer, cancellationToken) is { } denied) return denied;
        var itinerary = await CurrentItinerary(id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return itinerary is null ? NotFound(new ApiError(NoItineraryMessage)) : itinerary.ToDto();
    }

    // Keeps the current itinerary: a generated draft becomes saved. Saving again changes nothing.
    [HttpPost("{id:int}/itinerary/save")]
    public async Task<ActionResult<TripItineraryDto>> SaveItinerary(int id, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        await RecoverInterruptedAsync(cancellationToken);
        // The trip row lock (also taken by generation) stops a new revision replacing the one being saved.
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: true, cancellationToken);
        if (trip is null) return TripNotFound();
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for generation to finish before saving this trip."));
        var itinerary = await CurrentItinerary(id).SingleOrDefaultAsync(cancellationToken);
        if (itinerary is null) return NotFound(new ApiError(NoItineraryMessage));
        if (itinerary.Status != ItineraryStatus.Saved)
        {
            itinerary.Status = ItineraryStatus.Saved;
            itinerary.UpdatedAtUtc = UtcNow();
            await database.SaveChangesAsync(cancellationToken);
        }
        await edit.CommitAsync(cancellationToken);
        return itinerary.ToDto();
    }

    public const string OtherDatesMessage =
        "This version was planned for different dates. Change the trip's dates back to restore it, or plan the trip again.";

    // Every version of the trip's plan, newest first (GET /api/trips/{id}/itineraries).
    [HttpGet("{id:int}/itineraries")]
    public async Task<ActionResult<IReadOnlyList<ItineraryRevisionDto>>> ListItineraries(int id,
        CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Viewer, cancellationToken) is { } denied) return denied;
        var trip = await MyTrips.AsNoTracking().Select(t => new { t.Id, t.StartDate, t.EndDate, t.DestinationName, t.DestinationCountryCode })
            .SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (trip is null) return TripNotFound();
        var revisions = await database.Itineraries.AsNoTracking().Where(i => i.TripId == id)
            .OrderByDescending(i => i.RevisionNumber)
            .Select(i => new
            {
                i.Id, i.RevisionNumber, i.IsCurrent, i.Status, i.CreatedAtUtc, i.PlannedDestination, i.PlannedCountryCode,
                FirstDate = i.Days.Min(d => (DateOnly?)d.ItineraryDate),
                LastDate = i.Days.Max(d => (DateOnly?)d.ItineraryDate),
                DayCount = i.Days.Count, StopCount = i.Days.Sum(d => d.Stops.Count)
            })
            .ToListAsync(cancellationToken);
        return revisions.Select(r => new ItineraryRevisionDto(r.Id, r.RevisionNumber, r.IsCurrent,
            r.Status == ItineraryStatus.Saved, r.CreatedAtUtc, r.FirstDate, r.LastDate, r.DayCount, r.StopCount,
            !r.IsCurrent && MatchesDestination(r.PlannedDestination, r.PlannedCountryCode, trip.DestinationName, trip.DestinationCountryCode)
                && MatchesDates(r.FirstDate, r.LastDate, r.DayCount, trip.StartDate, trip.EndDate))).ToList();
    }

    // Makes an older version the current plan again (POST /api/trips/{id}/itineraries/{itineraryId}/restore).
    // Nothing is deleted: the version it replaces stays in the list. Restoring the current version changes nothing.
    [HttpPost("{id:int}/itineraries/{itineraryId:int}/restore")]
    public async Task<ActionResult<TripItineraryDto>> RestoreItinerary(int id, int itineraryId,
        CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Editor, cancellationToken) is { } denied) return denied;
        // A trip left on Generating by a restart can be restored to an earlier version.
        await RecoverInterruptedAsync(cancellationToken);
        // The trip row lock (also taken by generation and saving) keeps the current version from changing meanwhile.
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: true, cancellationToken);
        if (trip is null) return TripNotFound();
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for generation to finish before restoring a version."));
        var dates = await database.Itineraries.AsNoTracking().Where(i => i.Id == itineraryId && i.TripId == id)
            .Select(i => new
            {
                i.IsCurrent, i.PlannedDestination, i.PlannedCountryCode, First = i.Days.Min(d => (DateOnly?)d.ItineraryDate),
                Last = i.Days.Max(d => (DateOnly?)d.ItineraryDate), Count = i.Days.Count
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (dates is null) return NotFound(new ApiError("This version of the plan wasn't found."));
        if (!dates.IsCurrent)
        {
            if (!MatchesDestination(dates.PlannedDestination, dates.PlannedCountryCode, trip.DestinationName, trip.DestinationCountryCode))
                return BadRequest(new ApiError("This plan's destination is different or unknown. Please regenerate it."));
            if (!MatchesDates(dates.First, dates.Last, dates.Count, trip.StartDate, trip.EndDate))
                return BadRequest(new ApiError(OtherDatesMessage));
            // One statement each, in this order: the database allows only one current version per trip.
            await database.Itineraries.Where(i => i.TripId == id && i.IsCurrent)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCurrent, false), cancellationToken);
            await database.Itineraries.Where(i => i.Id == itineraryId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCurrent, true), cancellationToken);
            // A trip whose last generation failed has a plan again.
            trip.Status = TripStatus.Ready;
            trip.UpdatedAtUtc = UtcNow();
            await database.SaveChangesAsync(cancellationToken);
        }
        var restored = await CurrentItinerary(id).AsNoTracking().SingleAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        return restored.ToDto();
    }

    private static bool MatchesDestination(string? name, string? code, string current, string? country) =>
        !string.IsNullOrWhiteSpace(name) && string.Equals(name, current, StringComparison.OrdinalIgnoreCase)
        && string.Equals(code, country, StringComparison.OrdinalIgnoreCase);

    // A version fits the trip when it has one day for each date of the trip, from the first to the last.
    private static bool MatchesDates(DateOnly? first, DateOnly? last, int dayCount, DateOnly start, DateOnly end) =>
        first == start && last == end && dayCount == end.DayNumber - start.DayNumber + 1;

    private IQueryable<Itinerary> CurrentItinerary(int tripId) => database.Itineraries
        .Where(i => i.TripId == tripId && i.IsCurrent)
        .Include(i => i.Days).ThenInclude(d => d.Stops).ThenInclude(s => s.Place)
        .AsSplitQuery();

    // GET /api/trips?page=&pageSize=&search=&when=&today=
    // search: the destination contains this text (any case). when: "upcoming" (ends today or later), "past" (ended before
    // today) or "all" (the default). today: the user's local date, so "past" follows their calendar; the server's UTC date
    // otherwise.
    [HttpGet]
    public async Task<ActionResult<PagedResult<TripSummaryDto>>> List(
        [FromQuery] int page = 1, [FromQuery] int pageSize = DefaultPageSize, [FromQuery] string? search = null,
        [FromQuery] string? when = null, [FromQuery] DateOnly? today = null, CancellationToken cancellationToken = default)
    {
        if (page < 1) ModelState.AddModelError(nameof(page), "Page must be 1 or more.");
        if (pageSize is < 1 or > MaximumPageSize)
            ModelState.AddModelError(nameof(pageSize), $"Page size must be between 1 and {MaximumPageSize}.");
        if (search?.Length > TripListFilter.MaximumSearchLength)
            ModelState.AddModelError(nameof(search), $"Search can be up to {TripListFilter.MaximumSearchLength} characters.");
        TripTimeFilter filter = TripTimeFilter.All;
        if (!string.IsNullOrWhiteSpace(when) && !Enum.TryParse(when.Trim(), ignoreCase: true, out filter) || !Enum.IsDefined(filter))
            ModelState.AddModelError(nameof(when), "When must be upcoming, past or all.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        await RecoverInterruptedAsync(cancellationToken);
        var me = UserId;
        // The user's own trips and the ones friends shared with them.
        var trips = database.Trips.AsNoTracking().Where(t => t.UserId == me || t.Members.Any(m => m.UserId == me));
        if (search?.Trim() is { Length: > 0 } text)
        {
            var pattern = "%" + EscapeLike(text) + "%";
            trips = trips.Where(t => EF.Functions.ILike(t.DestinationName, pattern, "\\"));
        }
        var day = today ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        trips = filter switch
        {
            TripTimeFilter.Upcoming => trips.Where(t => t.EndDate >= day),
            TripTimeFilter.Past => trips.Where(t => t.EndDate < day),
            _ => trips
        };
        var total = await trips.CountAsync(cancellationToken);
        var items = await trips
            .OrderByDescending(t => t.StartDate).ThenByDescending(t => t.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(t => new TripSummaryDto
            {
                Id = t.Id,
                DestinationName = t.DestinationName,
                DestinationCountryCode = t.DestinationCountryCode,
                StartDate = t.StartDate,
                EndDate = t.EndDate,
                BudgetLevel = t.BudgetLevel.ToDto(),
                Status = t.Status.ToDto(),
                Interests = t.TripInterests.OrderBy(ti => ti.InterestId).Select(ti => ti.Interest.Name).ToList(),
                UpdatedAtUtc = t.UpdatedAtUtc,
                Role = t.UserId == me ? TripRole.Owner : t.Members.Where(m => m.UserId == me).Select(m => m.Role).First(),
                OwnerName = t.UserId == me ? null : t.User.DisplayName ?? t.User.UserName
            })
            .ToListAsync(cancellationToken);
        return new PagedResult<TripSummaryDto> { Items = items, Page = page, PageSize = pageSize, TotalCount = total };
    }

    // Makes %, _ and \ in the user's text match themselves in ILIKE.
    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    [HttpGet("{id:int}")]
    public async Task<ActionResult<TripDetailDto>> Get(int id, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Viewer, cancellationToken) is { } denied) return denied;
        await RecoverInterruptedAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: false, cancellationToken);
        return trip is null ? TripNotFound() : trip.ToDetailDto() with { Role = access!.Role, OwnerName = access.OwnerName };
    }

    [HttpPost]
    public async Task<ActionResult<TripDetailDto>> Create(TripRequest request, CancellationToken cancellationToken)
    {
        if (TripRules.StartsInThePast(request.StartDate, clock))
            ModelState.AddModelError(nameof(TripRequest.StartDate), TripRules.PastStartMessage);
        var interests = await FindInterestsAsync(request.InterestIds, cancellationToken);
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var now = UtcNow();
        var trip = new Trip { UserId = UserId, Status = TripStatus.Draft, CreatedAtUtc = now, UpdatedAtUtc = now };
        trip.Apply(request);
        trip.TripInterests = interests.Select(i => new TripInterest { Interest = i }).ToList();
        database.Trips.Add(trip);
        await database.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = trip.Id }, trip.ToDetailDto());
    }

    // Default: save and regenerate in one serialized workflow. Explicit save-only remains available.
    [HttpPut("{id:int}")]
    [EnableRateLimiting(RateLimitPolicies.ItineraryGeneration)]
    public async Task<ActionResult<TripDetailDto>> Save(int id, TripRequest request,
        [FromServices] BackgroundGeneration generation, CancellationToken cancellationToken,
        [FromQuery] bool regenerate = true)
    {
        // The trip's details (destination, dates, interests, stay) are the owner's; friends change the plan.
        if (await DenyAsync(id, TripRole.Owner, cancellationToken) is { } denied) return denied;
        if (regenerate)
        {
            var user = UserId;
            var result = await generation.RunAsync((service, token) => service.GenerateAsync(id, user, token, request), cancellationToken);
            if (result is null) return StillPlanning();
            if (result.StatusCode != 200) return StatusCode(result.StatusCode, result.Body);
            return Ok(result.Trip! with { Generation = (TripGenerationDto)result.Body });
        }
        await RecoverInterruptedAsync(cancellationToken);
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var trip = await LoadAsync(id, tracked: true, cancellationToken);
        if (trip is null) return TripNotFound();
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for generation to finish before editing this trip."));
        // A trip that has already started can still be edited, as long as its start date doesn't move into the past.
        if (request.StartDate != trip.StartDate && TripRules.StartsInThePast(request.StartDate, clock))
            ModelState.AddModelError(nameof(TripRequest.StartDate), TripRules.PastStartMessage);
        var interests = await FindInterestsAsync(request.InterestIds, cancellationToken);
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        trip.Apply(request);
        var wanted = interests.Select(i => i.Id).ToHashSet();
        trip.TripInterests.RemoveAll(ti => !wanted.Contains(ti.InterestId));
        foreach (var interest in interests.Where(i => trip.TripInterests.All(ti => ti.InterestId != i.Id)))
            trip.TripInterests.Add(new TripInterest { Interest = interest });
        trip.UpdatedAtUtc = UtcNow();
        await database.SaveChangesAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        return trip.ToDetailDto();
    }

    // Deletes the trip with its interests, generation runs and itineraries (cascade).
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        if (await DenyAsync(id, TripRole.Owner, cancellationToken) is { } denied) return denied;
        await RecoverInterruptedAsync(cancellationToken);
        var deleted = await MyTrips.Where(t => t.Id == id && t.Status != TripStatus.Generating).ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0 && await MyTrips.AnyAsync(t => t.Id == id, cancellationToken))
            return Conflict(new ApiError("Wait for generation to finish before deleting this trip."));
        return deleted == 0 ? TripNotFound() : NoContent();
    }

    // Frees this user's trips whose generation was cut off by an API restart (see InterruptedGenerations).
    private Task RecoverInterruptedAsync(CancellationToken cancellationToken) =>
        InterruptedGenerations.RecoverAsync(database, clock, OwnerId, cancellationToken);

    private Task<Trip?> LoadAsync(int id, bool tracked, CancellationToken cancellationToken)
    {
        var source = tracked ? database.Trips.FromSqlInterpolated(
            $"SELECT * FROM \"Trips\" WHERE \"Id\" = {id} AND \"UserId\" = {OwnerId} FOR UPDATE") : MyTrips;
        // Flights too: the trip shows the owner's, and new dates remove the ones that no longer fit.
        var query = source.Include(t => t.TripInterests).ThenInclude(ti => ti.Interest).Include(t => t.Flights).Where(t => t.Id == id);
        return (tracked ? query : query.AsNoTracking()).SingleOrDefaultAsync(cancellationToken);
    }

    // Adds a model error for any ID that isn't a known interest.
    private async Task<List<Interest>> FindInterestsAsync(IReadOnlyList<int> ids, CancellationToken cancellationToken)
    {
        // The app's interests, and the ones this user added: never another user's.
        var interests = await database.Interests.Where(i => ids.Contains(i.Id) && (i.OwnerUserId == null || i.OwnerUserId == UserId))
            .ToListAsync(cancellationToken);
        var unknown = ids.Except(interests.Select(i => i.Id)).ToArray();
        if (unknown.Length > 0)
            ModelState.AddModelError(nameof(TripRequest.InterestIds), $"Unknown interest IDs: {string.Join(", ", unknown)}.");
        return interests.OrderBy(i => i.Id).ToList();
    }

    // PostgreSQL stores microseconds, so round here to return exactly what was saved.
    private DateTime UtcNow()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return now.AddTicks(-(now.Ticks % 10));
    }

    private NotFoundObjectResult TripNotFound() => NotFound(new ApiError("Trip not found."));
}
