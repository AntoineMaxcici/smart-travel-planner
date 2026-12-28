using System.Globalization;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>A notification shortly before a stop: "Next: Jerónimos Monastery at 09:30".</summary>
public sealed record StopReminder(int Id, DateTime At, string Title, string Text);

/// <summary>Shows reminders at their time: scheduled with the phone's notifications, or while the app runs on Windows.</summary>
public interface IReminderScheduler
{
    /// <summary>Asks for permission to notify where the device needs it.</summary>
    /// <returns>False when notifications are off or not possible on this device.</returns>
    Task<bool> EnableAsync();

    /// <summary>Replaces the trip's reminders with these.</summary>
    Task ScheduleAsync(int tripId, IReadOnlyList<StopReminder> reminders);

    Task CancelAsync(int tripId);
}

/// <summary>The reminders for a plan: one per stop still ahead, a set time before it starts.</summary>
public static class StopReminders
{
    /// <summary>Phones keep a limited number of scheduled notifications per app; the next ones are what matter.</summary>
    public const int MaximumScheduled = 50;
    public static readonly IReadOnlyList<int> LeadChoices = [15, 30, 60];
    public const int DefaultLeadMinutes = 30;

    /// <summary>Ids per trip don't overlap: a trip's reminders are its id × 1000 plus the day and stop.</summary>
    public static int IdFor(int tripId, int dayNumber, int sortOrder) => checked(tripId * 1000 + dayNumber * 20 + sortOrder);

    public static IEnumerable<int> IdsOf(int tripId) => Enumerable.Range(0, 1000).Select(i => checked(tripId * 1000 + i));

    /// <summary>
    /// Times are the destination's local times, matched with the phone's own clock: right once the traveller is
    /// there, like the calendar export. A stop without a time is reminded at the start of its part of the day.
    /// </summary>
    public static IReadOnlyList<StopReminder> For(int tripId, TripItineraryDto plan, int leadMinutes, DateTime nowLocal) =>
        plan.Days.OrderBy(d => d.DayNumber)
            .SelectMany(day => day.Stops.OrderBy(s => s.SortOrder).Select(stop => (day, stop)))
            .Select(x =>
            {
                var start = x.day.ItineraryDate.ToDateTime(x.stop.StartTimeLocal ?? CalendarExport.SlotStart(x.stop.TimeSlot));
                return (x.day, x.stop, start, at: start.AddMinutes(-leadMinutes));
            })
            .Where(x => x.at > nowLocal)
            .OrderBy(x => x.at)
            .Take(MaximumScheduled)
            .Select(x => new StopReminder(IdFor(tripId, x.day.DayNumber, x.stop.SortOrder), x.at,
                x.stop.StartTimeLocal is { } time
                    ? $"Next: {x.stop.DisplayName} at {time.ToString("HH:mm", CultureInfo.InvariantCulture)}"
                    : $"Next: {x.stop.DisplayName} this {x.stop.TimeSlot.ToString().ToLowerInvariant()}",
                string.Join(" · ", new[] { LeadText(leadMinutes), x.stop.DisplayAddress?.Trim() }.Where(p => !string.IsNullOrEmpty(p)))))
            .ToArray();

    public static string LeadText(int minutes) => minutes % 60 == 0
        ? minutes == 60 ? "In 1 hour" : $"In {minutes / 60} hours"
        : $"In {minutes} minutes";

    public static string ChoiceText(int minutes) => minutes == 60 ? "1 hour before" : $"{minutes} minutes before";

    public static bool RemindsAbout(this IAppPreferences preferences, int tripId) => preferences.Get($"trip_{tripId}_reminders") == "on";
    public static void SetRemindsAbout(this IAppPreferences preferences, int tripId, bool on) =>
        preferences.Set($"trip_{tripId}_reminders", on ? "on" : null);

    public static int ReminderLead(this IAppPreferences preferences, int tripId) =>
        int.TryParse(preferences.Get($"trip_{tripId}_reminder_lead"), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
        && LeadChoices.Contains(minutes) ? minutes : DefaultLeadMinutes;
    public static void SetReminderLead(this IAppPreferences preferences, int tripId, int minutes) =>
        preferences.Set($"trip_{tripId}_reminder_lead", LeadChoices.Contains(minutes) && minutes != DefaultLeadMinutes
            ? minutes.ToString(CultureInfo.InvariantCulture) : null);
}