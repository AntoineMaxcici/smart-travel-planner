using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Data.Entities;

/// <summary>A friend on someone else's trip, as an editor or a viewer. The owner is the trip's UserId, never a member.</summary>
public class TripMember
{
    public int TripId { get; set; }
    public Trip Trip { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public TripRole Role { get; set; } = TripRole.Viewer;
    public DateTime JoinedAtUtc { get; set; }
}

/// <summary>An invitation to a trip. Only a hash of its code is kept, like refresh tokens.</summary>
public class TripInvite
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public Trip Trip { get; set; } = null!;
    public string CodeHash { get; set; } = string.Empty;
    public TripRole Role { get; set; } = TripRole.Viewer;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}