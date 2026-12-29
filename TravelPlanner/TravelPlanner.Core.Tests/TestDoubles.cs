using System.Net;
using System.Text;
using System.Text.Json;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.Tests;

internal static class TestTokens
{
    public static readonly UserProfile User = new("user-1", "traveler@example.com", "Traveler");
    public static string Create(DateTimeOffset expiry, string id = "one")
    {
        static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Encode("{\"alg\":\"HS256\"}")}.{Encode(JsonSerializer.Serialize(new { exp = expiry.ToUnixTimeSeconds(), jti = id }))}.signature";
    }
}

internal sealed class MemoryTokenStore : ITokenStore
{
    public string? Token { get; set; }
    public string? Refresh { get; set; }
    public string? Pending { get; private set; }
    public Task<string?> ReadPendingLogoutsAsync() => Task.FromResult(Pending);
    public Task WritePendingLogoutsAsync(string value) { Pending = value; return Task.CompletedTask; }
    public Exception? ReadError { get; set; }
    public Exception? WriteError { get; set; }
    public Exception? RemoveError { get; set; }
    public Action? OnWrite { get; set; }
    public Task<string?> ReadAsync() => ReadError is null ? Task.FromResult(Token) : Task.FromException<string?>(ReadError);
    public Task WriteAsync(string token)
    {
        if (WriteError is not null) return Task.FromException(WriteError);
        Token = token; OnWrite?.Invoke(); return Task.CompletedTask;
    }
    public Task<string?> ReadRefreshAsync() => ReadError is null ? Task.FromResult(Refresh) : Task.FromException<string?>(ReadError);
    public Task WriteRefreshAsync(string value)
    {
        if (WriteError is not null) return Task.FromException(WriteError);
        Refresh = value; return Task.CompletedTask;
    }
    public Task RemoveAsync()
    {
        if (RemoveError is not null) return Task.FromException(RemoveError);
        Token = null; Refresh = null; return Task.CompletedTask;
    }
}

internal sealed class StubAuthApi : IAuthApi
{
    public LoginResponse Response { get; set; } = null!;
    public Exception? LoginError { get; set; }
    public Exception? ProfileError { get; set; }
    public int ProfileCalls { get; private set; }
    public Action? OnGetProfile { get; set; }
    public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default) =>
        LoginError is null ? Task.FromResult(Response) : Task.FromException<LoginResponse>(LoginError);
    public RegisterRequest? RegisterRequest { get; private set; }
    public Exception? RegisterError { get; set; }
    public Func<Task> OnRegister { get; set; } = () => Task.CompletedTask;
    public int RegisterCalls { get; private set; }
    public async Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        RegisterCalls++; RegisterRequest = request; await OnRegister();
        if (RegisterError is not null) throw RegisterError;
        return new RegisterResponse(request.Email);
    }
    public ConfirmEmailRequest? ConfirmRequest { get; private set; }
    public Exception? ConfirmError { get; set; }
    public Task<LoginResponse> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default)
    {
        ConfirmRequest = request;
        return ConfirmError is null ? Task.FromResult(Response) : Task.FromException<LoginResponse>(ConfirmError);
    }
    public ForgotPasswordRequest? ForgotRequest { get; private set; }
    public Exception? ForgotError { get; set; }
    public int ForgotCalls { get; private set; }
    public Func<Task> OnForgot { get; set; } = () => Task.CompletedTask;
    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default)
    {
        ForgotCalls++; ForgotRequest = request; await OnForgot();
        if (ForgotError is not null) throw ForgotError;
    }
    public ResetPasswordRequest? ResetRequest { get; private set; }
    public Exception? ResetError { get; set; }
    public Task<LoginResponse> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        ResetRequest = request;
        return ResetError is null ? Task.FromResult(Response) : Task.FromException<LoginResponse>(ResetError);
    }
    public ResendConfirmationRequest? ResendRequest { get; private set; }
    public Exception? ResendError { get; set; }
    public int ResendCalls { get; private set; }
    public Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken cancellationToken = default)
    {
        ResendCalls++; ResendRequest = request;
        return ResendError is null ? Task.CompletedTask : Task.FromException(ResendError);
    }
    public Func<string, Task<LoginResponse>>? OnRefresh { get; set; }
    public List<string> RefreshCalls { get; } = [];
    public bool Offline { get; set; }
    public List<string> LogoutCalls { get; } = [];
    public Task<LoginResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        RefreshCalls.Add(refreshToken);
        return OnRefresh is null ? Task.FromException<LoginResponse>(new UnauthorizedSessionException()) : OnRefresh(refreshToken);
    }
    public Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        LogoutCalls.Add(refreshToken);
        return Offline ? Task.FromException(new HttpRequestException("offline")) : Task.CompletedTask;
    }
    public Task<UserProfile> GetMeAsync(string token, CancellationToken cancellationToken = default)
    {
        ProfileCalls++;
        OnGetProfile?.Invoke();
        return ProfileError is null ? Task.FromResult(TestTokens.User) : Task.FromException<UserProfile>(ProfileError);
    }
}

internal sealed class StubSession : ISessionService
{
    public event EventHandler? SessionChanged;
    public UserProfile? User { get; set; }
    public bool IsAuthenticated => User is not null;
    public LoginRequest? Request { get; private set; }
    public Func<Task> OnSignIn { get; set; } = () => Task.CompletedTask;
    public Func<Task> OnSignOut { get; set; } = () => Task.CompletedTask;
    public int SignInCalls { get; private set; }
    public int SignOutCalls { get; private set; }
    public string? Token { get; set; }
    public string? RejectedToken { get; private set; }
    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public async Task SignInAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        SignInCalls++; Request = request; await OnSignIn(); User = TestTokens.User; SessionChanged?.Invoke(this, EventArgs.Empty);
    }
    public ConfirmEmailRequest? ConfirmRequest { get; private set; }
    public Func<Task> OnConfirm { get; set; } = () => Task.CompletedTask;
    public int ConfirmCalls { get; private set; }
    public async Task ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default)
    {
        ConfirmCalls++; ConfirmRequest = request; await OnConfirm(); User = TestTokens.User; SessionChanged?.Invoke(this, EventArgs.Empty);
    }
    public ResetPasswordRequest? ResetRequest { get; private set; }
    public Func<Task> OnReset { get; set; } = () => Task.CompletedTask;
    public int ResetCalls { get; private set; }
    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        ResetCalls++; ResetRequest = request; await OnReset(); User = TestTokens.User; SessionChanged?.Invoke(this, EventArgs.Empty);
    }
    public Task RetryLogoutsAsync() => Task.CompletedTask;
    public async Task SignOutAsync()
    {
        SignOutCalls++; await OnSignOut(); User = null; Token = null; SessionChanged?.Invoke(this, EventArgs.Empty);
    }
    public Task<string?> GetAccessTokenAsync() => Task.FromResult(Token);
    public Task InvalidateAsync(string rejectedToken) { RejectedToken = rejectedToken; Token = null; return Task.CompletedTask; }
    public List<LoginResponse> SignInsUsed { get; } = [];
    public Task UseSignInAsync(LoginResponse response, CancellationToken cancellationToken = default)
    {
        SignInsUsed.Add(response); User = response.User; Token = response.AccessToken; return Task.CompletedTask;
    }
    public void UpdateUser(UserProfile profile) => User = profile;
}

internal sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    public static StubHttpHandler Returning(HttpStatusCode status) => new(_ => Task.FromResult(new HttpResponseMessage(status)));
}
