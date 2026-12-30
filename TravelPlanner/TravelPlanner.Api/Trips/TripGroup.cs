using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Trips;

/// <summary>
/// Group preferences: what everyone on the trip wants (their interests, budget and votes on stops), in the form the
/// planner reads. Names and ids are left out: the planner only needs the wishes.
/// </summary>
public static class TripGroup
{
    public static async Task<TripInput> AddToAsync(AppDbContext database, int tripId, TripInput input,
        CancellationToken cancellationToken)
    {
        // Only people still on the trip count: the owner and its current friends.
        var owner = await database.Trips.AsNoTracking().Where(t => t.Id == tripId).Select(t => t.UserId).SingleAsync(cancellationToken);
        var people = await database.TripMembers.AsNoTracking().Where(m => m.TripId == tripId).Select(m => m.UserId)
            .ToListAsync(cancellationToken);
        people.Add(owner);
        var wishes = await database.TripPreferences.AsNoTracking()
            .Where(p => p.TripId == tripId && people.Contains(p.UserId) && (p.Interests != null || p.BudgetLevel != null))
            .OrderBy(p => p.UserId).Take(TripGroupRules.MaximumPeople)
            .Select(p => new GroupMemberInput { Interests = p.Interests, BudgetLevel = p.BudgetLevel })
            .ToListAsync(cancellationToken);
        var votes = await database.StopVotes.AsNoTracking().Where(v => v.TripId == tripId && people.Contains(v.UserId))
            .GroupBy(v => v.StopName).Select(g => new { Name = g.Key, Score = g.Sum(v => v.Vote) })
            .Where(g => g.Score != 0).ToListAsync(cancellationToken);
        var liked = votes.Where(v => v.Score > 0).OrderByDescending(v => v.Score).Select(v => v.Name)
            .Take(TripGroupRules.MaximumVotedStops).ToArray();
        var disliked = votes.Where(v => v.Score < 0).OrderBy(v => v.Score).Select(v => v.Name)
            .Take(TripGroupRules.MaximumVotedStops).ToArray();
        return input with
        {
            Group = wishes.Count > 0 ? wishes : null,
            LikedStops = liked.Length > 0 ? liked : null,
            DislikedStops = disliked.Length > 0 ? disliked : null
        };
    }
}
