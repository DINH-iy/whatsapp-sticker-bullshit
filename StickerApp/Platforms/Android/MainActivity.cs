using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using System.Threading.Tasks;
using StickerApp.Core;

namespace StickerApp;

[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable }, DataScheme = "stikerin", DataHost = "join")]
[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable }, DataSchemes = new[] { "content", "file" }, DataMimeTypes = new[] { "application/zip", "application/x-zip-compressed", "application/octet-stream", "application/x-wastickers", "application/vnd.wastickers", "application/x-wasticker", "application/x-wassticker" })]
[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable }, DataSchemes = new[] { "content", "file" }, DataHost = "*", DataPathPatterns = new[] { ".*\\.wastickers", ".*\\.wasticker", ".*\\.wassticker" }, DataMimeType = "*/*")]
// A video shared from another app (gallery, WhatsApp, a video app): only files, never links.
[IntentFilter(new[] { Intent.ActionSend }, Categories = new[] { Intent.CategoryDefault }, DataMimeType = "video/*")]
[Activity(Exported = true, LaunchMode = LaunchMode.SingleTop, Theme = "@style/Maui.MainTheme.NoActionBar", MainLauncher = true, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>WhatsApp's answer to a sticker pack; <paramref name="Error"/> is its own reason for refusing one, when it gives any.</summary>
    internal sealed record AddPackResult(bool Added, string? Error, string ResultCode);

    /// <summary>The app's log, or null while the app is still starting.</summary>
    internal static AppLog? Log => IPlatformApplication.Current?.Services.GetService<AppLog>();

    private const int AddStickerPackRequestCode = 200;
    private const int PickFolderRequestCode = 201;
    private static MainActivity? current;
    private static TaskCompletionSource<AddPackResult>? addStickerPackResult;
    private static TaskCompletionSource<Android.Net.Uri>? pickFolderResult;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        current = this;
        base.OnCreate(savedInstanceState);
        StickerApp.Core.GroupInviteInbox.Receive(Intent?.DataString);
        ReceivePack(Intent);
        if (savedInstanceState is null) ReceiveVideo(Intent);
        // Until the page has loaded, the bars use the theme from last time.
        if (Window is { } window)
        {
            var (background, dark) = StickerApp.Services.AndroidNativeAppearance.Saved;
            StickerApp.Services.AndroidNativeAppearance.ApplyBars(window, background, dark);
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        StickerApp.Core.GroupInviteInbox.Receive(intent?.DataString);
        ReceivePack(intent);
        ReceiveVideo(intent);
    }

    private async void ReceiveVideo(Intent? intent)
    {
        if (intent?.Action != Intent.ActionSend || intent.Type?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) != true) return;
        var type = intent.Type;
        var uri = OperatingSystem.IsAndroidVersionAtLeast(33)
            ? intent.GetParcelableExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Android.Net.Uri))) as Android.Net.Uri
#pragma warning disable CA1422 // The typed overload only exists from Android 13.
            : intent.GetParcelableExtra(Intent.ExtraStream) as Android.Net.Uri;
#pragma warning restore CA1422
        // Handled once: a rotation or a return to the app must not add it again.
        intent.SetAction(null);
        if (uri is null) { StickerApp.Core.VideoShareInbox.ReportError("Share a video file. Links and other files can’t be used here."); return; }
        try
        {
            var name = DisplayName(uri);
            using var stream = ContentResolver?.OpenInputStream(uri) ?? throw new IOException("Could not open the shared video.");
            await StickerApp.Core.VideoShareInbox.ReceiveAsync(stream, name, type);
        }
        catch (Exception ex)
        { Log?.Error("Receive shared video", ex); StickerApp.Core.VideoShareInbox.ReportError(ex.Message); }
    }

    private string? DisplayName(Android.Net.Uri uri)
    {
        try
        {
            using var cursor = ContentResolver?.Query(uri, [Android.Provider.IOpenableColumns.DisplayName], null, null, null);
            return cursor is not null && cursor.MoveToFirst() ? cursor.GetString(0) : uri.LastPathSegment;
        }
        catch (Java.Lang.Exception) { return uri.LastPathSegment; }
    }

    private async void ReceivePack(Intent? intent)
    {
        if (intent?.Action != Intent.ActionView || intent.Data is not { } uri || uri.Scheme is not ("content" or "file")) return;
        try
        {
            using var stream = ContentResolver?.OpenInputStream(uri)
                ?? throw new IOException("Could not open this pack file.");
            await StickerApp.Core.PackFileInbox.ReceiveAsync(stream);
        }
        catch (Exception ex)
        { Log?.Error("Open pack file", ex); StickerApp.Core.PackFileInbox.ReportError(ex.Message); }
    }

    internal static Task<AddPackResult> AddStickerPackAsync(string identifier, string authority, string name)
    {
        if (current is null)
            throw new InvalidOperationException("The Android activity is not available.");
        if (addStickerPackResult is not null)
            throw new InvalidOperationException("Another WhatsApp sticker-pack request is already in progress.");

        var result = new TaskCompletionSource<AddPackResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        addStickerPackResult = result;
        var intent = new Intent("com.whatsapp.intent.action.ENABLE_STICKER_PACK");
        intent.PutExtra("sticker_pack_id", identifier);
        intent.PutExtra("sticker_pack_authority", authority);
        intent.PutExtra("sticker_pack_name", name);
        try
        {
            current.StartActivityForResult(intent, AddStickerPackRequestCode);
        }
        catch (ActivityNotFoundException)
        {
            addStickerPackResult = null;
            throw new InvalidOperationException("Install WhatsApp or WhatsApp Business to add sticker packs.");
        }
        catch
        {
            // Otherwise every later attempt would report a request still in progress.
            addStickerPackResult = null;
            throw;
        }
        return result.Task;
    }

    internal static Task<Android.Net.Uri> PickFolderAsync()
    {
        if (current is null)
            throw new InvalidOperationException("The Android activity is not available.");
        if (pickFolderResult is not null)
            throw new InvalidOperationException("Another folder request is already in progress.");

        var result = new TaskCompletionSource<Android.Net.Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        pickFolderResult = result;
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
        try
        {
            current.StartActivityForResult(intent, PickFolderRequestCode);
        }
        catch (ActivityNotFoundException)
        {
            pickFolderResult = null;
            throw new InvalidOperationException("This device cannot open a folder picker.");
        }
        return result.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != AddStickerPackRequestCode)
        {
            if (requestCode != PickFolderRequestCode)
                return;
            var folderResult = pickFolderResult;
            pickFolderResult = null;
            if (resultCode != Result.Ok || data?.Data is null)
                folderResult?.TrySetException(new global::System.OperationCanceledException("Folder selection was cancelled."));
            else
            {
                var uri = data.Data;
                ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission);
                folderResult?.TrySetResult(uri);
            }
            return;
        }

        var result = addStickerPackResult;
        addStickerPackResult = null;
        string? error = null;
        try { error = data?.GetStringExtra("validation_error"); }
        catch (Exception exception) { Log?.Error("WhatsApp pack result", exception); }
        result?.TrySetResult(new AddPackResult(resultCode == Result.Ok, string.IsNullOrWhiteSpace(error) ? null : error, resultCode.ToString()));
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(current, this))
            current = null;
        base.OnDestroy();
    }
}
