using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Trips;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

/// <summary>
/// Group preferences: everyone on a trip (viewers too) says what they like and what they can spend, and votes on
/// stops. Planning and replanning read these (see <see cref="TripGroup"/>), so the plan suits the whole group.
/// </summary>
[ApiController, Authorize, Route("api/trips/{id:int}/group")]
public sealed class TripGroupController(AppDbContext database, TimeProvider clock) : ControllerBase
{
    private string UserId => User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("The access token has no subject claim.");

    [HttpGet]
    public async Task<ActionResult<TripGroupDto>> Get(int id, CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Viewer) is { } denied) return denied;
        return await ReadAsync(id, cancellationToken);
    }

    [HttpPut("preferences/me")]
    public async Task<ActionResult<TripGroupDto>> SavePreferences(int id, SaveGroupPreferenceRequest request,
        CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Viewer) is { } denied) return denied;
        var me = UserId;
        var interests = string.IsNullOrWhiteSpace(request.Interests) ? null : request.Interests.Trim();
        var row = await database.TripPreferences.SingleOrDefaultAsync(p => p.TripId == id && p.UserId == me, cancellationToken);
        if (row is null)
        {
            row = new TripPreference { TripId = id, UserId = me };
            database.TripPreferences.Add(row);
        }
        row.Interests = interests;
        row.BudgetLevel = request.BudgetLevel;
        row.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        await database.SaveChangesAsync(cancellationToken);
        return await ReadAsync(id, cancellationToken);
    }

    [HttpPut("votes")]
    public async Task<ActionResult<TripGroupDto>> Vote(int id, StopVoteRequest request, CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Viewer) is { } denied) return denied;
        var me = UserId;
        var name = request.StopName.Trim();
        if (name.Length == 0) return BadRequest(new ApiError("Choose a stop to vote on."));
        var row = await database.StopVotes.SingleOrDefaultAsync(v => v.TripId == id && v.UserId == me && v.StopName == name,
            cancellationToken);
        if (request.Vote == 0)
        {
            if (row is not null) database.StopVotes.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new StopVote { TripId = id, UserId = me, StopName = name };
                database.StopVotes.Add(row);
            }
            row.Vote = request.Vote;
            row.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        }
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two votes at the same moment: the other one counts.
            database.ChangeTracker.Clear();
        }
        return await ReadAsync(id, cancellationToken);
    }

    private async Task<TripGroupDto> ReadAsync(int id, CancellationToken cancellationToken)
    {
        var me = UserId;
        var trip = await database.Trips.AsNoTracking().Where(t => t.Id == id)
            .Select(t => new
            {
                Owner = new { t.UserId, Name = t.User.DisplayName ?? t.User.UserName ?? "" },
                Members = t.Members.OrderBy(m => m.JoinedAtUtc).ThenBy(m => m.UserId)
                    .Select(m => new { m.UserId, Name = m.User.DisplayName ?? m.User.UserName ?? "" }).ToList()
            }).SingleAsync(cancellationToken);
        var people = trip.Members.Prepend(trip.Owner).ToList();
        var ids = people.Select(p => p.UserId).ToList();
        var wishes = await database.TripPreferences.AsNoTracking().Where(p => p.TripId == id && ids.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, cancellationToken);
        var votes = await database.StopVotes.AsNoTracking().Where(v => v.TripId == id && ids.Contains(v.UserId))
            .ToListAsync(cancellationToken);
        return new TripGroupDto(
            people.Select(p => new GroupPreferenceDto(p.UserId, p.Name, wishes.GetValueOrDefault(p.UserId)?.Interests,
                wishes.GetValueOrDefault(p.UserId)?.BudgetLevel, p.UserId == me)).ToList(),
            votes.GroupBy(v => v.StopName).OrderBy(g => g.Key)
                .Select(g => new StopVoteSummaryDto(g.Key, g.Count(v => v.Vote > 0), g.Count(v => v.Vote < 0),
                    g.FirstOrDefault(v => v.UserId == me)?.Vote ?? 0)).ToList());
    }
}
