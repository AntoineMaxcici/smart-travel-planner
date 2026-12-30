namespace TravelPlanner.Core.Dtos;

/// <summary>Rules for where the traveller stays and when they arrive and leave.</summary>
public static class StayRules
{
    public const int MaximumAddressLength = 200;
    public const int MaximumMustSeePlaces = 10;
    public const int MaximumMustSeeLength = 100;

    /// <summary>
    /// What is saved as the place to stay for a hotel that was picked: "Hotel Avenida Palace, Rua 1º de Dezembro 123, Lisbon",
    /// or the address alone when it already starts with the name. Cut to <see cref="MaximumAddressLength"/>.
    /// </summary>
    public static string StayText(string name, string? address)
    {
        name = name.Trim();
        address = address?.Trim();
        var text = string.IsNullOrEmpty(address) ? name
            : address.StartsWith(name, StringComparison.OrdinalIgnoreCase) ? address
            : $"{name}, {address}";
        return text.Length <= MaximumAddressLength ? text : text[..MaximumAddressLength].TrimEnd(' ', ',');
    }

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