using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using StickerApp.Core;
using StickerApp.Shared.Components.Library;

namespace StickerApp.Shared.Pages.Library;

public partial class Home
{
    private sealed record PendingImageImport(OriginalImportChoice Choice, Func<Task<byte[]>> ReadBytes);
    private List<PendingImageImport>? pendingImports;
    private Guid? pendingImportPackId;
    private bool pendingImportChooseDestination;
    private string? pendingImportNote;
    private int importPickerVersion;
    private bool showVideoImport;
    [SupplyParameterFromQuery(Name = "video")] public string? VideoRequested { get; set; }
    /// <summary>For a shared video: 1 keeps its sound on the sticker, 0 makes a silent sticker.</summary>
    [SupplyParameterFromQuery(Name = "sound")] public int? SoundRequested { get; set; }
    private SharedVideo? sharedVideo;
    private Stream? sharedVideoStream;

    /// <summary>A video shared from another app, chosen as a sticker in the "Use this video" sheet.</summary>
    private void OpenSharedVideo()
    {
        if (VideoRequested != "shared" || sharedVideo is not null || VideoShareInbox.Peek() is not { } shared) return;
        try { sharedVideoStream = File.OpenRead(shared.Path); sharedVideo = shared; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Write("Warning", "Shared video", "The shared video could not be opened.", exception);
            VideoShareInbox.Remove(shared.Path);
            notice = "The shared video could not be opened. Share it again from the other app."; noticeIsError = true;
        }
    }

    private void CloseSharedVideo()
    {
        sharedVideoStream?.Dispose(); sharedVideoStream = null;
        if (sharedVideo is { } shared) VideoShareInbox.Remove(shared.Path);
        sharedVideo = null;
        Navigation.NavigateTo(activePack is { } pack ? $"packs/{pack}" : "library", replace: true);
    }

    private async Task SharedVideoImported(Guid id)
    {
        await VideoImported(id);
        // Closing changes the address, which reloads the page and clears notices: show it again after.
        noticeAfterLoad = notice;
        CloseSharedVideo();
    }

    private string? noticeAfterLoad;

    private Task SharedVideoImportedWithSound(Guid id)
    {
        sharedVideoStream?.Dispose(); sharedVideoStream = null;
        if (sharedVideo is { } shared) VideoShareInbox.Remove(shared.Path);
        sharedVideo = null;
        return VideoImportedWithSound(id);
    }

    /// <summary>"Next: sound": the sticker kept its video's sound and opens in the sound editor to check or swap it.</summary>
    private Task VideoImportedWithSound(Guid id)
    {
        showVideoImport = false;
        var from = activePack is { } pack ? $"packs/{pack}" : "library";
        Navigation.NavigateTo($"stickers/{id}/sound?from={Uri.EscapeDataString(from)}");
        return Task.CompletedTask;
    }

    // Told just before the sticker arrives, so its notice can say why it is silent.
    private bool videoSoundMissing;
    private void VideoSoundMissing() => videoSoundMissing = true;

    /// <summary>"Keep sound from videos" in Settings; on unless turned off.</summary>
    private bool KeepVideoSound => Store.KeepVideoSound;
    private async Task VideoImported(Guid id)
    {
        showVideoImport = false;
        await Reload();
        if (activePack is null) imageToAdd = library.Stickers.Single(image => image.Id == id);
        notice = videoSoundMissing ? "This video has no sound we could use, so the sticker is silent." : "Animated sticker added. It is ready to edit and use.";
        noticeIsError = false;
        videoSoundMissing = false;
    }

    private async Task<byte[]> ReadFile(IBrowserFile file)
    {
        var gif = file.ContentType == "image/gif" || Path.GetExtension(file.Name).Equals(".gif", StringComparison.OrdinalIgnoreCase);
        if (file.Size > (gif ? Store.GifImportLimitBytes : LibraryStore.MaxImportBytes))
            throw new InvalidDataException(gif ? LibraryStore.GifLimitError(Store.GifImportLimitBytes, Store.DecimalStorageUnits) : "Choose a file smaller than 10 MB.");
        await using var stream = file.OpenReadStream(Math.Max(LibraryStore.MaxImportBytes, Store.GifImportLimitBytes));
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }

    private Task Import(InputFileChangeEventArgs e) => Run(async () =>
    {
        var files = e.GetMultipleFiles(30).Select(file =>
        {
            var animated = file.ContentType == "image/gif" || Path.GetExtension(file.Name).Equals(".gif", StringComparison.OrdinalIgnoreCase);
            return new PendingImageImport(new(file.Name, file.Size, animated,
                animated ? Store.KeepOriginalAnimations : Store.KeepOriginalStillImages), () => ReadFile(file));
        }).ToList();
        await BeginImageImport(files, activePack);
    });

    private async Task BeginImageImport(List<PendingImageImport> files, Guid? packId, string? note = null)
    {
        if (files.Count == 0) return;
        if (packId is null || Store.AskForOriginalOnImport)
        {
            pendingImportChooseDestination = packId is null;
            pendingImports = files;
            pendingImportPackId = packId;
            pendingImportNote = note;
            return;
        }
        await ImportImages(files, packId, true, note);
    }

    private Task ConfirmImageImport(bool useDefaults) => Run(async () =>
    {
        if (pendingImports is null) return;
        if (useDefaults && Store.AskForOriginalOnImport) await Store.SetAskForOriginalOnImportAsync(false);
        var files = pendingImports;
        var packId = pendingImportPackId;
        var note = pendingImportNote;
        pendingImports = null;
        await ImportImages(files, packId, useDefaults, note);
    });

    private void CancelImageImport()
    {
        pendingImports = null;
        pendingImportNote = null;
        pendingImportPackId = null;
        importPickerVersion++;
    }

    private async Task ImportImages(IReadOnlyList<PendingImageImport> files, Guid? packId, bool useDefaults, string? note)
    {
        using var preparationPause = await Preparation.SuspendForEditingAsync();
        var imported = 0;
        List<string> errors = [];
        foreach (var file in files)
        {
            try
            {
                await Store.ImportAsync(file.Choice.Name, await file.ReadBytes(), packId,
                    useDefaults ? null : file.Choice.KeepOriginal);
                imported++;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                Log.Error("Image import", exception);
                errors.Add($"{file.Choice.Name}: {exception.Message}");
            }
        }
        notice = $"Added {imported} of {files.Count} files.";
        importPickerVersion++;
        if (note is not null) notice += " " + note;
        if (errors.Count > 0)
        {
            notice += " " + string.Join(" ", errors);
            noticeIsError = true;
        }
    }

    private Task ImportFolder() => Run(async () =>
    {
        var files = await BulkImporter.PickFolderAsync();
        var pending = files.Take(30).Select(file =>
        {
            var info = MediaInspector.Inspect(file.Bytes);
            return new PendingImageImport(new(file.Name, file.Bytes.Length, info.Animated,
                info.Animated ? Store.KeepOriginalAnimations : Store.KeepOriginalStillImages), () => Task.FromResult(file.Bytes));
        }).ToList();
        await BeginImageImport(pending, activePack, files.Count > 30 ? $"Only the first 30 supported images were selected; {files.Count - 30} were skipped." : null);
    });

    private Task ImportPack(InputFileChangeEventArgs args) => Run(async () =>
    {
        busyText = "Importing pack…";
        try
        {
            if (!new[] { ".wastickers", ".wasstickers" }.Contains(Path.GetExtension(args.File.Name), StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .wastickers pack file.");
            await using var input = args.File.OpenReadStream(PackArchive.MaxArchiveBytes);
            var importedPack = await Store.ImportPackAsync(input, normalizeMedia: bytes => StickerApp.Shared.Services.PackImportMedia.NormalizeAsync(JS, bytes), destinationPackId: activePack);
            selected.Clear();
            if (activePack == importedPack) await Reload();
            else Navigation.NavigateTo($"packs/{importedPack}");
        }
        finally
        {
            busyText = "Processing…";
        }
    });

    private async Task FinishQuickAdd(string message)
    {
        imageToAdd = null;
        await Run(() =>
        {
            notice = message;
            return Task.CompletedTask;
        });
    }
}
