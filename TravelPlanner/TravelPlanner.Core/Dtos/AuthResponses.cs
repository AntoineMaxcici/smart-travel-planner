namespace TravelPlanner.Core.Dtos;

public sealed record UserProfile(string Id, string Email, string? DisplayName);
// RefreshToken keeps the device signed in after the access token expires (POST /api/auth/refresh). Each one works once.
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAtUtc, UserProfile User,
    string? RefreshToken = null, DateTimeOffset? RefreshExpiresAtUtc = null);
public sealed record RefreshRequest(string RefreshToken);
public sealed record ApiError(string Message);
