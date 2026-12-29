using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TravelPlanner.Core.Dtos;

/// <summary>
/// One flight the traveller added: the flight number, and the local date and time at the destination. For the outbound
/// flight that is when it lands; for the return flight, when it leaves.
/// </summary>
public sealed record TripFlightDto(string FlightNumber, DateOnly Date, TimeOnly Time);

// PUT /api/trips/{id}/flights: both flights at once. A null flight removes it.
public sealed record TripFlightsRequest : IValidatableObject
{
    public TripFlightDto? OutboundFlight { get; init; }
    public TripFlightDto? ReturnFlight { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (OutboundFlight is { } outbound && !FlightRules.IsValidNumber(outbound.FlightNumber))
            yield return new(FlightRules.InvalidNumberMessage, [nameof(OutboundFlight)]);
        if (ReturnFlight is { } back && !FlightRules.IsValidNumber(back.FlightNumber))
            yield return new(FlightRules.InvalidNumberMessage, [nameof(ReturnFlight)]);
    }
}

/// <summary>
/// The rules for flights on a trip, shared by the API and the app. The outbound flight lands on the trip's first day or
/// the evening before; the return flight leaves on the last day or just after midnight. A flight on the first or last
/// day sets the trip's arrival or departure time, so the plan starts after landing and ends before leaving.
/// </summary>
public static partial class FlightRules
{
    public const int MaximumNumberLength = 8;
    public const string InvalidNumberMessage = "Enter a flight number like TP1234: the airline's two-character code, then up to four digits.";

    // Two-character IATA airline code (letters, or a letter and a digit), 1–4 digits, and an optional suffix letter.
    [GeneratedRegex("^(?:[A-Z]{2}|[A-Z][0-9]|[0-9][A-Z])[0-9]{1,4}[A-Z]?$")]
    private static partial Regex NumberPattern();

    /// <summary>"tp 1234" and "TP-1234" become "TP1234".</summary>
    public static string Normalize(string? number) =>
        new string((number ?? "").Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();

    public static bool IsValidNumber(string? number)
    {
        var normalized = Normalize(number);
        return normalized.Length is > 2 and <= MaximumNumberLength && NumberPattern().IsMatch(normalized);
    }

    /// <summary>Null when the flights fit the trip's dates; otherwise what to fix.</summary>
    public static string? Check(DateOnly start, DateOnly end, TripFlightDto? outbound, TripFlightDto? back)
    {
        if (outbound is not null && !FitsOutbound(start, outbound))
            return $"The outbound flight should land on {Format(start)}, or the evening before.";
        if (back is not null && !FitsReturn(end, back))
            return $"The return flight should leave on {Format(end)}, or just after midnight.";
        if (outbound is not null && back is not null
            && back.Date.ToDateTime(back.Time) <= outbound.Date.ToDateTime(outbound.Time))
            return "The return flight must leave after the outbound flight lands.";
        return null;
    }

    public static bool FitsOutbound(DateOnly start, TripFlightDto flight) => flight.Date == start || flight.Date == start.AddDays(-1);
    public static bool FitsReturn(DateOnly end, TripFlightDto flight) => flight.Date == end || flight.Date == end.AddDays(1);

    /// <summary>The trip's arrival time from the outbound flight: its time when it lands on the first day, otherwise none.</summary>
    public static TimeOnly? ArrivalTime(DateOnly start, TripFlightDto? outbound) => outbound?.Date == start ? outbound.Time : null;

    /// <summary>The trip's departure time from the return flight: its time when it leaves on the last day, otherwise none.</summary>
    public static TimeOnly? DepartureTime(DateOnly end, TripFlightDto? back) => back?.Date == end ? back.Time : null;

    /// <summary>"✈ TP1234 lands 14:30" on the first day ("✈ TP1234 lands Thu 31 Dec 22:10" the evening before).</summary>
    public static string OutboundLabel(DateOnly start, TripFlightDto flight) =>
        $"✈ {flight.FlightNumber} lands {(flight.Date == start ? "" : Format(flight.Date) + " ")}{flight.Time:HH\\:mm}";

    /// <summary>"✈ TP1235 leaves 18:00" on the last day ("✈ TP1235 leaves Sat 2 Jan 00:40" after midnight).</summary>
    public static string ReturnLabel(DateOnly end, TripFlightDto flight) =>
        $"✈ {flight.FlightNumber} leaves {(flight.Date == end ? "" : Format(flight.Date) + " ")}{flight.Time:HH\\:mm}";

    /// <summary>
    /// Google Flights with the destination and dates filled in (a plain link, no API key), e.g.
    /// https://www.google.com/travel/flights?q=Flights%20to%20Lisbon%20on%202027-01-01%20through%202027-01-04
    /// </summary>
    public static Uri GoogleFlightsLink(string destination, DateOnly start, DateOnly end)
    {
        var dates = start == end
            ? $"on {Iso(start)}"
            : $"on {Iso(start)} through {Iso(end)}";
        return new Uri("https://www.google.com/travel/flights?q=" + Uri.EscapeDataString($"Flights to {destination.Trim()} {dates}"));
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Format(DateOnly date) => date.ToString("ddd d MMM", CultureInfo.CurrentCulture);
}
