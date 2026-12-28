using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace StickerApp.Core;

public sealed partial class LibraryStore
{
    private string IdentityFile => Path.Combine(DefaultRoot, "profile-identity.json");

    /// <summary>Write the complete library and/or profile. Pass device settings to include the profile.</summary>
    public async Task<BackupExport> ExportBackupAsync(Stream destination, bool includeLibrary, BackupDeviceSettings? device,
        IProgress<BackupProgress>? progress = null)
    {
        if (!includeLibrary && device is null) throw new InvalidOperationException("Choose what to include in the backup.");
        await gate.WaitAsync();
        try
        {
            // Large libraries take a while. Keep file work off the UI thread.
            return await Task.Run(async () =>
            {
                var library = await ReadInternalAsync();
                var manifest = new BackupManifest { Fonts = library.Fonts.Where(font => File.Exists(MediaPath(font.FileName))).ToList() };
                library.Fonts = [];
                var skipped = 0;
                if (includeLibrary)
                {
                    // One lost file must not prevent moving everything else.
                    skipped = library.Stickers.RemoveAll(sticker => !File.Exists(MediaPath(sticker.FileName)));
                    foreach (var sticker in library.Stickers)
                    {
                        if (sticker.OriginalFileName is { } original && !File.Exists(MediaPath(original))) sticker.OriginalFileName = null;
                        if (sticker.CompositionFileName is { } layers && !File.Exists(MediaPath(layers))) sticker.CompositionFileName = null;
                        if (sticker.SoundFileName is { } sound && !File.Exists(MediaPath(sound))) ClearSound(sticker);
                        if (sticker.SoundSourceFileName is { } source && !File.Exists(MediaPath(source))) sticker.SoundSourceFileName = null;
                    }
                    library.Sounds.RemoveAll(sound => sound.FileName is { } file && !File.Exists(MediaPath(file)));
                    var available = library.Stickers.Select(sticker => sticker.Id).ToHashSet();
                    foreach (var pack in library.Packs) pack.StickerIds.RemoveAll(id => !available.Contains(id));
                    manifest.Library = library;
                }
                if (device is not null) manifest.Profile = await ReadBackupProfileAsync(device);

                var files = manifest.Fonts.Select(font => font.FileName)
                    .Concat(manifest.Library is null ? [] : manifest.Library.Stickers.SelectMany(ImageFiles).Concat(OwnedFiles(manifest.Library))).Distinct(StringComparer.Ordinal).ToList();
                using (var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
                {
                    for (var index = 0; index < files.Count; index++)
                    {
                        var bytes = await File.ReadAllBytesAsync(MediaPath(files[index]));
                        manifest.Sha256[files[index]] = Convert.ToHexString(SHA256.HashData(bytes));
                        await PackArchive.WriteEntryAsync(archive, LibraryBackup.MediaEntry(files[index]), bytes);
                        progress?.Report(new(index + 1, files.Count));
                    }
                    var json = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
                    if (json.Length > LibraryBackup.MaxManifestBytes) throw new InvalidDataException("The library is too large for one backup file.");
                    await PackArchive.WriteEntryAsync(archive, LibraryBackup.ManifestName, json);
                }
                if (destination.Length > LibraryBackup.MaxBytes) throw new InvalidDataException("The library is too large for one backup file.");
                destination.Position = 0;
                return new BackupExport($"stik-er-in-backup-{DateTime.Now:yyyy-MM-dd}.zip",
                    manifest.Library?.Packs.Count ?? 0, manifest.Library?.Stickers.Count ?? 0, skipped);
            });
        }
        finally { gate.Release(); }
    }

    public static async Task<BackupInfo> ReadBackupInfoAsync(Stream source)
    {
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = await ReadBackupManifestAsync(archive);
        return new(manifest.CreatedUtc, manifest.Library is not null, manifest.Library?.Packs.Count ?? 0,
            manifest.Library?.Stickers.Count ?? 0, manifest.Profile is not null, manifest.Profile?.Profile.Username ?? "",
            manifest.Profile?.Device.Preferences.Keys.Any(LibraryBackup.ConnectionKeys.Contains) == true);
    }

    /// <summary>
    /// Merge a backup into this library. Existing stickers and packs are kept, so repeating a restore adds nothing twice.
    /// Profile fields and settings are replaced. The caller applies the returned device settings.
    /// </summary>
    public async Task<BackupRestore> RestoreBackupAsync(Stream source, bool restoreLibrary, bool restoreProfile,
        IProgress<BackupProgress>? progress = null)
    {
        await gate.WaitAsync();
        List<string> created = [];
        try
        {
            using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            var manifest = await ReadBackupManifestAsync(archive);
            restoreLibrary &= manifest.Library is not null;
            restoreProfile &= manifest.Profile is not null;
            if (!restoreLibrary && !restoreProfile) throw new InvalidOperationException("Choose what to restore from the backup.");
            // Reject an invalid profile before changing anything.
            var profile = restoreProfile ? CleanProfile(manifest.Profile!.Profile) : null;

            var library = await ReadInternalAsync();
            var staged = await Task.Run(() => StageBackupAsync(archive, manifest, library, restoreLibrary, created, progress));
            if (staged.Packs.Count + staged.Stickers.Count + staged.Folders.Count + staged.Fonts.Count + staged.Sounds.Count > 0)
            {
                library.Fonts.AddRange(staged.Fonts);
                library.Folders.AddRange(staged.Folders);
                library.Sounds.AddRange(staged.Sounds);
                library.Stickers.AddRange(staged.Stickers);
                library.Packs.AddRange(staged.Packs);
                await SaveLibrarySnapshotAsync(library);
            }
            // The library now references these files, even if saving the profile fails.
            created.Clear();
            if (profile is not null) await WriteBackupProfileAsync(manifest.Profile!, profile);
            var present = restoreLibrary ? manifest.Library!.Stickers.Count - staged.Stickers.Count : 0;
            return new(staged.Packs.Count, staged.Stickers.Count, present, restoreProfile ? manifest.Profile!.Device : null);
        }
        catch
        {
            foreach (var file in created) TryDeleteMedia(file);
            throw;
        }
        finally
        {
            gate.Release();
            Changed?.Invoke();
        }
    }

    private async Task<StickerLibrary> StageBackupAsync(ZipArchive archive, BackupManifest manifest, StickerLibrary current,
        bool includeLibrary, List<string> created, IProgress<BackupProgress>? progress)
    {
        var result = new StickerLibrary();
        var fontIds = current.Fonts.Select(font => font.Id).ToHashSet(StringComparer.Ordinal);
        var fonts = manifest.Fonts.Where(font => fontIds.Add(font.Id)).ToList();
        if (current.Fonts.Count + fonts.Count > 40) throw new InvalidOperationException("The font library supports up to 40 custom fonts.");

        List<Sticker> stickers = [];
        if (includeLibrary)
        {
            var source = manifest.Library!;
            var packIds = current.Packs.Select(pack => pack.Id).ToHashSet();
            result.Packs = source.Packs.Where(pack => packIds.Add(pack.Id)).ToList();
            if (current.Packs.Count + result.Packs.Count > 10)
                throw new InvalidOperationException($"This backup adds {result.Packs.Count} packs, but this app already has {current.Packs.Count} and supports up to 10. Delete some packs first.");
            var folderIds = current.Folders.Select(folder => folder.Id).ToHashSet();
            result.Folders = source.Folders.Where(folder => folderIds.Add(folder.Id)).ToList();
            var soundIds = current.Sounds.Select(sound => sound.Id).ToHashSet();
            var bundled = current.Sounds.Select(sound => sound.BundledId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            result.Sounds = source.Sounds.Where(sound => soundIds.Add(sound.Id) && (sound.BundledId is null || bundled.Add(sound.BundledId))).ToList();
            if (current.Sounds.Count + result.Sounds.Count > SoundRules.MaxSavedSounds)
                throw new InvalidOperationException("You can keep up to 200 saved sounds. Remove one first.");
            foreach (var folder in result.Folders) folder.Name = RestoredName(folder.Name, "Folder");
            var stickerIds = current.Stickers.Select(sticker => sticker.Id).ToHashSet();
            stickers = source.Stickers.Where(sticker => stickerIds.Add(sticker.Id)).ToList();
            foreach (var pack in result.Packs)
            {
                if (pack.CoverImage is not null) PackCover.ReadBytes(pack.CoverImage);
                pack.Name = RestoredName(pack.Name, "Stickers");
                pack.Publisher = RestoredName(pack.Publisher, "Sticker Studio");
                pack.StickerIds = pack.StickerIds.Where(stickerIds.Contains).Distinct().Take(30).ToList();
                if (pack.Collection is { } link && !IsValidCollection(link)) pack.Collection = null;
            }
            foreach (var sticker in stickers.Where(sticker => sticker.FolderId is { } id && !folderIds.Contains(id))) sticker.FolderId = null;
        }

        // Archive names are only lookup keys; every file gets a new name on this device.
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var total = fonts.Count + stickers.Count + result.Sounds.Count;
        var completed = 0;
        async Task<string> Stage(string name, int maximum, Func<byte[], string> validate)
        {
            if (names.TryGetValue(name, out var existing)) return existing;
            var entry = archive.GetEntry(LibraryBackup.MediaEntry(name))
                ?? throw new InvalidDataException("The backup is incomplete: a file is missing. Export it again.");
            await using var input = entry.Open();
            var bytes = await PackArchive.ReadBoundedAsync(input, maximum);
            if (!manifest.Sha256.TryGetValue(name, out var hash) ||
                !string.Equals(hash, Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The backup is damaged. Copy or export it again.");
            var file = Guid.NewGuid().ToString("N") + validate(bytes);
            created.Add(file);
            await File.WriteAllBytesAsync(MediaPath(file), bytes);
            return names[name] = file;
        }
        foreach (var font in fonts)
        {
            font.Name = RestoredName(font.Name, "Font");
            font.FileName = await Stage(font.FileName, MaxFontBytes, bytes => { ValidateFont(bytes); font.Bytes = bytes.Length; return ".font"; });
            progress?.Report(new(++completed, total));
        }
        foreach (var sound in result.Sounds)
        {
            sound.Name = CleanSoundName(sound.Name);
            if (sound.FileName is { } file)
                sound.FileName = await Stage(file, SoundRules.MaxSoundFileBytes, bytes => { sound.DurationMs = SoundRules.ValidateSound(bytes); return ".sound.wav"; });
            progress?.Report(new(++completed, total));
        }
        foreach (var sticker in stickers)
        {
            sticker.Name = RestoredName(sticker.Name, "Sticker");
            sticker.Tags = sticker.Tags is { Length: > 256 } tags ? tags[..256] : sticker.Tags ?? "";
            sticker.FileName = await Stage(sticker.FileName, LibraryBackup.MaxMediaBytes, bytes => MediaInspector.Inspect(bytes).Extension);
            // Trust the stored artwork over the manifest for facts that decide sticker preparation.
            var artwork = await File.ReadAllBytesAsync(MediaPath(sticker.FileName));
            var info = MediaInspector.Inspect(artwork);
            (sticker.MimeType, sticker.Width, sticker.Height, sticker.Animated) = (info.MimeType, info.Width, info.Height, info.Animated);
            (sticker.Bytes, sticker.DurationMs, sticker.MinimumFrameMs) = (artwork.Length, info.DurationMs, info.MinimumFrameMs);
            if (sticker.OriginalFileName is { } original)
                sticker.OriginalFileName = await Stage(original, LibraryBackup.MaxMediaBytes, bytes => MediaInspector.Inspect(bytes).Extension);
            if (sticker.CompositionFileName is { } layers)
                sticker.CompositionFileName = await Stage(layers, LayerComposition.MaxFileBytes, bytes => { PackArchive.ValidateComposition(bytes); return ".layers.json"; });
            if (sticker.SoundFileName is { } soundFile)
            {
                sticker.SoundName = CleanSoundName(sticker.SoundName ?? "");
                sticker.SoundFileName = await Stage(soundFile, SoundRules.MaxSoundFileBytes, bytes => { sticker.SoundDurationMs = SoundRules.ValidateSound(bytes); return ".sound.wav"; });
                if (sticker.SoundSourceFileName is { } untrimmed)
                    sticker.SoundSourceFileName = await Stage(untrimmed, SoundRules.MaxSourceFileBytes, bytes => { SoundRules.ValidateSource(bytes); return ".sound-source.wav"; });
            }
            else ClearSound(sticker);
            progress?.Report(new(++completed, total));
        }
        result.Fonts = fonts;
        result.Stickers = stickers;
        return result;
    }

    private static async Task<BackupManifest> ReadBackupManifestAsync(ZipArchive archive)
    {
        var entry = archive.GetEntry(LibraryBackup.ManifestName)
            ?? throw new InvalidDataException(archive.GetEntry("manifest.json") is not null || archive.GetEntry("title.txt") is not null
                ? "This is a single sticker pack. Open it with Import pack on My Packs."
                : "This is not a Stik-er-in backup file.");
        await using var input = entry.Open();
        BackupManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(await PackArchive.ReadBoundedAsync(input, LibraryBackup.MaxManifestBytes))
                ?? throw new InvalidDataException("The backup is damaged. Copy or export it again.");
        }
        catch (JsonException exception) { throw new InvalidDataException("The backup is damaged. Copy or export it again.", exception); }
        if (manifest.Format != LibraryBackup.FormatName) throw new InvalidDataException("This is not a Stik-er-in backup file.");
        if (manifest.Version != 1 || manifest.Library is { SchemaVersion: not 1 })
            throw new InvalidDataException("This backup needs a newer version of the app.");
        var library = manifest.Library;
        if (manifest.Fonts is null || manifest.Sha256 is null || manifest.Fonts.Any(font => font?.Id is null || font.FileName is null) ||
            manifest.Profile is { } saved && (saved.Profile?.Username is null || saved.Profile.FirstName is null || saved.Device?.Preferences is null) ||
            library is not null && (library.Stickers is null || library.Packs is null || library.Folders is null || library.Sounds is null || library.Sounds.Any(sound => sound is null) ||
                library.Stickers.Any(sticker => sticker?.FileName is null || sticker.Id == Guid.Empty) ||
                library.Packs.Any(pack => pack?.StickerIds is null || pack.Id == Guid.Empty) ||
                library.Folders.Any(folder => folder is null || folder.Id == Guid.Empty)))
            throw new InvalidDataException("The backup is damaged. Copy or export it again.");
        return manifest;
    }

    private async Task<BackupProfile> ReadBackupProfileAsync(BackupDeviceSettings device) => new()
    {
        Profile = File.Exists(ProfileFile) ? JsonSerializer.Deserialize<LocalProfile>(await File.ReadAllTextAsync(ProfileFile), Json) ?? new() : new(),
        Identity = File.Exists(IdentityFile) ? JsonSerializer.Deserialize<ProfileIdentity>(await File.ReadAllTextAsync(IdentityFile), Json) : null,
        KeepOriginalStillImages = KeepOriginalStillImages, KeepOriginalAnimations = KeepOriginalAnimations,
        StorageLimitBytes = StorageLimitBytes, DecimalStorageUnits = DecimalStorageUnits, DonutStorageChart = DonutStorageChart,
        AskForOriginalOnImport = AskForOriginalOnImport, BlurNsfwPreviews = BlurNsfwPreviews,
        GifImportLimitBytes = GifImportLimitBytes, PlaySoundOnTap = PlaySoundOnTap, KeepVideoSound = KeepVideoSound,
        MatchSoundLoudness = MatchSoundLoudness, Device = device
    };

    private async Task WriteBackupProfileAsync(BackupProfile saved, LocalProfile profile)
    {
        static async Task Write<T>(string path, T value)
        {
            await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(value, Json));
            File.Move(path + ".tmp", path, true);
        }
        long? limit = saved.StorageLimitBytes is >= 1024 * 1024 and <= 1024L * 1024 * 1024 * 1024 ? saved.StorageLimitBytes : null;
        var gifLimit = Math.Clamp(saved.GifImportLimitBytes, 5 * 1024 * 1024, 100 * 1024 * 1024);
        await Write(ProfileFile, profile with { SetupComplete = true });
        if (saved.Identity is { } identity && identity.Id != Guid.Empty) await Write(IdentityFile, identity);
        // The save folder is specific to a device and is never restored.
        await Write(settingsFile, new StorageSettings(Root, saved.KeepOriginalStillImages, saved.KeepOriginalAnimations, limit,
            saved.DecimalStorageUnits, saved.DonutStorageChart, saved.AskForOriginalOnImport, saved.BlurNsfwPreviews));
        await Write(MediaSettingsFile, new MediaSettings(gifLimit));
        var sound = new SoundSettings(saved.PlaySoundOnTap, saved.KeepVideoSound, saved.MatchSoundLoudness);
        await Write(SoundSettingsFile, sound);
        soundSettings = sound;
        KeepOriginalStillImages = saved.KeepOriginalStillImages; KeepOriginalAnimations = saved.KeepOriginalAnimations;
        StorageLimitBytes = limit; DecimalStorageUnits = saved.DecimalStorageUnits; DonutStorageChart = saved.DonutStorageChart;
        AskForOriginalOnImport = saved.AskForOriginalOnImport; BlurNsfwPreviews = saved.BlurNsfwPreviews;
        GifImportLimitBytes = gifLimit;
    }

    private static string RestoredName(string? name, string fallback)
    {
        var clean = string.Concat((name ?? "").Where(character => !char.IsControl(character))).Trim();
        return clean.Length == 0 ? fallback : clean.Length > 128 ? clean[..128].Trim() : clean;
    }
}
