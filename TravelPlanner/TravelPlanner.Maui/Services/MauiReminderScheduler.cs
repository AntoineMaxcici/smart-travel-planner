using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

/// <summary>
/// "Next stop" reminders. Android schedules them with the system (AlarmManager), so they arrive with the
/// app closed. Windows has no such schedule for this unpackaged app: reminders show while Triply is running.
/// </summary>
public sealed class MauiReminderScheduler(TimeProvider clock) : IReminderScheduler
{
#if ANDROID
    public async Task<bool> EnableAsync()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33)
                && await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.PostNotifications>) != PermissionStatus.Granted)
                return false;
            var context = global::Android.App.Application.Context;
            Platforms.Android.StopReminderReceiver.EnsureChannel(context);
            return AndroidX.Core.App.NotificationManagerCompat.From(context).AreNotificationsEnabled();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Notifications unavailable: {ex.Message}");
            return false;
        }
    }

    // Alarms with the system's AlarmManager, so a reminder arrives with the app closed. Exact where the phone
    // allows it (Android 12+ asks the user), within a few minutes otherwise.
    public async Task ScheduleAsync(int tripId, IReadOnlyList<StopReminder> reminders)
    {
        await CancelAsync(tripId);
        var context = global::Android.App.Application.Context;
        if (context.GetSystemService(global::Android.Content.Context.AlarmService) is not global::Android.App.AlarmManager alarms) return;
        var exact = !OperatingSystem.IsAndroidVersionAtLeast(31) || alarms.CanScheduleExactAlarms();
        var now = clock.GetLocalNow().DateTime;
        foreach (var reminder in reminders.Where(r => r.At > now))
        {
            var intent = new global::Android.Content.Intent(context, typeof(Platforms.Android.StopReminderReceiver))
                .PutExtra(Platforms.Android.StopReminderReceiver.IdExtra, reminder.Id)
                .PutExtra(Platforms.Android.StopReminderReceiver.TitleExtra, reminder.Title)
                .PutExtra(Platforms.Android.StopReminderReceiver.TextExtra, reminder.Text);
            var pending = global::Android.App.PendingIntent.GetBroadcast(context, reminder.Id, intent,
                global::Android.App.PendingIntentFlags.UpdateCurrent | global::Android.App.PendingIntentFlags.Immutable);
            if (pending is null) continue;
            var at = new DateTimeOffset(DateTime.SpecifyKind(reminder.At, DateTimeKind.Local)).ToUnixTimeMilliseconds();
            if (exact) alarms.SetExactAndAllowWhileIdle(global::Android.App.AlarmType.RtcWakeup, at, pending);
            else alarms.SetAndAllowWhileIdle(global::Android.App.AlarmType.RtcWakeup, at, pending);
        }
    }

    public Task CancelAsync(int tripId)
    {
        var context = global::Android.App.Application.Context;
        if (context.GetSystemService(global::Android.Content.Context.AlarmService) is not global::Android.App.AlarmManager alarms)
            return Task.CompletedTask;
        foreach (var id in StopReminders.IdsOf(tripId))
        {
            var intent = new global::Android.Content.Intent(context, typeof(Platforms.Android.StopReminderReceiver));
            var pending = global::Android.App.PendingIntent.GetBroadcast(context, id, intent,
                global::Android.App.PendingIntentFlags.NoCreate | global::Android.App.PendingIntentFlags.Immutable);
            if (pending is null) continue;
            alarms.Cancel(pending);
            pending.Cancel();
        }
        return Task.CompletedTask;
    }
#elif WINDOWS
    private readonly Lock gate = new();
    private readonly Dictionary<int, List<(StopReminder Reminder, ITimer Timer)>> scheduled = [];
    private bool registered;

    public Task<bool> EnableAsync()
    {
        try
        {
            lock (gate)
            {
                if (!registered) Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Register();
                registered = true;
            }
            return Task.FromResult(Microsoft.Windows.AppNotifications.AppNotificationManager.IsSupported());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Notifications unavailable: {ex.Message}");
            return Task.FromResult(false);
        }
    }

    public async Task ScheduleAsync(int tripId, IReadOnlyList<StopReminder> reminders)
    {
        await CancelAsync(tripId);
        if (!await EnableAsync()) return;
        var now = clock.GetLocalNow().DateTime;
        lock (gate)
        {
            // A timer waits at most about 49 days; reminders further away are set when the trip is opened nearer the time.
            scheduled[tripId] = reminders
                .Where(reminder => reminder.At > now && reminder.At - now < TimeSpan.FromDays(40))
                .Select(reminder => (reminder, clock.CreateTimer(_ => Show(reminder), null, reminder.At - now, Timeout.InfiniteTimeSpan)))
                .ToList();
        }
    }

    public Task CancelAsync(int tripId)
    {
        lock (gate)
        {
            if (scheduled.Remove(tripId, out var timers))
                foreach (var (_, timer) in timers) timer.Dispose();
        }
        return Task.CompletedTask;
    }

    private static void Show(StopReminder reminder)
    {
        try
        {
            var notification = new Microsoft.Windows.AppNotifications.Builder.AppNotificationBuilder()
                .AddText(reminder.Title).AddText(reminder.Text).BuildNotification();
            Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not show a reminder: {ex.Message}");
        }
    }
#else
    public Task<bool> EnableAsync() => Task.FromResult(false);
    public Task ScheduleAsync(int tripId, IReadOnlyList<StopReminder> reminders) => Task.CompletedTask;
    public Task CancelAsync(int tripId) => Task.CompletedTask;
#endif
}