using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Itineraries;

/// <summary>
/// Realistic days: once Google Places has given the stops their real positions, the travel time to each stop is
/// estimated from the distance (walk, public transport or taxi, see <see cref="TravelEstimate"/>), stops that no
/// longer fit are moved later, and a rest break is left after about three hours of sightseeing in a row.
/// No extra API call is made, so this adds no time or cost to planning.
/// </summary>
public static class RealisticDays
{
    /// <summary>Stops are not pushed past this local time; a stop that would be is left where it was.</summary>
    public static readonly TimeSpan LatestEnd = new(23, 30, 0);

    /// <summary>A gap this long between two stops already counts as a break.</summary>
    public static readonly TimeSpan NaturalBreak = TimeSpan.FromMinutes(30);

    public static void Apply(IEnumerable<ItineraryDay> days)
    {
        foreach (var day in days) Apply(day);
    }

    public static void Apply(ItineraryDay day)
    {
        var stops = day.Stops.OrderBy(s => s.SortOrder).ToList();
        ItineraryStop? previous = null;
        TimeSpan? blockStart = null;
        var breakAdded = false;
        foreach (var stop in stops)
        {
            if (previous is null)
            {
                stop.TravelMinutesFromPrevious = 0;
            }
            else if (previous.DisplayLatitude is double lat1 && previous.DisplayLongitude is double lon1
                && stop.DisplayLatitude is double lat2 && stop.DisplayLongitude is double lon2)
            {
                stop.TravelMinutesFromPrevious = TravelEstimate.Estimate(lat1, lon1, lat2, lon2).Minutes;
            }

            if (stop.StartTimeLocal is TimeOnly start && stop.EndTimeLocal is TimeOnly end)
            {
                var startSpan = start.ToTimeSpan();
                var endSpan = end.ToTimeSpan();
                if (previous?.EndTimeLocal is TimeOnly previousEnd)
                {
                    var travel = TimeSpan.FromMinutes(stop.TravelMinutesFromPrevious ?? 0);
                    var earliest = previousEnd.ToTimeSpan() + travel;
                    // Three hours of sightseeing without a pause: leave a short break before this stop.
                    var needsRest = blockStart is TimeSpan begun && previousEnd.ToTimeSpan() - begun >= TravelEstimate.RestAfter
                        && startSpan - earliest < NaturalBreak;
                    if (needsRest) earliest += TravelEstimate.RestBreak;
                    if (startSpan < earliest)
                    {
                        var shift = earliest - startSpan;
                        if (endSpan + shift <= LatestEnd)
                        {
                            startSpan += shift;
                            endSpan += shift;
                            stop.StartTimeLocal = TimeOnly.FromTimeSpan(startSpan);
                            stop.EndTimeLocal = TimeOnly.FromTimeSpan(endSpan);
                            stop.TimeSlot = startSpan.Hours < 12 ? TimeSlot.Morning : startSpan.Hours < 18 ? TimeSlot.Afternoon : TimeSlot.Evening;
                        }
                        else needsRest = false;
                    }
                    if (needsRest) breakAdded = true;
                    // A real pause (lunch, a gap, or the break just added) starts a new stretch of sightseeing.
                    if (needsRest || startSpan - previousEnd.ToTimeSpan() - travel >= NaturalBreak) blockStart = startSpan;
                }
                else blockStart = startSpan;
            }
            previous = stop;
        }

        if (breakAdded)
        {
            const string note = "Includes a short rest break after a long stretch of sightseeing.";
            var notes = string.IsNullOrWhiteSpace(day.Notes) ? note : $"{day.Notes.TrimEnd()} {note}";
            if (notes.Length <= 2000) day.Notes = notes;
        }
    }
}
