# smart-travel-planner
Final year project by Ricardo Salloum, Selim Kahi, Antoine Maxcici

**Triply** plans trips day by day. You choose a destination, dates, a budget and what you love, and an AI planner (Gemini) suggests stops. They are checked against Google Places for real addresses, map pins and opening hours. The app runs on Windows and Android (.NET MAUI) and talks to an ASP.NET Core API with PostgreSQL, deployed on Azure.

- **Run it:** [INSTALL.md](INSTALL.md) covers prerequisites, the app, the API and its keys, the database and the tests.
- **API:** [API.md](API.md) lists every endpoint and who may call it.
- **Limits:** see [Known limitations](#known-limitations) below.

## What the app does

- Sign up with an emailed code, sign in, and reset a forgotten password.
- Plan a trip: "Where to?" suggests destinations as you type. Add dates (up to 14 days), budget, interests, where you stay, arrival and departure times, and places you want to go.
- A day-by-day plan with times, estimated costs, addresses, photos, the weather (each part of the day for the next three days), and warnings with a fix when a stop is planned outside its opening hours.
- Change the plan: move, add, edit or remove stops, replan one day with your own wishes, and undo or restore any earlier version from Plan history.
- Budget per day, prices also shown in your own currency (with a switch on each trip), and **What you spent** next to the estimate.
- Hotel suggestions near the stops when you haven't said where you stay.
- Google Maps for each stop, for each day's route, and for the whole trip on one map. Share the plan as text, or add it to your calendar as an `.ics` file.
- Reminders shortly before each stop.
- **Planning with friends:** invite codes with view-only or edit rights, and Join a trip.

More detail on the app's pages: [TravelPlanner/TRIPS_UI.md](TravelPlanner/TRIPS_UI.md).

## Pull request checks

`.github/workflows/pr-checks.yml` runs on every pull request, on pushes to `main` and on manual dispatch. It has two jobs, which are the required checks for merging into `main`:

- **API and Core build and tests** (Ubuntu): builds the Core and API test projects and the `GeminiSmoke` tool in Release, then runs both test suites against a throwaway PostgreSQL 18 service container and uploads the TRX results.
- **Windows MAUI build** (Windows): pins the .NET 9 SDK, installs the `maui-windows` workload and builds the MAUI app in Debug.

No Gemini, Google Places, SMTP or production database secrets are needed, and the live smoke tools are built but never run in CI. If you rename a job, update the required checks in the `main` ruleset too, or merges will wait for a check that never reports.

GitHub references: [.NET build/test](https://docs.github.com/en/actions/tutorials/build-and-test-code/net), [PostgreSQL service containers](https://docs.github.com/en/actions/tutorials/use-containerized-services/create-postgresql-service-containers).

Verified December 6, 2026: both exact job names are enforced by the active main ruleset, strict up-to-date checking is enabled, and the [main workflow run](https://github.com/AntoineMaxcici/smart-travel-planner/actions/runs/47530421016) passed both jobs. PRs require one approval; new changes dismiss old approvals. Force pushes and branch deletion are blocked. Point 9 is complete.

## App smoke tests

`.github/workflows/app-smoke-tests.yml` runs the MAUI app itself on every pull request and push to `main`:

- **Android build and emulator smoke test** (Ubuntu): builds an x86_64 APK, starts it on an Android 14 emulator (Pixel 6), checks it keeps running, signs in with a made-up address against the deployed API and expects "Invalid email or password.", then takes phone and tablet screenshots (`.github/scripts/android-smoke.sh`).
- **Windows app smoke test** (Windows): builds and starts the unpackaged app, does the same sign-in through Windows UI Automation and takes screenshots at 430 and 1400 pixels wide (`.github/scripts/windows-smoke.ps1`).

The screenshots and logs are uploaded as the `android-smoke` and `windows-smoke` artifacts. The made-up sign-in creates nothing on the server; it proves each platform's build reaches the deployed API over HTTPS. This workflow is separate from **PR checks** on purpose: it is not a required check and the Azure deployment does not wait for it, because UI runs are slower and occasionally flaky.

## Deploying to Azure

The API runs at https://travelplanner-api-4ey9g.azurewebsites.net (Azure App Service, Linux F1, with Azure Database for PostgreSQL Flexible Server B1ms, UAE North). `/health` returns `Healthy` when the API can reach its database.

`.github/workflows/deploy-azure.yml` deploys `main` automatically: after **PR checks** passes on a push to `main`, it publishes the API, uploads it to App Service, applies any new EF Core migrations and checks `/health`. If the checks fail, nothing is deployed. It can also be run by hand from the Actions tab (**Deploy API to Azure**, then **Run workflow** on `main`).

- GitHub signs in to Azure with OIDC through the managed identity `travelplanner-github-deploy`. Azure only accepts tokens from this repository's `main` branch, and the identity can only manage this one web app. No Azure password or publish profile is stored in GitHub.
- Migrations run inside the web app's Kudu container, because the database firewall only admits Azure services. The migrations bundle only applies migrations the database doesn't have yet.
- Secrets (database connection string, JWT key, Gemini, Places and map keys, Gmail SMTP) live only in the App Service's App settings, never in the repository or in GitHub.
- Azure's Linux App Service no longer offers .NET 9, so the app runs on the .NET 10 runtime through the `DOTNET_ROLL_FORWARD=Major` App setting until the projects move to .NET 10.

## Week 4: edit and regenerate

`PUT /api/trips/{id}` saves the full trip request and generates a new current itinerary revision. Old revisions are retained. Its existing trip response now includes `generation` with the generated days, revision and IDs. Explicit `?regenerate=false` retains save-only behavior. See [generation setup and verification](TravelPlanner/ITINERARY_GENERATION.md) for failure/retry behavior, API examples and the five-city 8-second measurements.

## Weeks 3 and 4 in the app

- The app talks to the deployed API by default, on every platform and build. See [the app's API settings](TravelPlanner/TRIPS_UI.md#real-api-and-running-without-it) for using a local API instead.
- Pages use one column on phones and two on wide windows; see [Phones and desktops](TravelPlanner/TRIPS_UI.md#phones-and-desktops).
- **Edit trip** on the Trip page uses `PUT /api/trips/{id}` (save and re-plan, or save without re-planning, with Retry when saved edits fail to plan). Each stop has **Open in Google Maps**.
- **See all stops on a map** on the Trip page shows the whole trip on one Google map. The API needs a `GoogleMaps__BrowserKey` setting for it; see [Setting up the map key](TravelPlanner/TRIPS_UI.md#setting-up-the-map-key).

## Triply: name, icon, budget view and the deployed flow check

- **Name and icon.** The app is called **Triply** on every screen, in the window title and in the confirmation and reset emails. The icon is a glass map pin with a jet inside, on a dark neon background (`Resources/AppIcon`, `Resources/Splash`, and `triply_logo.png` next to the sign-in heading). The C# namespaces, project names and the Android package ID are unchanged, so existing installs, CI and the Azure deployment keep working.
- **Budget per day.** The Trip page has a **Budget per day** card. It adds up the estimated cost already stored on each stop: one line and bar per day (tap a line to open that day), the trip's total and its daily average. Prices in different currencies are added up separately rather than converted, and stops without a price are counted so the page can say the real total may be higher. See [Budget per day](TravelPlanner/TRIPS_UI.md#budget-per-day).
- **Deployed flow check.** `tools/TravelPlanner.DeployedFlowCheck` runs the whole create-and-regenerate flow against the deployed API with the app's own Core clients, checks every answer and times each step: health, sign in (or `--register`, which also proves the deployed SMTP settings deliver the code), create a 3-day trip, generate, read, save, edit to 4 days with regeneration, edit without regeneration, delete.

  ```
  cd TravelPlanner
  dotnet run --project tools/TravelPlanner.DeployedFlowCheck                    # existing account: asks for email and password
  dotnet run --project tools/TravelPlanner.DeployedFlowCheck -- --register      # new account: also asks for the emailed code
  dotnet run --project tools/TravelPlanner.DeployedFlowCheck -- --report flow.md
  ```

  The password is typed into the terminal and never stored. `.github/workflows/deployed-flow-check.yml` runs the same tool after every deployment (and by hand) once an admin adds the `TRIPLY_CHECK_EMAIL` and `TRIPLY_CHECK_PASSWORD` secrets for a dedicated test account; until then it stops with a notice. Each run uses 2 of that account's 10 generations per hour.

## Known limitations

These are known limits of this version, with the reason for each.

- **One API instance.** Rate limits (10 AI plans per user per hour, and the sign-in and email limits per IP) are kept in the API's memory. That's fine on the single Azure F1 instance, but several instances would each count separately and would need a shared store such as Redis.
- **The free Azure plan sleeps.** After about 20 idle minutes the API stops, so the first request afterwards is slow, often 20 seconds or more. The app waits up to 60 seconds. F1 also has a daily CPU quota.
- **Start dates are checked in UTC.** A trip can't start before today's date in UTC. West of UTC late in the evening, today's local date already counts as the past. To the east, "today" is accepted for a few hours after midnight local time.
- **Google Places needs billing.** Addresses, map pins, opening hours, the opening-hours check and hotel suggestions need a Places key on a Google Cloud billing account (the monthly free usage covers this project). Without it, stops still come from the AI planner but without verified details. AI suggestions can be wrong: the app says so, and prices are estimates.
- **Planning isn't a background job.** A plan is made during the request, in about 10 to 30 seconds. If the API restarts meanwhile, the run is marked as failed when the traveller next opens their trips, and they press Retry. There is no durable queue.
- **Two people editing at once.** Each change applies to the plan as it is on the server. A friend whose screen is out of date can move or remove a different stop than the one they see. Plan history can undo it. Changes from friends show when the trip is opened again, not live.
- **Invites are pasted.** An invite link opens a web page with the code, and the friend pastes it into Join a trip. Links don't open the app directly yet.
- **Reminders on Windows only while the app is open.** The Windows app isn't packaged, so it can't schedule notifications with the system. On Android, reminders come with the app closed, but a phone restart clears them until the trip is opened again.
- **Outside data.** Weather comes from Open-Meteo (up to 16 days ahead). Currency rates come from open.er-api.com (daily, kept for 12 hours) and are for orientation, not exact amounts. Photos come from Wikipedia and destination suggestions from Open-Meteo. When one of them is down, that part is simply missing.
- **Email through Gmail.** Codes are sent through a Gmail account with an app password, limited to about 500 emails a day.
- **.NET 9.** Its support ended on November 10, 2026. Moving the projects, CI and MAUI to .NET 10 LTS is planned as a separate step. Azure already runs the API on the .NET 10 runtime (see above).
- **Live checks need setup.** The tests fake Gemini, Google and email. `deployed-flow-check.yml` checks the deployed API end to end only once the `TRIPLY_CHECK_EMAIL` and `TRIPLY_CHECK_PASSWORD` secrets are added.