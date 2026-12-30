# Gemini itinerary generation

The API provides `POST /api/itineraries/generate`, protected by bearer authentication and the `ItineraryGeneration` rate-limit policy. It returns a preview containing `days`, each with its ordered `stops`. It does not save trips or itineraries or enrich places with Google Places data.

Generation permits 10 requests per signed-in user per fixed one-hour window by default. Configure `RateLimiting:ItineraryGeneration:PermitLimit` and `WindowSeconds` in `appsettings.json` or environment configuration. The partition key uses the JWT `sub` user ID, so users on the same IP have separate quotas and signing in again does not reset a quota. Authentication and authorization run before the limiter: anonymous calls return 401 without consuming generation quota. The auth endpoints retain their separate per-IP policies. Hotel suggestions while typing (`GET /api/places/stays`) have their own per-user policy, `RateLimiting:PlaceSuggestions` (60 per 5 minutes by default).

Requests over the limit return 429 with a positive `Retry-After` header in seconds and never invoke the generator. Failed or invalid authenticated generation attempts also count toward this request limit. Limits are held in memory per API process; deployments with multiple instances need a shared limiter to enforce one aggregate user quota.

## Local key setup

1. Open [Google AI Studio API keys](https://aistudio.google.com/apikey) and sign in to your Google account. Create a Gemini key in a project using the **Free** tier. Do not enable billing to run these checks. Google may require its terms or project verification first.
2. From the `TravelPlanner` folder, run `powershell -File .\tools\Set-GeminiKey.ps1` and paste the key into the hidden prompt. This saves **Gemini:ApiKey** to the API's existing .NET user-secrets store. It merges with the database connection and JWT secrets; it does not replace them. Do not paste the key into source files or chat.
3. Start the API in Development: `dotnet run --project TravelPlanner.Api`.

The key is server-side only. Production should use an environment secret named `Gemini__ApiKey`; .NET user-secrets are for local development. No key is committed or sent to MAUI. Missing keys return a helpful 503 for generation while authentication remains available.

Non-secret settings in `TravelPlanner.Api/appsettings.json` are `Gemini:Model`, `TimeoutSeconds` and `MaxOutputTokens`. The default is `gemini-3.5-flash-lite`, which Google's pricing documentation lists with free-tier text input/output as checked on November 15, 2026. Availability and quotas depend on the Google project. The code makes no automatic retries or paid-model fallbacks.

## Request

Sign in first and use the returned access token:

```http
POST /api/itineraries/generate
Authorization: Bearer <your access token>
Content-Type: application/json

{
  "destinationName": "Paris",
  "destinationCountryCode": "FR",
  "startDate": "2027-05-10",
  "endDate": "2027-05-11",
  "budgetLevel": "Medium",
  "interests": ["art", "history", "local food"],
  "notes": "First visit; leave time for lunch."
}
```

Trips may span 1–14 inclusive calendar days and have up to 10 interests. The start date must be today or later, using the current UTC date. `budgetLevel` is Low, Medium or High. Country codes, when present, are two uppercase letters. The API validates dates, text lengths, interests and budget before invoking the generator.

`IItineraryGenerator.GenerateAsync(TripInput, CancellationToken)` is the single-method boundary in Core. `GeminiItineraryGenerator` implements it on the API side through an injected HttpClient. Requests go to Google's fixed HTTPS `generateContent` endpoint, with the key in the redacted `x-goog-api-key` header. Redirects are disabled.

The generation configuration requests `application/json` and a `responseJsonSchema` exported from the actual `ItineraryDraftDto`, `ItineraryDayDto` and `ItineraryStopDto` serialization contracts, including field constraints. The prompt is versioned `itinerary-v2`. It separates system instructions from serialized trip data and asks for 3–6 real stops per day, geographic grouping, travel time, budget and interest matching, and nulls for uncertain details. Day and stop counts appear in descriptions rather than nested schema array bounds: real Gemini requests reject the bounded schema with `400 INVALID_ARGUMENT` because those bounds expand the output grammar. The API still enforces exact day counts and 3–6 stops per day after parsing.

Responses must be complete (`finishReason: STOP`), fit within 1 MiB, deserialize into the DTOs without unknown or missing properties, and pass validation of exact dates/day count, stop order, time slots, non-overlapping times, coordinate pairs and ranges, costs/currencies and durations. For stops with a start time, the API derives the Morning/Afternoon/Evening display label from that time; real responses sometimes label 11:30 as Afternoon or 17:00 as Evening. This deterministic correction leaves the generated schedule unchanged. All other invalid values are rejected. Opening hours, attraction existence, reservations, costs and real-world travel estimates still need independent checking; JSON validation cannot prove those facts.

Invalid input returns 400; anonymous calls return 401; provider quota returns 429; blocked/incomplete/invalid output returns 502; missing configuration or provider connection errors return 503; deadlines return 504. Caller cancellation propagates. The deadline includes reading the response body. Provider error bodies, prompts, keys and raw user input are not included in application error messages.

Domain validation runs once in the controller after the generator returns, protecting the endpoint even when a different generator or fake is injected. Direct callers of `IItineraryGenerator`, including the live-check tool, validate the candidate days before using them.

## Edit and regenerate (Week 4)

`PUT /api/trips/{id}` now accepts the existing full `TripRequest` (destination, dates, budget, interest IDs and notes) and regenerates by default. The owner check, input/interest validation, edit, and Pending run claim happen under the same row lock/transaction. The generator receives the new dates and resolved interest names. The response is still a `TripDetailDto`, with an additional `generation` object containing the run ID, itinerary ID, revision number, Ready status and generated days/stops.

Successful regeneration saves `max(revisionNumber) + 1`, marks only that revision current, and keeps the old itinerary days/stops. Failed regeneration keeps the previous current revision, persists the edited trip and Failed run, and returns an error explaining that the changes were saved. Retry with `POST /api/trips/{id}/generate` to use those edits. This intentionally creates a new run for each PUT; automatically replaying PUT is not an idempotent retry.

For explicit save-only behavior use `PUT /api/trips/{id}?regenerate=false`. It retains the existing rule allowing edits to an already-started trip when its start date is unchanged. Regeneration requires a trip starting today or later. Both PUT modes share the generation rate-limit policy; rejected/invalid requests cannot change trip data or create a run. Concurrent generation/edit/delete continues to return 409.

The client reads safe 409/502/503/504 API messages, and its authenticated HTTP timeout is 35 seconds so the API's 20-second workflow plus bounded cleanup can return an error. The authentication client retains its separate 20-second timeout. There is no schema migration.

Verified December 6, 2026: 209 Core tests and 246 PostgreSQL-backed API tests pass (455 total), covering new dates/interest names, preserved revisions, one current revision, failed PUT and retry, invalid input rollback, quotas, ownership and existing cancellation/concurrency behavior. Windows UI nullable/compiled-binding warnings were also corrected.

### Week 4 prompt timing

Two-day medium-budget trips for January 6–7, 2027, sequential single direct calls with no warmup or retry, same configured `gemini-3.5-flash-lite` model:

| City | Existing v3 | Tuned v4 | v4 stops | ≤8 seconds / valid |
| --- | ---: | ---: | ---: | --- |
| Paris | 6.80s | 4.44s | 7 | Yes / Yes |
| Tokyo | 3.26s | 4.35s | 6 | Yes / Yes |
| Beirut | 4.45s | 2.94s | 7 | Yes / Yes |
| Rome | 3.74s | 5.03s | 8 | Yes / Yes |
| Lisbon | 4.65s | 4.19s | 8 | Yes / Yes |

Prompt v4 favors three focused stops (allows up to six when needed), short themes and descriptions of at most 15 words, while retaining the full DTO schema, travel gaps and validation. Every response passed structural/domain validation. Individual timings vary; this is a small observed sample, not evidence of a guaranteed speedup. Measurement excludes Places, persistence, API retry and client overhead. Ten live calls were used. Model advice about opening hours, holiday access, names and costs still needs independent verification; prompt instructions alone cannot guarantee venue availability.

## Saved trip generation

`POST /api/trips/{id}/generate` has no request body. It uses the saved trip and its interest names, requires the owner's bearer token, and shares the `ItineraryGeneration` user quota with the preview endpoint. Missing trips and other users' trips both return 404. Past/invalid trip details return 400 before a run is created.

The endpoint commits a `Pending` GenerationRun and sets the trip to `Generating` before calling Gemini. Concurrent generation, editing, or deletion of that trip returns 409. A successful request returns 200 with `generationRunId`, `itineraryId`, `revisionNumber`, `status: "Ready"`, and `days` with their stops. This is a synchronous request; it returns when generation finishes rather than starting a background job.

If the API stops while a generation is running (a restart, a deploy or a crash), that run can't record its failure. Any run still `Pending` more than a minute after the 45-second limit (`InterruptedGenerations.StaleAfter`) is marked `Failed` with error code `Interrupted`, and its trip becomes `Failed` so it can be retried, edited or deleted. This happens the next time the trip's owner lists, opens, edits, saves, deletes or generates a trip, so nothing runs in the background.

The workflow has a shared **45-second deadline** (`TripGenerationService.Timeout`) for generation, its retry, and enrichment/persistence. It was 20 seconds until December 27, 2026, when Gemini alone took 17.7 seconds for a 14-day trip on the deployed API and the trip timed out in Places. Malformed JSON, schema failures, or invalid generated days/stops get exactly one retry within the remaining time. When Gemini is busy (a 5xx answer) or the network fails, the run waits one second and tries once more, but only if at least 20 seconds (`MinimumTimeForRetry`) of the deadline are left. When the main model is busy, the fallback model gets only `Gemini:FallbackTimeoutSeconds` (15 s by default); if it stays silent the run reports "busy", which leaves time for that one retry of the usually fast main model. Configuration, quota, blocked-content, other provider errors and timeouts are not retried. The preview endpoint's existing timeout remains unchanged.

Each successful run saves the next revision (maximum existing revision + 1), its days/stops and `IsCurrent = true`. Previous revisions remain stored with `IsCurrent = false`. Saving, enrichment and publishing the revision are one transaction, so a failed attempt keeps the previous current revision intact. Runs finish as `Succeeded` with the trip `Ready`, or `Failed` with the trip `Failed`, completion time, duration, error code and safe message. Request cancellation also records failure using a separate short cleanup deadline. This is request-scoped execution; recovery after process termination is not a durable job/recovery system.

### Reading and saving the itinerary

A new revision is saved as a **draft** (`ItineraryStatus.Draft`). The app's Trip page shows it with a Save button:

- `GET /api/trips/{id}/itinerary` returns the current revision: `{ "itineraryId", "revisionNumber", "isSaved", "days" }`, with days in order and each day's stops by `sortOrder`. It returns 404 `"Trip not found."` for missing or other users' trips, and 404 `"This trip has no itinerary yet. Generate one first."` when the trip has never been generated successfully. Each stop also has `googleMapsUri`: the matched Google place's Maps link from Places enrichment (HTTPS links only), or null. The field is removed from Gemini's response schema in `ItineraryPrompt.CreateSchema`, so generated stops never carry an invented link; the app falls back to a Maps search when it is null.
- `POST /api/trips/{id}/itinerary/save` (no body) marks the current revision saved and returns the same shape. Saving again is harmless. It returns 409 while the trip is generating, and the same 404s as above.

Generating again creates a new draft revision that replaces the saved one as current; the older revision stays stored.

### Plan history

- `GET /api/trips/{id}/itineraries` lists every revision, newest first: `itineraryId`, `revisionNumber`, `isCurrent`, `isSaved`, `createdAtUtc`, `firstDate`, `lastDate`, `dayCount`, `stopCount` and `canRestore`.
- `POST /api/trips/{id}/itineraries/{itineraryId}/restore` (no body) makes that revision current and returns it in the same shape as `GET /api/trips/{id}/itinerary`. It keeps its own saved or draft state, and the trip becomes `Ready` (also after a failed generation). Restoring the current revision changes nothing.
- A revision can only be restored when it has one day for each date of the trip as it is now; after the dates were edited, older revisions answer 400 with a readable message, and `canRestore` is false. It returns 409 while the trip is generating, and 404 for a revision of another trip or user.

Failures return `{ "generationRunId": 123, "code": "Timeout", "message": "Itinerary generation took too long. Please try again." }`. The app can show `message`. HTTP statuses are 504 for timeout, 502 for invalid/blocked output, 429 for provider quota, and 503 for unavailable/unconfigured services. Provider payloads and exception details are not returned or logged.

`IPlacesEnricher.EnrichAsync(Itinerary, CancellationToken)` receives the saved aggregate, including stop IDs, inside the publication transaction. The workflow saves its modifications before marking success. The registered implementation is `PlacesEnricher` (Google Places lookups and stop ordering, see [PLACES_ENRICHMENT.md](PLACES_ENRICHMENT.md)); `NoOpPlacesEnricher` remains for tests. Enrichers must honor cancellation and should avoid irreversible external writes because database rollback cannot undo those.

Verified on November 22, 2026 with PostgreSQL and fake generation/enrichment: 103 Core and 198 API tests passed (301 total). Coverage includes saved revisions, Pending visibility, ownership, shared rate limits, retry exhaustion/recovery, the shared timeout during both generation and enrichment, cancellation cleanup, concurrency, past dates and rollback after enrichment failure. These checks do not use Gemini quota.

## Automated and live verification

Verified on November 17, 2026: 90 shared-code tests and 148 API tests passed (238 total), including per-user throttling, anonymous requests, quota isolation across users and refreshed tokens, invalid limit settings, and past/today/future trip dates. API Debug/Release and Windows MAUI Debug builds completed without warnings or errors; the Windows build used cached restored dependencies.

The real prompt was verified on November 15, 2026: Paris (2 days, 8 stops), Tokyo (2 days, 7 stops) and Beirut (2 days, 7 stops) passed with the new TravelPlanner project's free-tier key. The review changes were tested with fake generators and consumed no Gemini quota. Other native platform builds were not exercised.

```powershell
dotnet test TravelPlanner.Core.Tests
dotnet test TravelPlanner.Api.Tests
dotnet build TravelPlanner.Api
dotnet build TravelPlanner.Maui -f net9.0-windows10.0.19041.0 -p:MauiTargetFrameworks=net9.0-windows10.0.19041.0
```

API integration tests need the same PostgreSQL setup as the authentication tests. They create and clean up isolated test databases. Itinerary endpoint tests replace `IItineraryGenerator` with a fake. Gemini adapter tests inject a fake HTTP handler, including Paris, Tokyo and Beirut examples, so normal tests need no Gemini key and consume no Gemini quota.

To test the real prompt with the saved key, run from `TravelPlanner`:

```powershell
dotnet run --project tools/TravelPlanner.GeminiSmoke -- --live gemini-five-cities.json
```

This makes one request each for Paris, Tokyo, Beirut, Rome and Lisbon using two-day trips next month, validates every returned itinerary and writes inputs, outputs, elapsed milliseconds (including failures), and the 8-second comparison to a JSON report. Exit code 0 requires all five outputs to be valid and within target; 2 means at least one city was not verified, and 3 means all outputs were valid but at least one missed the target. A missing key stops immediately without making any requests. Review the actual suggestions in the report in addition to structural checks.

### Five-city timing, November 28, 2026

One sequential request per city, no warmup or automatic retry, `gemini-3.5-flash-lite`, prompt `itinerary-v3`, medium-budget trips for December 28–29, 2026:

| City | Baseline v2 | Final v3 | Final stops | Valid / ≤8 seconds |
| --- | ---: | ---: | ---: | --- |
| Paris | 6.43s | 4.66s | 8 | Yes / Yes |
| Tokyo | 4.24s | 3.75s | 8 | Yes / Yes |
| Beirut | 3.74s | 2.96s | 6 | Yes / Yes |
| Rome | 3.81s | 3.75s | 8 | Yes / Yes |
| Lisbon | 4.03s | 4.42s | 8 | Yes / Yes |

All final outputs passed date, count, order, time-gap, type, coordinate and cost validation. Baseline review found a mixed garden name and a late winter shrine visit in Tokyo. The revised prompt asks for one canonical venue per stop, morning temples/shrines/gated gardens, conservative closure-day planning, and 3–4 well-spaced stops. In the final Tokyo output those visits end by noon and venue names are separate. Runs now record the actual prompt version instead of a hardcoded value.

These are individual observations, not a latency guarantee or percentile benchmark. Timing covers direct Gemini generation, parsing and domain validation; it excludes Places, persistence, API retries and client overhead. Valid structure does not establish venue existence, seasonal/holiday access, prices or current opening hours; those still need independent verification. No model speed setting or reduced token ceiling was needed. An intermediate v3 trial still scheduled two shrines late, so the prompt was tightened again before the final five-city run. Fifteen live requests were used across baseline, intermediate and final runs.

Export the exact schema without contacting Google:

```powershell
dotnet run --project tools/TravelPlanner.GeminiSmoke -- --schema gemini-response-schema.json
```

Google references: [API keys](https://ai.google.dev/gemini-api/docs/api-key), [structured output](https://ai.google.dev/gemini-api/docs/structured-output), [generateContent REST reference](https://ai.google.dev/api/generate-content), [model details](https://ai.google.dev/gemini-api/docs/models/gemini-3.5-flash-lite), [pricing](https://ai.google.dev/gemini-api/docs/pricing#gemini-3.5-flash-lite).
