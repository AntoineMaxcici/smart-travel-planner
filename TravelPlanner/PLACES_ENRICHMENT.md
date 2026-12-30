# Places enrichment and stop ordering (PB-5, PB-6)

After `POST /api/trips/{id}/generate` saves a new itinerary revision, `PlacesEnricher` runs inside the same
transaction (see [ITINERARY_GENERATION.md](ITINERARY_GENERATION.md)). It does two things:

1. **Real places (PB-5).** Each stop is looked up with Google **Places API (New) Text Search** using
   `"<stop name>, <destination>"`, the trip's country code as `regionCode`, and the AI's coordinates as a 10 km
   location bias. The field mask asks only for id, name, address, location, category, Maps link and weekly opening
   hours. A match is saved in `Places` (one row per Google place id, inserted or updated with a single
   `INSERT ... ON CONFLICT`), linked through `ItineraryStops.PlaceId`, and its name, address and coordinates are
   copied onto the stop.
2. **No closed doors.** `ClosedStops` takes out a stop Google lists as closed all day on the day it was planned for
   ("Wednesday: Closed"), renumbers the day and adds "Left out X: closed on Wednesdays." to the day's notes. A day
   keeps at least one stop; stops without hours, or open for part of the day, stay (the app warns about the time).
   Tests: `ClosedStopsTests`, and `PlacesEnrichmentTests.AStopClosedOnItsDayIsLeftOutAndTheRestAreRenumbered`.
2. **Sensible order (PB-6).** `StopOrdering` re-orders each day: the first stop stays first, then the nearest
   remaining stop comes next. Stops only move inside their morning/afternoon/evening slot, a slot only changes when
   the route gets at least 200 m shorter, and times are re-laid so stops still don't overlap. Travel minutes for
   stops that now follow a different stop are re-estimated (walk up to 1.5 km, otherwise a ride with 10 minutes of
   waiting). If any stop of a day has no coordinates, or the new times would leave a slot, that day keeps the AI's
   order.

## Fallbacks (FR-4)

A stop keeps the AI's text and an empty `PlaceId` when Google finds nothing, returns an error (quota, bad key,
outage), times out, or returns a place more than 30 km from where the AI put the stop. All lookups of one itinerary
share an 8-second budget, so the trip's 45-second generation deadline isn't used up by Places. Without an API key
no requests are made and stops are only re-ordered. Provider payloads and exception details are never logged.

When Google refuses the key (401 or 403: billing off, Places API (New) not enabled, or a key restricted to other APIs),
the remaining lookups of that itinerary stop at once and `PlacesAccess` pauses Places for the whole API process for
15 minutes, so later trips don't spend their deadline on lookups that cannot succeed. The API logs one warning per
pause. Turning billing on starts working again within 15 minutes, without a restart.

## Setup

1. In Google Cloud Console, create a project, enable **Places API (New)**, and create an API key restricted to
   that API. A billing account is required; the monthly free usage covers development.
2. Store the key in user-secrets (never in `appsettings.json`):

   ```
   dotnet user-secrets set "GooglePlaces:ApiKey" "<your key>" --project TravelPlanner.Api
   ```

   When deployed, set `GooglePlaces__ApiKey` in the App Service configuration instead.

Optional settings under `GooglePlaces` in `appsettings.json`: `RequestTimeoutSeconds` (5),
`LookupBudgetSeconds` (8), `MaxConcurrentLookups` (4), `MaxDistanceFromSuggestionKm` (30).

## Health check

`GET /health` (no sign-in) returns `200 Healthy` when the API can reach its database and `503 Unhealthy`
otherwise. Point Azure App Service's health check or an uptime monitor at it.

## Tests

`StopOrderingTests` (ordering rules), `GooglePlaceSearchTests` (request shape and parsing with a fake HTTP handler)
and `PlacesEnrichmentTests` (the generate endpoint against PostgreSQL with a fake AI and fake Places search,
including fallbacks, place reuse across revisions and the health endpoint). None of them call Google.

## Hotel suggestions while typing

`GET /api/places/stays?q=&destination=` (signed in) answers the "Where are you staying?" field on New trip and Edit trip
with up to five places to stay: Places Autocomplete (New) limited to `lodging` and restricted to a 30 km circle around
the destination (`locationRestriction`, so the same chain in other cities never shows). The app waits 300 ms after the last key press and taps fill in "name, address".

- No destination, or one Google doesn't know: an empty list, never hotels from anywhere.
- Fewer than 3 letters, no key, a refused key (the same 15-minute pause as the stop lookups) or Google unreachable:
  an empty list, and the field still takes any address typed by hand.
- The destination's centre comes from one Text Search and is kept for 30 days (an unknown destination for an hour);
  answers are kept for 6 hours per text and destination.
- Only the prediction's id and text are asked for (`GoogleStayAutocomplete.FieldMask`).
- Limited to 60 requests per user per 5 minutes (`RateLimiting:PlaceSuggestions`).
- Tests: `GoogleStayAutocompleteTests` (request shape and parsing) and `StayPlacesTests` (the endpoint, caching and fallbacks).

## Stop photos (Wikipedia)

After Places, `WikipediaPhotoFinder` looks for a free photo of each new stop: the lead image of the English Wikipedia
article about it, only when the article is clearly the same place, and only freely licensed images (`pilicense=free`).
"Clearly the same place" means one of:

- the article's title is the stop's whole name or its Google Places name (accents, word order, the city's name and
  words like "de" or "the" don't matter), and it is within 2 km when both have coordinates (`StopPhotos:MaxDistanceKm`);
- the title is only part of the name ("Louvre" for "Louvre Museum") and the article is within 300 m of the stop
  (`StopPhotos:PartialNameMaxDistanceMeters`). A district's or city's article sits at its centre, so "Pastéis de Belém"
  never gets the Belém district's picture of Belém Tower.

Anything else gets no photo: no photo is better than a wrong one. The card shows it beside the stop's name with
the author and licence the licence requires; tapping the credit opens the photo's page.

- Free, no key. Requests name the app in their User-Agent, as Wikimedia asks (`StopPhotos:UserAgent`).
- Looked up once: the photo, credit and lookup time are kept on the stop and copied with it into later versions,
  so editing, removing or replanning never looks up kept stops again. A failed lookup just means no photo.
- 5-second budget inside generation's 45-second deadline (`StopPhotos:LookupBudgetSeconds`); `StopPhotos:Enabled` turns it off.
- Google Place Photos are not used: Google's terms only allow keeping place IDs, so every view would be paid for.
- Landmarks and museums usually get a photo; most restaurants and shops have no article and keep a card without one.

## Destination photos on My Trips

Each trip's card on My Trips shows a photo of its destination: the lead image of the English Wikipedia article about
the place, with the same rules as the stop photos (freely licensed only, `pilicense=free`, and only with a credit that
could be read; the credit on the card opens the photo's page).

- `GET /api/photos/destination?name=Lisbon&country=PT` (signed in) answers `{ photoUrl, credit, sourceUrl }`, or 204
  when there is none. The article must be named like the destination ("Lisbon", "Paris, Texas", "Lisbon" for
  "Lisbon, Portugal"); a district, a landmark or a metro line never counts.
- Kept on the server per destination (any letter case): 30 days for a photo, a day for "none"; a failed lookup isn't
  kept. 120 requests per user per 5 minutes (`RateLimiting:DestinationPhotos`). `StopPhotos:Enabled` turns it off too.
- Kept on the device as well (`ApiDestinationPhotos`, same 30 days and a day), so My Trips shows the photos straight
  away next time. Until a photo has loaded, and when there is none, the card keeps its stock picture (`trip_photo_N.jpg`).
- Tests: `DestinationPhotoFinderTests`, `DestinationPhotoEndpointTests` (API) and `DestinationPhotosTests` (Core).
