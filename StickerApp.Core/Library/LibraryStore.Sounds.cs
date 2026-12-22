namespace StickerApp.Core;

/// <summary>Sticker sounds and saved sounds. Each sound is its own WAV file beside the sticker in the media folder.</summary>
public sealed partial class LibraryStore
{
    /// <summary>Gives a sticker a sound, or replaces its sound. The picture is untouched.</summary>
    /// <param name="wav">The finished sound: mono 16-bit PCM, at most 5 seconds.</param>
    /// <param name="source">The untrimmed sound, kept so the trim can change later; null keeps none.</param>
    public async Task SetStickerSoundAsync(Guid id, byte[] wav, string name, SoundEdit? edit = null, byte[]? source = null)
    {
        var duration = SoundRules.ValidateSound(wav);
        if (source is not null) SoundRules.ValidateSource(source);
        var cleanName = CleanSoundName(name);
        await gate.WaitAsync();
        var soundFile = $"{Guid.NewGuid():N}.sound.wav";
        var sourceFile = source is null ? null : $"{Guid.NewGuid():N}.sound-source.wav";
        List<string> replaced = [];
        try
        {
            await WriteNewMediaAsync(soundFile, wav);
            if (sourceFile is not null) await WriteNewMediaAsync(sourceFile, source!);
            await MutateInternalAsync(library =>
            {
                var sticker = library.Stickers.FirstOrDefault(item => item.Id == id)
                    ?? throw new InvalidOperationException("This sticker no longer exists.");
                replaced = SoundFiles(sticker).ToList();
                sticker.SoundFileName = soundFile;
                sticker.SoundSourceFileName = sourceFile;
                sticker.SoundDurationMs = duration;
                sticker.SoundName = cleanName;
                sticker.SoundEdit = edit;
                foreach (var pack in library.Packs.Where(pack => pack.StickerIds.Contains(id))) Touch(pack);
            });
        }
        catch
        {
            foreach (var file in new[] { soundFile, sourceFile }.OfType<string>()) TryDeleteMedia(file);
            throw;
        }
        finally { gate.Release(); }
        await DeleteUnreferencedAsync(replaced);
    }

    /// <summary>Makes a sticker silent again and deletes its sound files.</summary>
    public async Task RemoveStickerSoundAsync(Guid id)
    {
        List<string> replaced = [];
        await MutateAsync(library =>
        {
            var sticker = library.Stickers.FirstOrDefault(item => item.Id == id)
                ?? throw new InvalidOperationException("This sticker no longer exists.");
            if (!sticker.HasSound) return;
            replaced = SoundFiles(sticker).ToList();
            ClearSound(sticker);
            foreach (var pack in library.Packs.Where(pack => pack.StickerIds.Contains(id))) Touch(pack);
        });
        await DeleteUnreferencedAsync(replaced);
    }

    public async Task<byte[]?> ReadStickerSoundAsync(Sticker sticker, bool source = false)
    {
        var file = source ? sticker.SoundSourceFileName : sticker.SoundFileName;
        if (file is null) return null;
        await gate.WaitAsync();
        try { return File.Exists(MediaPath(file)) ? await File.ReadAllBytesAsync(MediaPath(file)) : null; }
        finally { gate.Release(); }
    }

    /// <summary>Hearts a bundled meme sound. Saving it twice does nothing.</summary>
    public Task<Guid> SaveBundledSoundAsync(string bundledId, string name, int durationMs)
    {
        if (string.IsNullOrWhiteSpace(bundledId) || bundledId.Length > 128) throw new ArgumentException("Invalid sound id.", nameof(bundledId));
        return SaveSoundInternalAsync(new SavedSound { BundledId = bundledId, Name = CleanSoundName(name), DurationMs = durationMs }, null);
    }

    /// <summary>Keeps a sound the user made (recorded, from a video or a file) for reuse on other stickers.</summary>
    public Task<Guid> SaveOwnSoundAsync(string name, byte[] wav) =>
        SaveSoundInternalAsync(new SavedSound { Name = CleanSoundName(name), DurationMs = SoundRules.ValidateSound(wav), FileName = $"{Guid.NewGuid():N}.sound.wav" }, wav);

    private async Task<Guid> SaveSoundInternalAsync(SavedSound sound, byte[]? wav)
    {
        await gate.WaitAsync();
        try
        {
            if (wav is not null) await WriteNewMediaAsync(sound.FileName!, wav);
            var id = sound.Id;
            try
            {
                await MutateInternalAsync(library =>
                {
                    if (sound.BundledId is not null && library.Sounds.FirstOrDefault(item => item.BundledId == sound.BundledId) is { } existing)
                    {
                        id = existing.Id;
                        return;
                    }
                    if (library.Sounds.Count >= SoundRules.MaxSavedSounds)
                        throw new InvalidOperationException("You can keep up to 200 saved sounds. Remove one first.");
                    library.Sounds.Insert(0, sound);
                });
            }
            catch
            {
                if (sound.FileName is not null) TryDeleteMedia(sound.FileName);
                throw;
            }
            return id;
        }
        finally { gate.Release(); }
    }

    /// <summary>Removes a saved sound. Stickers that already use it keep their own copy.</summary>
    public async Task RemoveSavedSoundAsync(Guid id)
    {
        List<string> replaced = [];
        await MutateAsync(library =>
        {
            var sound = library.Sounds.FirstOrDefault(item => item.Id == id);
            if (sound is null) return;
            library.Sounds.Remove(sound);
            if (sound.FileName is not null) replaced.Add(sound.FileName);
        });
        await DeleteUnreferencedAsync(replaced);
    }

    public Task UnsaveBundledSoundAsync(string bundledId) => MutateAsync(library => library.Sounds.RemoveAll(item => item.BundledId == bundledId));

    public async Task<byte[]?> ReadSavedSoundAsync(SavedSound sound)
    {
        if (sound.FileName is null) return null;
        await gate.WaitAsync();
        try { return File.Exists(MediaPath(sound.FileName)) ? await File.ReadAllBytesAsync(MediaPath(sound.FileName)) : null; }
        finally { gate.Release(); }
    }

    private static void ClearSound(Sticker sticker)
    {
        sticker.SoundFileName = null;
        sticker.SoundSourceFileName = null;
        sticker.SoundDurationMs = 0;
        sticker.SoundName = null;
        sticker.SoundEdit = null;
    }

    private static string CleanSoundName(string name)
    {
        var clean = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length == 0) clean = "Sound";
        return clean.Length > 64 ? clean[..64] : clean;
    }

    private async Task WriteNewMediaAsync(string file, byte[] bytes)
    {
        Directory.CreateDirectory(Path.Combine(Root, "media"));
        await using var output = new FileStream(MediaPath(file), FileMode.CreateNew, FileAccess.Write);
        await output.WriteAsync(bytes);
    }

    /// <summary>Deletes files that nothing in the library points at any more.</summary>
    private async Task DeleteUnreferencedAsync(IReadOnlyCollection<string> files)
    {
        if (files.Count == 0) return;
        await gate.WaitAsync();
        try
        {
            var library = await ReadInternalAsync();
            var retained = library.Stickers.SelectMany(ImageFiles).Concat(OwnedFiles(library)).ToHashSet();
            foreach (var file in files.Where(file => !retained.Contains(file))) TryDeleteMedia(file);
        }
        finally { gate.Release(); }
    }
}
