using System.ComponentModel.DataAnnotations;

namespace TravelPlanner.Core.Dtos;

// GET /api/account and the answer of PUT /api/account/profile.
public sealed record AccountSettingsDto(string Email, string? DisplayName, string? PreferredCurrency);

// PUT /api/account/profile: the name shown in the app and the currency the user prefers (only stored for now; prices
// are not converted yet). A null currency clears the choice.
public sealed record UpdateProfileRequest : IValidatableObject
{
    public const int MaximumDisplayNameLength = 100;

    [Required, StringLength(MaximumDisplayNameLength)]
    public string DisplayName { get; init; } = "";

    public string? PreferredCurrency { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(DisplayName))
            yield return new("Enter the name to show in the app.", [nameof(DisplayName)]);
        if (PreferredCurrency is not null && !Currencies.IsSupported(PreferredCurrency))
            yield return new("Choose one of the listed currencies.", [nameof(PreferredCurrency)]);
    }
}

// POST /api/account/change-password. The answer is a new sign-in for this device; every other device is signed out.
public sealed record ChangePasswordRequest
{
    [Required]
    public string CurrentPassword { get; init; } = "";

    [Required, MinLength(RegisterRequest.MinimumPasswordLength)]
    public string NewPassword { get; init; } = "";
}

// DELETE /api/account: the password confirms it is really the user.
public sealed record DeleteAccountRequest
{
    [Required]
    public string Password { get; init; } = "";
}

/// <summary>The currencies a user can prefer, by ISO 4217 code.</summary>
public static class Currencies
{
    public static readonly IReadOnlyList<CurrencyInfo> Supported =
    [
        new("USD", "US dollar"),
        new("EUR", "Euro"),
        new("GBP", "British pound"),
        new("LBP", "Lebanese pound"),
        new("AED", "UAE dirham"),
        new("SAR", "Saudi riyal"),
        new("TRY", "Turkish lira"),
        new("EGP", "Egyptian pound"),
        new("JOD", "Jordanian dinar"),
        new("CAD", "Canadian dollar"),
        new("AUD", "Australian dollar"),
        new("CHF", "Swiss franc"),
        new("JPY", "Japanese yen")
    ];

    public static bool IsSupported(string? code) => Supported.Any(c => c.Code == code);
}

public sealed record CurrencyInfo(string Code, string Name)
{
    public string DisplayText => $"{Code} · {Name}";
}
