# My Trips, New Trip and Trip pages

After signing in, users land on **My Trips** (`MyTripsPage` + `MyTripsViewModel`). It lists their trips from
`GET /api/trips`, newest start date first, 20 at a time (more load as you scroll), with pull to refresh. Each card
shows the destination, dates, duration, interests, budget, status and a countdown. The page has a floating
**New trip** button, a **Delete** button on each card that asks for confirmation first, and **Sign out**.

**New Trip** (`NewTripPage` + `NewTripViewModel`) has a destination entry, start and end DatePickers, interest chips
loaded from `GET /api/interests`, and a budget Picker. It checks the same rules as the API before sending
(`TripRequest` validation, no start date in the past, at most 14 days, at least one interest). **Create trip** then:

1. creates the trip with `POST /api/trips`;
2. plans it with `POST /api/trips/{id}/generate`, showing an ActivityIndicator and "Planning your days in Lisbon… This
   can take up to 20 seconds." The form is locked and Back is held meanwhile;
3. on success, replaces New Trip with the **Trip** page, so Back returns to My Trips.

If planning fails (timeout, provider error, quota, no connection), the page shows the server's message with **Retry**,
which only calls generate again: the trip already exists, so it is never created twice. **Back to My Trips** leaves the
trip there unplanned; it can be planned later from its Trip page.

**Trip** (`TripPage` + `TripViewModel`) opens from New Trip or by tapping a card on My Trips (route `trip?id=5`). It
loads `GET /api/trips/{id}` and `GET /api/trips/{id}/itinerary` and shows:

- **day buttons** at the top ("Day 1", "Mon 28 Dec"), the selected one in teal;
- the day's theme, number of stops and estimated total;
- **one card per stop** with the time slot (coloured edge and pill: Morning, Afternoon, Evening) and times, name,
  category, address, description and estimated cost ("Free", "$15", "€12.50", "250,000 LBP", or "Cost not available");
- a **Save trip** button. A new plan is a draft; Save calls `POST /api/trips/{id}/itinerary/save` and the button turns
  into "Saved" with a check. Opening a saved trip shows it as saved.

A trip without a plan (still a draft, or its planning failed) shows **Plan my days**, with the same ActivityIndicator,
error message and Retry.

## Code

| Piece | Where |
|---|---|
| `ITripsApi`, `TripsApiException` | `TravelPlanner.Core/Services/TripsContracts.cs` |
| `TripsApi` (HTTP client for `/api/trips` and `/api/interests`) | `TravelPlanner.Core/Services/TripsApi.cs` |
| `FakeTripsApi` (in-memory sample trips) | `TravelPlanner.Core/Services/FakeTripsApi.cs` |
| `INavigationService`, `IDialogService` | `TravelPlanner.Core/Services/UiContracts.cs`, implemented in `TravelPlanner.Maui/Services` with Shell |
| View models | `TravelPlanner.Core/ViewModels/MyTripsViewModel.cs`, `NewTripViewModel.cs`, `TripCardViewModel.cs`, `TripViewModel.cs` (with `TripDayViewModel` and `StopCardViewModel`) |
| Pages | `TravelPlanner.Maui/Views/MyTripsPage.xaml`, `NewTripPage.xaml`, `TripPage.xaml` |
| Shell routes | `mytrips` (root, `AppShell.xaml`), `newtrip` and `trip?id=…` (registered in `AppShell.xaml.cs`); names in `Services/AppRoutes.cs` |
| Styles | `TravelPlanner.Maui/Resources/Styles/Tourvex.xaml` and the palette in `Colors.xaml` |

`TripsApi` uses the app's authenticated `HttpClient`, so `BearerTokenHandler` adds the access token. A 401 becomes
`UnauthorizedSessionException`: the handler has already ended the session and the app returns to sign-in, so the
pages show no error for it. Other failures become `TripsApiException` with a message that is safe to show, including
the API's validation messages.

## Real API and running without it

The app uses the real API (`TripsApi`) by default: the trip, generate and itinerary endpoints are all on `main`.
Its HTTP client allows 60 seconds per request, because generation can take the API up to 20 seconds.

`FakeTripsApi` is still there for working on the UI without the API, Gemini or Google keys. It returns four sample
trips (the two "Ready" ones with saved plans) and the eight seeded interests, and supports create, save, delete,
generate (about 3 seconds, sample stops built from the trip's interests), and loading and saving itineraries until the
app closes. To use it, set the environment variable `TRAVELPLANNER_FAKE_TRIPS=1`, or change `UseFakeTripsByDefault`
to `true` in `TravelPlanner.Maui/Services/ApiSettings.cs`. You still sign in normally. To see the error and Retry, also
set `TRAVELPLANNER_FAKE_FAIL_GENERATIONS=1` (the first generation fails).

## Look

All pages follow the Tourvex template: teal `#2095AE`, navy `#0F2454`, body text `#5E6282`, light `#F4F5F8`.

**Sign in, sign up, confirm email and forgot password** use the template's home hero (`Controls/AuthLayout.cs`): navy
with the world-map pattern, the letter-spaced teal eyebrow, the big uppercase Barlow Condensed heading with its smaller
lowercase teal words, the three photo columns scrolling up endlessly (`PhotoMarquee`, 50s per loop, pauses on hover, navy
fade at the edges), the twinkling star, the plane gliding in from the right, the plane bobbing up and the turning compass
(`HeroDecorations`). The form sits in a white rounded card. Inputs are the template's outlined pills with a teal icon
(`PillField`, teal outline on hover and focus). Buttons are the template's arrow buttons (`ArrowButton`): `Teal` is
`butn-arrow` (Sign in, Create account, Confirm, Send code, Reset password) and `White` is `butn-arrow2` (the switch to
the other page, on the navy background). On hover the arrow slides down out of its circle while another slides in from the
top, and touch plays the same slide; while busy the circle shows a spinner. From 960px wide the hero uses the template's
two columns; narrower windows stack the text, form and photos.

**My Trips and New Trip** have a compact hero (`PageHero`: pattern, star, plane). Trip cards follow the template's tour
cards: photo on top with a status badge and countdown, location pin, title, interests, a "Duration" pill with a calendar
icon and the budget in teal; on hover the card lifts 10px and the photo zooms to 105%. New trip, Plan my first trip and
Create trip are arrow buttons, and New Trip uses the pill inputs.

`Controls/TvInputs.cs` removes the platforms' own entry, date picker and picker borders so only the pills show.

### Fonts

The template's fonts, in `TravelPlanner.Maui/Resources/Fonts` and registered in `MauiProgram`: Barlow Condensed (Medium
for headings, Regular for the teal accents, Italic for form-title accents, SemiBold) and Barlow Semi Condensed (Regular
and SemiBold). They are free under the SIL Open Font License (`TravelPlanner.Maui/Licenses/OFL-Barlow.txt`). The
template's icon font (Font Awesome Pro) needs its own commercial licence, so icons are drawn as vector paths
(`Controls/TvIcons.cs`).

### Photos

The template's photos are in `TravelPlanner.Maui/Resources/Images`, resized for the app (about 1.3 MB in total):
`tv_marquee_*.jpg` (hero columns), `tv_pattern_bg.png`, `tv_star.png`, `tv_flight_up.png`, `tv_flight_down.png`,
`tv_compass.png` (hero), and `trip_photo_1.jpg` to `trip_photo_4.jpg` (trip cards; a card uses the photo for its slot,
`TripCardViewModel.PhotoFile`). **Check your Envato licence before publishing the app:** many templates include demo
photos for the preview only. To swap a photo, replace the file and keep its name (lowercase, letters, digits and `_`).
