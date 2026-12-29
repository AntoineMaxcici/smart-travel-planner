using System.Globalization;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public class TripExpensesTests
{
    private readonly StubTripsApi api = new();

    private async Task<TripViewModel> PlannedTripAsync()
    {
        var trip = api.Seed("Lisbon", 10, 3, 1, 3);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.ExpensesLoad;
        return vm;
    }

    [Fact]
    public async Task ExpensesAreAddedComparedWithThePlanAndDeleted()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var vm = await PlannedTripAsync();
            var expenses = vm.Expenses;
            Assert.True(expenses.IsAvailable);
            Assert.False(expenses.HasItems);
            Assert.Equal("Nothing logged yet", expenses.SpentText);

            expenses.StartAddCommand.Execute(null);
            Assert.True(expenses.IsAdding);
            var planned = vm.TripBudget.SingleCurrency!;
            Assert.Equal(planned.CurrencyCode, expenses.NewCurrency);
            // The trip is in 10 days, so a new expense starts as "Before the trip".
            Assert.Equal("Before the trip", expenses.NewDayChoice);
            Assert.Equal(4, expenses.DayChoices.Count);

            expenses.NewDescription = "  Dinner   in Alfama ";
            expenses.NewAmountText = "12,50";
            expenses.NewCategory = expenses.CategoryChoices[0];
            expenses.NewDayChoice = expenses.DayChoices[2];
            await expenses.AddCommand.ExecuteAsync(null);
            Assert.False(expenses.IsAdding);
            var row = Assert.Single(expenses.Items);
            Assert.Equal("Dinner in Alfama", row.Description);
            Assert.Equal(12.5m, row.Expense.Amount);
            Assert.Equal(ExpenseCategory.Food, row.Expense.Category);
            Assert.Equal(vm.Header!.Trip.StartDate.AddDays(1), row.Expense.SpentOn);
            Assert.StartsWith("Food and drinks · ", row.DetailText);
            Assert.True(expenses.HasCompare);
            Assert.Contains("left", expenses.CompareText);
            Assert.False(expenses.IsOverBudget);
            Assert.InRange(expenses.SpentShare, 0.0001, 1);

            // Going over the estimate says by how much.
            expenses.StartAddCommand.Execute(null);
            expenses.NewDescription = "Fado show";
            expenses.NewAmountText = (planned.Amount + 10).ToString(CultureInfo.InvariantCulture);
            expenses.NewCategory = expenses.CategoryChoices[2];
            await expenses.AddCommand.ExecuteAsync(null);
            Assert.True(expenses.IsOverBudget);
            Assert.Contains("over the", expenses.CompareText);
            Assert.Equal(1, expenses.SpentShare);
            Assert.True(expenses.HasByCategory);
            Assert.StartsWith("Tickets and activities", expenses.ByCategoryText);
            // Oldest first: "Before the trip" goes above the dinner.
            Assert.Equal(["Fado show", "Dinner in Alfama"], expenses.Items.Select(i => i.Description));

            await expenses.DeleteCommand.ExecuteAsync(expenses.Items[0]);
            Assert.Equal(["Dinner in Alfama"], expenses.Items.Select(i => i.Description));
            Assert.False(expenses.IsOverBudget);

            // Opening the trip again shows what was saved.
            var again = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = vm.TripId };
            await again.LoadCommand.ExecuteAsync(null);
            await again.ExpensesLoad;
            Assert.Equal(["Dinner in Alfama"], again.Expenses.Items.Select(i => i.Description));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task ADifferentCurrencyIsAddedUpSeparately()
    {
        var vm = await PlannedTripAsync();
        var expenses = vm.Expenses;
        expenses.StartAddCommand.Execute(null);
        expenses.NewDescription = "Taxi";
        expenses.NewAmountText = "20";
        expenses.NewCurrency = expenses.CurrencyChoices.First(c => c != vm.TripBudget.SingleCurrency!.CurrencyCode);
        await expenses.AddCommand.ExecuteAsync(null);
        Assert.Single(expenses.Items);
        // Nothing to compare with an estimate in another currency.
        Assert.False(expenses.HasCompare);
        Assert.EndsWith(" spent", expenses.SpentText);
    }

    [Theory]
    [InlineData("", "10", "Say what the money was for.")]
    [InlineData("Taxi", "", "Write the amount as a number, like 12 or 12.50.")]
    [InlineData("Taxi", "0", "Write the amount as a number, like 12 or 12.50.")]
    [InlineData("Taxi", "abc", "Write the amount as a number, like 12 or 12.50.")]
    [InlineData("Taxi", "1.555", "Write the amount as a number, like 12 or 12.50.")]
    public async Task AnExpenseNeedsADescriptionAndAnAmount(string description, string amount, string error)
    {
        var vm = await PlannedTripAsync();
        vm.Expenses.StartAddCommand.Execute(null);
        vm.Expenses.NewDescription = description;
        vm.Expenses.NewAmountText = amount;
        await vm.Expenses.AddCommand.ExecuteAsync(null);
        Assert.Equal(error, vm.Expenses.Error);
        Assert.True(vm.Expenses.IsAdding);
        Assert.Empty(vm.Expenses.Items);
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("12.50", 12.5)]
    [InlineData("12,5", 12.5)]
    [InlineData("1,200", 1200)]
    [InlineData("€ 8.20", 8.2)]
    public void AmountsAreReadTheWayPeopleWriteThem(string text, double expected)
    {
        Assert.True(TripExpensesViewModel.TryReadAmount(text, out var amount));
        Assert.Equal((decimal)expected, amount);
    }

    [Fact]
    public async Task AServerWithoutExpensesHidesTheCard()
    {
        var vm = await PlannedTripAsync();
        api.ExpensesUnsupported = true;
        var again = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock()) { TripId = vm.TripId };
        await again.LoadCommand.ExecuteAsync(null);
        await again.ExpensesLoad;
        Assert.False(again.Expenses.IsAvailable);
        Assert.True(again.HasItinerary);
    }
}