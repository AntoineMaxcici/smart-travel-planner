# API overview

All endpoints are under https://travelplanner-api-4ey9g.azurewebsites.net (or http://localhost:5082 locally). They take and return JSON. Enums are strings, such as `"Medium"` or `"Editor"`. Everything except `/api/auth/*`, `/health`, `/trip-map` and `/join/{code}` needs `Authorization: Bearer <accessToken>` from sign-in.

Errors return `{ "message": "..." }` with a sentence that can be shown to the user, or a validation problem with `errors` per field. A trip that isn't yours or shared with you returns **404**. A shared trip you lack the rights for returns **403** with the reason. In Development, `/openapi/v1.json` lists every request and response in detail.

## Accounts: `/api/auth`

| Method and path | What it does |
| --- | --- |
| `POST register` | creates an account and emails a 6-digit code (rate limited per IP) |
| `POST confirm-email` | the code: confirms the email and signs in |
| `POST resend-confirmation` | a new code |
| `POST login` | email and password: `accessToken` (60 min), `refreshToken` (30 days), user |
| `POST refresh` | a new token pair (each refresh token works once) |
| `POST logout` | revokes the refresh token |
| `POST forgot-password`, `POST reset-password` | reset by emailed code. The answer is the same whether or not the account exists. |
| `GET me` | the signed-in user |

Details: [TravelPlanner/AUTHENTICATION.md](TravelPlanner/AUTHENTICATION.md).

## Trips: `/api/trips`

| Method and path | Who | What it does |
| --- | --- | --- |
| `GET /api/trips?page=1&pageSize=20` | you | your trips and trips shared with you, newest start first, each with your `role` |
| `POST /api/trips` | you | create a trip: destination, dates (up to 14 days, not before today in UTC), budget, interests, optional stay, arrival and departure times, notes and places you want to go |
| `GET /api/trips/{id}` | viewer | the trip, with your `role` and `ownerName` |
| `PUT /api/trips/{id}` | owner | save the trip and plan it again (`?regenerate=false` saves only) |
| `DELETE /api/trips/{id}` | owner | deletes it with its plans, expenses and friends |
| `GET /api/trips/{id}/flights` | viewer | everyone's flights with who added them, and the arrival and departure times they set |
| `POST /api/trips/{id}/flights` | editor | your flight one way (replaces yours that way); the plan starts after the last landing on day 1 and ends before the first departure on the last day |
| `DELETE /api/trips/{id}/flights/{flightId}` | editor | removes one of your own flights |
| `PUT /api/trips/{id}/flights` | editor | both of your flights at once, for older app versions |
| `POST /api/trips/{id}/generate` | editor | plan the trip with AI (10 per user per hour) |
| `GET /api/trips/{id}/stay-suggestions` | viewer | up to 3 hotels near the stops, for a trip with no place to stay |
| `GET /api/places/stays?q=&destination=` | you | up to 5 hotels matching what is typed (3 letters or more), only within 30 km of the destination (none without one), for "Where are you staying?" (60 per user per 5 minutes) |
| `GET /api/photos/destination?name=&country=` | you | a free Wikipedia photo of the destination with its credit, for the trip's card (204 when there is none; 120 per user per 5 minutes) |

## The plan

Each change makes a new version, so it can be undone from Plan history.

| Method and path | Who | What it does |
| --- | --- | --- |
| `GET /api/trips/{id}/itinerary` | viewer | the current plan: days, stops, times, costs, addresses, opening-hours warnings, photos |
| `POST /api/trips/{id}/itinerary/save` | editor | keep a draft |
| `POST …/itinerary/days/{day}/replan` | editor | plan one day again, with optional wishes (counts against the AI limit) |
| `POST …/itinerary/days/{day}/stops` | editor | add a place of your own, looked up on Google |
| `PUT …/itinerary/days/{day}/stops/{order}` | editor | change a stop's times, cost and note |
| `POST …/itinerary/days/{day}/stops/{order}/move` | editor | one place earlier (`-1`) or later (`+1`) |
| `DELETE …/itinerary/days/{day}/stops/{order}` | editor | remove a stop (a day keeps at least one) |
| `GET /api/trips/{id}/itineraries` | viewer | every version, newest first |
| `POST /api/trips/{id}/itineraries/{itineraryId}/restore` | editor | make an older version current again |

Generation is explained in [TravelPlanner/ITINERARY_GENERATION.md](TravelPlanner/ITINERARY_GENERATION.md), and Google Places matching and opening hours in [TravelPlanner/PLACES_ENRICHMENT.md](TravelPlanner/PLACES_ENRICHMENT.md).

## Expenses: `/api/trips/{id}/expenses`

| Method and path | Who | What it does |
| --- | --- | --- |
| `GET` | viewer | what was spent, oldest first |
| `POST` | editor | description, amount, currency (ISO code), category, date (up to a year before and 30 days after the trip). At most 300 per trip. |
| `DELETE /{expenseId}` | editor | removes one |

## Planning with friends

| Method and path | Who | What it does |
| --- | --- | --- |
| `GET /api/trips/{id}/members` | viewer | the owner, then friends, each with a role |
| `POST /api/trips/{id}/invites` | owner | `{ "role": "Viewer" \| "Editor" }`: a code like `ABCD-EFGH-JKMN-PQRS`, valid 7 days, for any number of friends (at most 10 on a trip) |
| `DELETE /api/trips/{id}/invites` | owner | stops every invite; friends already on the trip stay |
| `POST /api/trip-invites/accept` | anyone signed in | `{ "code": "<code or link>" }`: joins the trip |
| `PUT /api/trips/{id}/members/{userId}` | owner | `{ "role": ... }`: view only or can edit |
| `DELETE /api/trips/{id}/members/{userId}` | owner, or `me` | takes a friend off, or leaves |

Roles: a **viewer** sees everything. An **editor** also changes the plan and the expenses. The **owner** also changes the trip's details, shares it and deletes it.

## Other

| Path | What it does |
| --- | --- |
| `GET /api/interests`, `POST /api/interests` | the starting interests and the ones you added (up to 20) |
| `POST /api/itineraries/generate` | a plan preview that isn't saved (used by the smoke tool) |
| `GET /health` | `Healthy` when the database answers |
| `GET /trip-map` | the Google map page the app shows (stops are passed after `#`) |
| `GET /join/{code}` | where invite links open: explains how to join in the app |