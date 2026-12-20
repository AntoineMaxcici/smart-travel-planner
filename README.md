# smart-travel-planner
Final year project by Ricardo Salloum, Selim Kahi, Antoine Maxcici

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
- Secrets (database connection string, JWT key, Gemini and Places keys, Gmail SMTP) live only in the App Service's App settings, never in the repository or in GitHub.
- Azure's Linux App Service no longer offers .NET 9, so the app runs on the .NET 10 runtime through the `DOTNET_ROLL_FORWARD=Major` App setting until the projects move to .NET 10.

## Week 4: edit and regenerate

`PUT /api/trips/{id}` saves the full trip request and generates a new current itinerary revision. Old revisions are retained. Its existing trip response now includes `generation` with the generated days, revision and IDs. Explicit `?regenerate=false` retains save-only behavior. See [generation setup and verification](TravelPlanner/ITINERARY_GENERATION.md) for failure/retry behavior, API examples and the five-city 8-second measurements.

## Weeks 3 and 4 in the app

- The app talks to the deployed API by default, on every platform and build. See [the app's API settings](TravelPlanner/TRIPS_UI.md#real-api-and-running-without-it) for using a local API instead.
- Pages use one column on phones and two on wide windows; see [Phones and desktops](TravelPlanner/TRIPS_UI.md#phones-and-desktops).
- **Edit trip** on the Trip page uses `PUT /api/trips/{id}` (save and re-plan, or save without re-planning, with Retry when saved edits fail to plan). Each stop has **Open in Google Maps**.

## Remaining work found in the December 6 review

- Add a read/history UI/API if users need to open older revisions. Revisions are kept in PostgreSQL; the app shows only the current one.
- Plan an SDK/runtime/EF/MAUI upgrade together. The repository targets .NET 9, whose support ended November 10, 2026 according to [Microsoft's support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). .NET 10 LTS is a supported upgrade target; do the platform/workload migration separately and update CI at the same time.
- Validate live Places matching and SMTP delivery with the configured deployment accounts. The automated tests use fakes; successful builds do not prove these external services deliver correctly.
- Measure full authenticated generation/regeneration including Places and persistence against the product latency target, using several runs and longer trips. Current five-city figures cover only direct Gemini calls for two-day trips.
- Add restart recovery for Pending runs/Generating trips before production; the current request-scoped workflow handles cancellation but is not a durable job queue. Multi-instance deployments also need shared generation rate limits (the current limit is per API process).
