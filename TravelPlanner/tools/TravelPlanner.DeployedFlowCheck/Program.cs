// Runs the app's whole create-and-regenerate flow against the deployed API, with the same Core clients the app uses:
// sign in (or register and confirm the emailed code), create a trip, generate it, save it, edit it with regeneration,
// edit it without regeneration, then delete it. Every step is checked and timed.
//
//   dotnet run --project tools/TravelPlanner.DeployedFlowCheck                 # asks for email and password
//   dotnet run --project tools/TravelPlanner.DeployedFlowCheck -- --register   # new account: also checks the email code
//
// Options: --api <url> (default: the deployed API), --report <file.md>, --keep (don't delete the test trip).
// In CI, set TRIPLY_CHECK_EMAIL and TRIPLY_CHECK_PASSWORD instead of typing them.
// Exit codes: 0 = every check passed, 1 = a check failed, 2 = bad usage or no credentials.

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

const string DeployedApi = "https://travelplanner-api-4ey9g.azurewebsites.net/";
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;

var apiUrl = DeployedApi;
string? reportPath = null;
var register = false;
var keep = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--api" when i + 1 < args.Length: apiUrl = args[++i].TrimEnd('/') + "/"; break;
        case "--report" when i + 1 < args.Length: reportPath = args[++i]; break;
        case "--register": register = true; break;
        case "--keep": keep = true; break;
        case "--help" or "-h":
            Console.WriteLine("Usage: dotnet run --project tools/TravelPlanner.DeployedFlowCheck -- [--register] [--api <url>] [--report <file.md>] [--keep]");
            return 0;
        default:
            Console.Error.WriteLine($"Unknown option {args[i]}. Use --help.");
            return 2;
    }
}

var log = new FlowLog();
log.Title($"Triply flow check against {apiUrl}");
using var http = new HttpClient { BaseAddress = new Uri(apiUrl), Timeout = TimeSpan.FromSeconds(150) };
var auth = new AuthApi(http);
var trips = new TripsApi(http);
int? tripId = null;

try
{
    // 1. The API is up. The free App Service plan sleeps when idle, so the first answer can take a while.
    await log.StepAsync("API is healthy", async () =>
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await http.GetAsync("health");
                var body = (await response.Content.ReadAsStringAsync()).Trim();
                if (response.IsSuccessStatusCode && body == "Healthy") return attempt == 1 ? "Healthy" : $"Healthy after {attempt} tries";
                if (attempt >= 6) throw new CheckFailed($"/health answered {(int)response.StatusCode} {body}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && attempt < 6) { }
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    });

    // 2. Sign in, or register and confirm the emailed code (this also proves the deployed SMTP settings deliver).
    var email = Environment.GetEnvironmentVariable("TRIPLY_CHECK_EMAIL") ?? Ask("Email: ");
    var password = Environment.GetEnvironmentVariable("TRIPLY_CHECK_PASSWORD") ?? AskSecret("Password: ");
    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
    {
        Console.Error.WriteLine("An email and password are needed (or TRIPLY_CHECK_EMAIL and TRIPLY_CHECK_PASSWORD).");
        return 2;
    }

    LoginResponse session;
    if (register)
    {
        await log.StepAsync("Register a new account", async () =>
        {
            var registered = await auth.RegisterAsync(new RegisterRequest { Email = email, Password = password, DisplayName = "Flow check" });
            return $"Code sent to {registered.Email}";
        });
        session = await log.StepAsync("Confirm the emailed code", async () =>
        {
            for (var attempt = 1; ; attempt++)
            {
                var code = Ask("Enter the 6-digit code from the email (or r to resend): ").Trim();
                if (code.Equals("r", StringComparison.OrdinalIgnoreCase))
                {
                    await auth.ResendConfirmationAsync(new ResendConfirmationRequest { Email = email });
                    continue;
                }
                try { return await auth.ConfirmEmailAsync(new ConfirmEmailRequest { Email = email, Code = code }); }
                catch (AuthException ex) when (attempt < 3) { Console.WriteLine($"  {ex.Message}"); }
            }
        }, confirmed => $"Confirmed {confirmed.User.Email}");
    }
    else
    {
        session = await log.StepAsync("Sign in", () => auth.LoginAsync(new LoginRequest { Email = email, Password = password }),
            signedIn => $"Signed in as {signedIn.User.Email}");
    }
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);

    // 3. Create a trip from interests the server offers.
    var interests = await log.StepAsync("Load interests", () => trips.GetInterestsAsync(), list =>
        list.Count >= 3 ? $"{list.Count} interests" : throw new CheckFailed($"Only {list.Count} interests"));
    var start = DateOnly.FromDateTime(DateTime.Today).AddDays(30);
    var request = new TripRequest
    {
        DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = start, EndDate = start.AddDays(2),
        BudgetLevel = TripBudgetLevel.Medium, InterestIds = interests.Take(3).Select(i => i.Id).ToArray(),
        Notes = "Automated flow check; this trip is deleted at the end."
    };
    var created = await log.StepAsync("Create a 3-day trip", () => trips.CreateTripAsync(request),
        trip => $"Trip {trip.Id}, {trip.Status}");
    tripId = created.Id;

    // 4. Generate it (Gemini + Places + PostgreSQL on the server) and check the plan.
    var generated = await log.StepAsync("Generate the itinerary", () => trips.GenerateItineraryAsync(created.Id),
        g => CheckPlan(g.Days, 3, $"revision {g.RevisionNumber}"));
    await log.StepAsync("Read the current itinerary", () => trips.GetItineraryAsync(created.Id), itinerary =>
        itinerary is null ? throw new CheckFailed("No itinerary after generating")
        : itinerary.RevisionNumber != generated.RevisionNumber ? throw new CheckFailed($"Revision {itinerary.RevisionNumber}, expected {generated.RevisionNumber}")
        : itinerary.IsSaved ? throw new CheckFailed("A new plan should be a draft")
        : $"Draft revision {itinerary.RevisionNumber}; {BudgetLine(itinerary.Days)}");
    await log.StepAsync("Save the itinerary", () => trips.SaveItineraryAsync(created.Id), saved =>
        saved.IsSaved ? "Saved" : throw new CheckFailed("Still a draft after saving"));

    // 5. Edit with regeneration (PUT /api/trips/{id}): one more day, a lower budget, other interests.
    var edited = request with
    {
        EndDate = start.AddDays(3), BudgetLevel = TripBudgetLevel.Low,
        InterestIds = interests.Skip(1).Take(3).Select(i => i.Id).ToArray()
    };
    var regenerated = await log.StepAsync("Edit and regenerate (4 days, low budget)", () => trips.SaveTripAsync(created.Id, edited),
        trip => trip.Generation is not { } g ? throw new CheckFailed("The response has no generation")
        : g.RevisionNumber <= generated.RevisionNumber ? throw new CheckFailed($"Revision {g.RevisionNumber} is not newer than {generated.RevisionNumber}")
        : trip.BudgetLevel != TripBudgetLevel.Low || trip.EndDate != edited.EndDate ? throw new CheckFailed("The edits weren't saved")
        : CheckPlan(g.Days, 4, $"revision {g.RevisionNumber}"));
    var newRevision = regenerated.Generation!.RevisionNumber;
    await log.StepAsync("Read the regenerated itinerary", () => trips.GetItineraryAsync(created.Id), itinerary =>
        itinerary is null || itinerary.RevisionNumber != newRevision ? throw new CheckFailed("The new revision isn't current")
        : itinerary.IsSaved ? throw new CheckFailed("A regenerated plan should be a draft until saved")
        : $"Draft revision {itinerary.RevisionNumber}; {BudgetLine(itinerary.Days)}");

    // 6. Edit without regeneration keeps the plan.
    await log.StepAsync("Edit without regenerating", () => trips.SaveTripAsync(created.Id, edited with { Notes = "Edited without a new plan." }, regenerate: false),
        trip => trip.Generation is not null ? throw new CheckFailed("Save-only should not plan again")
        : trip.Notes != "Edited without a new plan." ? throw new CheckFailed("The notes weren't saved") : "Saved; no new plan");
    await log.StepAsync("The plan is unchanged", () => trips.GetItineraryAsync(created.Id), itinerary =>
        itinerary?.RevisionNumber == newRevision ? $"Still revision {newRevision}" : throw new CheckFailed("The revision changed"));

    // 7. Clean up.
    if (!keep)
    {
        await log.StepAsync("Delete the test trip", async () => { await trips.DeleteTripAsync(created.Id); return "Deleted"; });
        await log.StepAsync("The trip is gone", async () =>
        {
            try { await trips.GetTripAsync(created.Id); }
            catch (TripsApiException) { return "404 Not Found"; }
            throw new CheckFailed("The trip can still be loaded");
        });
        tripId = null;
    }
}
catch (StepFailed) { /* Already logged; clean up below. */ }
finally
{
    if (tripId is { } leftover && !keep)
    {
        try { await trips.DeleteTripAsync(leftover); log.Note($"Deleted test trip {leftover} after the failure."); }
        catch (Exception ex) { log.Note($"Couldn't delete test trip {leftover}: {ex.Message}"); }
    }
}

log.Summary();
if (reportPath is not null)
{
    await File.WriteAllTextAsync(reportPath, log.Markdown());
    Console.WriteLine($"Report written to {reportPath}");
}
return log.Failed ? 1 : 0;

// Every day exists, in order, and has named stops with sensible costs.
static string CheckPlan(IReadOnlyList<ItineraryDayDto> days, int expectedDays, string label)
{
    if (days.Count != expectedDays) throw new CheckFailed($"{days.Count} days, expected {expectedDays}");
    if (!days.Select(d => d.DayNumber).SequenceEqual(Enumerable.Range(1, expectedDays))) throw new CheckFailed("Days are out of order");
    if (days.Any(d => d.Stops.Count == 0)) throw new CheckFailed("A day has no stops");
    var stops = days.SelectMany(d => d.Stops).ToList();
    if (stops.Any(s => string.IsNullOrWhiteSpace(s.DisplayName))) throw new CheckFailed("A stop has no name");
    if (stops.Any(s => s.EstimatedCost < 0)) throw new CheckFailed("A stop has a negative cost");
    var withPlace = stops.Count(s => !string.IsNullOrWhiteSpace(s.GoogleMapsUri));
    return $"{label}: {days.Count} days, {stops.Count} stops, {stops.Count(s => s.EstimatedCost is not null)} priced, {withPlace} matched to Google Places";
}

// The same per-day totals the app's budget view shows.
static string BudgetLine(IReadOnlyList<ItineraryDayDto> days) =>
    string.Join(", ", days.OrderBy(d => d.DayNumber).Select(d => $"day {d.DayNumber} {CostTotals.Of(d.Stops).AmountText}"))
    + $" (trip {CostTotals.Sum(days.Select(d => CostTotals.Of(d.Stops))).AmountText})";

static string Ask(string prompt)
{
    Console.Write(prompt);
    return Console.ReadLine() ?? "";
}

// Reads a password without echoing it.
static string AskSecret(string prompt)
{
    Console.Write(prompt);
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var secret = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace) { if (secret.Length > 0) { secret.Length--; Console.Write("\b \b"); } }
        else if (!char.IsControl(key.KeyChar)) { secret.Append(key.KeyChar); Console.Write('*'); }
    }
    Console.WriteLine();
    return secret.ToString();
}

sealed class CheckFailed(string message) : Exception(message);
sealed class StepFailed : Exception;

sealed class FlowLog
{
    private readonly List<(string Step, bool Passed, TimeSpan Time, string Detail)> steps = [];
    private readonly List<string> notes = [];
    private string title = "";
    public bool Failed => steps.Any(s => !s.Passed);

    public void Title(string value) { title = value; Console.WriteLine(value); Console.WriteLine(); }
    public void Note(string value) { notes.Add(value); Console.WriteLine(value); }

    public Task<string> StepAsync(string name, Func<Task<string>> action) => StepAsync(name, action, detail => detail);

    public async Task<T> StepAsync<T>(string name, Func<Task<T>> action, Func<T, string> describe)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var result = await action();
            var detail = describe(result);
            timer.Stop();
            Record(name, true, timer.Elapsed, detail);
            return result;
        }
        catch (Exception ex) when (ex is not StepFailed)
        {
            timer.Stop();
            Record(name, false, timer.Elapsed, ex switch
            {
                CheckFailed or TripsApiException or AuthException => ex.Message,
                UnauthorizedSessionException => "The API answered 401 Unauthorized",
                TaskCanceledException => "Timed out",
                _ => $"{ex.GetType().Name}: {ex.Message}"
            });
            throw new StepFailed();
        }
    }

    private void Record(string name, bool passed, TimeSpan time, string detail)
    {
        steps.Add((name, passed, time, detail));
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")}  {name,-42} {time.TotalSeconds,6:0.0}s  {detail}");
    }

    public void Summary()
    {
        Console.WriteLine();
        var total = TimeSpan.FromTicks(steps.Sum(s => s.Time.Ticks));
        Console.WriteLine(Failed
            ? $"FAILED: {steps.Count(s => !s.Passed)} of {steps.Count} steps failed ({total.TotalSeconds:0.0}s)."
            : $"All {steps.Count} steps passed in {total.TotalSeconds:0.0}s.");
    }

    public string Markdown()
    {
        var text = new StringBuilder();
        text.AppendLine($"# {title}").AppendLine();
        text.AppendLine($"Run {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}. {(Failed ? "**Failed.**" : "**All steps passed.**")}").AppendLine();
        text.AppendLine("| Step | Result | Time | Details |").AppendLine("|---|---|---|---|");
        foreach (var (step, passed, time, detail) in steps)
            text.AppendLine($"| {step} | {(passed ? "Pass" : "Fail")} | {time.TotalSeconds:0.0} s | {detail.Replace("|", "\\|")} |");
        foreach (var note in notes) text.AppendLine().AppendLine(note);
        return text.ToString();
    }
}
