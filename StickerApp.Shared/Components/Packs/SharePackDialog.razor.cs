using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using StickerApp.Core;
using StickerApp.Shared.Services;
using StickerApp.Shared.Components.Settings;

namespace StickerApp.Shared.Components.Packs;

public partial class SharePackDialog
{
    [Parameter, EditorRequired] public StickerPack Pack { get; set; } = default!;
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter] public bool PreparationPending { get; set; }
    private bool WaitingForPreparation => format == "wastickers" && PreparationPending;

    private ElementReference dialog;
    private IJSObjectReference? dialogHelper;
    private IJSObjectReference? sharingClient;
    private PackSharingService.ShareResult? result;
    private string format = "wastickers";
    private bool isReady;
    private bool isWorking;
    private bool canPublish;
    private string progress = "";
    private bool publishing;
    private string? error;
    private string? copyNotice;

    protected override async Task OnAfterRenderInteropAsync(bool firstRender)
    {
        if (!firstRender) return;
        try
        {
            dialogHelper = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/ui/dialog.js");
            if (IsDisposed) return;
            await dialogHelper.InvokeVoidAsync("open", dialog);
            if (IsDisposed) return;
            sharingClient = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/packs/pack-sharing.js");
            if (IsDisposed) return;
            var settings = await sharingClient.InvokeAsync<PackSharingSettings.SharingSettings>("getSettings");
            if (IsDisposed) return;
            canPublish = settings.HasToken;
            isReady = true;
        }
        catch (JSException exception)
        {
            Log.Error("Load pack sharing", exception);
            error = "Sharing could not be loaded. Reload the app to try again.";
        }
        StateHasChanged();
    }

    private Task SaveFile() => RunShare(publish: false);
    private Task PublishLink() => RunShare(publish: true);

    private async Task RunShare(bool publish)
    {
        if (isWorking) return;
        isWorking = true;
        publishing = publish;
        result = null;
        copyNotice = error = null;
        progress = publish ? "Preparing and uploading pack…" : "Preparing pack file…";
        try
        {
            result = publish ? await Sharing.PublishAsync(Pack.Id, format == "wastickers") : await Sharing.SaveFileAsync(Pack.Id, format == "wastickers");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or JSException or OperationCanceledException)
        {
            var reference = Log.Error("Pack share/export", exception);
            error = exception is OperationCanceledException ? "Sharing timed out. Please try again." : exception.Message.Split('\n')[0];
            error += $" Reference: {reference}.";
        }
        finally
        {
            isWorking = false;
        }
    }

    private async Task CopyLink()
    {
        if (sharingClient is null || result?.Url is null) return;
        try
        {
            var copied = await sharingClient.InvokeAsync<bool>("copyText", result.Url);
            copyNotice = copied ? "Pack link copied." : "Select and copy the pack link above.";
        }
        catch (JSException)
        {
            copyNotice = "Select and copy the pack link above.";
        }
    }

    private async Task ShareLink()
    {
        if (result?.Url is null) return;
        try
        {
            if (await LinkSharer.ShareAsync(Pack.Name, result.Url)) { copyNotice = null; return; }
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException or NotSupportedException) { }
        await CopyLink();
        if (copyNotice == "Pack link copied.") copyNotice = "Sharing isn’t available here, so the link was copied.";
    }

    private Task Close() => isWorking ? Task.CompletedTask : OnClose.InvokeAsync();
    private Task HandleKey(KeyboardEventArgs args) => args.Key == "Escape" ? Close() : Task.CompletedTask;

    protected override async ValueTask DisposeInteropAsync()
    {
        try
        {
            if (sharingClient is not null) await sharingClient.DisposeAsync();
            if (dialogHelper is not null) await dialogHelper.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
    }
}
