using System.Globalization;
using System.Text;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>
/// The plan as an iCalendar file (RFC 5545) for "Add to calendar": one event per stop. Times are the destination's
/// local times written as "floating" times (no time zone), so 09:30 stays 09:30 wherever the phone is: right once
/// the traveller is there, which is when the events matter.
/// </summary>
public static class CalendarExport
{
    public const string MediaType = "text/calendar";

    /// <summary>The file name, like "Lisbon trip.ics", with characters that aren't allowed in file names made spaces.</summary>
    public static string FileName(string destination)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var kept = new string(destination.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        var name = string.Join(' ', kept.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        return (name.Length == 0 ? "Triply" : name.Length > 60 ? name[..60].TrimEnd() : name) + " trip.ics";
    }

    /// <summary>The start a stop without times gets: the middle of its part of the day.</summary>
    public static TimeOnly SlotStart(ItineraryTimeSlot slot) => slot switch
    {
        ItineraryTimeSlot.Morning => new TimeOnly(9, 0),
        ItineraryTimeSlot.Evening => new TimeOnly(19, 0),
        _ => new TimeOnly(13, 0)
    };

    public static string Build(int tripId, string destination, TripItineraryDto plan, DateTimeOffset now)
    {
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Triply//Trip plan//EN", "CALSCALE:GREGORIAN", "METHOD:PUBLISH",
            "X-WR-CALNAME:" + Text($"{destination} trip")
        };
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        foreach (var day in plan.Days.OrderBy(d => d.DayNumber))
        {
            // Untimed stops that follow each other in one part of the day are placed one after the other.
            DateTime? previousEnd = null;
            foreach (var stop in day.Stops.OrderBy(s => s.SortOrder))
            {
                var (start, end) = Times(day.ItineraryDate, stop, previousEnd);
                previousEnd = end;
                lines.Add("BEGIN:VEVENT");
                // Stable across versions of the plan: importing a newer version updates the same events.
                lines.Add($"UID:triply-trip{tripId}-day{day.DayNumber}-stop{stop.SortOrder}@triply.app");
                lines.Add($"SEQUENCE:{Math.Max(0, plan.RevisionNumber)}");
                lines.Add("DTSTAMP:" + stamp);
                lines.Add("DTSTART:" + Floating(start));
                lines.Add("DTEND:" + Floating(end));
                lines.Add("SUMMARY:" + Text(stop.DisplayName));
                if (!string.IsNullOrWhiteSpace(stop.DisplayAddress)) lines.Add("LOCATION:" + Text(stop.DisplayAddress.Trim()));
                if (stop.DisplayLatitude is { } lat && stop.DisplayLongitude is { } lon)
                    lines.Add(string.Create(CultureInfo.InvariantCulture, $"GEO:{lat:0.######};{lon:0.######}"));
                if (Uri.TryCreate(stop.GoogleMapsUri, UriKind.Absolute, out var maps) && maps.Scheme == Uri.UriSchemeHttps)
                    lines.Add("URL:" + maps.AbsoluteUri);
                lines.Add("DESCRIPTION:" + Text(Description(day, stop)));
                lines.Add("TRANSP:OPAQUE");
                lines.Add("END:VEVENT");
            }
        }
        lines.Add("END:VCALENDAR");
        var file = new StringBuilder();
        foreach (var line in lines) Fold(file, line);
        return file.ToString();
    }

    private static (DateTime Start, DateTime End) Times(DateOnly date, ItineraryStopDto stop, DateTime? previousEnd)
    {
        var minutes = stop.EstimatedVisitMinutes is > 0 ? stop.EstimatedVisitMinutes.Value : 90;
        if (stop.StartTimeLocal is { } from)
        {
            var start = date.ToDateTime(from);
            var end = stop.EndTimeLocal is { } to ? date.ToDateTime(to) : start.AddMinutes(minutes);
            // A stop that ends after midnight ends on the next day.
            if (end <= start) end = stop.EndTimeLocal is null ? start.AddMinutes(minutes) : end.AddDays(1);
            return (start, end);
        }
        var slotStart = date.ToDateTime(SlotStart(stop.TimeSlot));
        var at = previousEnd is { } before && before > slotStart && before.Date == slotStart.Date ? before : slotStart;
        return (at, at.AddMinutes(minutes));
    }

    private static string Description(ItineraryDayDto day, ItineraryStopDto stop)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(stop.Category)) parts.Add(stop.Category.Trim());
        if (!string.IsNullOrWhiteSpace(stop.ShortDescription)) parts.Add(stop.ShortDescription.Trim());
        if (stop.StartTimeLocal is null) parts.Add($"No set time: planned for the {stop.TimeSlot.ToString().ToLowerInvariant()}.");
        if (stop.EstimatedCost is { } cost)
            parts.Add(cost == 0 ? "Estimated cost: free"
                : string.Create(CultureInfo.InvariantCulture, $"Estimated cost: {cost:0.##} {stop.CurrencyCode}").TrimEnd());
        if (!string.IsNullOrWhiteSpace(stop.UserNote)) parts.Add("Note: " + stop.UserNote.Trim());
        if (!string.IsNullOrWhiteSpace(day.Theme)) parts.Add($"Day {day.DayNumber}: {day.Theme.Trim()}");
        parts.Add("Planned with Triply. Check opening hours and bookings before you go.");
        return string.Join("\n", parts);
    }

    private static string Floating(DateTime time) => time.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);

    /// <summary>A TEXT value: backslash, semicolon, comma and line breaks escaped (RFC 5545 3.3.11).</summary>
    public static string Text(string value) => value
        .Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,")
        .Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\\n");

    // Lines longer than 75 bytes are folded: CRLF and one space, never inside a UTF-8 character (RFC 5545 3.1).
    private static void Fold(StringBuilder file, string line)
    {
        var bytes = 0;
        var limit = 75;
        for (var i = 0; i < line.Length; i++)
        {
            var length = char.IsHighSurrogate(line[i]) && i + 1 < line.Length ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(line.AsSpan(i, length));
            if (bytes + size > limit)
            {
                file.Append("\r\n ");
                bytes = 0;
                limit = 74; // The leading space counts.
            }
            file.Append(line, i, length);
            bytes += size;
            i += length - 1;
        }
        file.Append("\r\n");
    }
}