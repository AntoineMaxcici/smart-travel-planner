using Microsoft.Extensions.Time.Testing;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.Tests;

// The access token lasts an hour; the refresh token keeps the user signed in after that.
public sealed class StaySignedInTests
{
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly MemoryTokenStore store = new();
    private readonly StubAuthApi api = new();
    private int issued;
    private LoginRequest Request => new() { Email = TestTokens.User.Email, Password = "password" };

    private LoginResponse Tokens()
    {
        issued++;
        var expiry = clock.GetUtcNow().AddHours(1);
        return new LoginResponse(TestTokens.Create(expiry, $"access-{issued}"), expiry, TestTokens.User,
            $"refresh-{issued}", clock.GetUtcNow().AddDays(30));
    }

    private SessionService Create()
    {
        api.Response = Tokens();
        api.OnRefresh = _ => Task.FromResult(Tokens());
        return new SessionService(api, store, clock);
    }

    [Fact]
    public async Task SigningInSavesTheRefreshTokenWithItsEnd()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        Assert.Equal($"{clock.GetUtcNow().AddDays(30).ToUnixTimeSeconds()}:refresh-1", store.Refresh);
    }

    [Fact]
    public async Task AnExpiringTokenIsRenewedQuietlyAndTheUserStaysSignedIn()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        var events = 0;
        session.SessionChanged += (_, _) => events++;
        var first = await session.GetAccessTokenAsync();
        Assert.Empty(api.RefreshCalls);

        clock.Advance(TimeSpan.FromMinutes(59.5));
        var renewed = await session.GetAccessTokenAsync();
        Assert.Equal(["refresh-1"], api.RefreshCalls);
        Assert.NotEqual(first, renewed);
        Assert.Equal(renewed, store.Token);
        Assert.EndsWith(":refresh-2", store.Refresh);

        // Hours later the user is still signed in; nothing sent them back to the sign-in page.
        clock.Advance(TimeSpan.FromHours(5));
        Assert.True(session.IsAuthenticated);
        Assert.NotNull(await session.GetAccessTokenAsync());
        Assert.Equal(["refresh-1", "refresh-2"], api.RefreshCalls);
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task RequestsAtTheSameTimeRenewOnlyOnce()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        clock.Advance(TimeSpan.FromHours(2));
        var release = new TaskCompletionSource();
        api.OnRefresh = async _ => { await release.Task; return Tokens(); };
        var calls = Enumerable.Range(0, 3).Select(_ => session.GetAccessTokenAsync()).ToList();
        release.SetResult();
        var tokens = await Task.WhenAll(calls);
        Assert.Single(api.RefreshCalls);
        Assert.Single(tokens.Distinct());
        Assert.NotNull(tokens[0]);
    }

    [Fact]
    public async Task OpeningTheAppAfterTheHourRenewsWithoutThePassword()
    {
        using (var first = Create()) await first.SignInAsync(Request);
        clock.Advance(TimeSpan.FromDays(3));
        using var session = new SessionService(api, store, clock);
        await session.InitializeAsync();
        Assert.True(session.IsAuthenticated);
        Assert.Equal(["refresh-1"], api.RefreshCalls);
        Assert.Equal(0, api.ProfileCalls);
        Assert.Equal(store.Token, await session.GetAccessTokenAsync());
    }

    [Fact]
    public async Task OpeningTheAppOfflineKeepsTheSavedSessionForLater()
    {
        using (var first = Create()) await first.SignInAsync(Request);
        clock.Advance(TimeSpan.FromDays(3));
        var saved = (store.Token, store.Refresh);
        api.OnRefresh = _ => Task.FromException<LoginResponse>(new HttpRequestException());
        using var session = new SessionService(api, store, clock);
        await Assert.ThrowsAsync<HttpRequestException>(() => session.InitializeAsync());
        Assert.False(session.IsAuthenticated);
        Assert.Equal(saved, (store.Token, store.Refresh));
    }

    [Fact]
    public async Task AnEndedSessionOnTheServerSignsTheUserOut()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        var events = 0;
        session.SessionChanged += (_, _) => events++;
        clock.Advance(TimeSpan.FromHours(2));
        api.OnRefresh = _ => Task.FromException<LoginResponse>(new UnauthorizedSessionException());
        Assert.Null(await session.GetAccessTokenAsync());
        Assert.False(session.IsAuthenticated);
        Assert.Null(store.Token);
        Assert.Null(store.Refresh);
        Assert.Equal(1, events);
    }

    [Fact]
    public async Task ServerTroubleInTheLastMinuteKeepsTheCurrentToken()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        var current = await session.GetAccessTokenAsync();
        clock.Advance(TimeSpan.FromMinutes(59.5));
        api.OnRefresh = _ => Task.FromException<LoginResponse>(new HttpRequestException());
        Assert.Equal(current, await session.GetAccessTokenAsync());
        clock.Advance(TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<HttpRequestException>(() => session.GetAccessTokenAsync());
        api.OnRefresh = _ => Task.FromException<LoginResponse>(new AuthException("Your session could not be renewed."));
        await Assert.ThrowsAsync<HttpRequestException>(() => session.GetAccessTokenAsync());
        // Still signed in: the next request tries again once the connection is back.
        Assert.True(session.IsAuthenticated);
        api.OnRefresh = _ => Task.FromResult(Tokens());
        Assert.NotNull(await session.GetAccessTokenAsync());
    }

    [Fact]
    public async Task TheSessionEndsWhenTheRefreshTokenRunsOut()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.SessionChanged += (_, _) => { if (!session.IsAuthenticated) ended.TrySetResult(); };
        clock.Advance(TimeSpan.FromHours(2));
        Assert.True(session.IsAuthenticated);
        clock.Advance(TimeSpan.FromDays(30));
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Null(store.Token);
        Assert.Empty(api.RefreshCalls);
    }

    [Fact]
    public async Task SigningOutEndsTheRefreshTokenOnTheServer()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        await session.SignOutAsync();
        Assert.StartsWith("logout:", Assert.Single(api.LogoutCalls));
        Assert.Empty(store.Pending!);
        Assert.Null(store.Refresh);
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task OfflineSignOutRetriesAfterRestartWithoutKeepingTheCredential()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        api.Offline = true;
        await session.SignOutAsync();
        Assert.Null(store.Token);
        Assert.Null(store.Refresh);
        Assert.False(session.IsAuthenticated);
        var pending = Assert.Single(api.LogoutCalls);
        Assert.Equal(pending, store.Pending);
        Assert.DoesNotContain("refresh-1", pending);
        api.Offline = false;
        using var restarted = Create();
        await restarted.InitializeAsync();
        await restarted.RetryLogoutsAsync();
        Assert.Equal([pending, pending], api.LogoutCalls);
        Assert.Empty(store.Pending!);
    }

    [Fact]
    public async Task NewTokensThatCannotBeSavedEndTheSession()
    {
        using var session = Create();
        await session.SignInAsync(Request);
        clock.Advance(TimeSpan.FromHours(2));
        store.WriteError = new AuthException("Storage unavailable.");
        Assert.Null(await session.GetAccessTokenAsync());
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task AnOlderServerWithoutRefreshTokensClearsAnOldOne()
    {
        using var session = Create();
        store.Refresh = "123:left-from-before";
        api.Response = api.Response with { RefreshToken = null, RefreshExpiresAtUtc = null };
        await session.SignInAsync(Request);
        Assert.Equal("", store.Refresh);
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Null(await session.GetAccessTokenAsync());
        Assert.Empty(api.RefreshCalls);
    }
}
