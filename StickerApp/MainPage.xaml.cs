namespace StickerApp;

public partial class MainPage : ContentPage
{
    public MainPage()
    {
        InitializeComponent();
#if IOS
        BackgroundColor = Color.FromArgb(Preferences.Default.Get("native.background", "#eef2f0"));
        blazorWebView.BlazorWebViewInitialized += (_, args) => EnableBackGesture(args.WebView);
        // Sound previews play inside the page instead of opening the full-screen player.
        // Sticker sounds start after the tap has gone through .NET, so they must not need a fresh tap.
        blazorWebView.BlazorWebViewInitializing += (_, args) =>
        {
            args.Configuration.AllowsInlineMediaPlayback = true;
            args.Configuration.MediaTypesRequiringUserActionForPlayback = WebKit.WKAudiovisualMediaTypes.None;
        };
#endif
#if ANDROID
        BackgroundColor = StickerApp.Services.AndroidNativeAppearance.Saved.Background;
#endif
#if ANDROID || IOS
        blazorWebView.BlazorWebViewInitialized += (_, args) => PassMicrophone(args);
#if DEBUG
        // Sound video spike on a simulator: SIMCTL_CHILD_STIK_SOUND_SPIKE=1 runs the developer test by itself.
        if (Environment.GetEnvironmentVariable("STIK_SOUND_SPIKE") == "1")
            blazorWebView.StartPath = "/settings?tab=developer&soundspike=auto#sound-video-test";
#endif
        // Keep the WebView inside system bars, cutouts, and the software keyboard.
        SafeAreaEdges = Microsoft.Maui.SafeAreaEdges.All;
#endif
    }

    private int foregroundVersion;
    internal void SetForeground(bool active)
    {
        var version = ++foregroundVersion;
        const string stop = "window.stickerSetForeground?.(false);document.querySelectorAll('video,audio').forEach(media=>media.pause());";
#if ANDROID
        if (blazorWebView.Handler?.PlatformView is Android.Webkit.WebView webView)
        {
            if (active) { webView.ResumeTimers(); webView.OnResume(); webView.EvaluateJavascript("window.stickerSetForeground?.(true)", null); }
            else webView.EvaluateJavascript(stop, new BackgroundResult(webView, () => version == foregroundVersion));
        }
#elif IOS || MACCATALYST
        if (blazorWebView.Handler?.PlatformView is WebKit.WKWebView webView)
            webView.EvaluateJavaScript(active ? "window.stickerSetForeground?.(true)" : stop, (result, error) => { });
#endif
    }
#if ANDROID
    private sealed class BackgroundResult(Android.Webkit.WebView webView, Func<bool> stillBackground) : Java.Lang.Object, Android.Webkit.IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value) { if (stillBackground()) { webView.OnPause(); webView.PauseTimers(); } }
    }
#endif

    internal void DisconnectBlazorHost() => blazorWebView.Handler?.DisconnectHandler();

#if ANDROID
    protected override bool OnBackButtonPressed()
    {
        if (blazorWebView.Handler?.PlatformView is Android.Webkit.WebView webView)
        {
            webView.EvaluateJavascript("window.stickerNavigation ? window.stickerNavigation.back(true) : false", new BackResult());
            return true;
        }
        return base.OnBackButtonPressed();
    }
    private sealed class BackResult : Java.Lang.Object, Android.Webkit.IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value)
        {
            if (value?.ToString() != "true") Platform.CurrentActivity?.MoveTaskToBack(true);
        }
    }
#endif
}
