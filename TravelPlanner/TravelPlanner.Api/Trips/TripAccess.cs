using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Trips;

/// <summary>The signed-in user's part in a trip: its owner, or a friend it was shared with.</summary>
public sealed record TripAccess(string OwnerId, TripRole Role, string? OwnerName)
{
    public bool CanEditPlan => Role.CanEditPlan();
    public bool IsOwner => Role == TripRole.Owner;

    public const string ReadOnlyMessage = "You can view this trip but not change it. Ask its owner for edit rights.";
    public const string OwnerOnlyMessage = "Only the trip's owner can do this.";

    /// <summary>Null when the trip doesn't exist or isn't shared with this user: both answer 404, like before sharing.</summary>
    public static async Task<TripAccess?> FindAsync(AppDbContext database, int tripId, string userId, CancellationToken cancellationToken)
    {
        var row = await database.Trips.AsNoTracking().Where(t => t.Id == tripId)
            .Select(t => new
            {
                t.UserId,
                OwnerName = t.User.DisplayName ?? t.User.UserName,
                Role = t.Members.Where(m => m.UserId == userId).Select(m => (TripRole?)m.Role).FirstOrDefault()
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;
        if (row.UserId == userId) return new TripAccess(row.UserId, TripRole.Owner, null);
        return row.Role is { } role ? new TripAccess(row.UserId, role, row.OwnerName) : null;
    }

    /// <summary>The answer when this access isn't enough for <paramref name="needed"/>, or null when it is.</summary>
    public static ActionResult? Deny(TripAccess? access, TripRole needed) => access switch
    {
        null => new NotFoundObjectResult(new ApiError("Trip not found.")),
        { IsOwner: false } when needed == TripRole.Owner =>
            new ObjectResult(new ApiError(OwnerOnlyMessage)) { StatusCode = StatusCodes.Status403Forbidden },
        { CanEditPlan: false } when needed == TripRole.Editor =>
            new ObjectResult(new ApiError(ReadOnlyMessage)) { StatusCode = StatusCodes.Status403Forbidden },
        _ => null
    };
}