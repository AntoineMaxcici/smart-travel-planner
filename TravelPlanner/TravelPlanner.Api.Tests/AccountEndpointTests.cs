using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

// Settings: name and currency, change password, delete account (api/account).
public sealed class AccountEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const string NewPassword = "Another-Passw0rd!";
    private static readonly DateOnly Start = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(1);

    // A fresh confirmed user for each test, so changing or deleting one never affects another test.
    private async Task<(string Email, HttpClient Client, LoginResponse Tokens)> NewUserAsync(string name = "Ana Silva")
    {
        var email = $"account-{Guid.NewGuid():N}@example.com";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var created = await users.CreateAsync(
                new ApplicationUser { UserName = email, Email = email, DisplayName = name, EmailConfirmed = true }, AuthApiFactory.Password);
            Assert.True(created.Succeeded);
        }
        var tokens = await LoginAsync(email, AuthApiFactory.Password);
        Assert.NotNull(tokens);
        return (email, Authorized(tokens!.AccessToken), tokens);
    }

    private HttpClient Authorized(string accessToken)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private async Task<LoginResponse?> LoginAsync(string email, string password)
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = password });
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<LoginResponse>() : null;
    }

    private static async Task<HttpResponseMessage> DeleteAccountAsync(HttpClient client, string password) =>
        await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/account")
        {
            Content = JsonContent.Create(new DeleteAccountRequest { Password = password })
        });

    private static async Task<string> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiError>())!.Message;

    [Fact]
    public async Task SettingsShowTheEmailNameAndCurrency()
    {
        var (email, client, _) = await NewUserAsync();
        using (client)
        {
            var settings = await client.GetFromJsonAsync<AccountSettingsDto>("/api/account");
            Assert.Equal(new AccountSettingsDto(email, "Ana Silva", null), settings);
        }
    }

    [Fact]
    public async Task EveryEndpointNeedsASignedInUser()
    {
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { DisplayName = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/account/change-password",
            new ChangePasswordRequest { CurrentPassword = "a", NewPassword = NewPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DeleteAccountAsync(anonymous, "x")).StatusCode);
    }

    [Fact]
    public async Task TheNameAndPreferredCurrencyAreSaved()
    {
        var (email, client, _) = await NewUserAsync();
        using (client)
        {
            using var response = await client.PutAsJsonAsync("/api/account/profile",
                new UpdateProfileRequest { DisplayName = "  Ana Maria  ", PreferredCurrency = "LBP" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new AccountSettingsDto(email, "Ana Maria", "LBP"), await response.Content.ReadFromJsonAsync<AccountSettingsDto>());
            Assert.Equal(new AccountSettingsDto(email, "Ana Maria", "LBP"), await client.GetFromJsonAsync<AccountSettingsDto>("/api/account"));

            // The next sign-in carries the new name.
            Assert.Equal("Ana Maria", (await LoginAsync(email, AuthApiFactory.Password))!.User.DisplayName);

            // Clearing the currency.
            using var cleared = await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { DisplayName = "Ana Maria" });
            Assert.Null((await cleared.Content.ReadFromJsonAsync<AccountSettingsDto>())!.PreferredCurrency);
        }
    }

    [Theory]
    [InlineData("Ana", "XYZ")]
    [InlineData("Ana", "usd")]
    [InlineData(" ", "EUR")]
    [InlineData("", null)]
    public async Task InvalidProfilesReturn400(string name, string? currency)
    {
        var (_, client, _) = await NewUserAsync();
        using (client)
        {
            using var response = await client.PutAsJsonAsync("/api/account/profile",
                new UpdateProfileRequest { DisplayName = name, PreferredCurrency = currency });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("Ana Silva", (await client.GetFromJsonAsync<AccountSettingsDto>("/api/account"))!.DisplayName);
        }
    }

    [Fact]
    public async Task ANameLongerThan100CharactersReturns400()
    {
        var (_, client, _) = await NewUserAsync();
        using (client)
        {
            using var response = await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { DisplayName = new string('a', 101) });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task AWrongCurrentPasswordChangesNothing()
    {
        var (email, client, _) = await NewUserAsync();
        using (client)
        {
            using var response = await client.PostAsJsonAsync("/api/account/change-password",
                new ChangePasswordRequest { CurrentPassword = "Wrong-Passw0rd!", NewPassword = NewPassword });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("Your current password is incorrect.", await ErrorAsync(response));
            Assert.NotNull(await LoginAsync(email, AuthApiFactory.Password));
            Assert.Null(await LoginAsync(email, NewPassword));
        }
    }

    [Fact]
    public async Task ChangingThePasswordSignsOtherDevicesOutAndKeepsThisOneSignedIn()
    {
        var (email, client, first) = await NewUserAsync();
        var otherDevice = await LoginAsync(email, AuthApiFactory.Password);
        using (client)
        {
            using var response = await client.PostAsJsonAsync("/api/account/change-password",
                new ChangePasswordRequest { CurrentPassword = AuthApiFactory.Password, NewPassword = NewPassword });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var renewed = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
            Assert.False(string.IsNullOrEmpty(renewed.RefreshToken));

            Assert.Null(await LoginAsync(email, AuthApiFactory.Password));
            Assert.NotNull(await LoginAsync(email, NewPassword));

            // The old access token stops working; the new one works.
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/account")).StatusCode);
            using var renewedClient = Authorized(renewed.AccessToken);
            Assert.Equal(HttpStatusCode.OK, (await renewedClient.GetAsync("/api/account")).StatusCode);

            // Refresh tokens from before can't sign anyone back in.
            using var anonymous = factory.CreateClient();
            foreach (var old in new[] { first.RefreshToken, otherDevice!.RefreshToken })
            {
                using var refresh = await anonymous.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(old!));
                Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
            }
            using var fresh = await anonymous.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(renewed.RefreshToken!));
            Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        }
    }

    [Fact]
    public async Task RepeatedWrongCurrentPasswordsLockTheAccountToo()
    {
        var (email, client, _) = await NewUserAsync();
        using (client)
        {
            var wrong = new ChangePasswordRequest { CurrentPassword = "Wrong-Passw0rd!", NewPassword = NewPassword };
            for (var attempt = 0; attempt < 5; attempt++)
            {
                using var guess = await client.PostAsJsonAsync("/api/account/change-password", wrong);
                Assert.Equal(HttpStatusCode.BadRequest, guess.StatusCode);
            }

            // The five failures were saved: even the right password is refused now, here and on Delete account.
            using var locked = await client.PostAsJsonAsync("/api/account/change-password",
                new ChangePasswordRequest { CurrentPassword = AuthApiFactory.Password, NewPassword = NewPassword });
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            using var delete = await DeleteAccountAsync(client, AuthApiFactory.Password);
            Assert.Equal(HttpStatusCode.TooManyRequests, delete.StatusCode);
            Assert.Null(await LoginAsync(email, NewPassword));
            using (var scope = factory.Services.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                Assert.True(await users.IsLockedOutAsync((await users.FindByEmailAsync(email))!));
            }
        }
    }

    [Fact]
    public async Task AFailedAttemptIsSavedAndASuccessResetsTheCount()
    {
        var (email, client, _) = await NewUserAsync();
        using (client)
        {
            using var guess = await client.PostAsJsonAsync("/api/account/change-password",
                new ChangePasswordRequest { CurrentPassword = "Wrong-Passw0rd!", NewPassword = NewPassword });
            Assert.Equal(HttpStatusCode.BadRequest, guess.StatusCode);
            Assert.Equal(1, await FailedCountAsync(email));

            using var changed = await client.PostAsJsonAsync("/api/account/change-password",
                new ChangePasswordRequest { CurrentPassword = AuthApiFactory.Password, NewPassword = NewPassword });
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            Assert.Equal(0, await FailedCountAsync(email));
        }
    }

    private async Task<int> FailedCountAsync(string email)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetAccessFailedCountAsync((await users.FindByEmailAsync(email))!);
    }

    [Theory]
    [InlineData("short1!")]
    [InlineData(AuthApiFactory.Password)]
    public async Task ATooShortOrUnchangedNewPasswordReturns400(string newPassword)
    {
        var (email, client, _) = await NewUserAsync();
        using (client)
        {
            using var response = await client.PostAsJsonAsync("/api/account/change-password",
                new ChangePasswordRequest { CurrentPassword = AuthApiFactory.Password, NewPassword = newPassword });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.NotNull(await LoginAsync(email, AuthApiFactory.Password));
        }
    }

    [Fact]
    public async Task AWrongPasswordDoesNotDeleteTheAccount()
    {
        var (email, client, _) = await NewUserAsync();
        using (client)
        {
            using var response = await DeleteAccountAsync(client, "Wrong-Passw0rd!");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("That password is incorrect.", await ErrorAsync(response));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/account")).StatusCode);
            Assert.NotNull(await LoginAsync(email, AuthApiFactory.Password));
        }
    }

    [Fact]
    public async Task RepeatedWrongPasswordsLockTheAccountForAFewMinutes()
    {
        var (_, client, _) = await NewUserAsync();
        using (client)
        {
            for (var attempt = 0; attempt < 5; attempt++)
                Assert.Equal(HttpStatusCode.BadRequest, (await DeleteAccountAsync(client, "Wrong-Passw0rd!")).StatusCode);
            using var locked = await DeleteAccountAsync(client, AuthApiFactory.Password);
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/account")).StatusCode);
        }
    }

    [Fact]
    public async Task DeletingTheAccountRemovesItsTripsInterestsAndSignInsButNobodyElses()
    {
        var (email, client, tokens) = await NewUserAsync();
        var (otherEmail, other, _) = await NewUserAsync("Other");
        using (client)
        using (other)
        {
            var trip = new TripRequest
            {
                DestinationName = "Lisbon", StartDate = Start, EndDate = Start.AddDays(2), BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1]
            };
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/trips", trip)).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/trips", trip with { DestinationName = "Porto" })).StatusCode);
            using var interest = await client.PostAsJsonAsync("/api/interests", new InterestRequest { Name = "Fado nights" });
            Assert.True(interest.IsSuccessStatusCode);
            using var othersTrip = await other.PostAsJsonAsync("/api/trips", trip with { DestinationName = "Rome" });
            var othersTripId = (await othersTrip.Content.ReadFromJsonAsync<TripDetailDto>())!.Id;
            using var othersInterest = await other.PostAsJsonAsync("/api/interests", new InterestRequest { Name = "Fado nights" });
            Assert.True(othersInterest.IsSuccessStatusCode);

            string userId;
            using (var scope = factory.Services.CreateScope())
                userId = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!.Id;

            using var response = await DeleteAccountAsync(client, AuthApiFactory.Password);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.False(await database.Users.AnyAsync(u => u.Id == userId));
                Assert.False(await database.Trips.AnyAsync(t => t.UserId == userId));
                Assert.False(await database.Interests.AnyAsync(i => i.OwnerUserId == userId));
                Assert.False(await database.RefreshTokens.AnyAsync(r => r.UserId == userId));
                // The app's shared interests stay.
                Assert.True(await database.Interests.AnyAsync(i => i.Id == 1 && i.OwnerUserId == null));
            }

            // The deleted user is signed out everywhere and can't sign in again.
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/trips")).StatusCode);
            Assert.Null(await LoginAsync(email, AuthApiFactory.Password));
            using var anonymous = factory.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await anonymous.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(tokens.RefreshToken!))).StatusCode);

            // The other user still has everything.
            Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/trips/{othersTripId}")).StatusCode);
            var theirInterests = await other.GetFromJsonAsync<List<InterestDto>>("/api/interests");
            Assert.Contains(theirInterests!, i => i.Name == "Fado nights");
            Assert.NotNull(await LoginAsync(otherEmail, AuthApiFactory.Password));
        }
    }
}
