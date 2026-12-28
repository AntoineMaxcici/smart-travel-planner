namespace TravelPlanner.Core.Dtos;

/// <summary>Rules for where the traveller stays and when they arrive and leave.</summary>
public static class StayRules
{
    public const int MaximumAddressLength = 200;

    /// <summary>On a one-day trip, leaving must come after arriving.</summary>
    public static string? CheckTimes(DateOnly start, DateOnly end, TimeOnly? arrival, TimeOnly? departure) =>
        start == end && arrival is { } a && departure is { } d && d <= a
            ? "On a one-day trip, the departure time must be after the arrival time."
            : null;
}