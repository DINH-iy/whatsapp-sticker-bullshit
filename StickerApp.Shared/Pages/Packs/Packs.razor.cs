using Microsoft.AspNetCore.Components.Forms;
using StickerApp.Core;

namespace StickerApp.Shared.Pages.Packs;

public partial class Packs
{
    private bool listView, disposed;
    private StickerLibrary library = new();
    private readonly Dictionary<Guid, string> covers = [];
    private string? error;
    private bool busy;
    private bool showCreate;
    private string ownershipFilter="all";
    private StickerPack? editingPack, deletingPack, packToShare;
    private LibraryBrowseSnapshot? browse;
    private string search = "";
    private string visibilityFilter="all",spoilerFilter="all",contentFilter="all";
    private string sort = "default";
    private string? browsePanel;
    private string typeFilter = "all";
    private string countFilter = "all";
    private string storageFilter = "all";
    private string SizeUnit => Store.DecimalStorageUnits ? "MB" : "MiB";
    private int FilterCount => new[] { typeFilter, countFilter, storageFilter, ownershipFilter,visibilityFilter,spoilerFilter,contentFilter }.Count(value => value != "all");
    private IReadOnlyList<StickerPack> VisiblePacks => browse is null ? [] : LibraryBrowsing.Packs(browse,
        new(search, typeFilter, countFilter, storageFilter, sort, ownershipFilter,visibilityFilter,spoilerFilter,contentFilter), Store.DecimalStorageUnits);
    private string PackSize(StickerPack pack) => StorageDisplay.Format(
        browse?.PackSizes.TryGetValue(pack.Id, out var size) == true ? size.StickerBytes + size.SourceBytes : 0,
        Store.DecimalStorageUnits);
    private string PackTypeLabel(StickerPack pack) => LibraryBrowsing.PackType(pack, library.Stickers) switch
        { "still" => "Still", "animated" => "Animated", "mixed" => "Mixed", _ => "Empty" };

    private static readonly (string Value, string Label)[] SortOptions =
    [
        ("default", "Oldest added"), ("newest", "Newest added"), ("name-asc", "Name: A–Z"), ("name-desc", "Name: Z–A"), ("publisher", "Publisher: A–Z"),
        ("updated-desc", "Recently updated"), ("updates-desc", "Most updates"), ("public-first", "Public packs first"),
        ("group-first", "Group packs first"), ("solo-first", "Solo packs first"), ("count-desc", "Most stickers"), ("count-asc", "Fewest stickers"),
        ("file-desc", "Image files: largest first"), ("file-asc", "Image files: smallest first"),
        ("storage-desc", "Stored size: largest first"), ("storage-asc", "Stored size: smallest first"),
    ];
    private string SortLabel => SortOptions.FirstOrDefault(option => option.Value == sort).Label ?? "Sort and filter";

    /// <summary>Up to four stickers shown on a pack card (three when the pack has its own cover).</summary>
    private List<Sticker> PackPreviews(StickerPack pack)
    {
        var count = covers.ContainsKey(pack.Id) ? 3 : 4;
        var byId = stickersById;
        return pack.StickerIds.Select(id => byId.GetValueOrDefault(id)).OfType<Sticker>().Take(count).ToList();
    }
    private Dictionary<Guid, Sticker> stickersById = [];

    private void ResetFilters()
    {
        search = "";
        sort = "default";
        typeFilter = countFilter = storageFilter = ownershipFilter = visibilityFilter = spoilerFilter = contentFilter = "all";
    }

    private Task DeletePack(bool deleteStickers)=>Run(async()=>{
        if(deletingPack is not { } pack)return;
        await StickerApp.Shared.Services.FriendsPackService.UnpublishAsync(JS,pack.Id);
        await Preparation.DeletePackAsync(pack.Id, deleteStickers);
        deletingPack=null;
        await Reload();
    });

    private Task PackDetailsSaved(Guid id) => Run(async () =>
    {
        editingPack = null;
        await Reload();
    });

    protected override async Task OnInitializedAsync()
    {
        Store.Changed += OnLibraryChanged;
        await Run(Reload);
    }
    private void OnLibraryChanged() => _ = InvokeAsync(async () =>
    {
        if (disposed || busy) return;
        await Run(Reload);
        if (!disposed) StateHasChanged();
    });
    public void Dispose() { disposed = true; Store.Changed -= OnLibraryChanged; }

    private async Task Reload()
    {
        browse = await Store.ReadBrowseSnapshotAsync();
        library = browse.Library;
        stickersById = library.Stickers.GroupBy(sticker => sticker.Id).ToDictionary(group => group.Key, group => group.First());
        covers.Clear();
        foreach (var pack in library.Packs)
        {
            if (pack.CoverImage is not null)
                covers[pack.Id] = pack.CoverImage;

        }
    }

    private void PackCreated(Guid id)
    {
        showCreate = false;
        Navigation.NavigateTo($"packs/{id}");
    }

    private Task ImportPack(InputFileChangeEventArgs args) => Run(async () =>
    {
        if (!new[] { ".wastickers", ".wasstickers" }.Contains(Path.GetExtension(args.File.Name), StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .wastickers pack file.");
            await using var input = args.File.OpenReadStream(PackArchive.MaxArchiveBytes);
        var id = await Store.ImportPackAsync(input, normalizeMedia: bytes => StickerApp.Shared.Services.PackImportMedia.NormalizeAsync(JS, bytes));
        Navigation.NavigateTo($"packs/{id}");
    });

    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        error = null;
        try { await action(); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            var reference = Log.Error("Pack action", exception);
            error = exception.Message + $" Reference: {reference}.";
        }
        finally { busy = false; }
    }
}
