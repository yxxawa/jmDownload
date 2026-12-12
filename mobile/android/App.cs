using Android.App;
using Android.Runtime;
using Android.Util;
using DesktopShell.NativeBackend;
using System.Text;

namespace JmDownload.Mobile;

internal static class AppLog
{
    private const string Tag = "JmDownload";
    private static string? _file;
    private static bool _initialized;

    /// <summary>第一次写日志时再定位日志文件，避免依赖自定义 Application 子类。</summary>
    private static void EnsureFile()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            var files = Android.App.Application.Context.FilesDir!.AbsolutePath;
            _file = Path.Combine(files, "jm-mobile.log");
            if (File.Exists(_file) && new FileInfo(_file).Length > 512 * 1024) File.Delete(_file);
        }
        catch { _file = null; }
    }

    public static void Info(string message) => Write("I", message);
    public static void Error(string message) => Write("E", message);

    private static void Write(string level, string message)
    {
        EnsureFile();
        if (level == "E") Log.Error(Tag, message); else Log.Info(Tag, message);
        if (_file is null) return;
        try
        {
            File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}", Encoding.UTF8);
        }
        catch { }
    }
}

/// <summary>
/// 进程内保存本地后端实例。它直接复用电脑端 NativeBackend 的同一份实现，
/// 因此搜索、下载、图片还原、导出与阅读行为与电脑端完全一致。
/// </summary>
internal static class BackendHost
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static NativeBackendServer? _server;

    public static int Port { get; private set; }
    public static string Token { get; private set; } = string.Empty;
    public static string BaseUrl => $"http://127.0.0.1:{Port}";

    public static async Task<int> StartAsync(Android.Content.Context context)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_server is not null) return Port;
            var files = context.FilesDir!.AbsolutePath;
            var dataRoot = Path.Combine(files, "data");
            Directory.CreateDirectory(dataRoot);

            var app = context.ApplicationContext!;
            var directory = DefaultDownloadDirectory;
            var store = new AppConfigStore(dataRoot, directory);
#if ANDROID_DOWNLOAD_CHECK
            store.Save(new AppConfigDto { BaseDir = PublicDownloadDirectory });
#endif
            var config = store.Load();
            // v1.3.6 wrote an inaccessible public path even if permission was declined.
            // Never move files or silently redirect a user's custom directory.
            if (config.BaseDir.StartsWith("/system/", StringComparison.Ordinal) ||
                !Path.IsPathFullyQualified(config.BaseDir) ||
                (config.BaseDir == PublicDownloadDirectory && !MainActivity.HasAllFilesAccess()))
            {
                config.BaseDir = directory;
                store.Save(config);
            }

            JmClient? client = null;
#if ANDROID_DOWNLOAD_CHECK
            client = await DownloadCheck.SeedAsync(dataRoot).ConfigureAwait(false);
#endif
            var server = new NativeBackendServer(dataRoot, client, projectRoot: Path.Combine(files, "no-source"),
                defaultDownloadDir: directory);
            server.DownloadStarted += () => BackendService.StartForDownload(app);
            await server.StartAsync(new Progress<string>(AppLog.Info)).ConfigureAwait(false);

            _server = server;
#if ANDROID_DOWNLOAD_CHECK
            _ = DownloadCheck.VerifyAsync(server);
#endif
            Port = server.Port;
            Token = server.Token;
            AppLog.Info($"本地服务已启动 {server.BaseUri}");

            return Port;
        }
        catch (Exception exception)
        {
            AppLog.Error("本地服务启动失败: " + exception);
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static DownloadSnapshot? Downloads => _server?.Downloads;
    public static void CancelDownloads() => _server?.StopDownloads();

    // Accessible without storage permissions, including on Android 11+.
    public static string DefaultDownloadDirectory { get; } = Path.Combine(
        Application.Context.GetExternalFilesDir(null)?.AbsolutePath ?? Application.Context.FilesDir!.AbsolutePath,
        "JMDownload");

    public static string PublicDownloadDirectory => Path.Combine(
        Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath, "JMDownload");
}
