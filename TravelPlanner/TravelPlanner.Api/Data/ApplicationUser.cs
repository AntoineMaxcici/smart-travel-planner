using Microsoft.AspNetCore.Identity;

namespace TravelPlanner.Api.Data;

public class ApplicationUser : IdentityUser
{
    public string? DisplayName { get; set; }
    /// <summary>ISO 4217 code the user picked in Settings (Currencies.Supported), or null. Prices aren't converted yet.</summary>
    public string? PreferredCurrency { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}