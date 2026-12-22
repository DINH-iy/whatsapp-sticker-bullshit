using Microsoft.AspNetCore.Components.WebView;

namespace StickerApp;

/// <summary>
/// Lets the app's own page record with the microphone (Record tab in the sound editor). Pages from anywhere
/// else are refused. The system permission is asked first by <see cref="Services.NativeMicrophoneAccess"/>.
/// </summary>
public partial class MainPage
{
#if ANDROID
    // The existing WebChromeClient (which picks files for InputFile) can only be read on Android 8+.
    internal static bool CanPassMicrophoneToWebView => OperatingSystem.IsAndroidVersionAtLeast(26);
#else
    internal static bool CanPassMicrophoneToWebView => true;
#endif

    private static bool IsAppOrigin(string? host) => host is "0.0.0.0" or "0.0.0.1" or "localhost";

    private static void PassMicrophone(BlazorWebViewInitializedEventArgs args)
    {
#if ANDROID
        var webView = args.WebView;
        // Sticker sounds start after the tap has gone through .NET, so they must not need a fresh tap.
        webView.Settings.MediaPlaybackRequiresUserGesture = false;
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        if (webView.WebChromeClient is { } inner) webView.SetWebChromeClient(new MicrophoneChromeClient(inner));
#elif IOS
        var webView = args.WebView;
        webView.UIDelegate = new MicrophoneUIDelegate(webView.UIDelegate);
#endif
    }

#if ANDROID
    private sealed class MicrophoneChromeClient(Android.Webkit.WebChromeClient inner) : Android.Webkit.WebChromeClient
    {
        public override void OnPermissionRequest(Android.Webkit.PermissionRequest? request)
        {
            if (request is null) return;
            var resources = request.GetResources() ?? [];
            var granted = IsAppOrigin(request.Origin?.Host)
                && resources.Length > 0
                && resources.All(resource => resource == Android.Webkit.PermissionRequest.ResourceAudioCapture)
                && AndroidX.Core.Content.ContextCompat.CheckSelfPermission(Platform.AppContext, Android.Manifest.Permission.RecordAudio) == Android.Content.PM.Permission.Granted;
            if (granted) request.Grant(resources); else request.Deny();
        }

        public override bool OnShowFileChooser(Android.Webkit.WebView? webView, Android.Webkit.IValueCallback? filePathCallback, FileChooserParams? fileChooserParams) =>
            inner.OnShowFileChooser(webView, filePathCallback, fileChooserParams);

        public override bool OnCreateWindow(Android.Webkit.WebView? view, bool isDialog, bool isUserGesture, Android.OS.Message? resultMsg) =>
            inner.OnCreateWindow(view, isDialog, isUserGesture, resultMsg);

        public override bool OnConsoleMessage(Android.Webkit.ConsoleMessage? consoleMessage) => inner.OnConsoleMessage(consoleMessage);
        public override void OnProgressChanged(Android.Webkit.WebView? view, int newProgress) => inner.OnProgressChanged(view, newProgress);
        public override void OnReceivedTitle(Android.Webkit.WebView? view, string? title) => inner.OnReceivedTitle(view, title);
        public override void OnCloseWindow(Android.Webkit.WebView? window) => inner.OnCloseWindow(window);
        public override bool OnJsAlert(Android.Webkit.WebView? view, string? url, string? message, Android.Webkit.JsResult? result) => inner.OnJsAlert(view, url, message, result);
        public override bool OnJsConfirm(Android.Webkit.WebView? view, string? url, string? message, Android.Webkit.JsResult? result) => inner.OnJsConfirm(view, url, message, result);
        public override bool OnJsPrompt(Android.Webkit.WebView? view, string? url, string? message, string? defaultValue, Android.Webkit.JsPromptResult? result) => inner.OnJsPrompt(view, url, message, defaultValue, result);
    }
#elif IOS
    private sealed class MicrophoneUIDelegate(WebKit.IWKUIDelegate? inner) : WebKit.WKUIDelegate
    {
        public override void RequestMediaCapturePermission(WebKit.WKWebView webView, WebKit.WKSecurityOrigin origin, WebKit.WKFrameInfo frame, WebKit.WKMediaCaptureType type, Action<WebKit.WKPermissionDecision> decisionHandler) =>
            decisionHandler(IsAppOrigin(origin.Host) && type == WebKit.WKMediaCaptureType.Microphone
                ? WebKit.WKPermissionDecision.Grant
                : WebKit.WKPermissionDecision.Deny);

        // BlazorWebView's own delegate shows alert() and confirm(): pass those on. The app never uses prompt().
        public override void RunJavaScriptAlertPanel(WebKit.WKWebView webView, string message, WebKit.WKFrameInfo frame, Action completionHandler)
        {
            if (Responds("webView:runJavaScriptAlertPanelWithMessage:initiatedByFrame:completionHandler:")) inner!.RunJavaScriptAlertPanel(webView, message, frame, completionHandler);
            else completionHandler();
        }

        public override void RunJavaScriptConfirmPanel(WebKit.WKWebView webView, string message, WebKit.WKFrameInfo frame, Action<bool> completionHandler)
        {
            if (Responds("webView:runJavaScriptConfirmPanelWithMessage:initiatedByFrame:completionHandler:")) inner!.RunJavaScriptConfirmPanel(webView, message, frame, completionHandler);
            else completionHandler(false);
        }

        private bool Responds(string selector) =>
            inner is Foundation.NSObject target && target.RespondsToSelector(new ObjCRuntime.Selector(selector));
    }
#endif
}
