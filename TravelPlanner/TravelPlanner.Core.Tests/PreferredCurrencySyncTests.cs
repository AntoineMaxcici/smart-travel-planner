using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

// The trip page converts prices into the currency this device keeps; it follows the signed-in account's choice,
// so on a shared trip each traveller sees their own currency.
public sealed class PreferredCurrencySyncTests
{
    private readonly StubAccountApi account = new();
    private readonly MemoryPreferences preferences = new();
    private readonly StubSession session = new() { User = TestTokens.User, Token = "token" };

    [Fact]
    public async Task MyTripsTakesTheAccountsCurrencyOntoTheDevice()
    {
        account.Settings = new AccountSettingsDto("ricardo@example.com", "Ricardo", "LBP");
        var vm = new MyTripsViewModel(new StubTripsApi(), session, new StubNavigation(), new StubDialogs(), TripTestData.Clock(),
            account: account, preferences: preferences);

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal("LBP", preferences.PreferredCurrency());
    }

    [Fact]
    public async Task AnAccountWithoutACurrencyGoesBackToTheDefault()
    {
        preferences.SetPreferredCurrency("LBP"); // left by the previous account on this device
        account.Settings = new AccountSettingsDto("antoine@example.com", "Antoine", null);
        var vm = new MyTripsViewModel(new StubTripsApi(), session, new StubNavigation(), new StubDialogs(), TripTestData.Clock(),
            account: account, preferences: preferences);

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(CurrencyPreferences.DefaultCurrency, preferences.PreferredCurrency());
    }

    [Fact]
    public async Task AnOfflineAccountLeavesTheDevicesCurrencyAlone()
    {
        preferences.SetPreferredCurrency("EUR");
        account.Error = new HttpRequestException("offline");
        var vm = new MyTripsViewModel(new StubTripsApi(), session, new StubNavigation(), new StubDialogs(), TripTestData.Clock(),
            account: account, preferences: preferences);

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal("EUR", preferences.PreferredCurrency());
    }

    [Fact]
    public async Task SavingSettingsUpdatesTheDevicesCurrency()
    {
        var vm = new SettingsViewModel(account, session, new StubNavigation(), new StubDialogs(), preferences);
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedCurrency = vm.Currencies.First(c => c.Code == "LBP");

        await vm.SaveProfileCommand.ExecuteAsync(null);

        Assert.Equal("LBP", preferences.PreferredCurrency());
    }
}
