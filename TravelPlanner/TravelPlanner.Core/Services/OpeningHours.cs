using System.Globalization;
using System.Text.RegularExpressions;

namespace TravelPlanner.Core.Services;

/// <summary>One stretch of a day when a place is open. <see cref="Close"/> is null when it stays open past midnight.</summary>
public sealed record OpenPeriod(TimeOnly Open, TimeOnly? Close)
{
    public bool Contains(TimeOnly time) => time >= Open && (Close is not { } close || time < close);
}

/// <summary>What a stop's planned time looks like against the place's opening hours that day.</summary>
/// <param name="Warning">"Opens at 11:00, planned at 09:00", or null when the visit fits.</param>
/// <param name="SuggestedStart">A start time that fits, keeping the visit's length, when there is one.</param>
public sealed record HoursCheck(string? Warning, TimeOnly? SuggestedStart);

/// <summary>
/// Reads Google Places' English opening hours for one day ("9:00 AM – 6:00 PM", "11:00 AM – 3:00 PM, 6:00 – 11:00 PM",
/// "Open 24 hours", "Closed") and checks a planned visit against them.
/// </summary>
public static partial class OpeningHours
{
    /// <summary>The day's open periods, in order; empty when closed all day; null when the text can't be read.</summary>
    public static IReadOnlyList<OpenPeriod>? Parse(string? hours)
    {
        if (string.IsNullOrWhiteSpace(hours)) return null;
        // Google uses narrow and thin no-break spaces and an en dash.
        var text = hours.Replace('\u202F', ' ').Replace('\u2009', ' ').Replace('\u00A0', ' ').Trim();
        if (text.Equals("Closed", StringComparison.OrdinalIgnoreCase)) return [];
        if (text.Contains("24 hours", StringComparison.OrdinalIgnoreCase)) return [new OpenPeriod(TimeOnly.MinValue, null)];

        var periods = new List<OpenPeriod>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = RangePattern().Match(part);
            if (!match.Success) return null;
            var closeSuffix = match.Groups["closeSuffix"].Value;
            if (ReadTime(match.Groups["close"].Value, closeSuffix) is not { } close) return null;
            var openSuffix = match.Groups["openSuffix"].Value;
            TimeOnly? open;
            if (openSuffix.Length > 0 || closeSuffix.Length == 0) open = ReadTime(match.Groups["open"].Value, openSuffix);
            else
            {
                // "9:00 – 11:30 AM" shares the suffix; "11:00 – 2:00 PM" means 11:00 AM.
                open = ReadTime(match.Groups["open"].Value, closeSuffix);
                if (open > close) open = ReadTime(match.Groups["open"].Value, "AM");
            }
            if (open is null) return null;
            // A close at or before the opening ("6:00 PM – 2:00 AM") runs past midnight.
            periods.Add(new OpenPeriod(open.Value, close <= open.Value ? null : close));
        }
        return periods.OrderBy(p => p.Open).ToArray();
    }

    /// <summary>
    /// Checks a visit from <paramref name="start"/> to <paramref name="end"/> (or for <paramref name="visitMinutes"/>)
    /// against the day's periods. Closed all day is reported elsewhere ("Closed on Monday"), so it gives no warning here.
    /// </summary>
    public static HoursCheck Check(IReadOnlyList<OpenPeriod>? periods, TimeOnly? start, TimeOnly? end, int? visitMinutes)
    {
        if (periods is not { Count: > 0 } || start is not { } from) return new(null, null);
        var length = end is { } to && to > from ? to - from : TimeSpan.FromMinutes(visitMinutes is > 0 ? visitMinutes.Value : 60);
        var until = from.Add(length);

        if (periods.FirstOrDefault(p => p.Contains(from)) is { } current)
        {
            if (current.Close is not { } close || until <= close || until < from) return new(null, null);
            var earlier = close.Add(-length);
            var fits = earlier >= current.Open && earlier < from;
            return new($"Closes at {Format(close)}, planned until {Format(until)}", fits ? earlier : null);
        }

        if (periods.FirstOrDefault(p => p.Open > from) is { } next)
            return new($"Opens at {Format(next.Open)}, planned at {Format(from)}", next.Open);

        var last = periods[^1];
        var lastStart = last.Close is { } lastClose ? lastClose.Add(-length) : last.Open;
        return new($"Closes at {Format(last.Close ?? last.Open)}, planned at {Format(from)}",
            lastStart >= last.Open ? lastStart : last.Open);
    }

    private static TimeOnly? ReadTime(string time, string suffix)
    {
        var value = suffix.Length > 0 ? $"{time} {suffix.ToUpperInvariant()}" : time;
        string[] formats = suffix.Length > 0 ? ["h:mm tt", "h tt"] : ["H:mm", "H"];
        return TimeOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
    }

    private static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?<open>\d{1,2}(:\d{2})?)\s*(?<openSuffix>[AP]M)?\s*[–—-]\s*(?<close>\d{1,2}(:\d{2})?)\s*(?<closeSuffix>[AP]M)?$",
        RegexOptions.IgnoreCase)]
    private static partial Regex RangePattern();
}
