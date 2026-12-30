using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TravelPlanner.Core.Dtos;

/// <summary>
/// One flight the traveller added: the flight number, and the local date and time at the destination. For the outbound
/// flight that is when it lands; for the return flight, when it leaves.
/// </summary>
public sealed record TripFlightDto(string FlightNumber, DateOnly Date, TimeOnly Time);

/// <summary>Which way a flight goes: there (its landing time counts) or back (its departure time counts).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FlightDirection>))]
public enum FlightDirection { Outbound, Return }

/// <summary>One person's flight on a trip, as GET /api/trips/{id}/flights lists it.</summary>
public sealed record GroupFlightDto
{
    public required int Id { get; init; }
    public required FlightDirection Direction { get; init; }
    public required string FlightNumber { get; init; }
    public required DateOnly Date { get; init; }
    public required TimeOnly Time { get; init; }
    /// <summary>Who added it: their name, or their email when they have no name.</summary>
    public required string AddedBy { get; init; }
    /// <summary>The signed-in user's own flight, which they can remove.</summary>
    public required bool IsMine { get; init; }

    [JsonIgnore]
    public TripFlightDto Flight => new(FlightNumber, Date, Time);
}

/// <summary>Everyone's flights on a trip, and the arrival and departure times they set.</summary>
public sealed record TripFlightsDto
{
    /// <summary>Outbound flights first, each direction by date and time.</summary>
    public required IReadOnlyList<GroupFlightDto> Flights { get; init; }
    public required TimeOnly? ArrivalTimeLocal { get; init; }
    public required TimeOnly? DepartureTimeLocal { get; init; }
    /// <summary>Owners and editors add flights; viewers only see them.</summary>
    public required bool CanAdd { get; init; }
}

// POST /api/trips/{id}/flights: the signed-in user's flight one way. It replaces their earlier flight that way.
public sealed record AddFlightRequest : IValidatableObject
{
    public required FlightDirection Direction { get; init; }
    public required string FlightNumber { get; init; }
    public required DateOnly Date { get; init; }
    public required TimeOnly Time { get; init; }

    /// <summary>The flight as it is kept: the number written the usual way, the time to the minute.</summary>
    [JsonIgnore]
    public TripFlightDto Flight => new(FlightRules.Normalize(FlightNumber), Date, new TimeOnly(Time.Hour, Time.Minute));

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enum.IsDefined(Direction)) yield return new("Choose the flight there or back.", [nameof(Direction)]);
        if (!FlightRules.IsValidNumber(FlightNumber)) yield return new(FlightRules.InvalidNumberMessage, [nameof(FlightNumber)]);
    }
}

// PUT /api/trips/{id}/flights: the signed-in user's flights both ways at once. A null flight removes it. Kept for
// app versions from before group flights; the app now adds and removes one flight at a time.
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

    /// <summary>
    /// A group's arrival time: the latest of everyone's landings on the first day, so the plan starts once all are there.
    /// Landings the evening before don't count. None when nobody lands on the first day.
    /// </summary>
    public static TimeOnly? GroupArrivalTime(DateOnly start, IEnumerable<TripFlightDto> outbound) =>
        outbound.Where(f => f.Date == start).Select(f => (TimeOnly?)f.Time).Max();

    /// <summary>
    /// A group's departure time: the earliest of everyone's departures on the last day, so the plan ends before the
    /// first person leaves. Departures after midnight don't count. None when nobody leaves on the last day.
    /// </summary>
    public static TimeOnly? GroupDepartureTime(DateOnly end, IEnumerable<TripFlightDto> back) =>
        back.Where(f => f.Date == end).Select(f => (TimeOnly?)f.Time).Min();

    /// <summary>Whether the flight fits the trip's dates the way it goes.</summary>
    public static bool Fits(DateOnly start, DateOnly end, FlightDirection direction, TripFlightDto flight) =>
        direction == FlightDirection.Outbound ? FitsOutbound(start, flight) : FitsReturn(end, flight);

    /// <summary>"✈ TP1234 · Antoine · lands Mon 4 Jan, 14:30".</summary>
    public static string GroupLabel(GroupFlightDto flight) =>
        $"✈ {flight.FlightNumber} · {flight.AddedBy} · {(flight.Direction == FlightDirection.Outbound ? "lands" : "leaves")} " +
        $"{flight.Date.ToString("ddd d MMM", CultureInfo.CurrentCulture)}, {flight.Time:HH\\:mm}";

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
