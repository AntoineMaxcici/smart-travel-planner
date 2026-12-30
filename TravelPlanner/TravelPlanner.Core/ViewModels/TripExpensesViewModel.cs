using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>One logged expense on the trip page.</summary>
public sealed class ExpenseRowViewModel(TripExpenseDto expense)
{
    public TripExpenseDto Expense { get; } = expense;
    public string Description => Expense.Description;
    public string AmountText => StopCardViewModel.FormatCost(Expense.Amount, Expense.CurrencyCode);
    public string DetailText => $"{TripExpensesViewModel.CategoryName(Expense.Category)} · {Expense.SpentOn.ToString("ddd d MMM", CultureInfo.CurrentCulture)}";
}

/// <summary>
/// "What you spent": expenses the traveller logs during the trip, added up per currency and compared with the
/// plan's estimate when both use the same currency.
/// </summary>
public sealed partial class TripExpensesViewModel(ITripsApi api, TimeProvider clock) : ObservableObject
{
    private int tripId;
    private DateOnly startDate;
    private DateOnly endDate;
    private CostTotals estimate = CostTotals.Empty;

    public ObservableCollection<ExpenseRowViewModel> Items { get; } = [];
    public IReadOnlyList<string> CategoryChoices { get; } = Enum.GetValues<ExpenseCategory>().Select(CategoryName).ToArray();

    /// <summary>False until the expenses are loaded, and on a server that can't track them: the card stays hidden.</summary>
    [ObservableProperty]
    private bool isAvailable;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddCommand), nameof(DeleteCommand))]
    private bool isBusy;
    /// <summary>False for a friend who can only view the trip: they see the expenses but don't add or delete any.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddCommand), nameof(DeleteCommand))]
    private bool canEdit = true;

    // The add panel.
    [ObservableProperty]
    private bool isAdding;
    [ObservableProperty]
    private string newDescription = "";
    [ObservableProperty]
    private string newAmountText = "";
    [ObservableProperty]
    private string? newCurrency;
    [ObservableProperty]
    private string? newCategory;
    [ObservableProperty]
    private string? newDayChoice;
    [ObservableProperty]
    private IReadOnlyList<string> currencyChoices = [];
    [ObservableProperty]
    private IReadOnlyList<string> dayChoices = [];

    public bool HasItems => Items.Count > 0;
    public string EmptyText => "Log what you spend on the trip to see it next to the plan's estimate.";

    /// <summary>"€84.50 spent", or "€84.50 + $20 spent" with more than one currency.</summary>
    public string SpentText => !HasItems ? "Nothing logged yet"
        : string.Join(" + ", Totals().Select(t => StopCardViewModel.FormatCost(t.Amount, t.CurrencyCode))) + " spent";

    /// <summary>"Of about €230 planned per person: €145.50 left", when spending and estimate share one currency.</summary>
    public string CompareText
    {
        get
        {
            if (Comparable() is not var (spent, planned, currency)) return "";
            var plannedText = StopCardViewModel.FormatCost(planned, currency);
            return spent <= planned
                ? $"Of about {plannedText} planned per person: {StopCardViewModel.FormatCost(planned - spent, currency)} left"
                : $"{StopCardViewModel.FormatCost(spent - planned, currency)} over the {plannedText} planned per person";
        }
    }
    public bool HasCompare => CompareText.Length > 0;
    public bool IsOverBudget => Comparable() is var (spent, planned, _) && spent > planned;
    /// <summary>The bar under the total: the share of the estimate already spent (0 to 1).</summary>
    public double SpentShare => Comparable() is var (spent, planned, _) && planned > 0 ? (double)Math.Min(1m, spent / planned) : 0;

    /// <summary>"Food €40 · Transport €12": the biggest kinds first, for one currency only.</summary>
    public string ByCategoryText => Totals() is [var only] && Items.Select(i => i.Expense.Category).Distinct().Count() > 1
        ? string.Join(" · ", Items.GroupBy(i => i.Expense.Category)
            .Select(g => (g.Key, Amount: g.Sum(i => i.Expense.Amount)))
            .OrderByDescending(g => g.Amount)
            .Select(g => $"{CategoryName(g.Key)} {StopCardViewModel.FormatCost(g.Amount, only.CurrencyCode)}"))
        : "";
    public bool HasByCategory => ByCategoryText.Length > 0;

    public static string CategoryName(ExpenseCategory category) => category switch
    {
        ExpenseCategory.Food => "Food and drinks",
        ExpenseCategory.Transport => "Transport",
        ExpenseCategory.Activities => "Tickets and activities",
        ExpenseCategory.Stay => "Stay",
        ExpenseCategory.Shopping => "Shopping",
        _ => "Other"
    };

    private CurrencyTotal[] Totals() => Items.GroupBy(i => i.Expense.CurrencyCode)
        .Select(g => new CurrencyTotal(g.Key, g.Sum(i => i.Expense.Amount)))
        .OrderByDescending(t => t.Amount).ToArray();

    private (decimal Spent, decimal Planned, string Currency)? Comparable() =>
        Totals() is [var spent] && estimate.SingleCurrency is { CurrencyCode: { } currency, Amount: > 0 } planned
            && string.Equals(spent.CurrencyCode, currency, StringComparison.OrdinalIgnoreCase)
            ? (spent.Amount, planned.Amount, currency)
            : null;

    /// <summary>Loads the trip's expenses. Called by the trip page after the trip and plan are shown.</summary>
    public async Task LoadAsync(int id, DateOnly start, DateOnly end, CostTotals planEstimate, CancellationToken cancellationToken)
    {
        tripId = id;
        startDate = start;
        endDate = end;
        estimate = planEstimate;
        try
        {
            var loaded = await api.GetExpensesAsync(id, cancellationToken);
            Items.Clear();
            foreach (var expense in loaded ?? []) Items.Add(new ExpenseRowViewModel(expense));
            IsAvailable = loaded is not null;
            Error = null;
        }
        catch (NotSupportedException) { IsAvailable = false; }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // The plan still shows; only this card says what went wrong.
            IsAvailable = true;
            Error = "Your expenses couldn't be loaded. Open the trip again to retry.";
        }
        Refresh();
    }

    /// <summary>The plan changed (a stop's cost was edited, a stop added...): compare with the new estimate.</summary>
    public void UpdateEstimate(CostTotals planEstimate)
    {
        estimate = planEstimate;
        Refresh();
    }

    [RelayCommand]
    private void StartAdd()
    {
        if (!CanEdit) return;
        var planCurrency = estimate.ByCurrency.Select(t => t.CurrencyCode).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
        var lastCurrency = Items.LastOrDefault()?.Expense.CurrencyCode;
        CurrencyChoices = new[] { lastCurrency, planCurrency, "USD", "EUR", "GBP" }
            .Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.ToUpperInvariant()).Distinct().ToArray();
        NewCurrency = CurrencyChoices[0];
        var days = Enumerable.Range(0, endDate.DayNumber - startDate.DayNumber + 1).Select(startDate.AddDays).ToArray();
        DayChoices = ["Before the trip", .. days.Select(DayLabel)];
        // Today during the trip, else the first day.
        var today = TripRules.LocalToday(clock);
        NewDayChoice = today >= startDate && today <= endDate ? DayLabel(today) : today < startDate ? DayChoices[0] : DayChoices[1];
        NewCategory = CategoryChoices[0];
        NewDescription = "";
        NewAmountText = "";
        Error = null;
        IsAdding = true;
    }

    [RelayCommand]
    private void CancelAdd()
    {
        IsAdding = false;
        Error = null;
    }

    private string DayLabel(DateOnly date) =>
        $"Day {date.DayNumber - startDate.DayNumber + 1}, {date.ToString("ddd d MMM", CultureInfo.CurrentCulture)}";

    private bool CanChange() => !IsBusy && CanEdit;

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task AddAsync(CancellationToken cancellationToken)
    {
        var description = string.Join(' ', NewDescription.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (description.Length == 0) { Error = "Say what the money was for."; return; }
        if (description.Length > AddExpenseRequest.MaximumDescriptionLength) { Error = "Keep the description to 100 characters."; return; }
        if (!TryReadAmount(NewAmountText, out var amount)) { Error = "Write the amount as a number, like 12 or 12.50."; return; }
        if (string.IsNullOrWhiteSpace(NewCurrency)) { Error = "Choose a currency."; return; }
        var index = Math.Max(0, DayChoices.ToList().IndexOf(NewDayChoice ?? ""));
        // "Before the trip" is saved as the day before it starts.
        var spentOn = startDate.AddDays(index - 1);
        var category = Enum.GetValues<ExpenseCategory>()[Math.Max(0, CategoryChoices.ToList().IndexOf(NewCategory ?? ""))];
        IsBusy = true;
        Error = null;
        try
        {
            var added = await api.AddExpenseAsync(tripId, new AddExpenseRequest
            {
                Description = description, Amount = amount, CurrencyCode = NewCurrency, Category = category, SpentOn = spentOn
            }, cancellationToken);
            var position = Items.TakeWhile(i => i.Expense.SpentOn <= added.SpentOn).Count();
            Items.Insert(position, new ExpenseRowViewModel(added));
            IsAdding = false;
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or TaskCanceledException or NotSupportedException)
        {
            Error = ex is TripsApiException ? ex.Message : "This expense couldn't be added. Check your connection and try again.";
        }
        finally { IsBusy = false; }
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task DeleteAsync(ExpenseRowViewModel? row, CancellationToken cancellationToken)
    {
        if (row is null) return;
        IsBusy = true;
        Error = null;
        try
        {
            await api.DeleteExpenseAsync(tripId, row.Expense.Id, cancellationToken);
            Items.Remove(row);
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is TripsApiException or HttpRequestException or TaskCanceledException or NotSupportedException)
        {
            Error = ex is TripsApiException ? ex.Message : "This expense couldn't be deleted. Check your connection and try again.";
        }
        finally { IsBusy = false; }
        Refresh();
    }

    /// <summary>"12,50", "12.50" and "1,200" read the way people write them; at most two decimals.</summary>
    public static bool TryReadAmount(string text, out decimal amount)
    {
        amount = 0;
        var value = new string(text.Where(c => char.IsDigit(c) || c is '.' or ',').ToArray());
        if (value.Count(c => c == ',') == 1 && !value.Contains('.') && value.Length - value.IndexOf(',') - 1 is 1 or 2)
            value = value.Replace(',', '.');
        value = value.Replace(",", "");
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)) return false;
        if (parsed <= 0 || parsed > AddExpenseRequest.MaximumAmount || decimal.Round(parsed, 2) != parsed) return false;
        amount = parsed;
        return true;
    }

    private void Refresh()
    {
        foreach (var name in new[]
                 {
                     nameof(HasItems), nameof(SpentText), nameof(CompareText), nameof(HasCompare), nameof(IsOverBudget),
                     nameof(SpentShare), nameof(ByCategoryText), nameof(HasByCategory)
                 })
            OnPropertyChanged(name);
    }
}