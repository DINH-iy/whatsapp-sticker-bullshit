using StickerApp.Core;

namespace StickerApp.Shared.Pages.Library;

public partial class Home
{
    private bool selectionMode;
    private IReadOnlyList<Sticker>? pendingBulkRemoval;

    private Task ActivateImage(Sticker image)
    {
        if (busy) return Task.CompletedTask;
        if (selectionMode) Toggle(image.Id);
        else if (CurrentPack is not null) focusedId = focusedId == image.Id ? null : image.Id;
        else infoImageId = image.Id;
        return Task.CompletedTask;
    }

    private void SelectAllVisible()
    {
        if (!busy) selected.UnionWith(Visible.Select(image => image.Id));
    }

    private void RequestBulkRemoval()
    {
        if (busy || selected.Count == 0) return;
        // Keep the confirmation tied to these exact images, independent of
        // later filter changes or a preparation refresh.
        pendingBulkRemoval = library.Stickers.Where(image => selected.Contains(image.Id)).ToList();
    }
}
