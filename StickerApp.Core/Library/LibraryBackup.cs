using System.IO.Compression;

namespace StickerApp.Core;

public sealed record BackupProgress(int Completed, int Total);
public sealed record BackupExport(string FileName, int Packs, int Stickers, int SkippedStickers);
public sealed record BackupInfo(DateTimeOffset CreatedUtc, bool HasLibrary, int Packs, int Stickers,
    bool HasProfile, string Username, bool HasConnections);
public sealed record BackupRestore(int PacksAdded, int StickersAdded, int AlreadyPresent, BackupDeviceSettings? Device);

/// <summary>Preferences held outside the library store: browser storage and native vibration.</summary>
public sealed class BackupDeviceSettings
{
    public Dictionary<string, string> Preferences { get; set; } = [];
    public bool? VibrationEnabled { get; set; }
    public int? VibrationIntensity { get; set; }
}

public sealed class BackupProfile
{
    public LocalProfile Profile { get; set; } = new();
    public ProfileIdentity? Identity { get; set; }
    public bool KeepOriginalStillImages { get; set; }
    public bool KeepOriginalAnimations { get; set; } = true;
    public long? StorageLimitBytes { get; set; }
    public bool DecimalStorageUnits { get; set; } = true;
    public bool DonutStorageChart { get; set; }
    public bool AskForOriginalOnImport { get; set; } = true;
    public bool BlurNsfwPreviews { get; set; } = true;
    public int GifImportLimitBytes { get; set; } = LibraryStore.MaxGifImportBytes;
    public bool PlaySoundOnTap { get; set; } = true;
    public bool KeepVideoSound { get; set; } = true;
    public bool MatchSoundLoudness { get; set; } = true;
    public BackupDeviceSettings Device { get; set; } = new();
}

public sealed class BackupManifest
{
    public string Format { get; set; } = LibraryBackup.FormatName;
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public StickerLibrary? Library { get; set; }
    public BackupProfile? Profile { get; set; }
    // Separate from the library: the app font is a profile preference that needs its file too.
    public List<CustomFont> Fonts { get; set; } = [];
    public Dictionary<string, string> Sha256 { get; set; } = [];
}

/// <summary>A ZIP for moving a whole installation: backup.json plus the referenced media files.</summary>
public static class LibraryBackup
{
    public const string FormatName = "sticker-studio-backup";
    public const string ManifestName = "backup.json";
    public const long MaxBytes = 4L * 1024 * 1024 * 1024;
    public const int MaxManifestBytes = 32 * 1024 * 1024;
    public const int MaxMediaBytes = 100 * 1024 * 1024;

    // These entries hold tokens and API keys. They are exported only when explicitly requested.
    public static readonly string[] ConnectionKeys =
        ["stickers.friends", "stickers.packSharing", "stickers.klipyApiKey", "stik-er-in.imgur-client-id"];

    public static string MediaEntry(string fileName) => "media/" + fileName;

    public static bool IsBackupFile(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return archive.GetEntry(ManifestName) is not null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }
}
