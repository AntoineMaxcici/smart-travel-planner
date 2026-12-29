using Android.App;
using Android.Content;
using AndroidX.Core.App;

namespace TravelPlanner.Maui.Platforms.Android;

/// <summary>Shows a "next stop" reminder when its alarm goes off (scheduled by MauiReminderScheduler).</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class StopReminderReceiver : BroadcastReceiver
{
    public const string ChannelId = "stop_reminders";
    public const string IdExtra = "reminder_id";
    public const string TitleExtra = "reminder_title";
    public const string TextExtra = "reminder_text";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null) return;
        var id = intent.GetIntExtra(IdExtra, 0);
        EnsureChannel(context);
        var open = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? "");
        var tap = open is null ? null
            : PendingIntent.GetActivity(context, id, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        var notification = new NotificationCompat.Builder(context, ChannelId)
            .SetSmallIcon(global::Android.Resource.Drawable.IcPopupReminder)
            .SetContentTitle(intent.GetStringExtra(TitleExtra))
            .SetContentText(intent.GetStringExtra(TextExtra))
            .SetPriority(NotificationCompat.PriorityHigh)
            .SetCategory(NotificationCompat.CategoryReminder)
            .SetAutoCancel(true)
            .SetContentIntent(tap)
            .Build();
        var manager = NotificationManagerCompat.From(context);
        if (manager.AreNotificationsEnabled()) manager.Notify(id, notification);
    }

    public static void EnsureChannel(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
        if (manager?.GetNotificationChannel(ChannelId) is not null) return;
        manager?.CreateNotificationChannel(new NotificationChannel(ChannelId, "Next stop reminders", NotificationImportance.High)
        {
            Description = "A notification shortly before each stop of a trip"
        });
    }
}