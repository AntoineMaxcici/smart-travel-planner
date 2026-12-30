using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

// Demo mode (ApiSettings.UseDemo): the app signed in as a sample traveller, with FakeTripsApi's sample trips and no
// server. For screenshots and trying the app without an account; nothing is sent anywhere or kept after it closes.

/// <summary>Always signed in until Sign out; any email and password sign in again.</summary>
public sealed class DemoSessionService : ISessionService
{
    public static readonly UserProfile DemoUser = new("demo-user", "demo@triply.example", "Demo Traveller");

    public event EventHandler? SessionChanged;
    public UserProfile? User { get; private set; } = DemoUser;
    public bool IsAuthenticated => User is not null;

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task SignInAsync(LoginRequest request, CancellationToken cancellationToken = default) => SignIn();
    public Task ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default) => SignIn();
    public Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default) => SignIn();
    public Task UseSignInAsync(LoginResponse response, CancellationToken cancellationToken = default) => SignIn();

    public Task SignOutAsync()
    {
        User = null;
        SessionChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task RetryLogoutsAsync() => Task.CompletedTask;
    public Task<string?> GetAccessTokenAsync() => Task.FromResult<string?>(IsAuthenticated ? "demo" : null);
    public Task InvalidateAsync(string rejectedToken) => Task.CompletedTask;
    public void UpdateUser(UserProfile profile) => User = profile;

    private Task SignIn()
    {
        User = DemoUser;
        SessionChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

/// <summary>The sample traveller's settings, kept in memory.</summary>
public sealed class DemoAccountApi : IAccountApi
{
    private AccountSettingsDto settings = new(DemoSessionService.DemoUser.Email, DemoSessionService.DemoUser.DisplayName, "EUR");

    public Task<AccountSettingsDto> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);

    public Task<AccountSettingsDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(settings = settings with { DisplayName = request.DisplayName, PreferredCurrency = request.PreferredCurrency });

    public Task<LoginResponse> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default) =>
        throw new AuthException("Passwords can't be changed in demo mode.");

    public Task DeleteAccountAsync(string password, CancellationToken cancellationToken = default) =>
        throw new AuthException("The demo account can't be deleted.");
}
