using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.ViewModels;

/// <summary>
/// Adds up the estimated costs already stored on itinerary stops, one total per currency. Nothing is fetched or
/// converted: a day with prices in two currencies shows both ("$40 + 1,500 LBP"). Stops without a price are counted
/// separately so the page can say the total is incomplete.
/// </summary>
public sealed class CostTotals
{
    public static readonly CostTotals Empty = new([], 0, 0);

    private CostTotals(IReadOnlyList<CurrencyTotal> byCurrency, int pricedStops, int unpricedStops)
    {
        ByCurrency = byCurrency;
        PricedStops = pricedStops;
        UnpricedStops = unpricedStops;
    }

    /// <summary>Totals per currency, largest first. A null currency is a price the plan gave without one.</summary>
    public IReadOnlyList<CurrencyTotal> ByCurrency { get; }
    public int PricedStops { get; }
    public int UnpricedStops { get; }
    public bool HasPrices => PricedStops > 0;
    public bool IsFree => HasPrices && ByCurrency.All(total => total.Amount == 0);

    /// <summary>The single total when every price uses one currency; null for mixed currencies or no prices.</summary>
    public CurrencyTotal? SingleCurrency => ByCurrency.Count == 1 ? ByCurrency[0] : null;

    public static CostTotals Of(IEnumerable<ItineraryStopDto> stops)
    {
        ArgumentNullException.ThrowIfNull(stops);
        var priced = 0;
        var unpriced = 0;
        var sums = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var stop in stops)
        {
            if (stop.EstimatedCost is not { } cost) { unpriced++; continue; }
            priced++;
            var key = Normalize(stop.CurrencyCode) ?? "";
            sums[key] = sums.GetValueOrDefault(key) + cost;
        }
        return new CostTotals(Order(sums), priced, unpriced);
    }

    /// <summary>The trip's total: every day's totals added together.</summary>
    public static CostTotals Sum(IEnumerable<CostTotals> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var priced = 0;
        var unpriced = 0;
        var sums = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            priced += part.PricedStops;
            unpriced += part.UnpricedStops;
            foreach (var total in part.ByCurrency)
            {
                var key = total.CurrencyCode ?? "";
                sums[key] = sums.GetValueOrDefault(key) + total.Amount;
            }
        }
        return new CostTotals(Order(sums), priced, unpriced);
    }

    /// <summary>"€15.50", "$40 + 1,500 LBP", "Free", or "No prices yet".</summary>
    public string AmountText
    {
        get
        {
            if (!HasPrices) return "No prices yet";
            if (IsFree) return "Free";
            return string.Join(" + ", ByCurrency.Where(total => total.Amount > 0)
                .Select(total => StopCardViewModel.FormatCost(total.Amount, total.CurrencyCode)));
        }
    }

    /// <summary>"", "1 stop has no price" or "3 stops have no price".</summary>
    public string UnpricedText => UnpricedStops switch
    {
        0 => "",
        1 => "1 stop has no price",
        var count => $"{count} stops have no price"
    };

    private static string? Normalize(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();

    private static CurrencyTotal[] Order(Dictionary<string, decimal> sums) => sums
        .Select(pair => new CurrencyTotal(pair.Key.Length == 0 ? null : pair.Key, pair.Value))
        .OrderByDescending(total => total.Amount)
        .ThenBy(total => total.CurrencyCode, StringComparer.Ordinal)
        .ToArray();
}

public sealed record CurrencyTotal(string? CurrencyCode, decimal Amount);
