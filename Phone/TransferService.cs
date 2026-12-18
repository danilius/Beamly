using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Android.OS;

namespace Beamly.Phone;

/// <summary>
/// Keeps a download alive with the screen off: a foreground service with a progress notification,
/// a partial wake lock and a high-performance Wi-Fi lock. The copying itself runs in Work.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class TransferService : Service
{
    const string Channel = "transfers", CancelAction = "beamly.cancel";
    const int Id = 1;
    PowerManager.WakeLock? wake;
    WifiManager.WifiLock? wifi;
    bool seenRunning;
    DateTime lastUpdate;

    public static void Start(Context c)
    {
        var intent = new Intent(c, typeof(TransferService));
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O) c.StartForegroundService(intent);
        else c.StartService(intent);
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == CancelAction) { Work.Cancel(); return StartCommandResult.NotSticky; }
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        manager.CreateNotificationChannel(new NotificationChannel(Channel, "Transfers", NotificationImportance.Low));
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q) StartForeground(Id, Compose(), ForegroundService.TypeDataSync);
        else StartForeground(Id, Compose());
        wake ??= ((PowerManager)GetSystemService(PowerService)!).NewWakeLock(WakeLockFlags.Partial, "beamly:transfer");
        wake!.SetReferenceCounted(false);
        wake.Acquire((long)TimeSpan.FromHours(6).TotalMilliseconds); // Safety cap; released when the copy ends.
#pragma warning disable CA1422
        wifi ??= ((WifiManager)ApplicationContext!.GetSystemService(WifiService)!).CreateWifiLock(
            Build.VERSION.SdkInt >= BuildVersionCodes.Q ? Android.Net.WifiMode.FullLowLatency : Android.Net.WifiMode.FullHighPerf, "beamly:transfer");
#pragma warning restore CA1422
        wifi!.SetReferenceCounted(false);
        wifi.Acquire();
        Work.Changed -= Update;
        Work.Changed += Update;
        // The download is started on the same thread just after this service is requested,
        // so it is running by now unless it has already ended.
        if (!Work.Running) Finish();
        return StartCommandResult.NotSticky;
    }

    Notification Compose()
    {
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var cancel = PendingIntent.GetService(this, 1, new Intent(this, typeof(TransferService)).SetAction(CancelAction),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
#pragma warning disable CA1422
        var builder = (Build.VERSION.SdkInt >= BuildVersionCodes.O ? new Notification.Builder(this, Channel) : new Notification.Builder(this))
            .SetSmallIcon(Android.Resource.Drawable.StatSysDownload)
            .SetContentTitle(Work.Headline)
            .SetContentText(Work.Status)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetContentIntent(open)
            .SetProgress(100, (int)Work.Progress, !Work.Copying);
        builder.AddAction(new Notification.Action.Builder((int)0, "Cancel", cancel).Build());
#pragma warning restore CA1422
        return builder.Build()!;
    }

    void Update()
    {
        if (Work.Running) seenRunning = true;
        if (seenRunning && !Work.Running) { Finish(); return; }
        // Throttle: the transfer reports progress many times a second.
        if (DateTime.UtcNow - lastUpdate < TimeSpan.FromMilliseconds(700)) return;
        lastUpdate = DateTime.UtcNow;
        ((NotificationManager)GetSystemService(NotificationService)!).Notify(Id, Compose());
    }

    void Finish()
    {
        Work.Changed -= Update;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.N) StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    public override void OnDestroy()
    {
        Work.Changed -= Update;
        if (wake?.IsHeld == true) wake.Release();
        if (wifi?.IsHeld == true) wifi.Release();
        base.OnDestroy();
    }
}
