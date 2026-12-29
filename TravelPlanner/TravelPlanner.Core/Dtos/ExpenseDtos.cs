using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace TravelPlanner.Core.Dtos;

/// <summary>What money went on, for the totals by kind on the trip page.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExpenseCategory>))]
public enum ExpenseCategory
{
    Food,
    Transport,
    Activities,
    Stay,
    Shopping,
    Other
}

/// <summary>Money really spent on a trip, which the trip page compares with the plan's estimate.</summary>
public sealed record TripExpenseDto(int Id, string Description, decimal Amount, string CurrencyCode, ExpenseCategory Category,
    DateOnly SpentOn);

/// <summary>POST /api/trips/{id}/expenses.</summary>
public sealed class AddExpenseRequest : IValidatableObject
{
    public const int MaximumDescriptionLength = 100;
    public const int MaximumExpensesPerTrip = 300;
    public const decimal MaximumAmount = 1_000_000m;

    [Required(ErrorMessage = "Say what the money was for."),
     StringLength(MaximumDescriptionLength, ErrorMessage = "Keep the description to 100 characters.")]
    public string Description { get; init; } = "";

    [Range(typeof(decimal), "0.01", "1000000", ErrorMessage = "Write an amount above 0 and up to 1,000,000.")]
    public decimal Amount { get; init; }

    [Required, RegularExpression("^[A-Z]{3}$", ErrorMessage = "Choose a currency, like EUR or USD.")]
    public string CurrencyCode { get; init; } = "";

    [EnumDataType(typeof(ExpenseCategory), ErrorMessage = "Choose what the money was for.")]
    public ExpenseCategory Category { get; init; } = ExpenseCategory.Other;

    public DateOnly SpentOn { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Description))
            yield return new ValidationResult("Say what the money was for.", [nameof(Description)]);
        if (decimal.Round(Amount, 2) != Amount)
            yield return new ValidationResult("Write the amount with at most two decimals.", [nameof(Amount)]);
    }

    /// <summary>Bookings made well before the trip still count; a date far from it is a typo.</summary>
    public static bool IsAroundTrip(DateOnly spentOn, DateOnly startDate, DateOnly endDate) =>
        spentOn >= startDate.AddYears(-1) && spentOn <= endDate.AddDays(30);
}