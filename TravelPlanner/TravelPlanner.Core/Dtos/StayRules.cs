namespace TravelPlanner.Core.Dtos;

/// <summary>Rules for where the traveller stays and when they arrive and leave.</summary>
public static class StayRules
{
    public const int MaximumAddressLength = 200;
    public const int MaximumMustSeePlaces = 10;
    public const int MaximumMustSeeLength = 100;

    /// <summary>The list as it is kept: trimmed, single spaces, no blanks or repeats.</summary>
    public static IReadOnlyList<string> CleanPlaces(IEnumerable<string?>? places) => (places ?? [])
        .Where(place => !string.IsNullOrWhiteSpace(place))
        .Select(place => string.Join(' ', place!.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static string? CheckPlaces(IReadOnlyList<string>? places)
    {
        var clean = CleanPlaces(places);
        if (clean.Count > MaximumMustSeePlaces) return $"Add at most {MaximumMustSeePlaces} places you want to go.";
        if (clean.Any(place => place.Length > MaximumMustSeeLength)) return $"Keep each place to {MaximumMustSeeLength} characters.";
        return null;
    }

    /// <summary>On a one-day trip, leaving must come after arriving.</summary>
    public static string? CheckTimes(DateOnly start, DateOnly end, TimeOnly? arrival, TimeOnly? departure) =>
        start == end && arrival is { } a && departure is { } d && d <= a
            ? "On a one-day trip, the departure time must be after the arrival time."
            : null;
}