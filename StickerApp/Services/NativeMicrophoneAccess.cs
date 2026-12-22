using StickerApp.Shared.Services;

namespace StickerApp.Services;

/// <summary>
/// Microphone permission through MAUI. Asked only when the person taps Record; recording itself runs in the WebView,
/// which the platform wrappers in MainPage.Microphone.cs allow for the app's own page only.
/// </summary>
public sealed class NativeMicrophoneAccess : IMicrophoneAccess
{
    public bool CanOpenSettings => true;
    public void OpenSettings() => AppInfo.Current.ShowSettingsUI();

    public async Task<DeviceAccess> CheckAsync()
    {
        if (!MainPage.CanPassMicrophoneToWebView) return DeviceAccess.Unavailable;
        var status = await MainThread.InvokeOnMainThreadAsync(Permissions.CheckStatusAsync<Permissions.Microphone>);
        return status switch
        {
            PermissionStatus.Granted => DeviceAccess.Granted,
#if IOS
            // iOS asks once; after "Don't Allow" only Settings can change it.
            PermissionStatus.Denied => DeviceAccess.Blocked,
#endif
            _ => DeviceAccess.Denied,
        };
    }

    public async Task<DeviceAccess> RequestAsync()
    {
        if (!MainPage.CanPassMicrophoneToWebView) return DeviceAccess.Unavailable;
        var status = await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.Microphone>);
        if (status == PermissionStatus.Granted) return DeviceAccess.Granted;
#if ANDROID
        // After "Don't allow" twice (or "Don't ask again"), Android stops showing the prompt.
        return Permissions.ShouldShowRationale<Permissions.Microphone>() ? DeviceAccess.Denied : DeviceAccess.Blocked;
#else
        return DeviceAccess.Blocked;
#endif
    }
}
