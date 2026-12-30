# Smarter trip planning

Four features that help while the trip is happening, not only before it.

## 1. Live replanning
On today's plan, the Plan tab shows **It's raining**, **A place is full** and **Running late**.
Each one opens the replan box for the rest of today. Stops that already started stay as they are;
only the rest of the day is planned again, from now (rounded up to the next quarter hour).

- Rain: indoor or covered places close together.
- A place is full: pick the stop; it is left out and replaced by something similar nearby.
- Running late: fewer stops, the most worthwhile ones, close together.

API: `POST /api/trips/{id}/itinerary/days/{day}/replan` now also takes `reason` (`Rain`, `PlaceFull`,
`RunningLate`, `Other`), `fromTimeLocal` (`"14:15:00"`) and `skipStopSortOrder`. Without them it plans the whole
day as before. It is one Gemini call for one day, like Replan this day.

## 2. Group preferences and votes
The Friends tab has **Group wishes**: everyone on the trip (viewers too) writes what they like and picks a budget.
Every stop card has 👍 and 👎. Votes are kept by stop name, so they carry over to new versions of the plan.
Planning and replanning send the wishes (without names) and the voted stops to Gemini: every traveller gets stops
they asked for, paid choices follow the lowest budget, liked stops are kept and disliked ones left out.

API: `GET /api/trips/{id}/group`, `PUT /api/trips/{id}/group/preferences/me`, `PUT /api/trips/{id}/group/votes`.
Database: migration `AddGroupPreferences` adds the `TripPreferences` and `StopVotes` tables (nothing else changes).

## 3. Realistic days
After Google Places gives the stops their real positions, `RealisticDays` estimates each leg from the distance
(`TravelEstimate`: walk up to about 20 minutes, otherwise public transport with 10 minutes to reach and wait for it,
taxi beyond 40 km), moves stops that no longer fit later in the day, and leaves a 20-minute rest break after about
three hours of sightseeing in a row. Each stop card shows "12 min walk · 0.9 km" or
"About 25 min by public transport · 6.1 km". There is no routing API call, so it adds no cost or waiting time.
Google's Routes API would give exact transit times later, at a cost per request.

## 4. Practical travel help
The Travel tab has **Travel help**: enter a passport country (two letters) and any accessibility needs, and get
the visa situation, a packing list for the season, local customs, safety tips, accessibility tips and the emergency
number. It is a separate, small Gemini call made only when asked (never during planning), kept for 6 hours.
Visa and safety rules change, so every answer says it is AI guidance to check with the embassy and official
travel advice.

API: `POST /api/trips/{id}/travel-help` with `passportCountryCode` and `accessibilityNeeds`.

## Reliable planning when the AI is busy

- **Background planning** (`Itineraries/BackgroundGeneration.cs`). A plan request waits up to 25 s. Most plans are done by then and come back as before. Otherwise the API answers `202` ("still planning") and keeps working on its own for up to 2 minutes, with quiet retries (1, 2, 4, 8 s apart). The app checks `GET /api/trips/{id}/generation` every 3 s (`TripsApi.WaitForPlanAsync`), so the user just sees "Generating…" a little longer. Closing the page doesn't stop the plan.
- **Backup AI** (`Itineraries/BackupAiOptions.cs`). When every Gemini model is busy or rate-limited, the same prompt goes to an OpenAI-compatible chat API: Groq's free `openai/gpt-oss-120b` by default. Its answer passes the same checks and repairs. The backup is off until `BackupAi:ApiKey` is set (user-secrets, or the `BackupAi__ApiKey` environment variable on Azure).
- **Repairs and reasons.** Small slips in an AI plan (wrong day numbers or dates, text a little too long, odd numbers) are fixed instead of rejected. Each rejection is logged with the check that failed.
