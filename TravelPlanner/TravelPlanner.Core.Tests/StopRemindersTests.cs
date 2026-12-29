using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public class StopRemindersTests
{
    private sealed class FakeReminders : IReminderScheduler
    {
        public bool Allowed { get; set; } = true;
        public int PermissionAsks { get; private set; }
        public Dictionary<int, IReadOnlyList<StopReminder>> Scheduled { get; } = [];
        public Task<bool> EnableAsync() { PermissionAsks++; return Task.FromResult(Allowed); }
        public Task ScheduleAsync(int tripId, IReadOnlyList<StopReminder> reminders) { Scheduled[tripId] = reminders; return Task.CompletedTask; }
        public Task CancelAsync(int tripId) { Scheduled.Remove(tripId); return Task.CompletedTask; }
    }

    private readonly StubTripsApi api = new();
    private readonly MemoryPreferences preferences = new();
    private readonly FakeReminders reminders = new();

    private async Task<TripViewModel> OpenAsync(int tripId)
    {
        var vm = new TripViewModel(api, new StubNavigation(), new StubLauncher(), TripTestData.Clock(), preferences: preferences,
            reminders: reminders) { TripId = tripId };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.ReminderUpdate;
        return vm;
    }

    private async Task<int> PlannedTripAsync()
    {
        var trip = api.Seed("Lisbon", 2, 2, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        return trip.Id;
    }

    [Fact]
    public async Task RemindersAreOffUntilTurnedOnThenFollowThePlan()
    {
        var id = await PlannedTripAsync();
        var vm = await OpenAsync(id);
        Assert.True(vm.CanRemind);
        Assert.False(vm.RemindersOn);
        Assert.Empty(reminders.Scheduled);

        vm.RemindersOn = true;
        await vm.ReminderUpdate;
        Assert.Equal(1, reminders.PermissionAsks);
        var stops = vm.Days.Sum(d => d.Stops.Count);
        var planned = reminders.Scheduled[id];
        Assert.Equal(stops, planned.Count);
        Assert.Equal(planned.OrderBy(r => r.At), planned);
        var first = vm.Days[0].Stops[0];
        var start = vm.Days[0].Day.ItineraryDate.ToDateTime(first.Stop.StartTimeLocal ?? CalendarExport.SlotStart(first.TimeSlot));
        Assert.Equal(start.AddMinutes(-30), planned[0].At);
        Assert.StartsWith($"Next: {first.Name}", planned[0].Title);
        Assert.StartsWith("In 30 minutes", planned[0].Text);
        Assert.StartsWith("Next reminder: ", vm.ReminderStatusText);

        vm.ReminderLeadChoice = "1 hour before";
        await vm.ReminderUpdate;
        Assert.Equal(start.AddMinutes(-60), reminders.Scheduled[id][0].At);
        Assert.StartsWith("In 1 hour", reminders.Scheduled[id][0].Text);

        // A removed stop loses its reminder.
        await vm.RemoveStopCommand.ExecuteAsync(vm.Days[0].Stops[0]);
        await vm.ReminderUpdate;
        Assert.Equal(stops - 1, reminders.Scheduled[id].Count);

        // Kept for the trip, with its lead time.
        var again = await OpenAsync(id);
        Assert.True(again.RemindersOn);
        Assert.Equal("1 hour before", again.ReminderLeadChoice);
        Assert.Equal(1, reminders.PermissionAsks);

        again.RemindersOn = false;
        await again.ReminderUpdate;
        Assert.False(reminders.Scheduled.ContainsKey(id));
        Assert.False(preferences.RemindsAbout(id));
    }

    [Fact]
    public async Task WithoutPermissionTheSwitchGoesBackOff()
    {
        reminders.Allowed = false;
        var id = await PlannedTripAsync();
        var vm = await OpenAsync(id);
        vm.RemindersOn = true;
        await vm.ReminderUpdate;
        Assert.False(vm.RemindersOn);
        Assert.Contains("Notifications are off", vm.ReminderStatusText);
        Assert.Empty(reminders.Scheduled);
        Assert.False(preferences.RemindsAbout(id));
    }

    [Fact]
    public void OnlyStopsStillAheadAreReminded()
    {
        var date = new DateOnly(2027, 3, 10);
        ItineraryStopDto Stop(int order, TimeOnly? start, ItineraryTimeSlot slot) => new()
        {
            SortOrder = order, TimeSlot = slot, StartTimeLocal = start, EndTimeLocal = null, DisplayName = $"Stop {order}",
            Category = null, ShortDescription = null, DisplayAddress = order == 1 ? " Rua Augusta 1 " : null, DisplayLatitude = null,
            DisplayLongitude = null, EstimatedCost = null, CurrencyCode = null, EstimatedVisitMinutes = 60, TravelMinutesFromPrevious = null
        };
        var plan = new TripItineraryDto(1, 1, true,
        [
            new ItineraryDayDto
            {
                DayNumber = 1, ItineraryDate = date, Theme = null, Notes = null,
                Stops = [Stop(1, new(9, 0), ItineraryTimeSlot.Morning), Stop(2, new(11, 15), ItineraryTimeSlot.Morning), Stop(3, null, ItineraryTimeSlot.Evening)]
            }
        ]);
        var found = StopReminders.For(7, plan, 15, date.ToDateTime(new TimeOnly(10, 0)));
        Assert.Equal(["Next: Stop 2 at 11:15", "Next: Stop 3 this evening"], found.Select(r => r.Title));
        Assert.Equal([date.ToDateTime(new TimeOnly(11, 0)), date.ToDateTime(new TimeOnly(18, 45))], found.Select(r => r.At));
        Assert.Equal([StopReminders.IdFor(7, 1, 2), StopReminders.IdFor(7, 1, 3)], found.Select(r => r.Id));
        Assert.All(found, r => Assert.Contains(r.Id, StopReminders.IdsOf(7)));
        Assert.DoesNotContain(StopReminders.IdFor(7, 1, 2), StopReminders.IdsOf(8));
        Assert.Equal("In 15 minutes · Rua Augusta 1", StopReminders.For(7, plan, 15, date.ToDateTime(new TimeOnly(6, 0)))[0].Text);
    }
}