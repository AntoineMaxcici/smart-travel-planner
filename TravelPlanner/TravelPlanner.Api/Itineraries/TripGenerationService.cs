using TravelPlanner.Api.Photos;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Trips;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Itineraries;

public sealed record TripGenerationResult(int StatusCode, object Body, TripDetailDto? Trip = null);

/// <summary>Plan only this day of the current plan again, with the user's optional wishes.</summary>
/// <summary>
/// Plan only this day of the current plan again, with the user's optional wishes. With <see cref="FromTimeLocal"/>
/// it is live replanning: stops before that time stay, and only the rest of the day is planned again, for the
/// <see cref="Reason"/> (rain, a full place, running late), without <see cref="SkipStopSortOrder"/>.
/// </summary>
public sealed record DayReplan(int DayNumber, string? Note, ReplanReason? Reason = null, TimeOnly? FromTimeLocal = null,
    int? SkipStopSortOrder = null);

public sealed class TripGenerationService(AppDbContext database, IItineraryGenerator generator,
    IPlacesEnricher enricher, IStopPhotoFinder photos, TimeProvider clock, IOptions<GeminiOptions> settings,
    ILogger<TripGenerationService> logger)
{
    // Planning runs in the background (see BackgroundGeneration), so it can keep trying while Google's AI is busy
    // instead of failing after the app's request time. A run still going after this gives up and says why.
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    // A retry only starts when at least this much of the deadline is left, so it has a real chance to finish.
    public static readonly TimeSpan MinimumTimeForRetry = TimeSpan.FromSeconds(12);

    // At most this many tries in one generation (busy waits double each time: 1 s, 2 s, 4 s, 8 s).
    public const int MaximumAttempts = 5;

    // Pause before retrying when Gemini was busy (503) or the network failed.
    public static readonly TimeSpan BusyRetryDelay = TimeSpan.FromSeconds(1);

    public async Task<TripGenerationResult> GenerateAsync(int id, string userId, CancellationToken cancellationToken,
        TripRequest? changes = null, DayReplan? replan = null)
    {
        Trip trip;
        GenerationRun run;
        TripInput input;
        // When replanning one day: the plan it changes, and that day's date.
        int? sourceItineraryId = null;
        DateOnly replanDate = default;
        // A run cut off by an API restart would otherwise block this trip with a permanent 409.
        await InterruptedGenerations.RecoverAsync(database, clock, userId, cancellationToken);
        // The row lock serializes claims and edits. Commit Pending before external work starts.
        await using (var claim = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            var found = await database.Trips.FromSqlInterpolated(
                $"SELECT * FROM \"Trips\" WHERE \"Id\" = {id} AND \"UserId\" = {userId} FOR UPDATE")
                .Include(t => t.TripInterests).ThenInclude(ti => ti.Interest).Include(t => t.Flights)
                .SingleOrDefaultAsync(cancellationToken);
            if (found is null) return new(404, new ApiError("Trip not found."));
            trip = found;
            if (trip.Status == TripStatus.Generating)
                return new(409, new ApiError("This trip is already generating. Please wait for it to finish."));
            if (changes is not null)
            {
                var validation = new List<ValidationResult>();
                if (!Validator.TryValidateObject(changes, new ValidationContext(changes), validation, true))
                    return new(400, new ApiError(string.Join(" ", validation.Select(v => v.ErrorMessage))));
                var interests = await database.Interests.Where(i => changes.InterestIds.Contains(i.Id) && (i.OwnerUserId == null || i.OwnerUserId == userId))
                    .ToListAsync(cancellationToken);
                if (interests.Count != changes.InterestIds.Count)
                    return new(400, new ApiError("Choose interests from the available interest list."));
                trip.Apply(changes);
                var wanted = changes.InterestIds.ToHashSet();
                trip.TripInterests.RemoveAll(ti => !wanted.Contains(ti.InterestId));
                foreach (var interest in interests.Where(i => trip.TripInterests.All(ti => ti.InterestId != i.Id)))
                    trip.TripInterests.Add(new TripInterest { Interest = interest });
            }
            input = await TripGroup.AddToAsync(database, trip.Id, trip.ToDetailDto().ToTripInput(), cancellationToken);
            if (replan is not null)
            {
                var source = await database.Itineraries.AsNoTracking().Where(i => i.TripId == id && i.IsCurrent)
                    .Include(i => i.Days).ThenInclude(d => d.Stops).AsSplitQuery().SingleOrDefaultAsync(cancellationToken);
                if (source is null) return new(404, new ApiError("This trip has no itinerary yet. Generate one first."));
                var day = source.Days.SingleOrDefault(d => d.DayNumber == replan.DayNumber);
                if (day is null) return new(404, new ApiError("This day isn't part of the plan."));
                if (TripRules.StartsInThePast(day.ItineraryDate, clock))
                    return new(400, new ApiError("This day has already passed, so it can't be planned again."));
                sourceItineraryId = source.Id;
                replanDate = day.ItineraryDate;
                if (replan.SkipStopSortOrder is { } skip && day.Stops.All(s => s.SortOrder != skip))
                    return new(404, new ApiError("This stop isn't part of the day any more."));
                input = ForOneDay(input, day, source, replan);
            }
            try { ItineraryValidation.ValidateInput(input); }
            catch (ValidationException)
            {
                return new(400, new ApiError("Check the trip dates and details before generating. The trip must start today or later."));
            }
            trip.Status = TripStatus.Generating;
            trip.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
            run = new GenerationRun
            {
                Trip = trip, Provider = "Gemini", Model = settings.Value.Model, PromptVersion = ItineraryPrompt.Version,
                Status = GenerationStatus.Pending, AttemptedAtUtc = clock.GetUtcNow().UtcDateTime
            };
            database.GenerationRuns.Add(run);
            await database.SaveChangesAsync(cancellationToken);
            await claim.CommitAsync(cancellationToken);
        }

        var elapsed = Stopwatch.StartNew();
        var started = clock.GetUtcNow();
        using var timer = new CancellationTokenSource(Timeout, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken);
        try
        {
            IReadOnlyList<ItineraryDayDto> days = [];
            // Quiet retries: Gemini is often busy for a while, and an answer is sometimes unusable. Keep trying, waiting
            // a little longer each time, as long as there is time left for a real try; only then show an error.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    days = await generator.GenerateAsync(input, deadline.Token).WaitAsync(deadline.Token);
                    days = ItineraryValidation.AlignDays(input, days);
                    ItineraryValidation.ValidateDays(input, days);
                    break;
                }
                catch (Exception error) when (attempt < MaximumAttempts - 1 && !deadline.IsCancellationRequested
                    && (IsBadJson(error) || error is ItineraryGenerationException { Transient: true })
                    && Timeout - (clock.GetUtcNow() - started) >= MinimumTimeForRetry)
                {
                    var reason = error is ItineraryGenerationException { Reason: { } why } ? why : error is JsonException ? "malformed JSON" : null;
                    logger.LogInformation("Generation run {RunId}: attempt {Attempt} failed ({Code}{Reason}), trying again.", run.Id,
                        attempt + 1, error is ItineraryGenerationException known ? known.Failure : GenerationFailure.InvalidResponse,
                        reason is null ? "" : ": " + reason);
                    if (error is ItineraryGenerationException { Transient: true })
                        await Task.Delay(BusyRetryDelay * Math.Pow(2, attempt), deadline.Token);
                }
            }
            deadline.Token.ThrowIfCancellationRequested();
            // Publish the new revision atomically. Rollback preserves the previous current revision
            // if saving/enrichment fails; the Pending run remains available for failure recording.
            await using var publish = await database.Database.BeginTransactionAsync(deadline.Token);
            if (!await LockPendingAsync(run.Id, deadline.Token))
                return new(409, new ApiError(InterruptedGenerations.Message));
            var revision = (await database.Itineraries.Where(i => i.TripId == id)
                .MaxAsync(i => (int?)i.RevisionNumber, deadline.Token) ?? 0) + 1;
            Itinerary? source = null;
            if (sourceItineraryId is { } sourceId)
            {
                source = await database.Itineraries.AsNoTracking().Where(i => i.Id == sourceId && i.IsCurrent)
                    .Include(i => i.Days).ThenInclude(d => d.Stops).AsSplitQuery().SingleOrDefaultAsync(deadline.Token);
                // The plan changed meanwhile (restored or edited): don't replace a version the user didn't see.
                if (source is null) throw new ItineraryGenerationException(GenerationFailure.Unavailable);
            }
            await database.Itineraries.Where(i => i.TripId == id && i.IsCurrent)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsCurrent, false), deadline.Token);
            var itinerary = source is not null ? WithNewDay(source, replan!, replanDate, days[0], revision, run) : new Itinerary
            {
                PlannedDestination = trip.DestinationName, PlannedCountryCode = trip.DestinationCountryCode,
                Trip = trip, GenerationRun = run, RevisionNumber = revision, IsCurrent = true,
                // A draft until the user presses Save (POST /api/trips/{id}/itinerary/save).
                Status = ItineraryStatus.Draft, CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
                UpdatedAtUtc = clock.GetUtcNow().UtcDateTime,
                Days = days.Select(day => new ItineraryDay
                {
                    DayNumber = day.DayNumber, ItineraryDate = day.ItineraryDate, Theme = day.Theme, Notes = day.Notes,
                    Stops = day.Stops.Select(stop => new ItineraryStop
                    {
                        SortOrder = stop.SortOrder, TimeSlot = Enum.Parse<TimeSlot>(stop.TimeSlot.ToString()),
                        StartTimeLocal = stop.StartTimeLocal, EndTimeLocal = stop.EndTimeLocal,
                        DisplayName = stop.DisplayName, Category = stop.Category, ShortDescription = stop.ShortDescription,
                        DisplayAddress = stop.DisplayAddress, DisplayLatitude = stop.DisplayLatitude,
                        DisplayLongitude = stop.DisplayLongitude, EstimatedCost = stop.EstimatedCost,
                        CurrencyCode = stop.CurrencyCode, EstimatedVisitMinutes = stop.EstimatedVisitMinutes,
                        TravelMinutesFromPrevious = stop.TravelMinutesFromPrevious
                    }).ToList()
                }).ToList()
            };
            database.Itineraries.Add(itinerary);
            await database.SaveChangesAsync(deadline.Token);
            await enricher.EnrichAsync(itinerary, deadline.Token);
            // Real positions are known now: travel times between stops, and stops moved so the day is doable.
            RealisticDays.Apply(source is not null ? itinerary.Days.Where(d => d.DayNumber == replan!.DayNumber) : itinerary.Days);
            // After Places, so photos are matched against the real coordinates. Stops kept from the
            // previous version (Replan this day) keep their photo and are not looked up again.
            // A place that already has a photo from an earlier plan reuses it, so Wikipedia is only asked about new places.
            await ReusePlacePhotosAsync(itinerary.Days.SelectMany(d => d.Stops).ToList(), deadline.Token);
            await photos.FillAsync(itinerary.Days.SelectMany(d => d.Stops).ToList(), trip.DestinationName, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            trip.Status = TripStatus.Ready;
            trip.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
            Complete(run, GenerationStatus.Succeeded, elapsed);
            await database.SaveChangesAsync(deadline.Token);
            await publish.CommitAsync(deadline.Token);
            return new(200, new TripGenerationDto(run.Id, itinerary.Id, revision, TripStatusDto.Ready,
                itinerary.Days.Select(d => new ItineraryDayDto
                {
                    DayNumber = d.DayNumber, ItineraryDate = d.ItineraryDate, Theme = d.Theme, Notes = d.Notes,
                    Stops = d.Stops.Select(s => new ItineraryStopDto
                    {
                        SortOrder = s.SortOrder, TimeSlot = Enum.Parse<ItineraryTimeSlot>(s.TimeSlot.ToString()),
                        StartTimeLocal = s.StartTimeLocal, EndTimeLocal = s.EndTimeLocal, DisplayName = s.DisplayName,
                        Category = s.Category, ShortDescription = s.ShortDescription, DisplayAddress = s.DisplayAddress,
                        DisplayLatitude = s.DisplayLatitude, DisplayLongitude = s.DisplayLongitude,
                        EstimatedCost = s.EstimatedCost, CurrencyCode = s.CurrencyCode,
                        EstimatedVisitMinutes = s.EstimatedVisitMinutes, TravelMinutesFromPrevious = s.TravelMinutesFromPrevious,
                        UserNote = s.UserNote,
                        PhotoUrl = s.PhotoUrl, PhotoCredit = s.PhotoCredit, PhotoSourceUrl = s.PhotoSourceUrl
                    }).ToArray()
                }).ToArray()), trip.ToDetailDto());
        }
        catch (Exception error)
        {
            var cancelled = cancellationToken.IsCancellationRequested;
            var failure = cancelled ? GenerationFailure.Unavailable
                : timer.IsCancellationRequested || error is OperationCanceledException ? GenerationFailure.Timeout
                : IsBadJson(error) ? GenerationFailure.InvalidResponse
                : error is ItineraryGenerationException known ? known.Failure : GenerationFailure.Unavailable;
            var message = cancelled ? "Generation was cancelled. Please try again."
                : new ItineraryGenerationException(failure).Message;
            if (changes is not null)
                message = $"Your changes were saved. Regeneration failed: {message}";
            if (replan is not null)
                message = $"Your plan wasn't changed. {message}";
            // Do not log provider payloads, input or exception text.
            logger.LogWarning("Generation run {RunId} failed ({Code}{Reason}).", run.Id, failure,
                error is ItineraryGenerationException { Reason: { } why } ? ": " + why : "");
            database.ChangeTracker.Clear();
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var recordFailure = await database.Database.BeginTransactionAsync(cleanup.Token);
            if (!await LockPendingAsync(run.Id, cleanup.Token))
            {
                if (cancelled) throw;
                return new(409, new ApiError(InterruptedGenerations.Message));
            }
            var savedRun = await database.GenerationRuns.Include(r => r.Trip).SingleAsync(r => r.Id == run.Id, cleanup.Token);
            // A failed day replan leaves the plan as it was, so the trip is still ready.
            savedRun.Trip.Status = replan is not null ? TripStatus.Ready : TripStatus.Failed;
            savedRun.Trip.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
            Complete(savedRun, GenerationStatus.Failed, elapsed);
            savedRun.ErrorCode = cancelled ? "Cancelled" : failure.ToString();
            savedRun.ErrorMessage = message;
            await database.SaveChangesAsync(cleanup.Token);
            await recordFailure.CommitAsync(cleanup.Token);
            if (cancelled) throw;
            var status = failure switch
            {
                GenerationFailure.Timeout => 504, GenerationFailure.InvalidResponse or GenerationFailure.Blocked => 502,
                GenerationFailure.RateLimited => 429, _ => 503
            };
            return new(status, new TripGenerationErrorDto(run.Id, failure.ToString(), message));
        }
    }

    // The trip limited to one date, with the user's wishes and the other days' stops so they aren't repeated.
    private static TripInput ForOneDay(TripInput trip, ItineraryDay day, Itinerary plan, DayReplan replan)
    {
        var note = replan.Note;
        var kept = KeptStops(day, replan);
        var elsewhere = plan.Days.Where(d => d.DayNumber != day.DayNumber).SelectMany(d => d.Stops)
            .Concat(kept).Select(s => s.DisplayName).Distinct().Take(60);
        var wishes = string.IsNullOrWhiteSpace(note) ? "" : $" The traveler's wishes for this day: \"{note.Trim()}\".";
        var live = LiveReason(day, replan);
        var notes = $"Replanning only day {day.DayNumber} of a {plan.Days.Count}-day trip, on {day.ItineraryDate:yyyy-MM-dd}."
            + live + wishes + $" Do not repeat stops already planned on other days or earlier today: {string.Join("; ", elsewhere)}."
            + (string.IsNullOrWhiteSpace(trip.Notes) ? "" : $" Trip notes: {trip.Notes}");
        // Places they want to go that another day already visits stay there; only the rest may land on this day.
        var visitedElsewhere = plan.Days.Where(d => d.DayNumber != day.DayNumber).SelectMany(d => d.Stops).Select(s => s.DisplayName).ToArray();
        var mustSee = (trip.MustSeePlaces ?? []).Where(place => !visitedElsewhere.Any(name =>
            name.Contains(place, StringComparison.OrdinalIgnoreCase) || place.Contains(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        return trip with
        {
            StartDate = day.ItineraryDate, EndDate = day.ItineraryDate, Notes = notes.Length > 2000 ? notes[..2000] : notes,
            // A replanned day isn't the arrival or departure day of the one-day "trip" it is planned as, unless it really is.
            ArrivalTimeLocal = LaterOf(day.ItineraryDate == trip.StartDate ? trip.ArrivalTimeLocal : null, StartAfter(replan)),
            DepartureTimeLocal = day.ItineraryDate == trip.EndDate ? trip.DepartureTimeLocal : null,
            MustSeePlaces = mustSee.Length > 0 ? mustSee : null
        };
    }

    // Live replanning: the stops that already started (or are done) before the time to plan from stay as they are.
    private static IReadOnlyList<ItineraryStop> KeptStops(ItineraryDay day, DayReplan replan) =>
        replan.FromTimeLocal is not TimeOnly from ? []
            : day.Stops.Where(s => s.SortOrder != replan.SkipStopSortOrder && s.StartTimeLocal is TimeOnly start && start < from)
                .OrderBy(s => s.SortOrder).ToList();

    // The arrival-time rule keeps new stops 90 minutes after "arrival"; this makes them start at the time to plan from.
    private static TimeOnly? StartAfter(DayReplan replan) =>
        replan.FromTimeLocal is TimeOnly from ? (from.ToTimeSpan() >= TimeSpan.FromMinutes(90) ? from.AddMinutes(-90) : TimeOnly.MinValue) : null;

    private static TimeOnly? LaterOf(TimeOnly? first, TimeOnly? second) =>
        first is null ? second : second is null ? first : first > second ? first : second;

    // Live replanning, told to the planner in plain words.
    private static string LiveReason(ItineraryDay day, DayReplan replan)
    {
        if (replan.FromTimeLocal is null && replan.Reason is null && replan.SkipStopSortOrder is null) return "";
        var from = replan.FromTimeLocal is TimeOnly time ? $" Plan only the rest of the day, with every stop starting at {time:HH\\:mm} or later." : "";
        var skipped = replan.SkipStopSortOrder is { } skip ? day.Stops.FirstOrDefault(s => s.SortOrder == skip)?.DisplayName : null;
        var reason = replan.Reason switch
        {
            ReplanReason.Rain => " It is raining: choose indoor or covered places (museums, markets, cafes, galleries) close together.",
            ReplanReason.PlaceFull => " A place the traveler wanted is full or closed: plan a similar place nearby instead.",
            ReplanReason.RunningLate => " The traveler is running late: plan fewer stops, keep the most worthwhile ones, close together.",
            _ => ""
        };
        var avoid = skipped is null ? "" : $" Do not include \"{skipped}\".";
        return " This is a live change during the trip." + from + reason + avoid;
    }

    // The current plan as a new version, with one day's stops replaced by the generated ones
    // (after the stops kept from earlier in the day, when only the rest of the day was planned again).
    private Itinerary WithNewDay(Itinerary source, DayReplan replan, DateOnly date, ItineraryDayDto generated, int revision,
        GenerationRun run)
    {
        var itinerary = ItineraryCopy.NewRevision(source, revision, clock.GetUtcNow().UtcDateTime);
        itinerary.GenerationRun = run;
        var day = itinerary.Days.Single(d => d.DayNumber == replan.DayNumber);
        var kept = KeptStops(day, replan);
        day.ItineraryDate = date;
        day.Theme = kept.Count > 0 ? day.Theme : generated.Theme;
        day.Notes = generated.Notes;
        day.Stops = kept.Select((stop, index) => { stop.SortOrder = index + 1; return stop; }).Concat(generated.Stops.Select(stop => new ItineraryStop
        {
            SortOrder = kept.Count + stop.SortOrder, TimeSlot = Enum.Parse<TimeSlot>(stop.TimeSlot.ToString()),
            StartTimeLocal = stop.StartTimeLocal, EndTimeLocal = stop.EndTimeLocal,
            DisplayName = stop.DisplayName, Category = stop.Category, ShortDescription = stop.ShortDescription,
            DisplayAddress = stop.DisplayAddress, DisplayLatitude = stop.DisplayLatitude,
            DisplayLongitude = stop.DisplayLongitude, EstimatedCost = stop.EstimatedCost,
            CurrencyCode = stop.CurrencyCode, EstimatedVisitMinutes = stop.EstimatedVisitMinutes,
            TravelMinutesFromPrevious = stop.TravelMinutesFromPrevious
        })).ToList();
        return itinerary;
    }

    // Copies the photo of the same real place (Google Places match) from any earlier stop that has one.
    private async Task ReusePlacePhotosAsync(IReadOnlyList<ItineraryStop> stops, CancellationToken cancellationToken)
    {
        var waiting = stops.Where(s => s.PhotoCheckedAtUtc is null && s.PlaceId is not null).ToList();
        if (waiting.Count == 0) return;
        var placeIds = waiting.Select(s => s.PlaceId!.Value).Distinct().ToList();
        var known = (await database.ItineraryStops.AsNoTracking()
                .Where(s => s.PlaceId != null && placeIds.Contains(s.PlaceId.Value) && s.PhotoUrl != null && s.PhotoCredit != null)
                .Select(s => new { PlaceId = s.PlaceId!.Value, s.PhotoUrl, s.PhotoCredit, s.PhotoSourceUrl, s.PhotoCheckedAtUtc })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.PlaceId).ToDictionary(g => g.Key, g => g.First());
        foreach (var stop in waiting)
        {
            if (!known.TryGetValue(stop.PlaceId!.Value, out var photo)) continue;
            stop.PhotoUrl = photo.PhotoUrl;
            stop.PhotoCredit = photo.PhotoCredit;
            stop.PhotoSourceUrl = photo.PhotoSourceUrl;
            stop.PhotoCheckedAtUtc = photo.PhotoCheckedAtUtc ?? clock.GetUtcNow().UtcDateTime;
        }
    }

    private static bool IsBadJson(Exception error) => error is JsonException
        || error is ItineraryGenerationException { Failure: GenerationFailure.InvalidResponse };

    // Recovery updates this same row first. The lock keeps the ownership check
    // valid until the transaction finishes publishing or recording a failure.
    private async Task<bool> LockPendingAsync(int runId, CancellationToken cancellationToken)
    {
        var current = await database.GenerationRuns.FromSqlInterpolated(
            $"SELECT * FROM \"GenerationRuns\" WHERE \"Id\" = {runId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return current?.Status == GenerationStatus.Pending;
    }

    private void Complete(GenerationRun run, GenerationStatus status, Stopwatch elapsed)
    {
        run.Status = status;
        run.CompletedAtUtc = clock.GetUtcNow().UtcDateTime;
        run.DurationMilliseconds = (int)Math.Min(elapsed.ElapsedMilliseconds, int.MaxValue);
    }
}
