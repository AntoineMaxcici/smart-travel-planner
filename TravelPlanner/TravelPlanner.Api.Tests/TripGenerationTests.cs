using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Tests;

public sealed class TripGenerationTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    [Fact]
    public async Task PutRegeneratesChangedDatesAndInterestsAndPreservesOldRevision()
    {
        TripInput? received = null;
        var generator = new Generator { Work = (input, _) =>
        {
            received = input;
            return Task.FromResult(ItineraryTestData.Days(input));
        } };
        using var host = Host(generator, new Enricher());
        using var client = await SignIn(host);
        var id = await Create(client);
        using var first = await client.PostAsync($"/api/trips/{id}/generate", null);
        first.EnsureSuccessStatusCode();
        var old = (await first.Content.ReadFromJsonAsync<TripGenerationDto>())!;
        var changes = Request() with { StartDate = Request().StartDate.AddDays(4), EndDate = Request().StartDate.AddDays(6), InterestIds = [4, 8] };
        using var response = await client.PutAsJsonAsync($"/api/trips/{id}", changes);
        response.EnsureSuccessStatusCode();
        var saved = (await response.Content.ReadFromJsonAsync<TripDetailDto>())!;
        Assert.Equal(TripStatusDto.Ready, saved.Status);
        Assert.Equal(changes.StartDate, saved.StartDate);
        Assert.Equal([4, 8], saved.Interests.Select(i => i.Id));
        Assert.Equal(changes.StartDate, received!.StartDate);
        Assert.Equal(["Nature", "Art"], received.Interests);
        Assert.Equal(2, saved.Generation!.RevisionNumber);
        Assert.Equal(3, saved.Generation.Days.Count);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var revisions = await db.Itineraries.Where(i => i.TripId == id).Include(i => i.Days).ThenInclude(d => d.Stops).OrderBy(i => i.RevisionNumber).ToListAsync();
        Assert.Equal(2, revisions.Count);
        Assert.False(revisions[0].IsCurrent);
        Assert.Equal(old.ItineraryId, revisions[0].Id);
        Assert.Equal(Request().StartDate, revisions[0].Days.Min(d => d.ItineraryDate));
        Assert.Equal(6, revisions[0].Days.Sum(d => d.Stops.Count));
        Assert.True(revisions[1].IsCurrent);
        Assert.Equal(changes.StartDate, revisions[1].Days.Min(d => d.ItineraryDate));
    }

    [Fact]
    public async Task FailedPutKeepsOldCurrentAndNewEditsCanBeRetried()
    {
        var generator = new Generator();
        using var host = Host(generator, new Enricher());
        using var client = await SignIn(host);
        var id = await Create(client);
        using var initial = await client.PostAsync($"/api/trips/{id}/generate", null);
        initial.EnsureSuccessStatusCode();
        generator.Work = (_, _) => throw new ItineraryGenerationException(GenerationFailure.Unavailable);
        var changes = Request() with { EndDate = Request().StartDate.AddDays(2), InterestIds = [8] };
        using var failed = await client.PutAsJsonAsync($"/api/trips/{id}", changes);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.StartsWith("Your changes were saved.", (await failed.Content.ReadFromJsonAsync<TripGenerationErrorDto>())!.Message);
        await CheckFailed(id, "Unavailable", 1);
        var stored = (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{id}"))!;
        Assert.Equal(changes.EndDate, stored.EndDate);
        Assert.Equal([8], stored.Interests.Select(i => i.Id));
        using (var scope = factory.Services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<AppDbContext>().Itineraries.SingleAsync(i => i.TripId == id)).IsCurrent);
        generator.Work = (input, _) => Task.FromResult(ItineraryTestData.Days(input));
        using var retry = await client.PostAsync($"/api/trips/{id}/generate", null);
        retry.EnsureSuccessStatusCode();
        Assert.Equal(2, (await retry.Content.ReadFromJsonAsync<TripGenerationDto>())!.RevisionNumber);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidPutDoesNotChangeTripOrCreateRun(bool past)
    {
        var generator = new Generator();
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        var changes = past ? Request() with { StartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), EndDate = DateOnly.FromDateTime(DateTime.UtcNow) }
            : Request() with { InterestIds = [999] };
        using var response = await client.PutAsJsonAsync($"/api/trips/{id}", changes);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(Request().StartDate, (await db.Trips.FindAsync(id))!.StartDate);
        Assert.False(await db.GenerationRuns.AnyAsync(r => r.TripId == id));
        var interestIds = await db.TripInterests.Where(t => t.TripId == id).OrderBy(t => t.InterestId).Select(t => t.InterestId).ToArrayAsync();
        Assert.Equal([1, 3], interestIds);
        Assert.Equal(0, generator.Calls);
    }

    [Fact]
    public async Task PutSharesGenerationQuotaAndCannotModifyWhenLimited()
    {
        var generator = new Generator();
        using var host = Host(generator, limit: 1);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var initial = await client.PostAsync($"/api/trips/{id}/generate", null);
        initial.EnsureSuccessStatusCode();
        using var response = await client.PutAsJsonAsync($"/api/trips/{id}", Request() with { InterestIds = [8] });
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal(1, generator.Calls);
        Assert.Equal([1, 3], (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{id}"))!.Interests.Select(i => i.Id));
    }

    [Fact]
    public async Task ListsVersionsNewestFirstAndRestoresAnOlderOne()
    {
        var generator = new Generator();
        using var host = Host(generator, new Enricher());
        using var client = await SignIn(host);
        var id = await Create(client);
        Assert.Empty((await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{id}/itineraries"))!);
        for (var i = 0; i < 2; i++)
            using (var generated = await client.PostAsync($"/api/trips/{id}/generate", null)) generated.EnsureSuccessStatusCode();
        using (var save = await client.PostAsync($"/api/trips/{id}/itinerary/save", null)) save.EnsureSuccessStatusCode();

        var versions = (await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{id}/itineraries"))!;
        Assert.Equal([2, 1], versions.Select(v => v.RevisionNumber));
        Assert.True(versions[0].IsCurrent);
        Assert.True(versions[0].IsSaved);
        Assert.False(versions[0].CanRestore);
        var older = versions[1];
        Assert.False(older.IsCurrent);
        Assert.False(older.IsSaved);
        Assert.True(older.CanRestore);
        Assert.Equal(Request().StartDate, older.FirstDate);
        Assert.Equal(Request().EndDate, older.LastDate);
        Assert.Equal(2, older.DayCount);
        Assert.Equal(6, older.StopCount);

        using var restore = await client.PostAsync($"/api/trips/{id}/itineraries/{older.ItineraryId}/restore", null);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var restored = (await restore.Content.ReadFromJsonAsync<TripItineraryDto>())!;
        Assert.Equal(1, restored.RevisionNumber);
        Assert.False(restored.IsSaved);
        Assert.Equal(1, (await client.GetFromJsonAsync<TripItineraryDto>($"/api/trips/{id}/itinerary"))!.RevisionNumber);
        versions = (await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{id}/itineraries"))!;
        Assert.Equal([false, true], versions.Select(v => v.IsCurrent));
        Assert.True(versions[0].CanRestore);

        // Restoring the current version again changes nothing.
        using var again = await client.PostAsync($"/api/trips/{id}/itineraries/{older.ItineraryId}/restore", null);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        // A new generation becomes version 3 and the current one.
        using (var third = await client.PostAsync($"/api/trips/{id}/generate", null)) third.EnsureSuccessStatusCode();
        versions = (await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{id}/itineraries"))!;
        Assert.Equal([3, 2, 1], versions.Select(v => v.RevisionNumber));
        Assert.Equal(1, versions.Count(v => v.IsCurrent));
    }

    [Fact]
    public async Task RestoreRefusesAVersionPlannedForOtherDatesAndFreesAFailedTrip()
    {
        var generator = new Generator();
        using var host = Host(generator, new Enricher());
        using var client = await SignIn(host);
        var id = await Create(client);
        using (var first = await client.PostAsync($"/api/trips/{id}/generate", null)) first.EnsureSuccessStatusCode();
        var moved = Request() with { StartDate = Request().StartDate.AddDays(10), EndDate = Request().EndDate.AddDays(10) };
        using (var put = await client.PutAsJsonAsync($"/api/trips/{id}", moved)) put.EnsureSuccessStatusCode();
        var versions = (await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{id}/itineraries"))!;
        Assert.False(versions.Single(v => v.RevisionNumber == 1).CanRestore);
        using var refused = await client.PostAsync($"/api/trips/{id}/itineraries/{versions[1].ItineraryId}/restore", null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("different dates", (await refused.Content.ReadFromJsonAsync<ApiError>())!.Message);
        Assert.Equal(2, (await client.GetFromJsonAsync<TripItineraryDto>($"/api/trips/{id}/itinerary"))!.RevisionNumber);

        // Moving the dates back makes version 1 fit again; a failed generation then leaves the trip Failed,
        // and restoring a version gives it a plan again.
        generator.Work = (_, _) => throw new ItineraryGenerationException(GenerationFailure.Unavailable);
        using (var back = await client.PutAsJsonAsync($"/api/trips/{id}", Request()))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, back.StatusCode);
        Assert.Equal(TripStatusDto.Failed, (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{id}"))!.Status);
        versions = (await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{id}/itineraries"))!;
        Assert.True(versions.Single(v => v.RevisionNumber == 1).CanRestore);
        Assert.False(versions.Single(v => v.RevisionNumber == 2).CanRestore);
        using var restore = await client.PostAsync($"/api/trips/{id}/itineraries/{versions[1].ItineraryId}/restore", null);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        Assert.Equal(TripStatusDto.Ready, (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{id}"))!.Status);
    }

    [Fact]
    public async Task VersionsOfAnotherTripOrUserAreNotFound()
    {
        using var host = Host(new Generator(), new Enricher());
        using var client = await SignIn(host);
        var mine = await Create(client);
        var other = await Create(client);
        using (var generated = await client.PostAsync($"/api/trips/{other}/generate", null)) generated.EnsureSuccessStatusCode();
        var otherVersion = (await client.GetFromJsonAsync<List<ItineraryRevisionDto>>($"/api/trips/{other}/itineraries"))![0];
        using var wrongTrip = await client.PostAsync($"/api/trips/{mine}/itineraries/{otherVersion.ItineraryId}/restore", null);
        Assert.Equal(HttpStatusCode.NotFound, wrongTrip.StatusCode);

        using var stranger = await SignIn(host, "bruteforce@example.com");
        using var list = await stranger.GetAsync($"/api/trips/{other}/itineraries");
        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        using var restore = await stranger.PostAsync($"/api/trips/{other}/itineraries/{otherVersion.ItineraryId}/restore", null);
        Assert.Equal(HttpStatusCode.NotFound, restore.StatusCode);
    }

    [Fact]
    public async Task GenerationInterruptedByARestartFreesTheTripAndCanBeRetried()
    {
        var generator = new Generator();
        using var host = Host(generator, new Enricher());
        using var client = await SignIn(host);
        var stuck = await Create(client);
        var running = await Create(client);
        // What an API restart leaves behind: Generating trips whose Pending run never finished.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var (id, age) in new[] { (stuck, InterruptedGenerations.StaleAfter + TimeSpan.FromMinutes(1)), (running, TimeSpan.FromSeconds(5)) })
            {
                var trip = await db.Trips.SingleAsync(t => t.Id == id);
                trip.Status = TripStatus.Generating;
                db.GenerationRuns.Add(new GenerationRun
                {
                    Trip = trip, Provider = "Gemini", Model = "test", Status = GenerationStatus.Pending,
                    AttemptedAtUtc = DateTime.UtcNow - age
                });
            }
            await db.SaveChangesAsync();
        }

        // Opening My Trips is enough to free the trip.
        using (var list = await client.GetAsync("/api/trips")) list.EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(TripStatus.Failed, (await db.Trips.SingleAsync(t => t.Id == stuck)).Status);
            // A generation that is still within its time limit is left alone.
            Assert.Equal(TripStatus.Generating, (await db.Trips.SingleAsync(t => t.Id == running)).Status);
        }
        using (var scope = factory.Services.CreateScope())
        {
            var run = await scope.ServiceProvider.GetRequiredService<AppDbContext>().GenerationRuns.SingleAsync(r => r.TripId == stuck);
            Assert.Equal(GenerationStatus.Failed, run.Status);
            Assert.Equal(InterruptedGenerations.ErrorCode, run.ErrorCode);
            Assert.NotNull(run.CompletedAtUtc);
        }
        using var retry = await client.PostAsync($"/api/trips/{stuck}/generate", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(TripStatusDto.Ready, (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{stuck}"))!.Status);
        using var blocked = await client.DeleteAsync($"/api/trips/{running}");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
    }

    [Fact]
    public async Task InterruptedGenerationIsRecoveredWhenTheTripIsOpenedOrDeleted()
    {
        using var host = Host(new Generator());
        using var client = await SignIn(host);
        var opened = await Create(client);
        var deleted = await Create(client);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var id in new[] { opened, deleted })
            {
                var trip = await db.Trips.SingleAsync(t => t.Id == id);
                trip.Status = TripStatus.Generating;
                db.GenerationRuns.Add(new GenerationRun
                {
                    Trip = trip, Provider = "Gemini", Model = "test", Status = GenerationStatus.Pending,
                    AttemptedAtUtc = DateTime.UtcNow - InterruptedGenerations.StaleAfter - TimeSpan.FromMinutes(1)
                });
            }
            await db.SaveChangesAsync();
        }
        Assert.Equal(TripStatusDto.Failed, (await client.GetFromJsonAsync<TripDetailDto>($"/api/trips/{opened}"))!.Status);
        using var delete = await client.DeleteAsync($"/api/trips/{deleted}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    private sealed class Generator : IItineraryGenerator
    {
        public int Calls;
        public Func<TripInput, CancellationToken, Task<IReadOnlyList<ItineraryDayDto>>> Work =
            (input, _) => Task.FromResult(ItineraryTestData.Days(input));
        public Task<IReadOnlyList<ItineraryDayDto>> GenerateAsync(TripInput input, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Work(input, cancellationToken);
        }
    }

    private sealed class Enricher : IPlacesEnricher
    {
        public bool Fail;
        public int Calls;
        public Func<CancellationToken, Task>? Work;
        public Task EnrichAsync(Itinerary itinerary, CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.True(itinerary.Id > 0);
            Assert.All(itinerary.Days.SelectMany(d => d.Stops), s => Assert.True(s.Id > 0));
            if (Fail) throw new InvalidOperationException("Private provider failure");
            itinerary.Days[0].Stops[0].DisplayAddress = "Enriched address";
            return Work?.Invoke(cancellationToken) ?? Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ASlowPlanIsFinishedInTheBackgroundAndTheAppWaitsForIt()
    {
        var generator = new Generator { Work = async (input, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5), token);
            return ItineraryTestData.Days(input);
        } };
        using var host = Host(generator, new Enricher(), backgroundWait: TimeSpan.FromMilliseconds(200));
        using var client = await SignIn(host);
        var id = await Create(client);
        using (var first = await client.PostAsync($"/api/trips/{id}/generate", null))
        {
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            Assert.Equal(BackgroundGeneration.StillPlanningMessage, (await first.Content.ReadFromJsonAsync<ApiError>())!.Message);
        }
        using (var check = await client.GetAsync($"/api/trips/{id}/generation"))
            Assert.Equal(HttpStatusCode.Accepted, check.StatusCode);
        HttpResponseMessage done;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while ((done = await client.GetAsync($"/api/trips/{id}/generation")).StatusCode == HttpStatusCode.Accepted && waited.Elapsed < TimeSpan.FromSeconds(20))
        {
            done.Dispose();
            await Task.Delay(100);
        }
        using (done)
        {
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            var plan = (await done.Content.ReadFromJsonAsync<TripGenerationDto>())!;
            Assert.Equal(TripStatusDto.Ready, plan.Status);
            Assert.Equal(2, plan.Days.Count);
        }

        // The app's own client hides the waiting: it just gets the plan, a little later.
        TripsApi.PlanCheckInterval = TimeSpan.FromMilliseconds(100);
        var plan2 = await new TripsApi(client).GenerateItineraryAsync(id);
        Assert.Equal(2, plan2.RevisionNumber);
        Assert.Equal(2, plan2.Days.Count);
    }

    [Fact]
    public async Task ABackgroundFailureIsReportedWhenTheAppAsks()
    {
        var generator = new Generator { Work = async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(600), token);
            throw new ItineraryGenerationException(GenerationFailure.Blocked);
        } };
        using var host = Host(generator, new Enricher(), backgroundWait: TimeSpan.FromMilliseconds(100));
        using var client = await SignIn(host);
        var id = await Create(client);
        TripsApi.PlanCheckInterval = TimeSpan.FromMilliseconds(100);
        var error = await Assert.ThrowsAsync<TripsApiException>(() => new TripsApi(client).GenerateItineraryAsync(id));
        Assert.Equal(new ItineraryGenerationException(GenerationFailure.Blocked).Message, error.Message);
    }

    private WebApplicationFactory<Program> Host(Generator generator, Enricher? enricher = null,
        FakeTimeProvider? clock = null, int limit = 1000, TimeSpan? backgroundWait = null) => factory.WithWebHostBuilder(builder =>
    {
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RateLimiting:ItineraryGeneration:PermitLimit"] = limit.ToString()
        }));
        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IItineraryGenerator>(generator));
            if (enricher is not null) services.Replace(ServiceDescriptor.Singleton<IPlacesEnricher>(enricher));
            if (clock is not null) services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
            if (backgroundWait is { } wait)
                services.Replace(ServiceDescriptor.Singleton(provider => new BackgroundGeneration(
                    provider.GetRequiredService<IServiceScopeFactory>(),
                    provider.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>(),
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BackgroundGeneration>>()) { Wait = wait }));
        });
    });

    private static async Task<HttpClient> SignIn(WebApplicationFactory<Program> host, string email = AuthApiFactory.Email)
    {
        var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = AuthApiFactory.Password });
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    [Theory]
    [InlineData("Oslo", "NO")]
    [InlineData("Paris", "US")]
    public async Task RestoreRejectsAnotherDestinationEvenWithIdenticalDates(string city, string country)
    {
        using var host = Host(new Generator(), new Enricher());
        using var client = await SignIn(host);
        var id = await Create(client);
        var url = $"/api/trips/{id}";
        using var first = await client.PostAsync(url + "/generate", null);
        first.EnsureSuccessStatusCode();
        using var put = await client.PutAsJsonAsync(url, Request() with { DestinationName = city, DestinationCountryCode = country });
        put.EnsureSuccessStatusCode();
        var versions = (await client.GetFromJsonAsync<List<ItineraryRevisionDto>>(url + "/itineraries"))!;
        Assert.False(versions[1].CanRestore);
        using var restore = await client.PostAsync($"{url}/itineraries/{versions[1].ItineraryId}/restore", null);
        Assert.Equal(HttpStatusCode.BadRequest, restore.StatusCode);
        var current = await client.GetFromJsonAsync<TripItineraryDto>(url + "/itinerary");
        Assert.Equal(2, current!.RevisionNumber);
        Assert.Equal(city, current.PlannedDestination);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LateCompletionCannotReplaceActiveRetry(bool fail)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new Generator();
        generator.Work = async (input, token) =>
        {
            if (generator.Calls == 1)
            {
                entered.SetResult();
                await release.Task.WaitAsync(token);
                if (fail) throw new InvalidOperationException("late error");
            }
            else
            {
                retry.SetResult();
                await finish.Task.WaitAsync(token);
            }
            return ItineraryTestData.Days(input);
        };
        using var host = Host(generator, new Enricher());
        using var client = await SignIn(host);
        var id = await Create(client);
        var url = $"/api/trips/{id}";
        var first = client.PostAsync(url + "/generate", null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var old = DateTime.UtcNow - InterruptedGenerations.StaleAfter - TimeSpan.FromMinutes(1);
        await db.GenerationRuns.Where(r => r.TripId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.AttemptedAtUtc, old));
        var second = client.PostAsync(url + "/generate", null);
        try
        {
            await retry.Task.WaitAsync(TimeSpan.FromSeconds(5));
            release.SetResult();
            using var late = await first;
            Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
            Assert.Equal(TripStatusDto.Generating, (await client.GetFromJsonAsync<TripDetailDto>(url))!.Status);
            Assert.False(await db.Itineraries.AnyAsync(i => i.TripId == id));
        }
        finally
        {
            release.TrySetResult();
            finish.TrySetResult();
            using var result = await second;
            result.EnsureSuccessStatusCode();
        }
        Assert.Equal(TripStatusDto.Ready, (await client.GetFromJsonAsync<TripDetailDto>(url))!.Status);
        Assert.Single(await db.Itineraries.Where(i => i.TripId == id).ToListAsync());
    }

    private static TripRequest Request()
    {
        var input = ItineraryTestData.Trip();
        return new TripRequest
        {
            DestinationName = input.DestinationName, DestinationCountryCode = input.DestinationCountryCode,
            StartDate = input.StartDate, EndDate = input.EndDate, BudgetLevel = input.BudgetLevel, InterestIds = [1, 3]
        };
    }

    private static async Task<int> Create(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/trips", Request());
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
    }

    private async Task CheckFailed(int id, string code, int itineraries = 0)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var trip = await db.Trips.Include(t => t.GenerationRuns).Include(t => t.Itineraries).SingleAsync(t => t.Id == id);
        Assert.Equal(TripStatus.Failed, trip.Status);
        var run = trip.GenerationRuns.OrderByDescending(r => r.Id).First();
        Assert.Equal(GenerationStatus.Failed, run.Status);
        Assert.Equal(code, run.ErrorCode);
        Assert.NotNull(run.CompletedAtUtc);
        Assert.NotNull(run.DurationMilliseconds);
        Assert.Equal(itineraries, trip.Itineraries.Count);
    }

    [Fact]
    public async Task SavesRevisionsAndCallsEnricherAfterSavingStops()
    {
        var generator = new Generator();
        var enricher = new Enricher();
        using var host = Host(generator, enricher);
        using var client = await SignIn(host);
        var id = await Create(client);
        for (var revision = 1; revision <= 2; revision++)
        {
            using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<TripGenerationDto>())!;
            Assert.Equal(revision, result.RevisionNumber);
            Assert.Equal(TripStatusDto.Ready, result.Status);
            Assert.Equal("Enriched address", result.Days[0].Stops[0].DisplayAddress);
        }
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var trip = await db.Trips.Include(t => t.GenerationRuns).Include(t => t.Itineraries)
            .ThenInclude(i => i.Days).ThenInclude(d => d.Stops).SingleAsync(t => t.Id == id);
        Assert.Equal(TripStatus.Ready, trip.Status);
        Assert.All(trip.GenerationRuns, r => Assert.Equal(ItineraryPrompt.Version, r.PromptVersion));
        Assert.All(trip.GenerationRuns, r => { Assert.Equal(GenerationStatus.Succeeded, r.Status); Assert.NotNull(r.CompletedAtUtc); Assert.Null(r.ErrorCode); });
        Assert.Equal(2, Assert.Single(trip.Itineraries, i => i.IsCurrent).RevisionNumber);
        Assert.Equal(2, trip.Itineraries.Count);
        Assert.All(trip.Itineraries, i => { Assert.Equal(2, i.Days.Count); Assert.All(i.Days, d => Assert.Equal(3, d.Stops.Count)); });
        Assert.Equal(2, enricher.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BadJsonOrContentIsRetriedQuietly(bool alwaysBad)
    {
        var generator = new Generator();
        generator.Work = (input, _) => generator.Calls == 1 || alwaysBad
            ? throw new JsonException("Private malformed payload") : Task.FromResult(ItineraryTestData.Days(input));
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(alwaysBad ? HttpStatusCode.BadGateway : HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(alwaysBad ? TripGenerationService.MaximumAttempts : 2, generator.Calls);
        if (alwaysBad)
        {
            var error = (await response.Content.ReadFromJsonAsync<TripGenerationErrorDto>())!;
            Assert.Equal("InvalidResponse", error.Code);
            Assert.DoesNotContain("Private", error.Message);
            await CheckFailed(id, "InvalidResponse");
        }
    }

    [Fact]
    public async Task InvalidDaysAreRetriedThenRejectedWithoutPersistence()
    {
        var generator = new Generator { Work = (_, _) => Task.FromResult<IReadOnlyList<ItineraryDayDto>>([]) };
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(TripGenerationService.MaximumAttempts, generator.Calls);
        await CheckFailed(id, "InvalidResponse");
    }

    [Theory]
    [InlineData(GenerationFailure.Unavailable, 503)]
    [InlineData(GenerationFailure.RateLimited, 429)]
    [InlineData(GenerationFailure.Blocked, 502)]
    [InlineData(GenerationFailure.NotConfigured, 503)]
    public async Task ProviderFailuresAreNotRetried(GenerationFailure failure, int status)
    {
        var generator = new Generator { Work = (_, _) => throw new ItineraryGenerationException(failure) };
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(1, generator.Calls);
        await CheckFailed(id, failure.ToString());
    }

    [Fact]
    public async Task BusyGeminiIsRetriedOnceAndTheTripStillGetsPlanned()
    {
        var generator = new Generator();
        generator.Work = (input, _) => generator.Calls == 1
            ? throw new ItineraryGenerationException(GenerationFailure.Unavailable, transient: true)
            : Task.FromResult(ItineraryTestData.Days(input));
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        response.EnsureSuccessStatusCode();
        Assert.Equal(2, generator.Calls);
    }

    [Fact]
    public async Task BusyGeminiAllTheTimeFailsAfterTheLastQuietRetry()
    {
        var generator = new Generator
        {
            Work = (_, _) => throw new ItineraryGenerationException(GenerationFailure.Unavailable, transient: true)
        };
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TripGenerationService.MaximumAttempts, generator.Calls);
        await CheckFailed(id, "Unavailable");
    }

    [Fact]
    public async Task BusyGeminiIsNotRetriedWhenTooLittleTimeIsLeft()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var generator = new Generator();
        generator.Work = (_, _) =>
        {
            clock.Advance(TripGenerationService.Timeout - TripGenerationService.MinimumTimeForRetry + TimeSpan.FromSeconds(1));
            throw new ItineraryGenerationException(GenerationFailure.Unavailable, transient: true);
        };
        using var host = Host(generator, clock: clock);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, generator.Calls);
        await CheckFailed(id, "Unavailable");
    }

    [Fact]
    public async Task TimeoutCoversBothAttemptsAndPendingStateIsVisible()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new Generator();
        generator.Work = async (input, token) =>
        {
            if (generator.Calls == 1) { clock.Advance(TripGenerationService.Timeout - TimeSpan.FromSeconds(20)); throw new JsonException(); }
            entered.SetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
            return ItineraryTestData.Days(input);
        };
        using var host = Host(generator, clock: clock);
        using var client = await SignIn(host);
        var id = await Create(client);
        var pending = client.PostAsync($"/api/trips/{id}/generate", null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(TripStatus.Generating, (await db.Trips.FindAsync(id))!.Status);
            Assert.Equal(GenerationStatus.Pending, (await db.GenerationRuns.SingleAsync(r => r.TripId == id)).Status);
        }
        using var duplicate = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var edit = await client.PutAsJsonAsync($"/api/trips/{id}", Request());
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        using var delete = await client.DeleteAsync($"/api/trips/{id}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        clock.Advance(TimeSpan.FromSeconds(20));
        using var response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal(2, generator.Calls);
        await CheckFailed(id, "Timeout");
    }

    [Fact]
    public async Task EnrichmentFailureRollsBackNewRevisionAndKeepsPreviousCurrent()
    {
        var generator = new Generator();
        var enricher = new Enricher();
        using var host = Host(generator, enricher);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var first = await client.PostAsync($"/api/trips/{id}/generate", null);
        first.EnsureSuccessStatusCode();
        enricher.Fail = true;
        using var failed = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.DoesNotContain("Private", await failed.Content.ReadAsStringAsync());
        await CheckFailed(id, "Unavailable", 1);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True((await db.Itineraries.SingleAsync(i => i.TripId == id)).IsCurrent);
        enricher.Fail = false;
        using var retry = await client.PostAsync($"/api/trips/{id}/generate", null);
        retry.EnsureSuccessStatusCode();
        Assert.Equal(2, (await retry.Content.ReadFromJsonAsync<TripGenerationDto>())!.RevisionNumber);
    }

    [Fact]
    public async Task OwnershipAnonymousMissingAndQuotaAreEnforced()
    {
        var generator = new Generator();
        using var host = Host(generator, limit: 3);
        using var client = await SignIn(host);
        var id = await Create(client);
        using var anonymous = host.CreateClient();
        using var unauthorized = await anonymous.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using var other = await SignIn(host, "bruteforce@example.com");
        using var forbidden = await other.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        using var missing = await client.PostAsync("/api/trips/2147483647/generate", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        // Preview and persisted generation share the same user quota.
        using var preview = await client.PostAsJsonAsync("/api/itineraries/generate", ItineraryTestData.Trip());
        preview.EnsureSuccessStatusCode();
        using var success = await client.PostAsync($"/api/trips/{id}/generate", null);
        success.EnsureSuccessStatusCode();
        using var limited = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.Equal(2, generator.Calls);
    }

    [Fact]
    public async Task EnrichmentSharesTheGenerationDeadlineAndRollsBack()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new Generator();
        generator.Work = (input, _) =>
        {
            clock.Advance(TripGenerationService.Timeout - TimeSpan.FromSeconds(8));
            return Task.FromResult(ItineraryTestData.Days(input));
        };
        var enricher = new Enricher
        {
            Work = async token => { entered.SetResult(); await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token); }
        };
        using var host = Host(generator, enricher, clock);
        using var client = await SignIn(host);
        var id = await Create(client);
        var pending = client.PostAsync($"/api/trips/{id}/generate", null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(8));
        using var response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal(1, generator.Calls);
        await CheckFailed(id, "Timeout");
    }

    [Fact]
    public async Task RequestCancellationStillRecordsFailure()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new Generator
        {
            Work = async (input, token) =>
            {
                entered.SetResult();
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                return ItineraryTestData.Days(input);
            }
        };
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        // Invoke the scoped workflow directly so the test waits for cancellation cleanup,
        // rather than merely observing that HttpClient stopped waiting for a response.
        using var scope = host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<TripGenerationService>();
        using var cancellation = new CancellationTokenSource();
        var pending = service.GenerateAsync(id, factory.UserId, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await CheckFailed(id, "Cancelled");
    }

    [Fact]
    public async Task PastTripCannotStartAGenerationRun()
    {
        var generator = new Generator();
        using var host = Host(generator);
        using var client = await SignIn(host);
        var id = await Create(client);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var trip = (await db.Trips.FindAsync(id))!;
            trip.StartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
            trip.EndDate = trip.StartDate.AddDays(1);
            await db.SaveChangesAsync();
        }
        using var response = await client.PostAsync($"/api/trips/{id}/generate", null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, generator.Calls);
        using var check = factory.Services.CreateScope();
        Assert.False(await check.ServiceProvider.GetRequiredService<AppDbContext>().GenerationRuns.AnyAsync(r => r.TripId == id));
    }
}
