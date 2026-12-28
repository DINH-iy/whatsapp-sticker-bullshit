using Android.OS;
using AndroidX.Core.View;
using Microsoft.Maui.Platform;
using StickerApp.Shared.Services;

namespace StickerApp.Services;

/// <summary>Paints the area behind the status and navigation bars in the app's theme, with icons that stay readable on it.</summary>
public sealed class AndroidNativeAppearance : INativeAppearance
{
    private const string BackgroundKey = "native.background", DarkKey = "native.dark";

    /// <summary>The last theme used; on a first start, the phone's own light or dark setting.</summary>
    internal static (Color Background, bool Dark) Saved
    {
        get
        {
            var dark = Preferences.Default.Get(DarkKey, AppInfo.Current.RequestedTheme == AppTheme.Dark);
            return (Color.FromArgb(Preferences.Default.Get(BackgroundKey, dark ? "#151719" : "#eef2f0")), dark);
        }
    }

    public Task ApplyAsync(string background, bool dark) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        if (background.Length != 7 || background[0] != '#' || !background.Skip(1).All(Uri.IsHexDigit)) return;
        Preferences.Default.Set(BackgroundKey, background);
        Preferences.Default.Set(DarkKey, dark);
        var color = Color.FromArgb(background);
        foreach (var window in Application.Current?.Windows ?? [])
            if (window.Page is { } page) page.BackgroundColor = color;
        if (Platform.CurrentActivity?.Window is { } native) ApplyBars(native, color, dark);
    });

    internal static void ApplyBars(Android.Views.Window window, Color background, bool dark)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            // Android's own see-through strip behind the navigation buttons would show as a different colour.
            window.NavigationBarContrastEnforced = false;
        }
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            // From Android 15 the bars are always see-through and show the page background.
            var color = background.ToPlatform();
            window.SetStatusBarColor(color);
            // Dark navigation icons need Android 8; before that a light bar would hide them.
            if (dark || OperatingSystem.IsAndroidVersionAtLeast(26)) window.SetNavigationBarColor(color);
        }
        if (WindowCompat.GetInsetsController(window, window.DecorView) is not { } controller) return;
        controller.AppearanceLightStatusBars = !dark;
        controller.AppearanceLightNavigationBars = !dark;
    }
}
