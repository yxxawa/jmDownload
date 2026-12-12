using Android.App;
using Path = System.IO.Path;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using System.Text;
using System.Text.Json;

namespace JmDownload.Mobile;

[Activity(
    MainLauncher = true,
    Exported = true,
    Label = "@string/app_name",
    Theme = "@style/AppTheme",
    HardwareAccelerated = true,
    LaunchMode = LaunchMode.SingleTask,
    WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.KeyboardHidden | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Density)]
public class MainActivity : Activity
{
    private const int StorageRequestCode = 4101;
    private const int NotificationRequestCode = 4102;
    private const int ExportRequestCode = 4103;
    private string? _exportSource;

    private static readonly Color LightBackground = Color.ParseColor("#F5F5F5");
    private static readonly Color DarkBackground = Color.ParseColor("#141414");

    private FrameLayout? _root;
    private WebView? _webView;
    private View? _splash;
    private BrandSplashView? _brandSplash;
    private bool _contentStarted;
    private bool _waitingForPageFrame;
    private int _insetLeft = -1, _insetTop = -1, _insetRight = -1, _insetBottom = -1;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        BuildInterface();
        ApplySystemBars(IsSystemDark());
        // Commit the native artwork before WebView starts its relatively expensive engine.
        _root!.ViewTreeObserver!.AddOnDrawListener(new LaunchDrawListener(this));
    }

    protected override void OnDestroy()
    {
        _webView?.StopLoading();
        _webView?.Destroy();
        _webView = null;
        base.OnDestroy();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (_splash is not null) _splash.BringToFront();
        else _webView?.BringToFront();
    }

    /* ───────────────────────── 界面 ───────────────────────── */

    private void BuildInterface()
    {
        _root = new FrameLayout(this);
        _root.SetBackgroundColor(IsSystemDark() ? DarkBackground : LightBackground);
        _root.AddView(BuildSplash(), new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _root.SetOnApplyWindowInsetsListener(new RootInsetsListener(this));
        SetContentView(_root);
    }

    private void StartContent()
    {
        if (_contentStarted || IsFinishing || IsDestroyed) return;
        _contentStarted = true;
        try
        {
            BuildWebView();
            _ = LoadWhenReadyAsync();
        }
        catch (Exception exception)
        {
            _contentStarted = false;
            ShowFailure(exception.Message);
        }
    }

    private void BuildWebView()
    {
        _webView = new WebView(this);
        var settings = _webView.Settings;
        settings.JavaScriptEnabled = true;
        settings.DomStorageEnabled = true;
        settings.DatabaseEnabled = true;
        settings.AllowFileAccess = false;
        settings.AllowContentAccess = false;
        settings.SetSupportZoom(false);
        settings.BuiltInZoomControls = false;
        settings.DisplayZoomControls = false;
        settings.UseWideViewPort = false;
        settings.LoadWithOverviewMode = false;
        settings.CacheMode = CacheModes.Default;
        settings.MediaPlaybackRequiresUserGesture = false;
        settings.SetGeolocationEnabled(false);
        settings.TextZoom = 100;
        _webView.SetBackgroundColor(IsSystemDark() ? DarkBackground : LightBackground);
        _webView.HapticFeedbackEnabled = false;
        _webView.SetWebViewClient(new LocalWebViewClient(this));
        _webView.SetWebChromeClient(new WebChromeClient());

        // Insert underneath the already visible splash; never reveal an empty WebView.
        _root!.AddView(_webView, 0, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    private View BuildSplash()
    {
        _brandSplash = new BrandSplashView(this);
        _brandSplash.SetDark(IsSystemDark());
        _brandSplash.Click += (_, _) =>
        {
            if (_brandSplash?.Clickable != true) return;
            _brandSplash.SetStatus("正在重新打开漫画世界");
            if (!_contentStarted) StartContent();
            else _ = LoadWhenReadyAsync();
        };
        _brandSplash.Clickable = false;
        _splash = _brandSplash;
        return _brandSplash;
    }

    private void HideSplash()
    {
        var splash = _splash;
        if (splash is null || splash.Alpha < 1f && splash.Visibility != ViewStates.Visible) return;
        _splash = null;
        _brandSplash = null;
        splash.Animate()?.Alpha(0f)?.SetDuration(180)?.WithEndAction(new Java.Lang.Runnable(() =>
        {
            splash.Visibility = ViewStates.Gone;
            (_root as ViewGroup)?.RemoveView(splash);
            splash.Dispose();
        }))?.Start();
    }

    /* ───────────────────────── 生命周期 ───────────────────────── */

    private async Task LoadWhenReadyAsync()
    {
        try
        {
            await Task.Run(() => BackendHost.StartAsync(ApplicationContext!)).ConfigureAwait(false);
            RunOnUiThread(() =>
            {
                if (IsFinishing || IsDestroyed) return;
                _waitingForPageFrame = false;
                _brandSplash?.SetStatus("正在翻开首页");
                _webView?.LoadUrl(BackendHost.BaseUrl + "/");
            });
        }
        catch (Exception exception)
        {
            RunOnUiThread(() => ShowFailure(exception.Message));
        }
    }

    private void ShowFailure(string message)
    {
        AppLog.Error("本地服务启动失败：" + message);
        _brandSplash?.SetStatus("启动暂时遇到问题，轻点重试", failed: true);
    }

    internal void OnPageReady()
    {
        // Page load alone does not mean Chromium has rendered the application.
        _webView?.EvaluateJavascript("if(window.__jmAppReady)location.href='jmd://ready'", null);
        _webView?.PostDelayed(() =>
        {
            if (_splash is null || _waitingForPageFrame || IsFinishing || IsDestroyed) return;
            _webView?.EvaluateJavascript("if(window.__jmAppReady)location.href='jmd://ready'", null);
            // Keep the artwork and offer retry if bootstrap failed; never uncover a blank page.
            ShowFailure("首页未能完成初始化，请轻点重试");
        }, 15000);
    }

    private void RevealPageWhenDrawn()
    {
        if (_splash is null || _webView is null || _waitingForPageFrame || IsFinishing || IsDestroyed) return;
        _waitingForPageFrame = true;
        _webView.PostVisualStateCallback(1, new FirstPageFrameCallback(this, _webView));
    }

    /* ───────────────────────── 系统栏 ───────────────────────── */

    private bool IsSystemDark()
    {
        var mode = Resources?.Configuration?.UiMode & Android.Content.Res.UiMode.NightMask;
        return mode == Android.Content.Res.UiMode.NightYes;
    }

    internal void ApplySystemBars(bool dark)
    {
        var window = Window;
        if (window is null) return;
        var background = dark ? DarkBackground : LightBackground;
        _root?.SetBackgroundColor(background);
        _splash?.SetBackgroundColor(background);
        _brandSplash?.SetDark(dark);

        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            window.SetDecorFitsSystemWindows(false);
            window.SetStatusBarColor(Color.Transparent);
            window.SetNavigationBarColor(Color.Transparent);
            var controller = window.InsetsController;
            if (controller is not null)
            {
                var light = (int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);
                controller.SetSystemBarsAppearance(dark ? 0 : light, light);
            }
        }
        else if (Build.VERSION.SdkInt >= BuildVersionCodes.M)
        {
            window.SetStatusBarColor(background);
            window.SetNavigationBarColor(background);
            var flags = window.DecorView!.SystemUiFlags;
            if (dark) flags &= ~(SystemUiFlags.LightStatusBar | SystemUiFlags.LightNavigationBar);
            else flags |= SystemUiFlags.LightStatusBar | SystemUiFlags.LightNavigationBar;
            window.DecorView.SystemUiFlags = flags;
        }
    }

    internal void SetKeepScreenOn(bool enabled) => RunOnUiThread(() =>
    {
        var window = Window;
        if (window is null) return;
        if (enabled) window.AddFlags(WindowManagerFlags.KeepScreenOn);
        else window.ClearFlags(WindowManagerFlags.KeepScreenOn);
    });

    /* 系统栏高度实时同步给页面，横竖屏切换、导航方式变化都会跟着更新。
       注意 WindowInsets 给的是物理像素，而页面用的是 CSS 像素，必须按屏幕密度换算，
       否则留白会按 2~3 倍放大。 */
    internal void ApplyPageInsets(int left, int top, int right, int bottom)
    {
        if (left == _insetLeft && top == _insetTop && right == _insetRight && bottom == _insetBottom) return;
        _insetLeft = left; _insetTop = top; _insetRight = right; _insetBottom = bottom;
        var script = $"window.__jmInsets&&window.__jmInsets({ToCss(left)},{ToCss(top)},{ToCss(right)},{ToCss(bottom)})";
        RunOnUiThread(() => _webView?.EvaluateJavascript(script, null));
    }

    private float Density => Resources?.DisplayMetrics?.Density ?? 1f;

    private int ToCss(int physicalPixels) => physicalPixels <= 0 ? 0 : (int)Math.Round(physicalPixels / Density);

    /// <summary>阅读器要沉浸式阅读时把系统栏藏起来，退出时恢复。</summary>
    private void SetSystemBarsVisible(bool visible)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.R) return;
        var controller = Window?.InsetsController;
        if (controller is null) return;
        controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        if (visible) controller.Show(WindowInsets.Type.SystemBars());
        else controller.Hide(WindowInsets.Type.SystemBars());
    }

    /* 返回键交给页面处理：先收浮层 → 退搜索 → 回「发现」，都没有才退出应用。
       用回调拿结果，页面还没加载完时（拿不到 __jmBack）同样会正常退出，不会出现“按了没反应”。 */
    public override void OnBackPressed()
    {
        var web = _webView;
        if (web is null) { base.OnBackPressed(); return; }
        web.EvaluateJavascript("(window.__jmBack&&window.__jmBack())||'exit'", new BackCallback(this));
    }

    private sealed class BackCallback : Java.Lang.Object, Android.Webkit.IValueCallback
    {
        private readonly MainActivity _activity;
        public BackCallback(MainActivity activity) => _activity = activity;

        public void OnReceiveValue(Java.Lang.Object? value)
        {
            var result = value?.ToString()?.Trim('"') ?? "exit";
            if (result == "handled") return;
            _activity.ExitApp();
        }
    }

    /// <summary>页面自己判断已经无路可退时调用。</summary>
    internal void ExitApp() => RunOnUiThread(Finish);

    /* ───────────────────────── 权限 ───────────────────────── */

    private void RequestNotificationPermission()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu) return;
        if (CheckSelfPermission(Android.Manifest.Permission.PostNotifications) == Permission.Granted) return;
        var prefs = GetSharedPreferences("jm-mobile", FileCreationMode.Private)!;
        if (prefs.GetBoolean("notification-asked", false)) return;
        prefs.Edit()!.PutBoolean("notification-asked", true)!.Apply();
        RequestPermissions([Android.Manifest.Permission.PostNotifications], NotificationRequestCode);
    }

    internal static bool HasAllFilesAccess()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R) return Android.OS.Environment.IsExternalStorageManager;
        return Android.App.Application.Context.CheckSelfPermission(Android.Manifest.Permission.WriteExternalStorage) == Permission.Granted;
    }

    internal void RequestAllFilesAccess()
    {
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                if (Android.OS.Environment.IsExternalStorageManager)
                {
                    Toast.MakeText(this, "已经可以读写手机存储", ToastLength.Short)?.Show();
                    return;
                }
                var intent = new Intent(Settings.ActionManageAppAllFilesAccessPermission, Android.Net.Uri.Parse("package:" + PackageName));
                StartActivityForResult(intent, StorageRequestCode);
            }
            else
            {
                RequestPermissions([Android.Manifest.Permission.WriteExternalStorage, Android.Manifest.Permission.ReadExternalStorage], StorageRequestCode);
            }
        }
        catch (Exception exception)
        {
            AppLog.Error("申请存储权限失败: " + exception.Message);
            Toast.MakeText(this, "无法打开权限页面，请在系统设置中授予「所有文件访问」", ToastLength.Long)?.Show();
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == StorageRequestCode) SyncStorageAccess();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == StorageRequestCode) SyncStorageAccess();
        if (requestCode == ExportRequestCode && _exportSource is { } source)
        {
            _exportSource = null;
            if (resultCode == Result.Ok && data?.Data is { } tree)
                _ = ExportDownloads.CopyAsync(ApplicationContext!, source, tree);
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        SyncStorageAccess();
    }

    private void SyncStorageAccess() => _webView?.EvaluateJavascript(
        $"window.__jmStorageChanged?.({JsonSerializer.Serialize(HasAllFilesAccess())})", null);

    /* ───────────────────────── 原生能力 ───────────────────────── */

    internal string InjectedBootstrap(string html)
    {
        var script = "<script>"
            + $"window.__JMDOWNLOAD_TOKEN__={JsonSerializer.Serialize(BackendHost.Token)};"
            + "window.__JMDOWNLOAD_DESKTOP__=false;"
            + "window.__JMDOWNLOAD_PLATFORM__=\"android\";"
            + $"window.__JMDOWNLOAD_DIRECTORY__={JsonSerializer.Serialize(BackendHost.DefaultDownloadDirectory)};"
            + $"window.__JMDOWNLOAD_PUBLIC__={JsonSerializer.Serialize(BackendHost.PublicDownloadDirectory)};"
            + $"window.__JMDOWNLOAD_STORAGE__={(HasAllFilesAccess() ? "true" : "false")};"
            + $"window.__JMDOWNLOAD_INSETS__={{left:{ToCss(_insetLeft)},top:{ToCss(_insetTop)},right:{ToCss(_insetRight)},bottom:{ToCss(_insetBottom)}}};"
            + "</script>";
        var head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
        return head < 0 ? script + html : html.Insert(head + 6, script);
    }

    internal void HandleNativeAction(string url)
    {
        Android.Net.Uri? uri = null;
        try { uri = Android.Net.Uri.Parse(url); } catch { }
        if (uri is null) return;
        switch (uri.Host)
        {
            case "ready":
                RevealPageWhenDrawn();
                break;
            case "open-folder":
                OpenFolder(uri.GetQueryParameter("path") ?? string.Empty);
                break;
            case "download-started":
                RequestNotificationPermission();
                break;
            case "request-storage":
                RequestAllFilesAccess();
                break;
            case "screen":
                SetKeepScreenOn(uri.GetQueryParameter("on") == "1");
                break;
            case "system-bars":
                SetSystemBarsVisible(uri.GetQueryParameter("visible") != "0");
                break;
            case "theme":
                ApplySystemBars(uri.GetQueryParameter("dark") == "1");
                break;
            case "exit":
                ExitApp();
                break;
            case "toast":
                Toast.MakeText(this, uri.GetQueryParameter("text") ?? string.Empty, ToastLength.Short)?.Show();
                break;
            case "haptic":
                _webView?.PerformHapticFeedback(
                    uri.GetQueryParameter("kind") == "strong"
                        ? FeedbackConstants.LongPress
                        : FeedbackConstants.VirtualKey);
                break;
        }
    }

    internal void OpenFolder(string path)
    {
        var directory = string.IsNullOrWhiteSpace(path) ? BackendHost.DefaultDownloadDirectory : path;
        try
        {
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            var root = BackendHost.DefaultDownloadDirectory;
            if (directory == root || directory.StartsWith(root + "/", StringComparison.Ordinal))
            {
                if (BackendHost.Downloads?.Running == true)
                {
                    Toast.MakeText(this, "请等待当前队列结束后再导出", ToastLength.Short)?.Show();
                    return;
                }
                if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Toast.MakeText(this, "还没有可导出的下载文件", ToastLength.Short)?.Show();
                    return;
                }
                _exportSource = directory;
                StartActivityForResult(new Intent(Intent.ActionOpenDocumentTree), ExportRequestCode);
                return;
            }
            var external = Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath;
            if (!string.IsNullOrEmpty(external) && directory.StartsWith(external + "/", StringComparison.Ordinal))
            {
                var relative = directory[external.Length..].Trim('/', '\\');
                if (!string.IsNullOrEmpty(relative))
                {
                    var document = Android.Provider.DocumentsContract.BuildDocumentUri("com.android.externalstorage.documents", "primary:" + relative);
                    var view = new Intent(Intent.ActionView);
                    view.SetDataAndType(document, Android.Provider.DocumentsContract.Document.MimeTypeDir);
                    view.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
                    // Always offer an app choice, including when a default file manager is set.
                    using var chooser = Intent.CreateChooser(view, "选择打开文件夹的应用");
                    StartActivity(chooser);
                    return;
                }
            }
        }
        catch (Exception exception)
        {
            AppLog.Error("打开目录失败: " + exception.Message);
        }
        Toast.MakeText(this, "文件保存在：" + directory, ToastLength.Long)?.Show();
    }

    private sealed class LaunchDrawListener : Java.Lang.Object, ViewTreeObserver.IOnDrawListener
    {
        private readonly MainActivity _activity;
        private bool _scheduled;
        internal LaunchDrawListener(MainActivity activity) => _activity = activity;

        public void OnDraw()
        {
            if (_scheduled) return;
            _scheduled = true;
            // Posting from OnDraw schedules the expensive work after this draw has completed.
            _activity._root?.Post(() =>
            {
                var observer = _activity._root?.ViewTreeObserver;
                if (observer?.IsAlive == true) observer.RemoveOnDrawListener(this);
                _activity.StartContent();
            });
        }
    }

    private sealed class FirstPageFrameCallback : WebView.VisualStateCallback
    {
        private readonly MainActivity _activity;
        private readonly WebView _view;
        internal FirstPageFrameCallback(MainActivity activity, WebView view)
        {
            _activity = activity;
            _view = view;
        }

        public override void OnComplete(long requestId)
        {
            if (!_activity.IsFinishing && !_activity.IsDestroyed && ReferenceEquals(_view, _activity._webView))
                _activity.HideSplash();
        }
    }

    /// <summary>
    /// 真正的全屏：内容和背景一直铺满整块屏幕（连状态栏、手势条下面也是），
    /// 只把系统栏的高度告诉页面，由 CSS 自己去避开 —— 这样背景能连贯到屏幕边缘，
    /// 而不是在系统栏位置留一条纯色带。
    /// </summary>
    private sealed class RootInsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        private readonly MainActivity _activity;
        public RootInsetsListener(MainActivity activity) => _activity = activity;

        public WindowInsets OnApplyWindowInsets(View view, WindowInsets insets)
        {
            if (insets is null) return insets!;
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                // Edge-to-edge disables automatic resize on some WebViews. Lay out the
                // WebView above the IME instead of hiding the sheet's input and CTA.
                var keyboard = insets.GetInsets(WindowInsets.Type.Ime()).Bottom;
                if (view.PaddingBottom != keyboard) view.SetPadding(0, 0, 0, keyboard);
                _activity.ApplyPageInsets(bars.Left, bars.Top, bars.Right, keyboard > 0 ? 0 : bars.Bottom);
                if (keyboard > 0)
                {
                    using var builder = new WindowInsets.Builder(insets);
                    return builder.SetInsets(WindowInsets.Type.Ime(), Insets.None!)!.Build()!;
                }
            }
            return insets!;
        }
    }

    private sealed class LocalWebViewClient : WebViewClient
    {
        private readonly MainActivity _activity;
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };

        public LocalWebViewClient(MainActivity activity) => _activity = activity;

        private static bool IsShell(string? url) =>
            System.Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "http" &&
            uri.Host == "127.0.0.1" && uri.Port == BackendHost.Port && uri.UserInfo.Length == 0 &&
            uri.AbsolutePath is "/" or "/index.html";

        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request)
        {
            var url = request?.Url?.ToString() ?? string.Empty;
            if (url.StartsWith("jmd://", StringComparison.Ordinal))
            {
                if (request?.IsForMainFrame == true && IsShell(view?.Url)) _activity.HandleNativeAction(url);
                return true;
            }
            return request?.IsForMainFrame != true || !IsShell(url);
        }

        public override WebResourceResponse? ShouldInterceptRequest(WebView? view, IWebResourceRequest? request)
        {
            var uri = request?.Url;
            if (request?.IsForMainFrame != true || uri == null || !IsShell(uri.ToString())) return null;
            var path = uri.Path ?? "/";
            if (path != "/" && path != "/index.html") return null;
            try
            {
                var html = _http.GetStringAsync($"{BackendHost.BaseUrl}/index.html").GetAwaiter().GetResult();
                var bytes = Encoding.UTF8.GetBytes(_activity.InjectedBootstrap(html));
                return new WebResourceResponse("text/html", "utf-8", new MemoryStream(bytes));
            }
            catch (Exception exception)
            {
                AppLog.Error("首页注入失败: " + exception.Message);
                return null;
            }
        }

        public override void OnPageFinished(WebView? view, string? url) => _activity.OnPageReady();
    }
}
