using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Places;

namespace TravelPlanner.Api.Itineraries;

/// <summary>Times for a day after the traveller moves or adds a stop.</summary>
public static class StopTimes
{
    /// <summary>Morning before 12:00, afternoon before 18:00, evening after; the same rule the planner uses.</summary>
    public static TimeSlot SlotFor(TimeOnly start) => start.Hour < 12 ? TimeSlot.Morning : start.Hour < 18 ? TimeSlot.Afternoon : TimeSlot.Evening;

    /// <summary>Travel minutes from one stop to the next: estimated from their positions, or kept as planned.</summary>
    public static int? Travel(ItineraryStop? from, ItineraryStop to) =>
        from is null ? 0
        : from.DisplayLatitude is not null && from.DisplayLongitude is not null && to.DisplayLatitude is not null && to.DisplayLongitude is not null
            ? StopOrdering.EstimateTravelMinutes(from, to)
            : to.TravelMinutesFromPrevious;

    /// <summary>
    /// Gives each stop, in its new order, a start no earlier than <paramref name="earliest"/> for its position and after
    /// the stop before (plus travel), keeping how long it lasts. Returns false, changing nothing, if the day runs past midnight.
    /// </summary>
    public static bool Retime(IReadOnlyList<ItineraryStop> ordered, IReadOnlyList<TimeOnly> earliest)
    {
        var planned = new List<(TimeOnly Start, TimeOnly End, int? Travel)>(ordered.Count);
        TimeSpan? previousEnd = null;
        for (var i = 0; i < ordered.Count; i++)
        {
            var stop = ordered[i];
            var length = stop.EndTimeLocal!.Value - stop.StartTimeLocal!.Value;
            var travel = Travel(i == 0 ? null : ordered[i - 1], stop);
            var start = earliest[i].ToTimeSpan();
            if (previousEnd is { } end && end + TimeSpan.FromMinutes(travel ?? 0) > start) start = end + TimeSpan.FromMinutes(travel ?? 0);
            var finish = start + length;
            if (length <= TimeSpan.Zero || finish >= TimeSpan.FromDays(1)) return false;
            planned.Add((TimeOnly.FromTimeSpan(start), TimeOnly.FromTimeSpan(finish), travel));
            previousEnd = finish;
        }
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].StartTimeLocal = planned[i].Start;
            ordered[i].EndTimeLocal = planned[i].End;
            ordered[i].TimeSlot = SlotFor(planned[i].Start);
            ordered[i].TravelMinutesFromPrevious = planned[i].Travel;
        }
        return true;
    }
}