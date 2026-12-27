using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelPlanner.Api.Auth;
using TravelPlanner.Api.Controllers;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

public sealed class RefreshTokenTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private async Task<string> NewUserAsync()
    {
        var email = $"refresh-{Guid.NewGuid():N}@example.com";
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var result = await users.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, AuthApiFactory.Password);
        Assert.True(result.Succeeded);
        return email;
    }

    private async Task<LoginResponse> LoginAsync(string email)
    {
        using var response = await factory.Client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = AuthApiFactory.Password });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    private async Task<(HttpStatusCode Status, LoginResponse? Tokens, string Body)> RefreshAsync(string? token)
    {
        using var response = await factory.Client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(token!));
        var body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<LoginResponse>() : null, body);
    }

    private async Task UpdateTokensAsync(string email, Func<IQueryable<TravelPlanner.Api.Data.Entities.RefreshToken>, Task> change)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await change(database.RefreshTokens.Where(r => r.User.Email == email));
    }

    [Fact]
    public async Task SigningInGivesARefreshTokenThatWorksOnceAndIsStoredOnlyAsAHash()
    {
        var email = await NewUserAsync();
        var before = DateTimeOffset.UtcNow;
        var login = await LoginAsync(email);
        Assert.False(string.IsNullOrWhiteSpace(login.RefreshToken));
        Assert.InRange(login.RefreshExpiresAtUtc!.Value, before.AddDays(30).AddMinutes(-1), before.AddDays(30).AddMinutes(1));
        using (var scope = factory.Services.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens.AsNoTracking()
                .Where(r => r.User.Email == email).ToListAsync();
            Assert.DoesNotContain(stored, r => r.TokenHash.Contains(login.RefreshToken!));
            Assert.Single(stored);
        }

        var (status, refreshed, _) = await RefreshAsync(login.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEqual(login.RefreshToken, refreshed!.RefreshToken);
        Assert.Equal(login.User.Id, refreshed.User.Id);
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        using (var profile = await factory.Client.SendAsync(me)) Assert.Equal(HttpStatusCode.OK, profile.StatusCode);

        // The used token no longer works. Within a few seconds that's a race between two requests, not theft,
        // so the new token keeps working.
        var (again, _, body) = await RefreshAsync(login.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, again);
        Assert.Contains(AuthController.SessionEndedMessage, body);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(refreshed.RefreshToken)).Status);
    }

    [Fact]
    public async Task AUsedTokenComingBackLaterEndsEverySignInOfThatUser()
    {
        var email = await NewUserAsync();
        var stolen = (await LoginAsync(email)).RefreshToken;
        var otherDevice = (await LoginAsync(email)).RefreshToken;
        var current = (await RefreshAsync(stolen)).Tokens!.RefreshToken;
        await UpdateTokensAsync(email, tokens => tokens.Where(r => r.RevokedAtUtc != null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAtUtc, DateTime.UtcNow - JwtTokenService.ReuseGrace - TimeSpan.FromMinutes(1))));

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(stolen)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(current)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(otherDevice)).Status);
        // Signing in with the password still works.
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync((await LoginAsync(email)).RefreshToken)).Status);
    }

    [Fact]
    public async Task ExpiredUnknownAndSignedOutTokensDoNotWork()
    {
        var email = await NewUserAsync();
        var expired = (await LoginAsync(email)).RefreshToken;
        await UpdateTokensAsync(email, tokens => tokens.ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(expired)).Status);

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync("not-a-real-token")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(new string('a', 500))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(null)).Status);

        var signedOut = (await LoginAsync(email)).RefreshToken;
        using (var logout = await factory.Client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(signedOut!)))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(signedOut)).Status);
        using (var unknown = await factory.Client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest("unknown")))
            Assert.Equal(HttpStatusCode.NoContent, unknown.StatusCode);
    }

    [Fact]
    public async Task SignOutFingerprintCanOnlyRevoke()
    {
        var login = await LoginAsync(await NewUserAsync());
        var receipt = "logout:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(login.RefreshToken!)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(receipt)).Status);
        using var response = await factory.Client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(receipt));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(login.RefreshToken)).Status);
    }

    [Fact]
    public async Task ConcurrentRefreshIssuesExactlyOneReplacement()
    {
        var login = await LoginAsync(await NewUserAsync());
        var results = await Task.WhenAll(RefreshAsync(login.RefreshToken), RefreshAsync(login.RefreshToken));
        var winner = Assert.Single(results, r => r.Status == HttpStatusCode.OK);
        Assert.Single(results, r => r.Status == HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(winner.Tokens!.RefreshToken)).Status);
    }

    [Fact]
    public async Task FailedReplacementRollsBackTheClaim()
    {
        var email = await NewUserAsync();
        var login = await LoginAsync(email);
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<JwtTokenService>();
        // Force replacement SaveChanges to violate the unique token index.
        var duplicate = await database.RefreshTokens.AsNoTracking().SingleAsync(r => r.User.Email == email);
        duplicate.Id = 0;
        database.RefreshTokens.Add(duplicate);
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            service.RefreshAsync(login.RefreshToken!, _ => Task.FromResult(true), CancellationToken.None));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(login.RefreshToken)).Status);
    }

    [Fact]
    public async Task ALockedOutAccountCannotStaySignedIn()
    {
        var email = await NewUserAsync();
        var token = (await LoginAsync(email)).RefreshToken;
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(email))!, DateTimeOffset.UtcNow.AddMinutes(5));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(token)).Status);
    }
}
