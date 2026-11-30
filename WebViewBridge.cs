using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace DesktopShell;

public sealed class WebViewBridge
{
    private DesktopBridge? _desktopBridge;

    internal static bool IsAppPage(Uri origin, string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        uri.Scheme == origin.Scheme && uri.IdnHost == origin.IdnHost && uri.Port == origin.Port &&
        uri.UserInfo.Length == 0 && uri.AbsolutePath is "/" or "/index.html";

    public async Task ConfigureAsync(CoreWebView2 webView, Uri origin, string token, Window owner)
    {
        webView.Settings.AreDefaultContextMenusEnabled = false;
#if DEBUG
        webView.Settings.AreDevToolsEnabled = true;
#else
        webView.Settings.AreDevToolsEnabled = false;
#endif
        webView.Settings.IsStatusBarEnabled = false;
        webView.Settings.IsZoomControlEnabled = true;
        webView.NavigationStarting += (_, e) => { if (!IsAppPage(origin, e.Uri)) e.Cancel = true; };
        webView.FrameNavigationStarting += (_, e) => e.Cancel = true;
        webView.NewWindowRequested += (_, e) => e.Handled = true;

        var expected = JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority));
        await webView.AddScriptToExecuteOnDocumentCreatedAsync(
            "if (window === top && location.origin === " + expected +
            " && ['/', '/index.html'].includes(location.pathname)) {" +
            "window.__JMDOWNLOAD_TOKEN__ = " + JsonSerializer.Serialize(token) + ";" +
            "window.__JMDOWNLOAD_DESKTOP__ = !!window.chrome?.webview; }");
        // The application already authorizes its own fetch/image/WebSocket requests.
        // Never attach its bearer token to arbitrary browser requests or redirects.
        _desktopBridge = new DesktopBridge(webView, origin, owner);
    }
}
