using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Itineraries;

namespace TravelPlanner.Api.Places;

// PB-5 + PB-6. Runs inside the generation transaction (see TripGenerationService), after the new
// revision's days and stops are saved:
// 1. Looks up each stop with Google Places and links it to a row in Places (reused by Google place id).
// 2. Copies the real name, address and coordinates onto the stop. Stops without a match keep the AI's text
//    and PlaceId stays empty, so one bad suggestion never fails the whole trip (FR-4).
// 3. Takes out stops Google says are closed all day on the day they were planned for (ClosedStops), with a note
//    on the day, so a plan never sends anyone to a closed door.
// 4. Re-orders each day's stops to cut backtracking (StopOrdering).
public sealed class PlacesEnricher(AppDbContext database, IPlaceSearch search, IOptions<GooglePlacesOptions> options,
    TimeProvider clock, PlacesAccess access, ILogger<PlacesEnricher> logger) : IPlacesEnricher
{
    // Temporary SortOrder offset: (ItineraryDayId, SortOrder) is unique, so swapping 1 and 2 directly would clash.
    private const int SortOrderOffset = 1000;

    public async Task EnrichAsync(Itinerary itinerary, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (itinerary.Trip is null)
            await database.Entry(itinerary).Reference(i => i.Trip).LoadAsync(cancellationToken);
        // Stops copied from an earlier version with a place already keep it; only new stops are looked up.
        var stops = itinerary.Days.SelectMany(d => d.Stops).Where(s => s.PlaceId is null).ToList();

        if (search.IsConfigured && stops.Count > 0 && access.IsPaused)
            logger.LogInformation("Places lookups skipped for itinerary {ItineraryId}: Google refused the key recently.", itinerary.Id);
        else if (search.IsConfigured && stops.Count > 0)
        {
            var matches = await LookUpAsync(itinerary.Trip!, stops, cancellationToken);
            var placeIds = new Dictionary<string, int>();
            foreach (var stop in stops)
            {
                if (matches[stop] is not { } match) continue;
                if (!placeIds.TryGetValue(match.GooglePlaceId, out var placeId))
                    placeIds[match.GooglePlaceId] = placeId = await PlaceRows.UpsertAsync(database, match, clock, cancellationToken);
                PlaceRows.Apply(stop, match, placeId);
            }
            logger.LogInformation("Places enrichment matched {Matched} of {Total} stops for itinerary {ItineraryId}.",
                stops.Count(s => matches[s] is not null), stops.Count, itinerary.Id);

            var removed = ClosedStops.Remove(itinerary, stop => matches.TryGetValue(stop, out var m) ? m?.OpeningHours : null);
            if (removed.Count > 0)
            {
                database.RemoveRange(removed);
                await database.SaveChangesAsync(cancellationToken);
                // Close the gaps the removed stops left (SortOrder is unique per day, hence the offset).
                var renumbered = itinerary.Days.SelectMany(d => d.Stops).ToList();
                foreach (var stop in renumbered) stop.SortOrder += SortOrderOffset;
                await database.SaveChangesAsync(cancellationToken);
                foreach (var day in itinerary.Days)
                {
                    var order = 1;
                    foreach (var stop in day.Stops.OrderBy(s => s.SortOrder)) stop.SortOrder = order++;
                }
                // Saved now, before any reordering below: that step moves the stops up by the offset again, and those
                // numbers could clash with the ones still saved here, which EF Core refuses as a circular dependency.
                await database.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Took out {Count} stops closed on their day from itinerary {ItineraryId}.", removed.Count, itinerary.Id);
            }
        }

        var reordered = itinerary.Days.Where(StopOrdering.Optimize).ToList();
        if (reordered.Count > 0)
        {
            var moved = reordered.SelectMany(d => d.Stops).ToList();
            foreach (var stop in moved) stop.SortOrder += SortOrderOffset;
            await database.SaveChangesAsync(cancellationToken);
            foreach (var stop in moved) stop.SortOrder -= SortOrderOffset;
        }
        await database.SaveChangesAsync(cancellationToken);
    }

    // One lookup per distinct stop name, a few at a time, all within LookupBudgetSeconds.
    private async Task<Dictionary<ItineraryStop, PlaceMatch?>> LookUpAsync(Trip trip, List<ItineraryStop> stops,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(settings.LookupBudgetSeconds), clock);
        using var refused = new CancellationTokenSource();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, refused.Token, cancellationToken);
        using var gate = new SemaphoreSlim(settings.MaxConcurrentLookups);

        async Task<PlaceMatch?> FindAsync(ItineraryStop stop)
        {
            var query = new PlaceQuery($"{stop.DisplayName}, {trip.DestinationName}", trip.DestinationCountryCode,
                stop.DisplayLatitude, stop.DisplayLongitude);
            try
            {
                await gate.WaitAsync(budget.Token);
                try
                {
                    var match = await search.FindAsync(query, budget.Token);
                    return IsPlausible(stop, match, settings) ? match : null;
                }
                finally { gate.Release(); }
            }
            catch (PlacesAccessDeniedException) when (!cancellationToken.IsCancellationRequested)
            {
                // Every other lookup would be refused too: stop them now and keep the AI's text.
                if (access.MarkRefused())
                    logger.LogWarning("Google Places refused the API key (check billing and that Places API (New) is enabled). " +
                        "Lookups are paused for {Minutes} minutes.", PlacesAccess.PauseAfterRefusal.TotalMinutes);
                refused.Cancel();
                return null;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Timeouts, network and parsing errors fall back to the AI's text for this stop.
                // Never log the exception: it can contain the request URL or provider payload.
                return null;
            }
        }

        var lookups = stops.GroupBy(s => s.DisplayName.Trim().ToLowerInvariant())
            .Select(group => (Stops: group.ToList(), Task: FindAsync(group.First()))).ToList();
        await Task.WhenAll(lookups.Select(l => l.Task));
        cancellationToken.ThrowIfCancellationRequested();
        return lookups.SelectMany(l => l.Stops.Select(stop => (stop, match: l.Task.Result)))
            .ToDictionary(pair => pair.stop, pair => pair.match);
    }

    // Rejects a result that is far away from where the AI said the stop is (usually a same-name place elsewhere).
    private static bool IsPlausible(ItineraryStop stop, PlaceMatch? match, GooglePlacesOptions settings) =>
        match is not null && (stop.DisplayLatitude is not double lat || stop.DisplayLongitude is not double lng ||
            StopOrdering.DistanceKm(lat, lng, match.Latitude, match.Longitude) <= settings.MaxDistanceFromSuggestionKm);
}
