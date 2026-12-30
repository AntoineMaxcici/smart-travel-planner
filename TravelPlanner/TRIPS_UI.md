# My Trips, New Trip, Trip and Edit Trip pages

After signing in, users land on **My Trips** (`MyTripsPage` + `MyTripsViewModel`). It lists their trips from
`GET /api/trips`, newest start date first, 20 at a time (more load as you scroll), with pull to refresh. Each card
shows the destination, dates, duration, interests, budget, status and a countdown. The page has a floating
**New trip** button, a **Delete** button on each card that asks for confirmation first, and **Sign out**.

**Search and filter.** Above the list, a search box narrows My Trips to the destinations containing what you type (any
case), once typing pauses for about a third of a second. The **Upcoming · Past · All** chips filter by date: past means
the trip's end date is before today, so a trip ending today is still upcoming. Both combine, and the API does the
filtering (`GET /api/trips?search=rome&when=upcoming&today=2026-12-29`; `today` is the phone's local date), so trips
beyond the first page are found too. When nothing matches, the page says so ("No trips match 'Rome'", "No past trips
yet") with a **Show all trips** button, instead of the "No trips yet" card for new users. The header's trip and
upcoming counts always count every trip.

**New Trip** (`NewTripPage` + `NewTripViewModel`) has a destination entry, start and end DatePickers, interest chips
loaded from `GET /api/interests`, and a budget Picker. It checks the same rules as the API before sending
(`TripRequest` validation, no start date in the past, at most 14 days, at least one interest). **Create trip** then:

1. creates the trip with `POST /api/trips`;
2. plans it with `POST /api/trips/{id}/generate`, showing an ActivityIndicator and "Planning your days in Lisbon… This
   usually takes 10 to 30 seconds." The form is locked and Back is held meanwhile;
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
- a **Budget per day** card (below);
- a **Save trip** button. A new plan is a draft; Save calls `POST /api/trips/{id}/itinerary/save` and the button turns
  into "Saved" with a check. Opening a saved trip shows it as saved.

A trip without a plan (still a draft, or its planning failed) shows **Plan my days**, with the same ActivityIndicator,
error message and Retry. Each stop card also has **Open in Google Maps**, **See all stops on a map** opens the Trip map, and
the header has **Edit trip** (below).
The page reloads when you come back to it, so edits and a new plan show straight away.

**Edit Trip** (`EditTripPage` + `EditTripViewModel`, route `edittrip?id=5`) opens from the Trip page's **Edit trip**
button. It uses the same form as New Trip, filled with the trip, and saves with Selim's `PUT /api/trips/{id}`:

- **Save changes** saves the edits and plans the trip again (a new draft revision; the old plan is kept as an older
  version), with an ActivityIndicator, then returns to the Trip page, which shows the new plan.
- **Save without re-planning** sends `?regenerate=false`: the edits are saved and the current plan stays.
- If the edits were saved but planning failed (the API answers with a generation run, e.g. a timeout), the page says
  so, keeps the old plan and offers **Retry**, which calls `POST /api/trips/{id}/generate`. Other errors (validation,
  409 while generating, no connection) leave the form editable and nothing saved.
- A trip that has already started keeps its start date: the date picker allows it, and the start date is only checked
  against today when it changes, as on the API.

**Google Maps.** Each stop's **Open in Google Maps** opens `StopCardViewModel.MapUri` with `Launcher.OpenAsync`
(through `IUrlLauncher`, implemented by `Services/MauiUrlLauncher.cs`): the Maps app if it is installed, otherwise the
browser. The link is the matched place's own Google Maps link when Places enrichment found one (the API returns it as
`googleMapsUri` on `GET /api/trips/{id}/itinerary`, HTTPS only), otherwise a Maps search for the stop's coordinates, or
its name and address. Android needs the `<queries>` entry in `Platforms/Android/AndroidManifest.xml` for this.

**Share this plan** opens the device's share sheet (`IShareService`, implemented with MAUI's `Share` in
`Services/MauiShareService.cs`) with the whole plan as text: the trip and its dates, then each day with its forecast,
its stops (time, name, kind, address and cost) and its total, then the trip budget. It can go by email, messages, notes
or any app that takes text.

**Weather.** Each day shows the forecast at the destination, e.g. "Partly cloudy · 18° / 11° · 20% chance of rain",
from [Open-Meteo](https://open-meteo.com) (`OpenMeteoWeatherService`, free for non-commercial use, no key). The place is
the day's first located stop, or the destination found by name when that day has no coordinates. Forecasts only exist up
to 16 days ahead, so days further away (and past days) show none. The forecast loads after the plan is on screen; if it
fails (no connection, a timeout), the days simply have no forecast. Only the destination's coordinates or name are sent.

**Directions for this day** opens Google Maps with a route through the selected day's stops in visiting order
(`TripDayViewModel.DirectionsUri`, a [Maps directions URL](https://developers.google.com/maps/documentation/urls/get-started#directions-action)):
the first stop is the start, the last the end, the others waypoints. It needs no API key. Stops are given by their
coordinates, or their name and address. The button is hidden for a day with fewer than two stops.

**Opening hours.** When Places enrichment matched a stop to a Google place with opening hours, the API returns them as
`openingHours` (Google's seven lines, e.g. `"Tuesday: 9:00 AM – 6:00 PM"`) and the stop card shows the hours for the
day of the visit: "Open Tuesday: 9:00 AM – 6:00 PM", or "Closed on Monday" in orange when the place is closed that day.
Like the Maps link, Gemini is never asked for them. Without a working Places key, no hours are shown.

**Trip map** (`TripMapPage` + `TripMapViewModel`, route `tripmap?id=5`) shows every stop of the trip on one Google map.
Pins are coloured by day and numbered in visiting order, and a line joins each day's stops. **All days** and the day
buttons filter the pins. Tapping a pin shows the stop's name, day, time and an **Open in Google Maps** link. Stops
without coordinates are counted above the map instead of drawn.

MAUI's own map control doesn't support Windows, so the map is a web page that the API serves at `GET /trip-map`
(`TravelPlanner.Api/TripMap/TripMapPage.cs`) and the app shows in a WebView. The page needs no sign-in because it holds
no trip data: the app puts the stops after the `#` in the address, which is never sent to the server. It is a Google map
because Google's terms don't allow Places results on other maps.

**Plan history** (`TripVersionsPage` + `TripVersionsViewModel`, route `tripversions?id=5`, opened with **Plan
history** on the Trip page) lists every version of the trip's plan, newest first: its number, whether it is the current
plan, saved or a draft, its days, stops and dates, and when it was made. **Restore** makes an older version the current
plan again (`POST /api/trips/{id}/itineraries/{itineraryId}/restore`) and returns to the Trip page, which shows it.
Nothing is deleted: the plan it replaces stays in the list. A version planned for other dates (before the trip's dates
were edited) can't be restored, and its card says why.

### Setting up the map key

1. In Google Cloud Console, enable **Maps JavaScript API** and create a **new** API key. Don't reuse the
   `GooglePlaces:ApiKey` key: anyone who opens the map page can read this one.
2. Restrict the key to **Maps JavaScript API** and to the website
   `https://travelplanner-api-4ey9g.azurewebsites.net/*` (add `http://localhost:5082/*` to use it locally).
3. Set it as `GoogleMaps__BrowserKey` in the App Service's App settings, or locally with
   `dotnet user-secrets set "GoogleMaps:BrowserKey" "<your key>" --project TravelPlanner.Api`.

Without a key, the deployed page says the map isn't set up yet. In Development it still loads, with Google's "for
development purposes only" watermark and a warning that can be dismissed.

## Budget per day

The Trip page's **Budget per day** card adds up the `estimatedCost` already stored on each stop of the current plan;
nothing is fetched, estimated again or converted. `CostTotals` (`TravelPlanner.Core/ViewModels/CostTotals.cs`) keeps one
total per currency and counts the stops that have no price. The card shows:

- the trip's total per person ("About $240 per person") and, when every price uses one currency, the daily average;
- one line per day with its stop count and total ("$60", "Free", "No prices yet"), and a bar comparing it to the most
  expensive day. Tapping a line opens that day, like the day buttons;
- "2 stops in this trip have no price, so the real total may be higher." when some stops have no cost.
- **By kind of stop** (`BudgetLineViewModel.ByCategory`): the three biggest kinds of stop by the stop's category,
  ignoring case, with a bar for their share of the total and the rest as "Everything else". Shown when every price uses
  one currency and at least two kinds cost something.

Prices in more than one currency (say USD and LBP) are shown side by side ("$40 + 1,500 LBP") and the bars are hidden,
because amounts in different currencies can't be compared. Flights and hotels aren't included: the plan only prices the
places to visit. On phones the card comes after the stops; on wide windows it sits in the left column above Save.

## Flights

The Trip page's **Travel** tab has a **Flights** card (its own block in `TripPage.xaml`, with its view model code in
`TripViewModel.Flights.cs`). On a shared trip it lists everyone's flights:

- Each flight says who added it: "✈ TP1234 · Antoine · lands Mon 4 Jan, 14:30". Your own have **Remove**.
- **Find flights** opens Google Flights with the destination and dates filled in. It's a plain link, with no API key:
  `https://www.google.com/travel/flights?q=Flights to Lisbon on 2027-01-01 through 2027-01-04`.
- **Add my flight** (owner and editors; viewers only see the list) asks for your outbound flight (flight number, date
  and the local time it **lands**) and your return flight (the local time it **leaves**). An empty flight number leaves
  that flight out. Only what changed is sent: `POST /api/trips/{id}/flights` adds or replaces your flight one way,
  `DELETE /api/trips/{id}/flights/{flightId}` removes one of yours. Each person has at most one flight each way, kept in
  the `TripFlights` table (migration `AddTripFlightsTable`, which moved the earlier `Trip.OutboundFlight*` and
  `Trip.ReturnFlight*` columns over as the owner's flights).
- The outbound flight lands on the trip's first day or the evening before; the return flight leaves on the last day or
  just after midnight (`FlightRules`, shared by the app and the API). Flight numbers are an airline code and up to four
  digits (`TP1234`, `U21234`); `tp 1234` is saved as `TP1234`. Your return must leave after your own outbound lands.
- Everyone's flights fill in the trip's **arrival and departure** times (the ones Edit trip shows): the arrival is the
  latest landing on the first day, so the plan starts once everyone is there, and the departure is the earliest
  departure on the last day, so it ends before the first person leaves. Flights the evening before, or after midnight,
  don't count. When the last flight one way goes, the time it had set goes too, but not a time typed by hand. The
  current plan isn't changed; the card suggests planning the trip again.
- Day 1 shows "✈ TP1234 lands 14:30" and the last day "✈ TP1235 leaves 18:00" under the day's title, with the name of
  who flies when more than one person has a flight.
- If Edit trip moves the dates so a flight no longer fits, that flight is removed, whoever added it, with the time it
  had set. Leaving a trip, or being taken off it, removes your flights.
- `PUT /api/trips/{id}/flights` (both of your flights at once) still works for app versions from before group flights,
  and the trip's `OutboundFlight` and `ReturnFlight` are the owner's.

## Light and dark

**Settings > Appearance** chooses the app's colours: **System** (the default: light or dark like the device), **Light**
or **Dark**. The choice is kept on the device (`IAppPreferences`, key `appearance`), applied at once to every page
(`Application.UserAppTheme`, through `IAppearanceService`) and again when the app starts (`App.xaml.cs`).

- Every page colour is an `AppThemeBinding` pair: the template's light colours, and their dark side in `Colors.xaml`
  (`TourvexNavyDark`, `SurfaceDark`, `LineDark` and so on). The navy hero, the teal buttons and the photos look the same
  in both.
- Controls built in code (`PillField`, the sign-in card in `AuthLayout`) take their colours from `ThemeColors`.
- New pages should use the `Tv…` styles, or an `AppThemeBinding` with a `…Dark` colour, never a single fixed colour
  for text, cards or lines.

## Demo mode and screenshots

`TRAVELPLANNER_DEMO=1` (or, in a Debug build, a file named `triply-demo` in the app's data folder) starts the app signed
in as a sample traveller with the sample trips and no API (`DemoServices.cs`). Nothing is sent or kept. The
**Screenshots** workflow (Actions > Screenshots > Run workflow) uses it to visit every page on Windows and on an Android
emulator and saves a screenshot of each, light and dark (`.github/scripts/screenshot-tour-*`).

## Phones and desktops

Pages use one column on narrow screens and two on wide ones:

| Page | Narrow | Wide |
|---|---|---|
| Sign in, Create account, Confirm email, Forgot password | text, form, photos stacked | template hero: text and form left, photo columns right (from 960 wide) |
| My Trips | one card per row | two cards per row (from 900 wide, `MyTripsPage.TwoColumnWidth`) |
| New Trip, Edit Trip | form sections stacked | where and when left, interests and budget right (from 760 wide) |
| Trip | days, summary, stops, Save | days, summary and Save left, stop cards right (from 900 wide) |
| Trip map | day buttons, then the map filling the rest | the same |

The form and Trip page use `Controls/AdaptiveColumns.cs`: a layout that stacks its children below `Breakpoint` and,
from it up, puts each child in the column named by `controls:AdaptiveColumns.Column` (a child with
`controls:AdaptiveColumns.Span="True"` uses the full width). The New Trip and Edit Trip form is one shared view,
`Views/TripFormView.xaml`, bound to `TripFormViewModel`, the base class of both view models.

Dates shown in the app (today, defaults, countdowns) use the device's local day, so a trip shows "Starts tomorrow"
correctly after midnight in Beirut; the API keeps checking start dates against the UTC date, which local "today"
always passes in UTC+ time zones.

**Testing.** The **App smoke tests** workflow runs the app on an Android emulator (phone and tablet sizes) and on
Windows (430 and 1400 wide) on every pull request, and uploads the screenshots; see the README.

## Code

| Piece | Where |
|---|---|
| `ITripsApi`, `TripsApiException`, `TripChangesSavedException` | `TravelPlanner.Core/Services/TripsContracts.cs` |
| `TripsApi` (HTTP client for `/api/trips` and `/api/interests`) | `TravelPlanner.Core/Services/TripsApi.cs` |
| `FakeTripsApi` (in-memory sample trips) | `TravelPlanner.Core/Services/FakeTripsApi.cs` |
| `INavigationService`, `IDialogService`, `IUrlLauncher` | `TravelPlanner.Core/Services/UiContracts.cs`, implemented in `TravelPlanner.Maui/Services` with Shell and Launcher |
| View models | `TravelPlanner.Core/ViewModels/MyTripsViewModel.cs`, `TripFormViewModel.cs` (shared by `NewTripViewModel.cs` and `EditTripViewModel.cs`), `TripCardViewModel.cs`, `TripViewModel.cs` (with `TripDayViewModel` and `StopCardViewModel`), `CostTotals.cs` (budget per day), `TripMapViewModel.cs`, `TripVersionsViewModel.cs` |
| Pages | `TravelPlanner.Maui/Views/MyTripsPage.xaml`, `NewTripPage.xaml`, `EditTripPage.xaml`, `TripFormView.xaml` (the shared form), `TripPage.xaml`, `TripMapPage.xaml`, `TripVersionsPage.xaml` |
| Shell routes | `mytrips` (root, `AppShell.xaml`), `newtrip`, `trip?id=…`, `edittrip?id=…`, `tripmap?id=…` and `tripversions?id=…` (registered in `AppShell.xaml.cs`); names in `Services/AppRoutes.cs` |
| Layout | `TravelPlanner.Maui/Controls/AdaptiveColumns.cs` |
| Styles | `TravelPlanner.Maui/Resources/Styles/Tourvex.xaml` and the palette in `Colors.xaml` |

`TripsApi` uses the app's authenticated `HttpClient`, so `BearerTokenHandler` adds the access token. A 401 becomes
`UnauthorizedSessionException`: the handler has already ended the session and the app returns to sign-in, so the
pages show no error for it. Other failures become `TripsApiException` with a message that is safe to show, including
the API's validation messages.

## Real API and running without it

The app uses the real API (`TripsApi`) by default, and every build (Debug and Release, Windows and Android) talks to the
deployed API at `https://travelplanner-api-4ey9g.azurewebsites.net/` (`ApiSettings.DeployedApiUrl`). To use the API on
your own computer instead, set `UseLocalApiInDebug` to `true` in `TravelPlanner.Maui/Services/ApiSettings.cs` (Debug
builds then use `http://localhost:5082/`, or `http://10.0.2.2:5082/` on the Android emulator), or set
`TRAVELPLANNER_API_URL`. Both HTTP clients allow 60 seconds per request: generation can take the API up to 45 seconds,
and the free Azure plan stops the API when idle, so the first request after a pause can take much longer than usual.

`FakeTripsApi` is still there for working on the UI without the API, Gemini or Google keys. It returns four sample
trips (the two "Ready" ones with saved plans) and the eight seeded interests, and supports create, save, delete,
generate (about 3 seconds, sample stops built from the trip's interests), and loading and saving itineraries until the
app closes. To use it, set the environment variable `TRAVELPLANNER_FAKE_TRIPS=1`, or change `UseFakeTripsByDefault`
to `true` in `TravelPlanner.Maui/Services/ApiSettings.cs`. You still sign in normally. To see the error and Retry, also
set `TRAVELPLANNER_FAKE_FAIL_GENERATIONS=1` (the first generation fails).

## Look

All pages follow the Tourvex template: teal `#2095AE`, navy `#0F2454`, body text `#5E6282`, light `#F4F5F8`.

**Sign in, sign up, confirm email and forgot password** use the template's home hero (`Controls/AuthLayout.cs`): navy
with the world-map pattern, the Triply logo beside the letter-spaced teal eyebrow, the big uppercase Barlow Condensed heading with its smaller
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
