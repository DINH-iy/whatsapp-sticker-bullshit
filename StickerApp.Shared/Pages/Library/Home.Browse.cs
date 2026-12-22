using System.Globalization;
using Microsoft.AspNetCore.Components;
using StickerApp.Core;

namespace StickerApp.Shared.Pages.Library;

/// <summary>Browse, folders, pick mode and the pack sheets of the redesigned library and pack screens.</summary>
public partial class Home
{
    /// <summary><c>library?view=folders</c> shows the folders screen.</summary>
    [SupplyParameterFromQuery(Name = "view")] public string? ViewRequested { get; set; }
    /// <summary><c>library?pick={packId}</c> picks library stickers for that pack.</summary>
    [SupplyParameterFromQuery(Name = "pick")] public Guid? PickRequested { get; set; }

    private bool showPackOptions, creatingPack;
    private string? selectionSheet, folderSheet;
    private Guid? focusedId;
    private string? parametersView;
    private Guid? parametersPick;

    private bool ShowFolders => string.Equals(ViewRequested, "folders", StringComparison.OrdinalIgnoreCase);
    private StickerPack? PickPack => CurrentPack is null && PickRequested is { } id ? library.Packs.FirstOrDefault(pack => pack.Id == id) : null;
    private Sticker? FocusedImage => focusedId is { } id ? PackImages.FirstOrDefault(image => image.Id == id) : null;
    private long SelectedBytes => library.Stickers.Where(image => selected.Contains(image.Id)).Sum(image => ImageSize(image).TotalBytes);

    private string FolderLabel => folderFilter switch
    {
        "all" => L["All folders"],
        "none" => L["Unfiled"],
        _ => library.Folders.FirstOrDefault(folder => folder.Id.ToString() == folderFilter)?.Name ?? L["Folder"],
    };

    private static readonly (string Value, string Label)[] TypeChips =
        [("all", "All"), ("still", "Still"), ("animated", "Animated"), ("sound", "Sound")];

    private (string Value, string Label)[] SortOptions =>
    [
        ("default", CurrentPack is null ? "Newest added" : "Saved pack order"),
        .. CurrentPack is null ? Array.Empty<(string, string)>() : [("newest", "Newest added")],
        ("oldest", "Oldest added"),
        ("name-asc", "Name A–Z"),
        ("name-desc", "Name Z–A"),
        ("type", "Type"),
        ("favorites-first", "Favourites first"),
        ("layers-desc", "Most layers"),
        ("groups-desc", "Most groups"),
        ("duration-desc", "Longest animation"),
        ("duration-asc", "Shortest animation"),
        ("file-desc", "Largest file"),
        ("file-asc", "Smallest file"),
        ("storage-desc", "Most stored"),
        ("storage-asc", "Least stored"),
    ];

    private string SortLabel => SortOptions.FirstOrDefault(option => option.Value == sort).Label ?? SortOptions[0].Label;

    private sealed record FilterGroup(string Key, string Label, (string Value, string Label)[] Options, Func<string> Get, Action<string> Set);

    private IEnumerable<FilterGroup> FilterGroups
    {
        get
        {
            if (CurrentPack is null)
                yield return new("membership", "In a pack", [("all", "All"), ("packed", "In a pack"), ("unpacked", "Not in a pack")], () => membershipFilter, value => membershipFilter = value);
            else
                yield return new("type", "Type", TypeChips, () => typeFilter, value => typeFilter = value);
            yield return new("sound", "Sound", [("all", "Any"), ("sound", "With sound"), ("silent", "Silent")], () => soundFilter, value => soundFilter = value);
            yield return new("editing", "Editing", [("all", "All"), ("flat", "Flat"), ("layered", "Has layers"), ("grouped", "Has groups"), ("text", "Has text")], () => editingFilter, value => editingFilter = value);
            yield return new("favorites", "Favourites", [("all", "All"), ("yes", "Favourites"), ("no", "Not favourites")], () => favoritesFilter, value => favoritesFilter = value);
            yield return new("nsfw", "NSFW", [("all", "All"), ("nsfw", "NSFW"), ("safe", "Not NSFW")], () => spoilerFilter, value => spoilerFilter = value);
        }
    }

    private string TileLabel(Sticker image) =>
        CurrentPack is null && !selectionMode ? L.Format("Details for {0}", image.Name) : selectionMode ? image.Name : PackTileLabel(image);

    private static string Seconds(int milliseconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{milliseconds / 1000.0:0.#} s");

    private string ListSummary(Sticker image)
    {
        var parts = new List<string> { L[image.Animated ? "Animated" : "Still"] };
        if (image.Animated && image.DurationMs > 0) parts.Add(Seconds(image.DurationMs));
        parts.Add(Size(ImageSize(image).FileBytes));
        if (image.Favorite) parts.Add(L["favourite"]);
        return string.Join(", ", parts);
    }

    private IEnumerable<(string Key, string Title, IReadOnlyList<Sticker> Stickers)> FolderCards
    {
        get
        {
            foreach (var folder in library.Folders.OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase))
                yield return (folder.Id.ToString(), folder.Name, library.Stickers.Where(image => image.FolderId == folder.Id).ToList());
            yield return ("none", L["Unfiled"], library.Stickers.Where(image => image.FolderId is null).ToList());
        }
    }

    private void OpenFolder(string key)
    {
        folderFilter = key;
        Navigation.NavigateTo("library");
    }

    private void OpenFolderSheet(string mode)
    {
        folderSheet = mode;
        folderName = mode == "rename" ? FolderLabel : "";
    }

    private async Task SaveFolderSheet()
    {
        if (string.IsNullOrWhiteSpace(folderName)) return;
        var mode = folderSheet;
        folderSheet = null;
        if (mode == "new") await CreateFolder(); else await RenameFolder();
    }

    private void StartSelecting()
    {
        selected.Clear();
        selectionMode = true;
        focusedId = null;
    }

    private void FinishSelecting()
    {
        selectionMode = false;
        selected.Clear();
        selectionSheet = null;
        if (PickRequested is { } pick) Navigation.NavigateTo($"packs/{pick}");
    }

    private Task AddSelectionToPickPack() => Run(async () =>
    {
        if (PickPack is not { } pack || selected.Count == 0) return;
        var room = 30 - pack.StickerIds.Count;
        var ids = selected.Where(id => !pack.StickerIds.Contains(id)).Take(Math.Max(0, room)).ToList();
        await Store.AddToPackAsync(pack.Id, ids);
        selected.Clear();
        selectionMode = false;
        Navigation.NavigateTo($"packs/{pack.Id}");
    }, reload: false);

    private Task CopySelectionTo(Guid packId) => Run(async () =>
    {
        await Store.AddToPackAsync(packId, selected);
        var name = library.Packs.FirstOrDefault(pack => pack.Id == packId)?.Name ?? "";
        notice = L.Format(selected.Count == 1 ? "Added {0} sticker to {1}." : "Added {0} stickers to {1}.", selected.Count, name);
        selected.Clear();
        selectionSheet = null;
        selectionMode = false;
    });

    private Task MoveSelectionTo(Guid? folderId) => Run(async () =>
    {
        await Store.MoveToFolderAsync(selected, folderId);
        selected.Clear();
        selectionSheet = null;
        selectionMode = false;
    });

    private bool pickingDestination;

    /// <summary>The add sheet's Change link: reopen the sheet in the chosen pack or the library, so imports land there.</summary>
    private void ChangeAddDestination(Guid? packId)
    {
        pickingDestination = false;
        Navigation.NavigateTo(packId is { } id ? $"packs/{id}?add=1" : "library?add=1");
    }

    private void FromPackOptions(Action action)
    {
        showPackOptions = false;
        action();
    }

    private Task RemoveFromPack(Sticker image) => Run(async () =>
    {
        infoImageId = null;
        if (activePack is { } pack) await Store.RemoveFromPackAsync(pack, [image.Id]);
    });

    private async Task SecondPackCreated(Guid id)
    {
        creatingPack = false;
        Navigation.NavigateTo($"packs/{id}");
        await Task.CompletedTask;
    }

    /// <summary>True when only the add, view or pick query changed, so the loaded data stays.</summary>
    private bool OnlyQueryChanged()
    {
        var queryOnly = parametersSeen && parametersPackId == PackId
            && (parametersAdd != AddRequested || parametersView != ViewRequested || parametersPick != PickRequested);
        var pickChanged = parametersPick != PickRequested;
        parametersView = ViewRequested;
        parametersPick = PickRequested;
        if (pickChanged && PickRequested is not null) StartSelecting();
        return queryOnly;
    }
}
