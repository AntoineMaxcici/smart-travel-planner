using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;

namespace TravelPlanner.Api.Itineraries;

// A generation that was running when the API stopped (a restart, a deploy, a crash) never reaches its
// failure handler, so its trip would stay "Generating" forever and could not be edited, deleted or retried.
// Every generation gives up after TripGenerationService.Timeout, so a run still Pending well after that
// was interrupted. This marks such runs Failed and frees their trips, like any other failed generation.
public static class InterruptedGenerations
{
    public const string ErrorCode = "Interrupted";
    public const string Message = "Generation was interrupted. Please try again.";

    // Comfortably longer than the generation timeout, so a run that is still working is never touched.
    public static readonly TimeSpan StaleAfter = TripGenerationService.Timeout + TimeSpan.FromMinutes(1);

    // Recovers the signed-in user's trips only. Returns how many trips were freed.
    public static async Task<int> RecoverAsync(AppDbContext database, TimeProvider clock, string userId,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var cutoff = now - StaleAfter;
        await using var recovery = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.GenerationRuns
            .Where(r => r.Status == GenerationStatus.Pending && r.AttemptedAtUtc < cutoff && r.Trip.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, GenerationStatus.Failed)
                .SetProperty(r => r.CompletedAtUtc, now)
                .SetProperty(r => r.ErrorCode, ErrorCode)
                .SetProperty(r => r.ErrorMessage, Message), cancellationToken);
        // A trip is only "Generating" while one of its runs is Pending. The run is created in the same
        // transaction that sets the status, so a trip with no Pending run left was interrupted too.
        var freed = await database.Trips
            .Where(t => t.UserId == userId && t.Status == TripStatus.Generating
                && !t.GenerationRuns.Any(r => r.Status == GenerationStatus.Pending))
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, TripStatus.Failed)
                .SetProperty(t => t.UpdatedAtUtc, now), cancellationToken);
        await recovery.CommitAsync(cancellationToken);
        return freed;
    }
}
