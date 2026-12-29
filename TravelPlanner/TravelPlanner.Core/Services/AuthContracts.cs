using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

public interface ITokenStore
{
    Task<string?> ReadAsync();
    Task WriteAsync(string token);
    // The refresh token that keeps the device signed in, saved next to the access token. RemoveAsync clears both.
    Task<string?> ReadRefreshAsync();
    Task WriteRefreshAsync(string value);
    Task RemoveAsync();
    Task<string?> ReadPendingLogoutsAsync();
    Task WritePendingLogoutsAsync(string value);
}

public interface IAuthApi
{
    Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);
    Task<LoginResponse> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default);
    Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken cancellationToken = default);
    Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default);
    Task<LoginResponse> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default);
    Task<UserProfile> GetMeAsync(string token, CancellationToken cancellationToken = default);
    /// <summary>New tokens for a refresh token. Throws UnauthorizedSessionException when the session has ended.</summary>
    Task<LoginResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default);
    /// <summary>Ends the refresh token on the server.</summary>
    Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default);
}

public interface ISessionService
{
    event EventHandler? SessionChanged;
    UserProfile? User { get; }
    bool IsAuthenticated { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task SignInAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default);
    /// <summary>Sets a new password with the emailed code, then signs the user in.</summary>
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default);
    Task SignOutAsync();
    Task RetryLogoutsAsync();
    Task<string?> GetAccessTokenAsync();
    Task InvalidateAsync(string rejectedToken);
    /// <summary>Makes a sign-in returned by another call (a password change) the current session.</summary>
    Task UseSignInAsync(LoginResponse response, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Shows a changed name right away (the greeting on My Trips), without signing in again.</summary>
    void UpdateUser(UserProfile profile) { }
}

public sealed class AuthException(string message) : Exception(message);
public sealed class UnauthorizedSessionException : Exception;
/// <summary>The password was correct but the email address has not been confirmed yet. The API has sent a new code.</summary>
public sealed class EmailNotConfirmedException(string message) : Exception(message);
