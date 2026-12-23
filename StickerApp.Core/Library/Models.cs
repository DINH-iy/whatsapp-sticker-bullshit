namespace StickerApp.Core;

public sealed class Sticker
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public bool Nsfw { get; set; }
    public string FileName { get; set; } = "";
    public string? OriginalFileName { get; set; }
    public bool OriginalDiscarded { get; set; }
    public bool? KeepOriginalOverride { get; set; }
    public string? CompositionFileName { get; set; }
    public Guid? BackupStickerId { get; set; }
    public string MimeType { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bytes { get; set; }
    public bool Animated { get; set; }
    public int DurationMs { get; set; }
    public int MinimumFrameMs { get; set; }
    public Guid? FolderId { get; set; }
    public bool Favorite { get; set; }
    public string Tags { get; set; } = "";
    /// <summary>The sticker's sound: a mono 16-bit WAV in the media folder, at most 5 seconds. Null for a silent sticker.</summary>
    public string? SoundFileName { get; set; }
    public int SoundDurationMs { get; set; }
    /// <summary>What the sound is called, such as a meme sound's name or "Recording".</summary>
    public string? SoundName { get; set; }
    /// <summary>The untrimmed sound the edit was made from, kept so the trim can be changed later.</summary>
    public string? SoundSourceFileName { get; set; }
    public SoundEdit? SoundEdit { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasSound => SoundFileName is not null;
}

/// <summary>How a sticker's sound was cut from its source.</summary>
public sealed class SoundEdit
{
    /// <summary>original (from the video), library, recording, file, video or saved.</summary>
    public string Source { get; set; } = "file";
    /// <summary>The meme sound or saved sound id when the source is library or saved.</summary>
    public string? SourceId { get; set; }
    public int StartMs { get; set; }
    public int EndMs { get; set; }
    public double Volume { get; set; } = 1;
    public bool FadeOut { get; set; }
    /// <summary>Evened out to the loudness of other sounds ("Make it loud enough").</summary>
    public bool MatchLoudness { get; set; }
}

/// <summary>A sound kept for reuse: a hearted meme sound (BundledId) or one the user made (FileName).</summary>
public sealed class SavedSound
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? BundledId { get; set; }
    public string? FileName { get; set; }
    public int DurationMs { get; set; }
    public DateTimeOffset SavedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record GroupCollectionLink(string ServerUrl, Guid CollectionId, int Revision);

public sealed class StickerPack
{
    public GroupCollectionLink? Collection { get; set; }
    public bool Public { get; set; }
    public long UpdateCount { get; set; }
    public DateTimeOffset? LastUpdatedUtc { get; set; }
    public string Publisher { get; set; } = "Sticker Studio";
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public bool Nsfw { get; set; }
    public bool Animated { get; set; }
    public string Version { get; set; } = Guid.NewGuid().ToString("N");
    public List<Guid> StickerIds { get; set; } = [];
    public string? CoverImage { get; set; }
}

public sealed class LibraryFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
}

public sealed class StickerLibrary
{
    public int SchemaVersion { get; set; } = 1;
    public List<Sticker> Stickers { get; set; } = [];
    public List<StickerPack> Packs { get; set; } = [];
    public List<CustomFont> Fonts { get; set; } = [];
    public List<LibraryFolder> Folders { get; set; } = [];
    public List<SavedSound> Sounds { get; set; } = [];
    public bool IsNsfw(Sticker sticker) => sticker.Nsfw || Packs.Any(pack => pack.Nsfw && pack.StickerIds.Contains(sticker.Id));
    public bool IsNsfw(StickerPack pack) => pack.Nsfw || Stickers.Any(sticker => pack.StickerIds.Contains(sticker.Id) && IsNsfw(sticker));
}

public interface IWhatsAppExporter
{
    bool IsAvailable { get; }
    /// <summary>Adds the pack to WhatsApp. Sticker sounds go along where WhatsApp's sticker sound API allows it.</summary>
    Task<PackExportResult> ExportAsync(StickerPack pack, IReadOnlyList<Sticker> stickers);
}

/// <summary>How many stickers went with their sound, and how many arrived silent because their sound could not be sent.</summary>
public sealed record PackExportResult(int WithSound, int LostSound);

public sealed class BrowserWhatsAppExporter : IWhatsAppExporter
{
    public bool IsAvailable => false;
    public Task<PackExportResult> ExportAsync(StickerPack pack, IReadOnlyList<Sticker> stickers) =>
        throw new NotSupportedException("Open the Android or iPhone app to add packs to WhatsApp.");
}

