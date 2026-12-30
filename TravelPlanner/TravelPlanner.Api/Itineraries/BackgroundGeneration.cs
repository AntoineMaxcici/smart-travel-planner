namespace TravelPlanner.Api.Itineraries;

// Planning runs in the background, not inside the app's request. Google's AI is often busy for a minute at a time, and
// a request has to answer within about a minute, so planning used to fail exactly when a little patience would have
// worked. Now the API waits a short while: most plans are ready by then and come back as before. Otherwise it answers
// 202 "still planning", keeps trying on its own (TripGenerationService.Timeout), and the app checks
// GET /api/trips/{id}/generation until the plan is ready or has failed. Closing the app doesn't stop it either.
public sealed class BackgroundGeneration(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime,
    ILogger<BackgroundGeneration> logger)
{
    /// <summary>How long a request waits for the plan before answering 202 "still planning".</summary>
    public static readonly TimeSpan ForegroundWait = TimeSpan.FromSeconds(25);

    /// <summary>This instance's wait (tests use a short one).</summary>
    public TimeSpan Wait { get; init; } = ForegroundWait;

    public const string StillPlanningMessage = "Still planning your trip. This can take a minute when the AI is busy.";

    /// <summary>The finished result, or null when the plan is still being made in the background.</summary>
    public async Task<TripGenerationResult?> RunAsync(Func<TripGenerationService, CancellationToken, Task<TripGenerationResult>> work,
        CancellationToken requestAborted)
    {
        // Its own scope (and database connection): the request's scope is disposed when the request ends.
        var job = Task.Run(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            try
            {
                return await work(scope.ServiceProvider.GetRequiredService<TripGenerationService>(), lifetime.ApplicationStopping);
            }
            catch (Exception error)
            {
                // Only a shutdown or a database failure gets here; the run is recovered later as interrupted.
                logger.LogWarning("A background generation stopped ({Error}).", error.GetType().Name);
                return new TripGenerationResult(503, new TravelPlanner.Core.Dtos.ApiError(InterruptedGenerations.Message));
            }
        });
        try
        {
            await job.WaitAsync(Wait, requestAborted);
        }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested) { return null; }
        return await job;
    }
}
