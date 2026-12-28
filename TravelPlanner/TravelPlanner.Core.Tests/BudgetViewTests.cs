using System.Globalization;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

// The per-day budget view adds up the costs already stored on each stop; nothing is fetched or converted.
public sealed class CostTotalsTests : IDisposable
{
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;
    public CostTotalsTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    public void Dispose() => CultureInfo.CurrentCulture = previous;

    internal static ItineraryStopDto Stop(decimal? cost, string? currency = "EUR", int order = 1) => new()
    {
        SortOrder = order, TimeSlot = ItineraryTimeSlot.Morning, StartTimeLocal = null, EndTimeLocal = null,
        DisplayName = $"Stop {order}", Category = null, ShortDescription = null, DisplayAddress = null,
        DisplayLatitude = null, DisplayLongitude = null, EstimatedCost = cost, CurrencyCode = currency,
        EstimatedVisitMinutes = 60, TravelMinutesFromPrevious = 0
    };

    [Fact]
    public void AddsTheStoredCostsAndCountsStopsWithoutAPrice()
    {
        var totals = CostTotals.Of([Stop(10m), Stop(null), Stop(5.5m, "eur"), Stop(0m)]);
        Assert.Equal(3, totals.PricedStops);
        Assert.Equal(1, totals.UnpricedStops);
        Assert.Equal(new CurrencyTotal("EUR", 15.5m), totals.SingleCurrency);
        Assert.Equal("€15.50", totals.AmountText);
        Assert.Equal("1 stop has no price", totals.UnpricedText);
    }

    [Fact]
    public void KeepsCurrenciesApartLargestFirst()
    {
        var totals = CostTotals.Of([Stop(5m, "USD"), Stop(1500m, "LBP"), Stop(7m, "USD")]);
        Assert.Null(totals.SingleCurrency);
        Assert.Equal(new[] { "LBP", "USD" }, totals.ByCurrency.Select(t => t.CurrencyCode));
        Assert.Equal("1,500 LBP + $12", totals.AmountText);
    }

    [Fact]
    public void FreeAndUnpricedDaysHaveTheirOwnText()
    {
        Assert.Equal("Free", CostTotals.Of([Stop(0m), Stop(0m, "USD")]).AmountText);
        var none = CostTotals.Of([Stop(null), Stop(null)]);
        Assert.False(none.HasPrices);
        Assert.Equal("No prices yet", none.AmountText);
        Assert.Equal("2 stops have no price", none.UnpricedText);
        Assert.Equal("No prices yet", CostTotals.Empty.AmountText);
    }

    [Fact]
    public void ZeroTotalsInOneCurrencyAreLeftOutOfMixedText()
    {
        Assert.Equal("$20", CostTotals.Of([Stop(20m, "USD"), Stop(0m, "EUR")]).AmountText);
    }

    [Fact]
    public void TheTripTotalIsTheSumOfItsDays()
    {
        var trip = CostTotals.Sum([CostTotals.Of([Stop(10m), Stop(null)]), CostTotals.Of([Stop(20m), Stop(2m, "USD")]), CostTotals.Empty]);
        Assert.Equal(3, trip.PricedStops);
        Assert.Equal(1, trip.UnpricedStops);
        Assert.Equal("€30 + $2", trip.AmountText);
    }
}

public sealed class TripBudgetViewTests : IDisposable
{
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;
    private readonly StubTripsApi api = new();
    public TripBudgetViewTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    public void Dispose() => CultureInfo.CurrentCulture = previous;

    private static ItineraryDayDto Day(int number, params ItineraryStopDto[] stops) => new()
    {
        DayNumber = number, ItineraryDate = new DateOnly(2026, 12, 1).AddDays(number - 1), Theme = null, Notes = null, Stops = stops
    };

    private async Task<TripViewModel> LoadedAsync()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1, 3);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task EachDayAndTheTripAddUpTheStopsStoredCosts()
    {
        var vm = await LoadedAsync();
        var itinerary = await api.Inner.GetItineraryAsync(vm.TripId);
        foreach (var (day, dto) in vm.Days.Zip(itinerary!.Days.OrderBy(d => d.DayNumber)))
        {
            var expected = dto.Stops.Where(s => s.EstimatedCost is not null).Sum(s => s.EstimatedCost!.Value);
            Assert.Equal(expected, day.Budget.ByCurrency.Sum(t => t.Amount));
        }
        var tripTotal = itinerary.Days.SelectMany(d => d.Stops).Where(s => s.EstimatedCost is not null).Sum(s => s.EstimatedCost!.Value);
        Assert.Equal(tripTotal, vm.TripBudget.ByCurrency.Sum(t => t.Amount));
        Assert.True(vm.HasBudget);
        Assert.StartsWith("About ", vm.TripBudgetText);
    }

    [Fact]
    public async Task BarsCompareDaysToTheMostExpensiveOne()
    {
        var vm = await ShowAsync(Day(1, CostTotalsTests.Stop(40m, "USD")),
            Day(2, CostTotalsTests.Stop(10m, "USD"), CostTotalsTests.Stop(10m, "USD", 2)),
            Day(3, CostTotalsTests.Stop(null, "USD")));
        Assert.Equal(new[] { 1.0, 0.5, 0.0 }, vm.Days.Select(d => d.BudgetShare));
        Assert.True(vm.ShowBudgetBars);
        Assert.Equal("About $60 per person", vm.TripBudgetText);
        Assert.Equal("Around $20 a day on average", vm.TripBudgetDetailText);
        Assert.Equal("1 stop in this trip has no price, so the real total may be higher.", vm.BudgetNoteText);
        Assert.Equal(new[] { "$40", "$20", "No prices yet" }, vm.Days.Select(d => d.BudgetText));
        Assert.Equal("1 stop · 1 stop has no price", vm.Days[2].BudgetDetailText);
    }

    [Fact]
    public async Task MixedCurrenciesAreAddedUpSeparatelyWithoutBars()
    {
        var vm = await ShowAsync(Day(1, CostTotalsTests.Stop(30m, "EUR")), Day(2, CostTotalsTests.Stop(12m, "USD")));
        Assert.False(vm.ShowBudgetBars);
        Assert.All(vm.Days, d => Assert.Equal(0, d.BudgetShare));
        Assert.Equal("About €30 + $12 per person", vm.TripBudgetText);
        Assert.Equal("Prices use more than one currency, so they are added up separately.", vm.TripBudgetDetailText);
        Assert.False(vm.HasBudgetNote);
    }

    [Fact]
    public async Task APlanWithoutPricesSaysSo()
    {
        var none = await ShowAsync(Day(1, CostTotalsTests.Stop(null)));
        Assert.False(none.HasBudget);
        Assert.Equal("No prices in this plan yet", none.TripBudgetText);
        Assert.False(none.HasTripBudgetDetail);
        var free = await ShowAsync(Day(1, CostTotalsTests.Stop(0m)), Day(2, CostTotalsTests.Stop(0m)));
        Assert.Equal("Free trip", free.TripBudgetText);
        Assert.False(free.ShowBudgetBars);
    }

    // Loads the given days through the Trip page's normal LoadCommand.
    private static async Task<TripViewModel> ShowAsync(params ItineraryDayDto[] days)
    {
        var api = new FixedItineraryApi(new TripItineraryDto(1, 1, false, days));
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = 1 };
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.ShowContent);
        return vm;
    }

    private sealed class FixedItineraryApi(TripItineraryDto itinerary) : Services.ITripsApi
    {
        public Task<StaySuggestionsDto> GetStaySuggestionsAsync(int id, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StaySuggestionsDto { Hotels = [], StopCount = 0 });
        public Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default) => Task.FromResult(new TripDetailDto
        {
            Id = id, DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = itinerary.Days[0].ItineraryDate,
            EndDate = itinerary.Days[^1].ItineraryDate, BudgetLevel = TripBudgetLevel.Medium, Status = TripStatusDto.Ready,
            Interests = [], Notes = null, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        public Task<TripItineraryDto?> GetItineraryAsync(int id, CancellationToken cancellationToken = default) =>
            Task.FromResult<TripItineraryDto?>(itinerary);
        public Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = 20, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, bool regenerate = true, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteTripAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InterestDto>> GetInterestsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripGenerationDto> GenerateItineraryAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripItineraryDto> SaveItineraryAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ItineraryRevisionDto>> GetItineraryVersionsAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TripItineraryDto> RestoreItineraryAsync(int id, int itineraryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
