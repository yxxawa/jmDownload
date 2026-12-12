using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace JmDownload.Mobile;

/// <summary>
/// 前台服务：让本地后端在应用退到后台后继续下载，并在通知栏显示进度。
/// 没有它，Android 会在内存紧张时直接杀掉进程，正在进行的下载就会中断。
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync, Label = "@string/app_name")]
public class BackendService : Service
{
    public const int NotificationId = 710421;
    private const string ChannelId = "jm-download";

    private readonly Handler _main = new(Looper.MainLooper!);
    private Timer? _timer;
    private int _startId;

    internal static void StartForDownload(Context context)
    {
        try
        {
            var intent = new Intent(context, typeof(BackendService));
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O) context.StartForegroundService(intent);
            else context.StartService(intent);
        }
        catch (Exception error)
        {
            // A vendor background restriction must not abort the foreground download.
            AppLog.Error("无法启用后台下载：" + error.Message);
        }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        CreateChannel();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        _startId = startId;
        StartForegroundCompat(BuildNotification(GetString(Resource.String.notification_idle)));
        _timer ??= new Timer(_ => _main.Post(RefreshNotification), null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        return StartCommandResult.NotSticky;
    }

    private void RefreshNotification()
    {
        if (_timer is null) return;
        var snapshot = BackendHost.Downloads;
        if (snapshot?.Running != true)
        {
            StopSelf(_startId);
            return;
        }
        var remaining = snapshot.Tasks.Count(t => t.Status is "running" or "queued" or "stopping");
        try
        {
            var text = GetString(Resource.String.notification_running, remaining);
            var manager = (NotificationManager?)GetSystemService(NotificationService);
            manager?.Notify(NotificationId, BuildNotification(text));
        }
        catch (Exception error) { AppLog.Error("更新下载通知失败：" + error.Message); }
    }

    public override void OnTimeout(int startId, ForegroundService fgsType)
    {
        BackendHost.CancelDownloads();
        StopSelf(startId);
    }

    public override void OnDestroy()
    {
        _timer?.Dispose();
        _timer = null;
        // The WebView owns the in-process server, not the transient download notification.
        base.OnDestroy();
    }

    private void CreateChannel()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        if (manager is null) return;
        var channel = new NotificationChannel(ChannelId, GetString(Resource.String.notification_channel_name), NotificationImportance.Low)
        {
            Description = GetString(Resource.String.notification_channel_description)
        };
        channel.SetShowBadge(false);
        manager.CreateNotificationChannel(channel);
    }

    private Notification BuildNotification(string text)
    {
        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.SingleTop);
        var pending = PendingIntent.GetActivity(this, 0, intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var builder = Build.VERSION.SdkInt >= BuildVersionCodes.O
            ? new Notification.Builder(this, ChannelId)
            : new Notification.Builder(this);
        builder
            .SetContentTitle(GetString(Resource.String.notification_title))
            .SetContentText(text)
            .SetSmallIcon(Resource.Drawable.ic_stat_download)
            .SetContentIntent(pending)
            .SetOngoing(true)
            .SetShowWhen(false);
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) builder.SetPriority((int)NotificationPriority.Low);
        return builder.Build()!;
    }

    private void StartForegroundCompat(Notification notification)
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            StartForeground(NotificationId, notification, ForegroundService.TypeDataSync);
        else
            StartForeground(NotificationId, notification);
    }
}
