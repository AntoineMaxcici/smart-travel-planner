# smart-travel-planner
Final year project by Ricardo Salloum, Selim Kahi, Antoine Maxcici

## Pull request checks

`.github/workflows/pr-checks.yml` runs on every pull request, on pushes to `main` and on manual dispatch. It has two jobs, which are the required checks for merging into `main`:

- **API and Core build and tests** (Ubuntu): builds the Core and API test projects and the `GeminiSmoke` tool in Release, then runs both test suites against a throwaway PostgreSQL 18 service container and uploads the TRX results.
- **Windows MAUI build** (Windows): pins the .NET 9 SDK, installs the `maui-windows` workload and builds the MAUI app in Debug.

No Gemini, Google Places, SMTP or production database secrets are needed, and the live smoke tools are built but never run in CI. If you rename a job, update the required checks in the `main` ruleset too, or merges will wait for a check that never reports.

GitHub references: [.NET build/test](https://docs.github.com/en/actions/tutorials/build-and-test-code/net), [PostgreSQL service containers](https://docs.github.com/en/actions/tutorials/use-containerized-services/create-postgresql-service-containers).

Verified December 6, 2026: both exact job names are enforced by the active main ruleset, strict up-to-date checking is enabled, and the [main workflow run](https://github.com/AntoineMaxcici/smart-travel-planner/actions/runs/47530421016) passed both jobs. PRs require one approval; new changes dismiss old approvals. Force pushes and branch deletion are blocked. Point 9 is complete.

## Week 4: edit and regenerate

`PUT /api/trips/{id}` saves the full trip request and generates a new current itinerary revision. Old revisions are retained. Its existing trip response now includes `generation` with the generated days, revision and IDs. Explicit `?regenerate=false` retains save-only behavior. See [generation setup and verification](TravelPlanner/ITINERARY_GENERATION.md) for failure/retry behavior, API examples and the five-city 8-second measurements.

## Remaining work found in the December 6 review

- Review/merge [PR #12](https://github.com/AntoineMaxcici/smart-travel-planner/pull/12), which adds the trip page and initial generation/retry UI. It is still open; main currently only creates a draft from New Trip. Rebase it against this change and retain the longer authenticated-client timeout.
- Connect the edit UI to the new PUT response, display the current generated itinerary, and add a read/history UI/API if users need to open older revisions. This change preserves revisions in PostgreSQL; it does not add a history browser.
- Plan an SDK/runtime/EF/MAUI upgrade together. The repository targets .NET 9, whose support ended November 10, 2026 according to [Microsoft's support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). .NET 10 LTS is a supported upgrade target; do the platform/workload migration separately and update CI at the same time.
- Validate live Places matching and SMTP delivery with the configured deployment accounts, and set the real HTTPS API URL before shipping. The automated tests use fakes; successful builds do not prove these external services deliver correctly.
- Measure full authenticated generation/regeneration including Places and persistence against the product latency target, using several runs and longer trips. Current five-city figures cover only direct Gemini calls for two-day trips.
- Add restart recovery for Pending runs/Generating trips before production; the current request-scoped workflow handles cancellation but is not a durable job queue. Multi-instance deployments also need shared generation rate limits (the current limit is per API process).
