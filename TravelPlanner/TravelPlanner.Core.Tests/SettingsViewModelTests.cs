using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

internal sealed class StubAccountApi : IAccountApi
{
    public AccountSettingsDto Settings { get; set; } = new("traveler@example.com", "Traveler", null);
    public Exception? Error { get; set; }
    public List<UpdateProfileRequest> Profiles { get; } = [];
    public List<ChangePasswordRequest> PasswordChanges { get; } = [];
    public List<string> Deletes { get; } = [];
    public LoginResponse NewSignIn { get; set; } = new("new-token", DateTimeOffset.UtcNow.AddHours(1), TestTokens.User, "new-refresh");

    public Task<AccountSettingsDto> GetAsync(CancellationToken cancellationToken = default) =>
        Error is null ? Task.FromResult(Settings) : Task.FromException<AccountSettingsDto>(Error);

    public Task<AccountSettingsDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        Profiles.Add(request);
        if (Error is not null) return Task.FromException<AccountSettingsDto>(Error);
        Settings = Settings with { DisplayName = request.DisplayName, PreferredCurrency = request.PreferredCurrency };
        return Task.FromResult(Settings);
    }

    public Task<LoginResponse> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        PasswordChanges.Add(request);
        return Error is null ? Task.FromResult(NewSignIn) : Task.FromException<LoginResponse>(Error);
    }

    public Task DeleteAccountAsync(string password, CancellationToken cancellationToken = default)
    {
        Deletes.Add(password);
        return Error is null ? Task.CompletedTask : Task.FromException(Error);
    }
}

public sealed class SettingsViewModelTests
{
    private readonly StubAccountApi api = new();
    private readonly StubSession session = new() { User = TestTokens.User, Token = "token" };
    private readonly StubNavigation navigation = new();
    private readonly StubDialogs dialogs = new();

    private async Task<SettingsViewModel> LoadedAsync()
    {
        var vm = new SettingsViewModel(api, session, navigation, dialogs);
        await vm.LoadCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task LoadingShowsTheEmailNameAndCurrency()
    {
        api.Settings = new AccountSettingsDto("ana@example.com", "Ana", "EUR");
        var vm = await LoadedAsync();
        Assert.True(vm.ShowForm);
        Assert.Equal("ana@example.com", vm.Email);
        Assert.Equal("Ana", vm.DisplayName);
        Assert.Equal("EUR", vm.SelectedCurrency?.Code);
        Assert.False(vm.HasProfileChanges);
        Assert.False(vm.SaveProfileCommand.CanExecute(null));
        Assert.Contains(vm.Currencies, c => c.Code == "LBP");
    }

    [Fact]
    public async Task ALoadErrorIsShownWithoutTheForm()
    {
        api.Error = new AccountApiException("Your settings couldn't be loaded. Please try again.");
        var vm = await LoadedAsync();
        Assert.False(vm.ShowForm);
        Assert.Equal("Your settings couldn't be loaded. Please try again.", vm.LoadError);
    }

    [Fact]
    public async Task SavingTheNameAndCurrencyUpdatesTheGreetingToo()
    {
        var vm = await LoadedAsync();
        vm.DisplayName = "  Ana Maria ";
        vm.SelectedCurrency = vm.Currencies.Single(c => c.Code == "LBP");
        Assert.True(vm.SaveProfileCommand.CanExecute(null));

        await vm.SaveProfileCommand.ExecuteAsync(null);

        var sent = Assert.Single(api.Profiles);
        Assert.Equal(("Ana Maria", "LBP"), (sent.DisplayName, sent.PreferredCurrency));
        Assert.Equal("Saved.", vm.ProfileMessage);
        Assert.False(vm.HasProfileChanges);
        Assert.Equal("Ana Maria", session.User!.DisplayName);
    }

    [Fact]
    public async Task AnEmptyNameIsNotSent()
    {
        var vm = await LoadedAsync();
        vm.DisplayName = "   ";
        await vm.SaveProfileCommand.ExecuteAsync(null);
        Assert.Empty(api.Profiles);
        Assert.Equal("Enter the name to show in the app.", vm.ProfileError);
    }

    [Fact]
    public async Task APasswordChangeKeepsThisDeviceSignedInWithTheNewTokens()
    {
        var vm = await LoadedAsync();
        vm.CurrentPassword = "old-password";
        vm.NewPassword = vm.ConfirmPassword = "new-password-1";

        await vm.ChangePasswordCommand.ExecuteAsync(null);

        var sent = Assert.Single(api.PasswordChanges);
        Assert.Equal(("old-password", "new-password-1"), (sent.CurrentPassword, sent.NewPassword));
        Assert.Equal(api.NewSignIn, Assert.Single(session.SignInsUsed));
        Assert.Equal("Password changed. Your other devices have been signed out.", vm.PasswordMessage);
        Assert.Equal(("", "", ""), (vm.CurrentPassword, vm.NewPassword, vm.ConfirmPassword));
    }

    [Theory]
    [InlineData("old-password", "short", "short", "Your new password needs at least 8 characters.")]
    [InlineData("old-password", "new-password-1", "new-password-2", "The new passwords don't match.")]
    [InlineData("same-password", "same-password", "same-password", "Choose a new password that is different from the current one.")]
    public async Task PasswordMistakesAreCaughtBeforeSending(string current, string next, string confirm, string error)
    {
        var vm = await LoadedAsync();
        vm.CurrentPassword = current;
        vm.NewPassword = next;
        vm.ConfirmPassword = confirm;
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Empty(api.PasswordChanges);
        Assert.Equal(error, vm.PasswordError);
    }

    [Fact]
    public async Task AWrongCurrentPasswordShowsTheServersMessage()
    {
        var vm = await LoadedAsync();
        api.Error = new AccountApiException("Your current password is incorrect.");
        vm.CurrentPassword = "wrong-password";
        vm.NewPassword = vm.ConfirmPassword = "new-password-1";
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Equal("Your current password is incorrect.", vm.PasswordError);
        Assert.Empty(session.SignInsUsed);
        Assert.Equal("wrong-password", vm.CurrentPassword);
    }

    [Fact]
    public async Task DeletingAsksForThePasswordThenConfirmsThenSignsOut()
    {
        var vm = await LoadedAsync();
        Assert.True(vm.ShowDeleteStart);
        vm.StartDeleteCommand.Execute(null);
        Assert.True(vm.IsDeleteConfirmationVisible);
        Assert.False(vm.DeleteAccountCommand.CanExecute(null));

        vm.DeletePassword = "my-password";
        await vm.DeleteAccountCommand.ExecuteAsync(null);

        var (title, message, accept, _) = Assert.Single(dialogs.Shown);
        Assert.Equal("Delete your account?", title);
        Assert.Contains("can't be undone", message);
        Assert.Equal("Delete account", accept);
        Assert.Equal("my-password", Assert.Single(api.Deletes));
        Assert.Equal(1, session.SignOutCalls);
    }

    [Fact]
    public async Task KeepingTheAccountInTheDialogDeletesNothing()
    {
        var vm = await LoadedAsync();
        vm.StartDeleteCommand.Execute(null);
        vm.DeletePassword = "my-password";
        dialogs.Answer = false;
        await vm.DeleteAccountCommand.ExecuteAsync(null);
        Assert.Empty(api.Deletes);
        Assert.Equal(0, session.SignOutCalls);
    }

    [Fact]
    public async Task AWrongPasswordKeepsTheUserSignedIn()
    {
        var vm = await LoadedAsync();
        vm.StartDeleteCommand.Execute(null);
        vm.DeletePassword = "wrong";
        api.Error = new AccountApiException("That password is incorrect.");
        await vm.DeleteAccountCommand.ExecuteAsync(null);
        Assert.Equal("That password is incorrect.", vm.DeleteError);
        Assert.Equal(0, session.SignOutCalls);
        Assert.True(vm.IsDeleteConfirmationVisible);
    }

    [Fact]
    public async Task CancellingHidesThePasswordBoxAndForgetsIt()
    {
        var vm = await LoadedAsync();
        vm.StartDeleteCommand.Execute(null);
        vm.DeletePassword = "my-password";
        vm.CancelDeleteCommand.Execute(null);
        Assert.False(vm.IsDeleteConfirmationVisible);
        Assert.Equal("", vm.DeletePassword);
    }

    [Fact]
    public async Task TheGearOnMyTripsOpensSettings()
    {
        var vm = new MyTripsViewModel(new StubTripsApi(), session, navigation, dialogs, TripTestData.Clock());
        await vm.OpenSettingsCommand.ExecuteAsync(null);
        Assert.Equal(1, navigation.SettingsCalls);
    }
}

public sealed class AccountApiTests
{
    private static HttpClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new StubHttpHandler(send)) { BaseAddress = new Uri("https://api.example/") };

    [Fact]
    public async Task DeleteSendsThePasswordInTheBody()
    {
        string? body = null;
        using var client = Client(async request =>
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Equal("/api/account", request.RequestUri!.PathAndQuery);
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        await new AccountApi(client).DeleteAccountAsync("secret-1");
        Assert.Equal("{\"password\":\"secret-1\"}", body);
    }

    [Fact]
    public async Task TheServersMessageExplainsAFailure()
    {
        using var client = Client(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"message\":\"Your current password is incorrect.\"}", Encoding.UTF8, "application/json")
        }));
        var error = await Assert.ThrowsAsync<AccountApiException>(() => new AccountApi(client)
            .ChangePasswordAsync(new ChangePasswordRequest { CurrentPassword = "a", NewPassword = "b" }));
        Assert.Equal("Your current password is incorrect.", error.Message);
    }

    [Fact]
    public async Task AValidationProblemIsReadToo()
    {
        using var client = Client(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"errors\":{\"PreferredCurrency\":[\"Choose one of the listed currencies.\"]}}", Encoding.UTF8, "application/json")
        }));
        var error = await Assert.ThrowsAsync<AccountApiException>(() => new AccountApi(client)
            .UpdateProfileAsync(new UpdateProfileRequest { DisplayName = "Ana", PreferredCurrency = "XYZ" }));
        Assert.Equal("Choose one of the listed currencies.", error.Message);
    }

    [Fact]
    public async Task A401EndsTheSession()
    {
        using var client = Client(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        await Assert.ThrowsAsync<UnauthorizedSessionException>(() => new AccountApi(client).GetAsync());
    }
}

public sealed class SessionUpdateTests
{
    [Fact]
    public async Task APasswordChangeSignInReplacesTheSavedTokens()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var store = new MemoryTokenStore();
        var auth = new StubAuthApi();
        var expiry = clock.GetUtcNow().AddHours(1);
        auth.Response = new LoginResponse(TestTokens.Create(expiry, "first"), expiry, TestTokens.User);
        using var session = new SessionService(auth, store, clock);
        await session.SignInAsync(new LoginRequest { Email = TestTokens.User.Email, Password = "password" });

        var renewed = new LoginResponse(TestTokens.Create(expiry, "second"), expiry, TestTokens.User, "refresh-2", expiry.AddDays(30));
        await session.UseSignInAsync(renewed);

        Assert.Equal(renewed.AccessToken, store.Token);
        Assert.Equal(renewed.AccessToken, await session.GetAccessTokenAsync());
        Assert.True(session.IsAuthenticated);
    }

    [Fact]
    public async Task ANewNameShowsRightAwayButOnlyForTheSignedInUser()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var auth = new StubAuthApi();
        var expiry = clock.GetUtcNow().AddHours(1);
        auth.Response = new LoginResponse(TestTokens.Create(expiry), expiry, TestTokens.User);
        using var session = new SessionService(auth, new MemoryTokenStore(), clock);
        session.UpdateUser(TestTokens.User with { DisplayName = "Nobody" });
        Assert.Null(session.User);

        await session.SignInAsync(new LoginRequest { Email = TestTokens.User.Email, Password = "password" });
        session.UpdateUser(TestTokens.User with { DisplayName = "Ana Maria" });
        Assert.Equal("Ana Maria", session.User!.DisplayName);
        session.UpdateUser(new UserProfile("someone-else", "x@example.com", "X"));
        Assert.Equal("Ana Maria", session.User!.DisplayName);
    }
}
