using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Places;

/// <summary>
/// The AI sometimes plans a place on a day it's closed (a museum on its closing day). Once Google Places has given the
/// real opening hours, a stop that is closed all day on its date is taken out of that day, and the day's notes say so.
/// A day keeps at least one stop. Stops without hours, or open for part of the day, stay (the app warns about the time).
/// </summary>
public static class ClosedStops
{
    /// <summary>Takes the closed stops out of their days and returns them, so they can be deleted.</summary>
    public static IReadOnlyList<ItineraryStop> Remove(Itinerary itinerary, Func<ItineraryStop, IReadOnlyList<string>?> hoursOf)
    {
        var removed = new List<ItineraryStop>();
        foreach (var day in itinerary.Days)
        {
            var closed = day.Stops.Where(stop => IsClosedOn(hoursOf(stop), day.ItineraryDate)).ToList();
            if (closed.Count == 0) continue;
            if (closed.Count == day.Stops.Count) closed.RemoveAt(closed.Count - 1);
            if (closed.Count == 0) continue;
            foreach (var stop in closed) day.Stops.Remove(stop);
            removed.AddRange(closed);
            var note = $"Left out {string.Join(", ", closed.Select(s => s.DisplayName))}: closed on {day.ItineraryDate.DayOfWeek}s.";
            day.Notes = Truncate(string.IsNullOrWhiteSpace(day.Notes) ? note : $"{day.Notes.Trim()} {note}", 2000);
        }
        return removed;
    }

    /// <summary>True when Google's weekday lines ("Wednesday: Closed") say the place is closed all that day.</summary>
    public static bool IsClosedOn(IReadOnlyList<string>? weekdayLines, DateOnly date)
    {
        if (weekdayLines is not { Count: > 0 }) return false;
        var prefix = date.DayOfWeek + ":";
        var line = weekdayLines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return line is not null && OpeningHours.Parse(line[prefix.Length..]) is { Count: 0 };
    }

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];
}
