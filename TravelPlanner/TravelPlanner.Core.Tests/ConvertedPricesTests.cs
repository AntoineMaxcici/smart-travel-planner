using System.Globalization;
using System.Net;
using System.Text;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public class ConvertedPricesTests
{
    private sealed class FixedRates(decimal? rate) : ICurrencyRates
    {
        public List<(string From, string To)> Asked { get; } = [];
        public Task<decimal?> RateAsync(string from, string to, CancellationToken cancellationToken = default)
        {
            Asked.Add((from, to));
            return Task.FromResult(rate);
        }
    }

    private readonly StubTripsApi api = new();
    private readonly MemoryPreferences preferences = new();
    private int? tripId;

    private async Task<TripViewModel> OpenAsync(ICurrencyRates rates)
    {
        if (tripId is null)
        {
            var trip = api.Seed("Lisbon", 10, 2, 1);
            await api.Inner.GenerateItineraryAsync(trip.Id);
            tripId = trip.Id;
        }
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), rates: rates, preferences: preferences)
            { TripId = tripId.Value };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.ConversionLoad;
        return vm;
    }

    [Fact]
    public async Task PricesShowInThePreferredCurrencyTooUntilTheTripsSwitchIsOff()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var rates = new FixedRates(1.1m);
            // The offline plan's prices are in US dollars, so this traveller's own currency is the euro.
            preferences.SetPreferredCurrency("EUR");
            var vm = await OpenAsync(rates);
            var currency = vm.TripBudget.SingleCurrency!.CurrencyCode!;
            Assert.Equal([(currency, "EUR")], rates.Asked);
            Assert.True(vm.CanConvertPrices);
            Assert.True(vm.ConvertPrices);
            Assert.Equal("Also show prices in EUR", vm.ConvertToggleText);

            var priced = vm.Days.SelectMany(d => d.Stops).First(s => s.Stop.EstimatedCost > 0);
            var expected = decimal.Round(priced.Stop.EstimatedCost!.Value * 1.1m, priced.Stop.EstimatedCost.Value * 1.1m >= 10 ? 0 : 2,
                MidpointRounding.AwayFromZero);
            Assert.Equal("≈ " + StopCardViewModel.FormatCost(expected, "EUR"), priced.ConvertedCostText);
            Assert.All(vm.Days.SelectMany(d => d.Stops).Where(s => s.Stop.EstimatedCost is null or 0), s => Assert.False(s.HasConvertedCost));
            Assert.True(vm.Days[0].HasConvertedBudget);
            Assert.EndsWith(" per person", vm.TripBudgetConvertedText);
            Assert.StartsWith("≈ ", vm.TripBudgetConvertedText);

            vm.ConvertPrices = false;
            Assert.False(priced.HasConvertedCost);
            Assert.False(vm.HasTripBudgetConverted);
            Assert.False(vm.Days[0].HasConvertedBudget);

            // The switch is kept for this trip.
            var again = await OpenAsync(rates);
            Assert.False(again.ConvertPrices);
            Assert.True(again.CanConvertPrices);
            Assert.False(again.Days.SelectMany(d => d.Stops).Any(s => s.HasConvertedCost));
            again.ConvertPrices = true;
            Assert.True(preferences.ShowsConvertedPrices(again.TripId));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task ThePreferredCurrencyComesFromSettingsAndTheSameCurrencyShowsNothing()
    {
        var rates = new FixedRates(2m);
        const string planCurrency = "USD";
        // Unset means US dollars: the same as the offline plan's prices, so nothing to convert.
        var vm = await OpenAsync(rates);
        Assert.Empty(rates.Asked);
        Assert.False(vm.CanConvertPrices);

        preferences.SetPreferredCurrency("GBP");
        vm = await OpenAsync(rates);
        Assert.Equal((planCurrency, "GBP"), rates.Asked.Single());
        Assert.Equal("Also show prices in GBP", vm.ConvertToggleText);
    }

    [Fact]
    public async Task WithoutARateTheSwitchStaysHidden()
    {
        var vm = await OpenAsync(new FixedRates(null));
        Assert.False(vm.CanConvertPrices);
        Assert.False(vm.HasTripBudgetConverted);
        Assert.True(vm.HasItinerary);
    }

    [Theory]
    [InlineData(12.0, 1.1, "USD", "≈ $13")]
    [InlineData(4.2, 1.1, "USD", "≈ $4.62")]
    [InlineData(10.0, 89500, "LBP", "≈ 895,000 LBP")]
    public void ConvertedAmountsAreRoundedLikePrices(double amount, double rate, string to, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, StopCardViewModel.FormatConverted((decimal)amount, "EUR", new("EUR", to, (decimal)rate)));
            Assert.Null(StopCardViewModel.FormatConverted((decimal)amount, "GBP", new("EUR", to, (decimal)rate)));
            Assert.Null(StopCardViewModel.FormatConverted(0, "EUR", new("EUR", to, (decimal)rate)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task RatesAreAskedOncePerCurrencyAndAFailureIsRetriedLater()
    {
        var asked = 0;
        var fail = true;
        var clock = TripTestData.Clock();
        var handler = new StubHttpHandler(_ =>
        {
            asked++;
            if (fail) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"result":"success","base_code":"EUR","rates":{"EUR":1,"USD":1.0832,"LBP":95754.55}}""",
                    Encoding.UTF8, "application/json")
            });
        });
        var rates = new OpenExchangeRates(new HttpClient(handler), clock);
        Assert.Null(await rates.RateAsync("EUR", "USD"));
        Assert.Null(await rates.RateAsync("EUR", "USD"));
        Assert.Equal(1, asked);
        fail = false;
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(1.0832m, await rates.RateAsync("eur", "usd"));
        Assert.Equal(95754.55m, await rates.RateAsync("EUR", "LBP"));
        Assert.Null(await rates.RateAsync("EUR", "XYZ"));
        Assert.Equal(2, asked);
        Assert.Equal(1m, await rates.RateAsync("USD", "USD"));
        Assert.Null(await rates.RateAsync("EU", "USD"));
        clock.Advance(TimeSpan.FromHours(13));
        await rates.RateAsync("EUR", "USD");
        Assert.Equal(3, asked);
    }
}