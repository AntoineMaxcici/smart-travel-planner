using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Trips;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

/// <summary>
/// Planning with friends. The owner makes an invite code (valid 7 days, for as many friends as the trip has room for),
/// friends paste it into "Join a trip", and the owner can change what each friend may do or take them off the trip.
/// </summary>
[ApiController, Authorize]
public sealed class TripSharingController(AppDbContext database, TimeProvider clock) : ControllerBase
{
    // 32 letters and digits without the look-alikes 0/O and 1/I: 16 of them are 80 random bits.
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int MaximumActiveInvites = 20;
    public const string InvalidInviteMessage = "This invite isn't valid any more. Ask your friend for a new one.";

    private string UserId => User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("The access token has no subject claim.");

    private DateTime UtcNow() => clock.GetUtcNow().UtcDateTime;

    [HttpGet("api/trips/{id:int}/members")]
    public async Task<ActionResult<IReadOnlyList<TripMemberDto>>> Members(int id, CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Viewer) is { } denied) return denied;
        var me = UserId;
        var owner = await database.Trips.AsNoTracking().Where(t => t.Id == id)
            .Select(t => new { t.UserId, Name = t.User.DisplayName ?? t.User.UserName ?? "" }).SingleAsync(cancellationToken);
        var members = await database.TripMembers.AsNoTracking().Where(m => m.TripId == id)
            .OrderBy(m => m.JoinedAtUtc).ThenBy(m => m.UserId)
            .Select(m => new { m.UserId, Name = m.User.DisplayName ?? m.User.UserName ?? "", m.Role })
            .ToListAsync(cancellationToken);
        return members.Select(m => new TripMemberDto(m.UserId, m.Name, m.Role, m.UserId == me))
            .Prepend(new TripMemberDto(owner.UserId, owner.Name, TripRole.Owner, owner.UserId == me)).ToList();
    }

    [HttpPost("api/trips/{id:int}/invites")]
    public async Task<ActionResult<TripInviteDto>> CreateInvite(int id, CreateInviteRequest request, CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Owner) is { } denied) return denied;
        if (request.Role == TripRole.Owner) return BadRequest(new ApiError("Invite friends as editors or viewers."));
        var now = UtcNow();
        await database.TripInvites.Where(i => i.TripId == id && i.ExpiresAtUtc <= now).ExecuteDeleteAsync(cancellationToken);
        if (await database.TripInvites.CountAsync(i => i.TripId == id, cancellationToken) >= MaximumActiveInvites)
            return Conflict(new ApiError("This trip has too many open invites. Stop the invites and make a new one."));
        if (await database.TripMembers.CountAsync(m => m.TripId == id, cancellationToken) >= TripSharing.MaximumMembers)
            return Conflict(new ApiError($"A trip can have at most {TripSharing.MaximumMembers} friends."));

        var letters = RandomNumberGenerator.GetString(Alphabet, 16);
        var code = TripSharing.ReadCode(letters)!;
        var invite = new TripInvite
        {
            TripId = id, CodeHash = Hash(code), Role = request.Role,
            CreatedAtUtc = now, ExpiresAtUtc = now + TripSharing.InviteLifetime
        };
        database.TripInvites.Add(invite);
        await database.SaveChangesAsync(cancellationToken);
        return new TripInviteDto(code, invite.Role, invite.ExpiresAtUtc);
    }

    // Stops every invite of the trip; friends already on it stay.
    [HttpDelete("api/trips/{id:int}/invites")]
    public async Task<IActionResult> StopInvites(int id, CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Owner) is { } denied) return denied;
        await database.TripInvites.Where(i => i.TripId == id).ExecuteDeleteAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("api/trip-invites/accept")]
    public async Task<ActionResult<JoinedTripDto>> Accept(AcceptInviteRequest request, CancellationToken cancellationToken)
    {
        if (TripSharing.ReadCode(request.Code) is not { } code)
            return BadRequest(new ApiError("That doesn't look like an invite code. It has 16 letters and numbers."));
        var hash = Hash(code);
        var now = UtcNow();
        var invite = await database.TripInvites.AsNoTracking().Where(i => i.CodeHash == hash && i.ExpiresAtUtc > now)
            .Select(i => new { i.TripId, i.Role, i.Trip.UserId, i.Trip.DestinationName }).SingleOrDefaultAsync(cancellationToken);
        if (invite is null) return NotFound(new ApiError(InvalidInviteMessage));
        var me = UserId;
        if (invite.UserId == me) return new JoinedTripDto(invite.TripId, invite.DestinationName, TripRole.Owner);

        var member = await database.TripMembers.SingleOrDefaultAsync(m => m.TripId == invite.TripId && m.UserId == me, cancellationToken);
        if (member is not null)
            // Already on the trip: an invite never takes rights away.
            return new JoinedTripDto(invite.TripId, invite.DestinationName, member.Role);
        if (await database.TripMembers.CountAsync(m => m.TripId == invite.TripId, cancellationToken) >= TripSharing.MaximumMembers)
            return Conflict(new ApiError($"This trip already has {TripSharing.MaximumMembers} friends on it."));
        database.TripMembers.Add(new TripMember { TripId = invite.TripId, UserId = me, Role = invite.Role, JoinedAtUtc = now });
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Accepted twice at the same moment: the first one counts.
            database.ChangeTracker.Clear();
            if (!await database.TripMembers.AsNoTracking().AnyAsync(m => m.TripId == invite.TripId && m.UserId == me, cancellationToken))
                throw;
        }
        return new JoinedTripDto(invite.TripId, invite.DestinationName, invite.Role);
    }

    [HttpPut("api/trips/{id:int}/members/{userId}")]
    public async Task<ActionResult<TripMemberDto>> ChangeRole(int id, string userId, ChangeMemberRequest request,
        CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Owner) is { } denied) return denied;
        if (request.Role == TripRole.Owner) return BadRequest(new ApiError("A friend can be an editor or a viewer."));
        var member = await database.TripMembers.Include(m => m.User)
            .SingleOrDefaultAsync(m => m.TripId == id && m.UserId == userId, cancellationToken);
        if (member is null) return NotFound(new ApiError("This friend isn't on the trip any more."));
        member.Role = request.Role;
        await database.SaveChangesAsync(cancellationToken);
        return new TripMemberDto(member.UserId, member.User.DisplayName ?? member.User.UserName ?? "", member.Role, false);
    }

    // The owner takes a friend off the trip, or a friend leaves it.
    [HttpDelete("api/trips/{id:int}/members/{userId}")]
    public async Task<IActionResult> Remove(int id, string userId, CancellationToken cancellationToken)
    {
        // DELETE …/members/me: leave the trip.
        if (userId == "me") userId = UserId;
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, userId == UserId ? TripRole.Viewer : TripRole.Owner) is { } denied) return denied;
        if (userId == access!.OwnerId) return BadRequest(new ApiError("The owner can't leave their own trip. Delete it instead."));
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var removed = await database.TripMembers.Where(m => m.TripId == id && m.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        if (removed == 0) return NotFound(new ApiError("This friend isn't on the trip any more."));
        // Their flights go with them, and the arrival and departure times follow the flights that are left.
        var trip = await database.Trips.FromSqlInterpolated($"SELECT * FROM \"Trips\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(t => t.Flights).SingleAsync(cancellationToken);
        if (trip.Flights.Any(f => f.UserId == userId))
        {
            TripFlights.RemovePerson(trip, userId);
            trip.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
            await database.SaveChangesAsync(cancellationToken);
        }
        await edit.CommitAsync(cancellationToken);
        return NoContent();
    }

    private static string Hash(string code) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}