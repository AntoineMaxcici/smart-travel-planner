using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Data.Entities;

/// <summary>Money the traveller really spent on a trip. Deleted with the trip.</summary>
public class TripExpense
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public Trip Trip { get; set; } = null!;
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public ExpenseCategory Category { get; set; }
    public DateOnly SpentOn { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}