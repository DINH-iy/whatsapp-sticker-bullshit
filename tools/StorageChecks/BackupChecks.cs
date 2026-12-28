using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using StickerApp.Core;

// Full backups: everything moves to an empty installation, merges are repeatable, and bad files change nothing.
static class BackupChecks
{
    public static async Task<int> RunAsync(string root, byte[] png, byte[] webp, byte[] gif)
    {
        var checks = 0;
        void Pass(string name) { checks++; Console.WriteLine($"PASS {name}"); }
        LibraryStore Fresh(string name) => new(Path.Combine(root, "backup-" + name));
        string[] Media(LibraryStore store) => Directory.GetFiles(Path.Combine(store.Root, "media"));
        byte[] Tone(int ms) => WavFile.Write(Enumerable.Range(0, 44100 * ms / 1000).Select(i => (short)(Math.Sin(i / 16.0) * 6000)).ToArray(), 44100);

        var source = Fresh("source");
        var font = await source.ImportFontAsync("Caption.ttf", await File.ReadAllBytesAsync("StickerApp.Shared/wwwroot/fonts/Anton-Regular.ttf"));
        var packA = await source.CreatePackAsync("Pack A", "Me", isPublic: true);
        var packB = await source.CreatePackAsync("Pack B", "Me");
        var composition = new LayerComposition { Layers = [new() { Id = "art", Name = "Artwork", Source = "data:image/png;base64," + Convert.ToBase64String(png) }] };
        var layered = await source.SaveCompositionAsync(null, "Layered", webp, composition, packA);
        var shared = await source.ImportAsync("Shared.png", png, packA);
        await source.AddToPackAsync(packB, [shared]);
        var loose = await source.ImportAsync("Loose.gif", gif);
        await source.ReplaceImageAsync(loose, webp, keepOriginal: true);
        await source.FavoriteAsync(loose);
        var folder = await source.CreateFolderAsync("Memes");
        await source.MoveToFolderAsync([loose], folder);
        await source.SetStickerSoundAsync(shared, Tone(500), "Boing", new SoundEdit { StartMs = 100, EndMs = 600 }, Tone(1500));
        await source.SaveOwnSoundAsync("Mine", Tone(300));
        await source.SaveBundledSoundAsync("ding", "Ding", 400);
        await source.SaveProfileAsync(new("dinny", "Test", PackCover.FromBytes(png), true));
        await source.SetGifImportLimitAsync(50);
        await source.SetBlurNsfwPreviewsAsync(false);
        await source.SetPlaySoundOnTapAsync(false);
        var identity = (await source.ReadProfileOverviewAsync()).Identity;
        var before = await source.ReadAsync();
        var device = new BackupDeviceSettings { Preferences = new() { ["stickers.theme"] = "dark" }, VibrationEnabled = false, VibrationIntensity = 60 };

        using var full = new MemoryStream();
        var export = await source.ExportBackupAsync(full, true, device);
        Require(export is { Packs: 2, Stickers: 3, SkippedStickers: 0 } && export.FileName.EndsWith(".zip"), "Export totals are wrong");
        var info = await LibraryStore.ReadBackupInfoAsync(full);
        Require(info is { HasLibrary: true, HasProfile: true, HasConnections: false, Username: "dinny", Packs: 2, Stickers: 3 }, "Backup summary is wrong");

        var target = Fresh("target");
        var result = await target.RestoreBackupAsync(full, true, true);
        Require(result is { PacksAdded: 2, StickersAdded: 3, AlreadyPresent: 0 } && result.Device?.Preferences["stickers.theme"] == "dark" &&
            result.Device.VibrationIntensity == 60, "Restore result is wrong");
        target = new LibraryStore(target.DefaultRoot);
        var after = await target.ReadAsync();
        Require(after.Packs.Select(p => (p.Id, p.Name, p.Public, p.Version, string.Join(",", p.StickerIds))).SequenceEqual(
            before.Packs.Select(p => (p.Id, p.Name, p.Public, p.Version, string.Join(",", p.StickerIds)))), "Packs, order or shared membership changed");
        foreach (var old in before.Stickers)
        {
            var copy = after.Stickers.Single(s => s.Id == old.Id);
            Require((copy.Name, copy.Favorite, copy.FolderId, copy.MimeType, copy.Width, copy.SoundName, copy.SoundDurationMs, copy.SoundEdit?.EndMs) ==
                (old.Name, old.Favorite, old.FolderId, old.MimeType, old.Width, old.SoundName, old.SoundDurationMs, old.SoundEdit?.EndMs), "Sticker details changed: " + old.Name);
            foreach (var (a, b) in new[] { (old.FileName, copy.FileName), (old.OriginalFileName, copy.OriginalFileName), (old.CompositionFileName, copy.CompositionFileName),
                (old.SoundFileName, copy.SoundFileName), (old.SoundSourceFileName, copy.SoundSourceFileName) })
                Require(a is null ? b is null : File.ReadAllBytes(source.MediaPath(a)).SequenceEqual(File.ReadAllBytes(target.MediaPath(b!))), "A file did not survive: " + old.Name);
        }
        Require(after.Stickers.Single(s => s.Id == loose).OriginalFileName is not null && await target.ReadCompositionAsync(layered) is not null, "Original or layers were lost");
        Require(after.Folders.Single().Name == "Memes" && after.Sounds.Count == 2 && (await target.ReadFontAsync(font.Id)).Data == font.Data, "Folders, saved sounds or fonts were lost");
        var overview = await target.ReadProfileOverviewAsync();
        Require(overview.Profile == await source.ReadProfileAsync() && overview.Identity == identity, "Profile was not restored");
        Require(target.GifImportLimitBytes == 50 * 1024 * 1024 && !target.BlurNsfwPreviews && !target.PlaySoundOnTap && target.Root == target.DefaultRoot, "Settings were not restored");
        Require((await target.GetStatisticsAsync()).UnusedFiles == 0, "Restore left unused files");
        Pass("full backup moves packs, stickers, originals, layers, sounds, folders, fonts, profile and settings to an empty app");

        var files = Media(target).Length;
        await target.RenamePackAsync(packA, "Renamed here");
        var own = await target.ImportAsync("Already here.png", png);
        result = await target.RestoreBackupAsync(full, true, false);
        after = await target.ReadAsync();
        Require(result is { PacksAdded: 0, StickersAdded: 0, AlreadyPresent: 3, Device: null } && Media(target).Length == files + 1, "A repeated restore added copies");
        Require(after.Packs.Single(p => p.Id == packA).Name == "Renamed here" && after.Stickers.Any(s => s.Id == own), "A restore overwrote local changes");
        Pass("repeating a restore adds nothing twice and keeps local changes");

        using var profileOnly = new MemoryStream();
        await source.ExportBackupAsync(profileOnly, false, device);
        using var packsOnly = new MemoryStream();
        await source.ExportBackupAsync(packsOnly, true, null);
        var partial = Fresh("partial");
        await partial.RestoreBackupAsync(profileOnly, true, true);
        Require((await partial.ReadAsync()).Stickers.Count == 0 && (await partial.ReadProfileAsync()).Username == "dinny", "Profile-only backup is wrong");
        partial = Fresh("partial-packs");
        await partial.RestoreBackupAsync(packsOnly, true, true);
        Require((await partial.ReadAsync()).Packs.Count == 2 && (await partial.ReadProfileAsync()).Username == "", "Packs-only backup is wrong");
        await Rejects(() => source.ExportBackupAsync(new MemoryStream(), false, null));
        Pass("packs and profile can be backed up separately");

        var victim = Fresh("victim");
        await victim.ImportAsync("Mine.png", png);
        var index = await File.ReadAllTextAsync(Path.Combine(victim.Root, "library.json"));
        var mediaName = before.Stickers.Last().FileName;
        async Task RejectChanged(Action<ZipArchive> change, string message)
        {
            using var copy = new MemoryStream();
            full.Position = 0; await full.CopyToAsync(copy);
            using (var zip = new ZipArchive(copy, ZipArchiveMode.Update, true)) change(zip);
            copy.Position = 0;
            await Rejects(() => victim.RestoreBackupAsync(copy, true, true));
            Require(await File.ReadAllTextAsync(Path.Combine(victim.Root, "library.json")) == index && Media(victim).Length == 1 &&
                (await victim.ReadProfileAsync()).Username == "", message);
        }
        void EditManifest(ZipArchive zip, Action<JsonNode> edit)
        {
            JsonNode json;
            using (var input = zip.GetEntry("backup.json")!.Open()) json = JsonNode.Parse(input)!;
            edit(json);
            zip.GetEntry("backup.json")!.Delete();
            using var output = new StreamWriter(zip.CreateEntry("backup.json").Open());
            output.Write(json.ToJsonString());
        }
        await RejectChanged(zip => zip.GetEntry("media/" + mediaName)!.Delete(), "A missing file changed the library");
        await RejectChanged(zip => { zip.GetEntry("media/" + mediaName)!.Delete(); using var output = zip.CreateEntry("media/" + mediaName).Open(); output.Write(png); output.WriteByte(1); }, "A damaged file changed the library");
        await RejectChanged(zip => EditManifest(zip, json => json["Version"] = 2), "A newer version changed the library");
        await RejectChanged(zip => EditManifest(zip, json => json["Library"]!["Stickers"]![0]!["FileName"] = "../../library.json"), "An unsafe path changed the library");
        await RejectChanged(zip => EditManifest(zip, json => json["Profile"]!["Profile"]!["Picture"] = "nonsense"), "An invalid profile changed the library");
        for (var i = 0; i < 9; i++) await victim.CreatePackAsync("Full " + i);
        index = await File.ReadAllTextAsync(Path.Combine(victim.Root, "library.json"));
        await RejectChanged(_ => { }, "Going over the pack limit changed the library");
        Pass("damaged, incomplete, unsafe, newer and over-limit backups change nothing");

        full.Position = 0;
        await Rejects(() => victim.ImportPackAsync(full));
        using var single = new MemoryStream();
        await source.ExportPackAsync(packA, single);
        await Rejects(() => LibraryStore.ReadBackupInfoAsync(single));
        File.Delete(source.MediaPath(before.Stickers.Single(s => s.Id == shared).FileName));
        using var incomplete = new MemoryStream();
        export = await source.ExportBackupAsync(incomplete, true, null);
        Require(export is { Stickers: 2, SkippedStickers: 1 }, "A lost file was not reported");
        partial = Fresh("partial-lost");
        Require((await partial.RestoreBackupAsync(incomplete, true, false)).StickersAdded == 2, "A backup without a lost file did not restore");
        Pass("pack and backup files are told apart, and one lost file does not block a backup");
        return checks;
    }

    private static async Task Rejects(Func<Task> action)
    {
        try { await action(); }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException) { return; }
        throw new Exception("Expected this backup operation to be rejected");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
