namespace TravelPlanner.Api.Data.Entities;

// Keeps a signed-in device signed in after its short-lived access token expires (POST /api/auth/refresh).
// Only a SHA-256 hash of the token is stored, so a database leak can't be used to sign in.
public class RefreshToken
{
    public int Id { get; set; }

    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    // Set when the token is used (each one works once), on sign-out, or when the password changes.
    public DateTime? RevokedAtUtc { get; set; }
}
