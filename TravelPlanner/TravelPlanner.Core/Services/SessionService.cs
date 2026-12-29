using System.Globalization;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

// Keeps the user signed in. The access token lasts an hour; the refresh token saved next to it renews it quietly
// (POST /api/auth/refresh) shortly before it runs out, so "stay signed in" lasts until the refresh token ends
// (30 days without using the app) or the user signs out.
public sealed class SessionService(IAuthApi api, ITokenStore store, TimeProvider clock) : ISessionService, IDisposable
{
    // Renew this long before the access token runs out, so a request never leaves with a token about to expire.
    public static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(1);
    // Timers can't wait longer than about 49 days, so long waits are done in steps.
    private static readonly TimeSpan LongestTimer = TimeSpan.FromDays(20);

    private readonly SemaphoreSlim gate = new(1, 1);
    private string? token;
    private SavedRefresh? refresh;
    private ITimer? expiryTimer;
    public event EventHandler? SessionChanged;
    public UserProfile? User { get; private set; }

    public bool IsAuthenticated => User is not null && token is not null && EndOf(token, refresh) > clock.GetUtcNow();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            _ = RetryLogoutsAsync();
            var saved = await store.ReadAsync();
            if (string.IsNullOrEmpty(saved)) return;
            var savedRefresh = SavedRefresh.Parse(await store.ReadRefreshAsync());
            if (TokenExpiry.Read(saved) is not { } expiry)
            {
                await store.RemoveAsync();
                return;
            }
            if (expiry <= clock.GetUtcNow().Add(RenewBefore) && savedRefresh is not null)
            {
                if (savedRefresh.ExpiresAtUtc <= clock.GetUtcNow()) { await store.RemoveAsync(); return; }
                // Coming back after the hour: renew instead of asking for the password again. Offline, the error goes
                // to the caller and the saved session is kept for next time.
                try { await SaveAsync(await api.RefreshAsync(savedRefresh.Token, cancellationToken)); }
                catch (UnauthorizedSessionException) { await store.RemoveAsync(); return; }
            }
            else if (expiry <= clock.GetUtcNow())
            {
                await store.RemoveAsync();
                return;
            }
            else
            {
                try
                {
                    var profile = await api.GetMeAsync(saved, cancellationToken);
                    if (string.IsNullOrWhiteSpace(profile?.Id))
                        throw new AuthException("The server returned an invalid profile.");
                    if (expiry <= clock.GetUtcNow()) { await store.RemoveAsync(); return; }
                    SetSession(saved, savedRefresh, profile, expiry);
                }
                catch (UnauthorizedSessionException) { await store.RemoveAsync(); }
            }
        }
        finally { gate.Release(); }
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task SignInAsync(LoginRequest request, CancellationToken cancellationToken = default) =>
        StartSessionAsync(() => api.LoginAsync(request, cancellationToken), cancellationToken);

    // Confirming the email code returns the same token response as login, so the user is signed in.
    public Task ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default) =>
        StartSessionAsync(() => api.ConfirmEmailAsync(request, cancellationToken), cancellationToken);

    public Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default) =>
        StartSessionAsync(() => api.ResetPasswordAsync(request, cancellationToken), cancellationToken);

    public Task UseSignInAsync(LoginResponse response, CancellationToken cancellationToken = default) =>
        StartSessionAsync(() => Task.FromResult(response), cancellationToken);

    public void UpdateUser(UserProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        // Only for the signed-in user: a late answer must not bring back a signed-out session.
        if (User is { } current && current.Id == profile.Id) User = profile;
    }

    private async Task StartSessionAsync(Func<Task<LoginResponse>> authenticate, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try { await SaveAsync(await authenticate()); _ = RetryLogoutsAsync(); }
        finally { gate.Release(); }
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    // Checks a sign-in or refresh response, saves it, then makes it the current session. Call inside the gate.
    private async Task SaveAsync(LoginResponse response)
    {
        if (TokenExpiry.Read(response.AccessToken) is not { } expiry || expiry <= clock.GetUtcNow()
            || string.IsNullOrWhiteSpace(response.User?.Id))
            throw new AuthException("The server returned an invalid sign-in response.");
        var newRefresh = string.IsNullOrWhiteSpace(response.RefreshToken) || response.RefreshExpiresAtUtc is not { } refreshExpiry
            ? null : new SavedRefresh(response.RefreshToken, refreshExpiry);
        try
        {
            await store.WriteAsync(response.AccessToken);
            // An empty value replaces a refresh token from an earlier sign-in.
            await store.WriteRefreshAsync(newRefresh?.ToString() ?? "");
        }
        catch (AuthException)
        {
            // Half-saved tokens would sign the user in with the wrong pair next time.
            try { await store.RemoveAsync(); } catch (AuthException) { }
            ClearSession();
            throw;
        }
        if (expiry <= clock.GetUtcNow())
        {
            await store.RemoveAsync();
            ClearSession();
            throw new AuthException("Your session expired while signing in. Please try again.");
        }
        SetSession(response.AccessToken, newRefresh, response.User, expiry);
    }

    private readonly SemaphoreSlim queueGate = new(1, 1);
    private readonly SemaphoreSlim sending = new(1, 1);

    public async Task SignOutAsync()
    {
        string? receipt = null;
        await gate.WaitAsync();
        try
        {
            if (refresh is { } current)
            {
                // A receipt can revoke a token but cannot sign anyone in.
                var bytes = System.Text.Encoding.UTF8.GetBytes(current.Token);
                receipt = "logout:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes));
            }
            await store.RemoveAsync();
            ClearSession();
        }
        finally { gate.Release(); }
        SessionChanged?.Invoke(this, EventArgs.Empty);
        if (receipt is null) return;
        try { await UpdateQueueAsync(add: receipt); }
        catch (AuthException)
        {
            // Storage unavailable: still attempt to notify the server immediately.
            _ = TryLogoutAsync(receipt);
            return;
        }
        _ = RetryLogoutsAsync();
    }

    private async Task<string[]> UpdateQueueAsync(string? add = null, string? remove = null)
    {
        await queueGate.WaitAsync();
        try
        {
            var pending = (await store.ReadPendingLogoutsAsync() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Where(item => item.StartsWith("logout:", StringComparison.Ordinal)).ToHashSet();
            if (add is not null) pending.Add(add);
            if (remove is not null) pending.Remove(remove);
            if (add is not null || remove is not null) await store.WritePendingLogoutsAsync(string.Join("\n", pending));
            return pending.ToArray();
        }
        finally { queueGate.Release(); }
    }

    private async Task<bool> TryLogoutAsync(string receipt)
    {
        try { await api.LogoutAsync(receipt); return true; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or AuthException) { return false; }
    }

    public async Task RetryLogoutsAsync()
    {
        await sending.WaitAsync();
        try
        {
            foreach (var receipt in await UpdateQueueAsync())
            {
                if (!await TryLogoutAsync(receipt)) break;
                await UpdateQueueAsync(remove: receipt);
            }
        }
        catch (AuthException) { /* Retry on resume or reconnect. */ }
        finally { sending.Release(); }
    }

    public async Task<string?> GetAccessTokenAsync()
    {
        var current = token;
        if (current is null) return null;
        var expiry = TokenExpiry.Read(current);
        if (expiry > clock.GetUtcNow().Add(RenewBefore)) return current;
        if (refresh is null)
        {
            if (expiry > clock.GetUtcNow()) return current;
            await InvalidateAsync(current);
            return null;
        }
        return await RenewAsync(current);
    }

    // Swaps the refresh token for new tokens. Only one renewal runs at a time; callers that waited get its result.
    private async Task<string?> RenewAsync(string stale)
    {
        var ended = false;
        await gate.WaitAsync();
        try
        {
            if (token != stale) return token;
            // Once the session has ended the request goes without a token, gets a 401, and the app returns to sign-in.
            if (refresh is not { } current || current.ExpiresAtUtc <= clock.GetUtcNow())
            {
                ended = true;
                await EndAsync();
                return null;
            }
            try
            {
                await SaveAsync(await api.RefreshAsync(current.Token));
                return token;
            }
            catch (UnauthorizedSessionException)
            {
                ended = true;
                await EndAsync();
                return null;
            }
            catch (AuthException) when (token is null)
            {
                // The new tokens couldn't be saved; SaveAsync has ended the session.
                ended = true;
                return null;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or AuthException)
            {
                // Offline in the last minute: the old token still works, and the next request tries again.
                if (TokenExpiry.Read(stale) > clock.GetUtcNow()) return stale;
                if (ex is HttpRequestException) throw;
                throw new HttpRequestException("Cannot reach Triply to renew your session.", ex);
            }
        }
        finally
        {
            gate.Release();
            if (ended) SessionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // Clears memory even when the secure storage can't be cleared.
    private async Task EndAsync()
    {
        try { await store.RemoveAsync(); }
        catch (AuthException) { }
        finally { ClearSession(); }
    }

    public async Task InvalidateAsync(string rejectedToken)
    {
        var changed = false;
        await gate.WaitAsync();
        try
        {
            // A late 401 from an old request must not clear a more recent login.
            if (token != rejectedToken) return;
            try { await store.RemoveAsync(); }
            finally { ClearSession(); changed = true; }
        }
        finally
        {
            gate.Release();
            if (changed) SessionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // The session lasts as long as the access token, or the refresh token when there is one.
    private static DateTimeOffset? EndOf(string accessToken, SavedRefresh? savedRefresh) =>
        savedRefresh?.ExpiresAtUtc ?? TokenExpiry.Read(accessToken);

    private void SetSession(string accessToken, SavedRefresh? savedRefresh, UserProfile profile, DateTimeOffset expiry)
    {
        token = accessToken;
        refresh = savedRefresh;
        User = profile;
        ScheduleEnd(accessToken, savedRefresh?.ExpiresAtUtc ?? expiry);
    }

    private void ScheduleEnd(string accessToken, DateTimeOffset end)
    {
        expiryTimer?.Dispose();
        var due = end - clock.GetUtcNow();
        if (due < TimeSpan.Zero) due = TimeSpan.Zero;
        var step = due > LongestTimer ? LongestTimer : due;
        expiryTimer = clock.CreateTimer(_ =>
        {
            if (step < due) { if (token == accessToken) ScheduleEnd(accessToken, end); }
            else _ = ExpireAsync(accessToken);
        }, null, step, Timeout.InfiniteTimeSpan);
    }

    private async Task ExpireAsync(string expiredToken)
    {
        try { await InvalidateAsync(expiredToken); }
        catch (AuthException) { /* Memory is cleared even when encrypted storage is unavailable. */ }
    }

    private void ClearSession()
    {
        token = null;
        refresh = null;
        User = null;
        expiryTimer?.Dispose();
        expiryTimer = null;
    }

    public void Dispose() => expiryTimer?.Dispose();

    // Saved as "<unix seconds>:<token>". Refresh tokens are base64url, so they never contain ':'.
    private sealed record SavedRefresh(string Token, DateTimeOffset ExpiresAtUtc)
    {
        public override string ToString() => $"{ExpiresAtUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}:{Token}";

        public static SavedRefresh? Parse(string? saved)
        {
            if (string.IsNullOrWhiteSpace(saved)) return null;
            var split = saved.IndexOf(':');
            if (split <= 0 || split == saved.Length - 1) return null;
            return long.TryParse(saved.AsSpan(0, split), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                && seconds is > 0 and < 253402300799
                ? new SavedRefresh(saved[(split + 1)..], DateTimeOffset.FromUnixTimeSeconds(seconds)) : null;
        }
    }
}
