using TravelPlanner.Api.Data.Entities;

namespace TravelPlanner.Api.Itineraries;

/// <summary>
/// Copies a plan into a new revision for the user's own edits (removing a stop, replanning one day), so every edit
/// is a version in Plan history and can be undone by restoring the one before.
/// </summary>
public static class ItineraryCopy
{
    /// <param name="stops">The stops to keep for each day, in order; by default all of them.</param>
    public static Itinerary NewRevision(Itinerary source, int revision, DateTime nowUtc,
        Func<ItineraryDay, IEnumerable<ItineraryStop>>? stops = null) => new()
    {
        TripId = source.TripId,
        PlannedDestination = source.PlannedDestination,
        PlannedCountryCode = source.PlannedCountryCode,
        RevisionNumber = revision,
        IsCurrent = true,
        // An edit of a saved plan stays saved; an edit of a draft is still a draft.
        Status = source.Status,
        Summary = source.Summary,
        CreatedAtUtc = nowUtc,
        UpdatedAtUtc = nowUtc,
        Days = source.Days.OrderBy(d => d.DayNumber).Select(day => new ItineraryDay
        {
            DayNumber = day.DayNumber,
            ItineraryDate = day.ItineraryDate,
            Theme = day.Theme,
            Notes = day.Notes,
            Stops = Renumber((stops ?? (d => d.Stops))(day).Select(Copy))
        }).ToList()
    };

    public static ItineraryStop Copy(ItineraryStop stop) => new()
    {
        PlaceId = stop.PlaceId,
        SortOrder = stop.SortOrder,
        TimeSlot = stop.TimeSlot,
        StartTimeLocal = stop.StartTimeLocal,
        EndTimeLocal = stop.EndTimeLocal,
        DisplayName = stop.DisplayName,
        Category = stop.Category,
        ShortDescription = stop.ShortDescription,
        DisplayAddress = stop.DisplayAddress,
        DisplayLatitude = stop.DisplayLatitude,
        DisplayLongitude = stop.DisplayLongitude,
        EstimatedCost = stop.EstimatedCost,
        CurrencyCode = stop.CurrencyCode,
        EstimatedVisitMinutes = stop.EstimatedVisitMinutes,
        TravelMinutesFromPrevious = stop.TravelMinutesFromPrevious,
        UserNote = stop.UserNote,
        PhotoUrl = stop.PhotoUrl,
        PhotoCredit = stop.PhotoCredit,
        PhotoSourceUrl = stop.PhotoSourceUrl,
        PhotoCheckedAtUtc = stop.PhotoCheckedAtUtc
    };

    // Numbers the stops 1, 2, 3... in their order; the first stop of a day has no travel before it.
    public static List<ItineraryStop> Renumber(IEnumerable<ItineraryStop> stops)
    {
        var list = stops.OrderBy(s => s.SortOrder).ToList();
        for (var i = 0; i < list.Count; i++) list[i].SortOrder = i + 1;
        if (list.Count > 0) list[0].TravelMinutesFromPrevious = 0;
        return list;
    }
}