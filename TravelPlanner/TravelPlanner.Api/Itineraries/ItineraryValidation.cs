using System.ComponentModel.DataAnnotations;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Itineraries;

public static class ItineraryValidation
{
    public static IReadOnlyList<ItineraryDayDto> NormalizeTimeSlots(IReadOnlyList<ItineraryDayDto>? days)
    {
        if (days is null) Invalid("no days");
        var result = new List<ItineraryDayDto>(days.Count);
        foreach (var day in days)
        {
            if (day is null || day.Stops is null) Invalid("a day without stops");
            var stops = new List<ItineraryStopDto>(day.Stops.Count);
            foreach (var original in Repair(day.Stops))
            {
                var stop = original;
                // The local start time unambiguously determines this redundant display label.
                // Preserve unknown enum values so validation still rejects them.
                stops.Add(stop.StartTimeLocal is TimeOnly start && Enum.IsDefined(stop.TimeSlot)
                    ? stop with { TimeSlot = TimeSlotFor(start) } : stop);
            }
            result.Add(day with { Stops = stops });
        }
        return result;
    }

    /// <summary>
    /// Small, safe fixes to an otherwise good answer, so a whole plan isn't thrown away (and Gemini asked again, which
    /// is slow and often busy) for one slip: stops renumbered 1, 2, 3 in time order, at most 6, no travel before the
    /// first, a lone latitude or longitude dropped, a cost without a currency dropped, an impossible time range
    /// dropped, and a stop that overlaps the one before moved a little later.
    /// </summary>
    private static IEnumerable<ItineraryStopDto> Repair(IReadOnlyList<ItineraryStopDto> stops)
    {
        if (stops.Any(s => s is null)) Invalid("an empty stop");
        var ordered = (stops.All(s => s.StartTimeLocal is not null)
            ? stops.OrderBy(s => s.StartTimeLocal).ThenBy(s => s.SortOrder) : stops.OrderBy(s => s.SortOrder)).Take(6).ToList();
        TimeSpan? previousEnd = null;
        for (var index = 0; index < ordered.Count; index++)
        {
            var stop = ordered[index];
            var travel = index == 0 ? 0 : Math.Max(stop.TravelMinutesFromPrevious ?? 0, 0);
            stop = stop with { SortOrder = index + 1, TravelMinutesFromPrevious = index == 0 ? (stop.TravelMinutesFromPrevious is null ? null : 0) : stop.TravelMinutesFromPrevious };
            if (stop.DisplayLatitude.HasValue != stop.DisplayLongitude.HasValue
                || stop.DisplayLatitude is < -90 or > 90 || stop.DisplayLongitude is < -180 or > 180
                || (stop.DisplayLatitude is double lat && !double.IsFinite(lat)) || (stop.DisplayLongitude is double lng && !double.IsFinite(lng)))
                stop = stop with { DisplayLatitude = null, DisplayLongitude = null };
            // Text a little over its limit is cut rather than failing the plan.
            stop = stop with
            {
                DisplayName = Cut(stop.DisplayName?.Trim(), 200)!, Category = Cut(stop.Category, 100),
                ShortDescription = Cut(stop.ShortDescription, 1000), DisplayAddress = Cut(stop.DisplayAddress, 300),
                CurrencyCode = stop.CurrencyCode?.Trim().ToUpperInvariant() is { Length: 3 } code && code.All(char.IsAsciiLetterUpper) ? code : null,
                EstimatedVisitMinutes = stop.EstimatedVisitMinutes is >= 1 and <= 1440 ? stop.EstimatedVisitMinutes : null,
                TravelMinutesFromPrevious = stop.TravelMinutesFromPrevious is >= 0 and <= 1440 ? stop.TravelMinutesFromPrevious : null,
                EstimatedCost = stop.EstimatedCost is >= 0 and <= 99999999.99m ? stop.EstimatedCost : null
            };
            if (string.IsNullOrWhiteSpace(stop.DisplayName)) Invalid($"stop {index + 1} has no name");
            if (stop.EstimatedCost.HasValue && string.IsNullOrWhiteSpace(stop.CurrencyCode))
                stop = stop with { EstimatedCost = null };
            if (stop.StartTimeLocal.HasValue != stop.EndTimeLocal.HasValue
                || (stop.StartTimeLocal is TimeOnly s0 && stop.EndTimeLocal is TimeOnly e0 && e0 <= s0))
                stop = stop with { StartTimeLocal = null, EndTimeLocal = null };
            if (stop.StartTimeLocal is TimeOnly start && stop.EndTimeLocal is TimeOnly end)
            {
                var earliest = previousEnd + TimeSpan.FromMinutes(travel);
                if (earliest is TimeSpan needed && start.ToTimeSpan() < needed)
                {
                    var shift = needed - start.ToTimeSpan();
                    var newEnd = end.ToTimeSpan() + shift;
                    stop = newEnd < TimeSpan.FromHours(24)
                        ? stop with { StartTimeLocal = TimeOnly.FromTimeSpan(needed), EndTimeLocal = TimeOnly.FromTimeSpan(newEnd) }
                        : stop with { StartTimeLocal = null, EndTimeLocal = null };
                }
                if (stop.EndTimeLocal is TimeOnly kept) previousEnd = kept.ToTimeSpan();
            }
            yield return stop;
        }
    }

    private static string? Cut(string? text, int length) => text is null ? null : text.Length <= length ? text : text[..length];

    /// <summary>
    /// The right number of days but a wrong day number or date (an off-by-one the AI sometimes makes): numbered from 1
    /// on the trip's dates, with a theme and notes cut to their limits. A wrong number of days is left for validation.
    /// </summary>
    public static IReadOnlyList<ItineraryDayDto> AlignDays(TripInput trip, IReadOnlyList<ItineraryDayDto>? days)
    {
        var count = trip.EndDate.DayNumber - trip.StartDate.DayNumber + 1;
        if (days is null || days.Count != count || days.Any(d => d is null)) return days!;
        return days.Select((day, index) => day with
        {
            DayNumber = index + 1, ItineraryDate = trip.StartDate.AddDays(index),
            Theme = Cut(day.Theme, 200), Notes = Cut(day.Notes, 2000)
        }).ToArray();
    }

    public static void ValidateInput(TripInput trip)
    {
        ArgumentNullException.ThrowIfNull(trip);
        Validator.ValidateObject(trip, new ValidationContext(trip), validateAllProperties: true);
    }

    /// <summary>
    /// Three stops a day, except a day shortened by arriving or leaving, which may have just one:
    /// the planner is told to keep those days light.
    /// </summary>
    public static int MinimumStops(TripInput trip, int dayIndex, int dayCount) =>
        (dayIndex == 0 && trip.ArrivalTimeLocal is not null) || (dayIndex == dayCount - 1 && trip.DepartureTimeLocal is not null) ? 1 : 3;

    public static void ValidateDays(TripInput trip, IReadOnlyList<ItineraryDayDto>? days)
    {
        var count = trip.EndDate.DayNumber - trip.StartDate.DayNumber + 1;
        if (days is null || days.Count != count) Invalid($"{days?.Count ?? 0} days instead of {count}");
        for (var index = 0; index < days!.Count; index++)
        {
            var day = days[index];
            if (day is null || !ValidObject(day) || day.DayNumber != index + 1 ||
                day.ItineraryDate != trip.StartDate.AddDays(index) || day.Stops is null)
                Invalid($"day {index + 1}: wrong number, date or text");
            if (day.Stops.Count < MinimumStops(trip, index, count) || day.Stops.Count > 6)
                Invalid($"day {index + 1}: {day.Stops.Count} stops");
            TimeOnly? previousEnd = null;
            ItineraryTimeSlot previousSlot = ItineraryTimeSlot.Morning;
            for (var stopIndex = 0; stopIndex < day!.Stops.Count; stopIndex++)
            {
                var stop = day.Stops[stopIndex];
                if (stop is null || !ValidObject(stop) || stop.SortOrder != stopIndex + 1 || stop.TimeSlot < previousSlot ||
                    stop.DisplayLatitude.HasValue != stop.DisplayLongitude.HasValue ||
                    (stop.DisplayLatitude is double latitude && !double.IsFinite(latitude)) ||
                    (stop.DisplayLongitude is double longitude && !double.IsFinite(longitude)) ||
                    stop.StartTimeLocal.HasValue != stop.EndTimeLocal.HasValue ||
                    (stop.EstimatedCost.HasValue && string.IsNullOrWhiteSpace(stop.CurrencyCode)) ||
                    (stopIndex == 0 && stop.TravelMinutesFromPrevious is > 0))
                    Invalid($"day {index + 1}, stop {stopIndex + 1}: invalid fields");
                if (stop!.StartTimeLocal is TimeOnly start && stop.EndTimeLocal is TimeOnly end)
                {
                    var slot = TimeSlotFor(start);
                    if (end <= start || slot != stop.TimeSlot ||
                        (previousEnd is TimeOnly lastEnd && start.ToTimeSpan() < lastEnd.ToTimeSpan() + TimeSpan.FromMinutes(stop.TravelMinutesFromPrevious ?? 0)))
                        Invalid($"day {index + 1}, stop {stopIndex + 1}: times");
                    previousEnd = end;
                }
                previousSlot = stop.TimeSlot;
            }
        }
    }

    private static bool ValidObject(object value) => Validator.TryValidateObject(value, new ValidationContext(value), [], true);
    private static ItineraryTimeSlot TimeSlotFor(TimeOnly start) => start.Hour < 12 ? ItineraryTimeSlot.Morning
        : start.Hour < 18 ? ItineraryTimeSlot.Afternoon : ItineraryTimeSlot.Evening;
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Invalid(string reason) => throw new ItineraryGenerationException(GenerationFailure.InvalidResponse, reason: reason);
}
