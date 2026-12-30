using Microsoft.Extensions.Options;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Photos;

namespace TravelPlanner.Api.Places;

/// <summary>
/// Finds the real place for a stop the traveller adds by name: Google Places near the day's other stops, then a free
/// Wikipedia photo. Nothing found keeps the name as typed, so adding a stop never fails because of a lookup.
/// </summary>
public sealed class StopLookup(AppDbContext database, IPlaceSearch search, IStopPhotoFinder photos, PlacesAccess access,
    IOptions<GooglePlacesOptions> options, TimeProvider clock, ILogger<StopLookup> logger)
{
    public async Task FillAsync(ItineraryStop stop, Trip trip, IReadOnlyList<ItineraryStop> sameDay, CancellationToken cancellationToken)
    {
        var located = sameDay.Where(s => s.DisplayLatitude is not null && s.DisplayLongitude is not null).ToArray();
        double? nearLat = located.Length > 0 ? located.Average(s => s.DisplayLatitude!.Value) : null;
        double? nearLng = located.Length > 0 ? located.Average(s => s.DisplayLongitude!.Value) : null;
        if (search.IsConfigured && !access.IsPaused)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(TimeSpan.FromSeconds(options.Value.LookupBudgetSeconds));
            try
            {
                var match = await search.FindAsync(new PlaceQuery($"{stop.DisplayName}, {trip.DestinationName}",
                    trip.DestinationCountryCode, nearLat, nearLng), budget.Token);
                // A same-name place in another city is not the one they mean.
                var plausible = match is not null && (nearLat is not { } lat || nearLng is not { } lng
                    || StopOrdering.DistanceKm(lat, lng, match.Latitude, match.Longitude) <= options.Value.MaxDistanceFromSuggestionKm);
                if (plausible)
                    PlaceRows.Apply(stop, match!, await PlaceRows.UpsertAsync(database, match!, clock, cancellationToken));
            }
            catch (PlacesAccessDeniedException)
            {
                if (access.MarkRefused()) logger.LogWarning("Google Places refused the API key; lookups are paused.");
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Timeouts and network errors keep the name as typed. Never log the exception: it can hold the request.
            }
        }
        try { await photos.FillAsync([stop], trip.DestinationName, cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
    }
}