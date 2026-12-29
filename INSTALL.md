# Install guide

How to run Triply on your own computer: the API (ASP.NET Core and PostgreSQL) and the app (.NET MAUI, Windows and Android). If you only want to use the app, you don't need the API. The app talks to the deployed API at https://travelplanner-api-4ey9g.azurewebsites.net by default, so step 2 is enough.

## 1. What to install

| Tool | Version | Needed for |
| --- | --- | --- |
| [.NET SDK](https://dotnet.microsoft.com/download/dotnet/9.0) | 9.0 (9.0.3xx) | everything |
| MAUI workload | `dotnet workload install maui` | the app |
| Visual Studio 2022 (optional) | 17.12 or later, ".NET Multi-platform App UI" workload | debugging the app |
| Android SDK and an emulator (optional) | API 34 | the Android app |
| [PostgreSQL](https://www.postgresql.org/download/) | 16 or later (CI uses 18) | the API, and the API tests |

Windows 10 version 1809 or later is needed for the Windows app. The repository targets .NET 9. See [Known limitations](README.md#known-limitations).

## 2. Run the app

From the `TravelPlanner` folder:

```powershell
dotnet build TravelPlanner.Maui -f net9.0-windows10.0.19041.0
.\TravelPlanner.Maui\bin\Debug\net9.0-windows10.0.19041.0\win10-x64\TravelPlanner.Maui.exe
```

For Android, start an emulator (or plug in a phone with USB debugging), then run:

```powershell
dotnet build TravelPlanner.Maui -f net9.0-android -t:Run
```

Create an account in the app. The 6-digit confirmation code arrives by email from the deployed API.

Settings in `TravelPlanner.Maui/Services/ApiSettings.cs` and environment variables:

- `TRAVELPLANNER_API_URL=http://localhost:5082/` uses your own API (see step 3). Alternatively, set `UseLocalApiInDebug = true` for Debug builds. The Android emulator reaches your computer at `http://10.0.2.2:5082/`.
- `TRAVELPLANNER_FAKE_TRIPS=1` runs with sample trips and a made-up planner, so you don't need the API keys. You still sign in normally.

More detail: [TravelPlanner/TRIPS_UI.md](TravelPlanner/TRIPS_UI.md#real-api-and-running-without-it).

## 3. Run the API

### Database

Create an empty database, for example `travelplanner`, in your local PostgreSQL. Then, from the `TravelPlanner` folder:

```powershell
dotnet tool restore
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=travelplanner;Username=postgres;Password=YOUR_PASSWORD" --project TravelPlanner.Api
dotnet tool run dotnet-ef database update --project TravelPlanner.Api
```

`database update` creates every table and the eight starting interests. Run it again after pulling changes that add a migration (they are in `TravelPlanner.Api/Data/Migrations`).

### Secrets

Secrets are stored in .NET user-secrets on your computer, never in `appsettings.json` or in Git. On Azure they are App settings with `__` in place of `:`, for example `Gemini__ApiKey`.

| Setting | Required? | What it does | How to get it |
| --- | --- | --- | --- |
| `ConnectionStrings:DefaultConnection` | yes | PostgreSQL | above |
| `Jwt:SigningKey` | yes | signs sign-in tokens | generate it, see [AUTHENTICATION.md](TravelPlanner/AUTHENTICATION.md#configuration-and-running) |
| `Gemini:ApiKey` | for planning | AI day plans | `powershell -File .\tools\Set-GeminiKey.ps1`, see [ITINERARY_GENERATION.md](TravelPlanner/ITINERARY_GENERATION.md#local-key-setup) |
| `GooglePlaces:ApiKey` | optional | real addresses, map pins, opening hours, hotel suggestions | [PLACES_ENRICHMENT.md](TravelPlanner/PLACES_ENRICHMENT.md#setup) (needs a Google billing account) |
| `GoogleMaps:BrowserKey` | optional | the "see all stops" map | [TRIPS_UI.md](TravelPlanner/TRIPS_UI.md#setting-up-the-map-key) (a separate key) |
| `Email:Smtp:*` | optional locally | confirmation and password-reset emails | `powershell -File .\tools\Set-GmailEmail.ps1 -SenderAddress you@gmail.com`, see [AUTHENTICATION.md](TravelPlanner/AUTHENTICATION.md#sending-confirmation-emails-with-gmail) |

To generate the signing key without printing it:

```powershell
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
dotnet user-secrets set "Jwt:SigningKey" $key --project TravelPlanner.Api
```

Without SMTP settings, the API in Development prints each email, including its code, in its console window. Without a Gemini key, planning answers "not set up" and everything else still works. Without a Places key, stops have no verified address or hours, and there are no hotel suggestions. Weather (Open-Meteo), currency rates (open.er-api.com), destination suggestions (Open-Meteo geocoding) and stop photos (Wikipedia) need no keys.

### Start it

```powershell
dotnet run --project TravelPlanner.Api --launch-profile http
```

The API listens on http://localhost:5082. `GET /health` returns `Healthy` when it can reach the database, and in Development `/openapi/v1.json` describes every endpoint. See [API.md](API.md) for an overview.

## 4. Run the tests

```powershell
dotnet test TravelPlanner.Core.Tests
dotnet test TravelPlanner.Api.Tests
```

The Core tests need nothing else. The API tests need a running PostgreSQL: they create and drop their own throwaway databases with the `DefaultConnection` user, so that user must be allowed to create databases. Google, Gemini and email are faked in the tests, so no keys are needed. GitHub runs the same tests on every pull request (see the [README](README.md#pull-request-checks)).

## 5. Deploy

Merging into `main` deploys the API to Azure automatically, including new migrations. See [Deploying to Azure](README.md#deploying-to-azure).