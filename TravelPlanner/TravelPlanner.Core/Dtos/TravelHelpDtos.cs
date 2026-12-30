using System.ComponentModel.DataAnnotations;

namespace TravelPlanner.Core.Dtos;

/// <summary>POST /api/trips/{id}/travel-help: practical advice for this trip.</summary>
public sealed record TravelHelpRequest
{
    /// <summary>The traveller's passport country, ISO 3166 alpha-2 ("LB"), for the visa section. Optional.</summary>
    [RegularExpression("^[A-Z]{2}$")]
    public string? PassportCountryCode { get; init; }

    /// <summary>Accessibility needs, such as "wheelchair user" or "can't walk far". Optional.</summary>
    [StringLength(300)]
    public string? AccessibilityNeeds { get; init; }
}

/// <summary>
/// AI-written guidance for the trip. Visa and safety rules change, so every answer carries a reminder to check
/// official sources, and the app shows links to them.
/// </summary>
public sealed record TravelHelpDto
{
    public required string VisaSummary { get; init; }
    public required IReadOnlyList<string> Packing { get; init; }
    public required IReadOnlyList<string> Customs { get; init; }
    public required IReadOnlyList<string> Safety { get; init; }
    public required IReadOnlyList<string> Accessibility { get; init; }
    /// <summary>Emergency number(s) at the destination, such as "112".</summary>
    public string? EmergencyNumber { get; init; }
    public required string Disclaimer { get; init; }
    public required DateTime GeneratedAtUtc { get; init; }
}
