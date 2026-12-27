using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Auth;

// Signs users in: a short-lived access token (JWT) for API calls, and a refresh token that keeps the device signed in
// for Jwt:RefreshDays. Each refresh token works once: using it revokes it and returns a new pair.
public sealed class JwtTokenService(IOptions<JwtOptions> options, TimeProvider clock, AppDbContext database)
{
    // Two requests from the same device can race to refresh with the same token. Within this window the loser just gets
    // a 401; after it, a used token coming back is treated as stolen and every sign-in of that user is ended.
    public static readonly TimeSpan ReuseGrace = TimeSpan.FromSeconds(30);

    // All paths that create tokens take the user row before touching refresh rows.
    // Identity updates this same row when resetting a password.
    private Task<ApplicationUser?> LockUserAsync(string id, CancellationToken cancellationToken) =>
        database.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\" = {id} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    public async Task<LoginResponse?> IssueForSignInAsync(ApplicationUser checkedUser, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var current = await LockUserAsync(checkedUser.Id, cancellationToken);
        if (current is null || current.SecurityStamp != checkedUser.SecurityStamp) return null;
        var issued = await IssueAsync(current, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return issued;
    }

    internal async Task<LoginResponse> IssueAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var refresh = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var refreshExpires = now.AddDays(settings.RefreshDays);
        // Old, unusable tokens of this user are removed as new ones are made, so the table doesn't grow forever.
        var stale = now.UtcDateTime.AddDays(-1);
        await database.RefreshTokens.Where(r => r.UserId == user.Id && (r.ExpiresAtUtc < stale || r.RevokedAtUtc < stale))
            .ExecuteDeleteAsync(cancellationToken);
        database.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, TokenHash = Hash(refresh), CreatedAtUtc = now.UtcDateTime, ExpiresAtUtc = refreshExpires.UtcDateTime
        });
        await database.SaveChangesAsync(cancellationToken);
        return CreateAccess(user) with { RefreshToken = refresh, RefreshExpiresAtUtc = refreshExpires };
    }

    public enum RefreshOutcome { Refreshed, Invalid, Reused }

    // Exchanges a refresh token for a new pair. The user must still be allowed to sign in.
    public async Task<(RefreshOutcome Outcome, LoginResponse? Tokens)> RefreshAsync(string refreshToken,
        Func<ApplicationUser, Task<bool>> canSignIn, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 200) return (RefreshOutcome.Invalid, null);
        var hash = Hash(refreshToken);
        var userId = await database.RefreshTokens.Where(r => r.TokenHash == hash)
            .Select(r => r.UserId).SingleOrDefaultAsync(cancellationToken);
        if (userId is null) return (RefreshOutcome.Invalid, null);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var user = await LockUserAsync(userId, cancellationToken);
        if (user is null) return (RefreshOutcome.Invalid, null);
        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await database.RefreshTokens.AsNoTracking()
            .SingleOrDefaultAsync(r => r.TokenHash == hash, cancellationToken);
        if (stored is null) return (RefreshOutcome.Invalid, null);
        if (stored.RevokedAtUtc is { } revoked)
        {
            if (now - revoked <= ReuseGrace) return (RefreshOutcome.Invalid, null);
            await RevokeAllAsync(stored.UserId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (RefreshOutcome.Reused, null);
        }
        if (stored.ExpiresAtUtc <= now || !await canSignIn(user)) return (RefreshOutcome.Invalid, null);
        // Only one request can use the token, even if two arrive at once.
        var claimed = await database.RefreshTokens.Where(r => r.Id == stored.Id && r.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAtUtc, now), cancellationToken);
        if (claimed == 0) return (RefreshOutcome.Invalid, null);
        var issued = await IssueAsync(user, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (RefreshOutcome.Refreshed, issued);
    }

    // Sign-out: the token stops working. Unknown tokens are ignored.
    public Task RevokeAsync(string refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 200) return Task.CompletedTask;
        // Offline sign-out queues only a revocation fingerprint, never a reusable credential.
        var hash = refreshToken.StartsWith("logout:", StringComparison.Ordinal) ? refreshToken[7..] : Hash(refreshToken);
        var now = clock.GetUtcNow().UtcDateTime;
        return database.RefreshTokens.Where(r => r.TokenHash == hash && r.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAtUtc, now), cancellationToken);
    }

    // Ends every sign-in of the user (a new password, or a stolen token).
    public Task RevokeAllAsync(string userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return database.RefreshTokens.Where(r => r.UserId == userId && r.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAtUtc, now), cancellationToken);
    }

    private LoginResponse CreateAccess(ApplicationUser user)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(settings.ExpiryMinutes);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id),
            new Claim("session_version", Hash(user.SecurityStamp!)),
            new Claim(JwtRegisteredClaimNames.Email, user.Email ?? ""),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
        };
        var token = new JwtSecurityToken(settings.Issuer, settings.Audience, claims,
            now.UtcDateTime, expires.UtcDateTime,
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SigningKey)), SecurityAlgorithms.HmacSha256));
        return new LoginResponse(new JwtSecurityTokenHandler().WriteToken(token), expires,
            new UserProfile(user.Id, user.Email ?? "", user.DisplayName));
    }

    public static async Task ValidateSessionAsync(Microsoft.AspNetCore.Authentication.JwtBearer.TokenValidatedContext context)
    {
        var id = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub);
        var version = context.Principal?.FindFirstValue("session_version");
        if (id is null || version is null) { context.Fail("Session expired."); return; }
        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var stamp = await db.Users.Where(u => u.Id == id).Select(u => u.SecurityStamp)
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
        if (stamp is null || version != Hash(stamp)) context.Fail("Session expired.");
    }

    private static string Hash(string token) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
