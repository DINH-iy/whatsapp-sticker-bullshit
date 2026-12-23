using System.Text.Json;

namespace StickerApp.Core;

/// <summary>Sound settings, kept in their own small file beside the storage settings so older settings files stay as they are.</summary>
public sealed partial class LibraryStore
{
    private sealed record SoundSettings(bool PlayOnTap = true, bool KeepVideoSound = true, bool MatchLoudness = true);
    private SoundSettings? soundSettings;
    private string SoundSettingsFile => Path.Combine(DefaultRoot, "sound-settings.json");

    private SoundSettings Sound
    {
        get
        {
            if (soundSettings is not null) return soundSettings;
            try { soundSettings = File.Exists(SoundSettingsFile) ? JsonSerializer.Deserialize<SoundSettings>(File.ReadAllText(SoundSettingsFile)) : null; }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { soundSettings = null; }
            return soundSettings ??= new SoundSettings();
        }
    }

    /// <summary>A tap on a sticker in a pack plays its sound.</summary>
    public bool PlaySoundOnTap => Sound.PlayOnTap;
    /// <summary>"Keep the video’s sound" starts on when a video becomes a sticker.</summary>
    public bool KeepVideoSound => Sound.KeepVideoSound;
    /// <summary>"Make it loud enough" starts on for recordings, files and videos.</summary>
    public bool MatchSoundLoudness => Sound.MatchLoudness;

    public Task SetPlaySoundOnTapAsync(bool value) => SaveSoundSettingsAsync(Sound with { PlayOnTap = value });
    public Task SetKeepVideoSoundAsync(bool value) => SaveSoundSettingsAsync(Sound with { KeepVideoSound = value });
    public Task SetMatchSoundLoudnessAsync(bool value) => SaveSoundSettingsAsync(Sound with { MatchLoudness = value });

    private async Task SaveSoundSettingsAsync(SoundSettings settings)
    {
        await gate.WaitAsync();
        try
        {
            await File.WriteAllTextAsync(SoundSettingsFile + ".tmp", JsonSerializer.Serialize(settings, Json));
            File.Move(SoundSettingsFile + ".tmp", SoundSettingsFile, true);
            soundSettings = settings;
        }
        finally { gate.Release(); }
        Changed?.Invoke();
    }

    /// <summary>For a factory reset: back to the defaults.</summary>
    private void ResetSoundSettings()
    {
        soundSettings = new SoundSettings();
        try { File.Delete(SoundSettingsFile); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
}
