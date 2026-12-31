using StickerApp.Core;

namespace StickerApp.Shared.Services;

/// <summary>What happens to a finished sticker video on this host.</summary>
public enum SoundVideoDestination
{
    /// <summary>This host cannot make sticker videos.</summary>
    None,
    /// <summary>The browser downloads the video file.</summary>
    Download,
    /// <summary>The video is saved to Photos (iOS) or the gallery (Android).</summary>
    Photos,
}

/// <summary>Result of asking for a device permission or using it.</summary>
public enum DeviceAccess
{
    Granted,
    /// <summary>The person said no this time; asking again may show the system prompt.</summary>
    Denied,
    /// <summary>The system will not ask again: the person has to allow it in Settings.</summary>
    Blocked,
    Unavailable,
}

/// <summary>A sound encoded for a WhatsApp sticker pack (.opus or .m4a).</summary>
public sealed record PackSoundFile(byte[] Bytes, string Extension, string Encoder);

/// <summary>
/// Turns one sticker plus sound into a short MP4 the person finishes in WhatsApp's own sticker maker,
/// and encodes sounds for WhatsApp packs. Native hosts use the platform encoders; the browser uses MediaRecorder when it can.
/// </summary>
public interface ISoundStickerExporter
{
    SoundVideoDestination Destination { get; }
    /// <summary>Encoder name for diagnostics, e.g. "Android MediaCodec".</summary>
    string EncoderName { get; }
    /// <summary>Whether sounds can be encoded for WhatsApp packs on this host.</summary>
    bool CanEncodePackSounds { get; }

    /// <summary>Encodes H.264 video and AAC audio in an MP4 and returns its bytes.</summary>
    Task<byte[]> CreateVideoAsync(SoundVideoRequest request, CancellationToken cancellationToken = default);

    /// <summary>Saves a finished video. Asks for Photos access when needed (iOS, older Android).</summary>
    Task<DeviceAccess> SaveVideoAsync(byte[] mp4, string fileName, CancellationToken cancellationToken = default);

    /// <summary>Encodes mono PCM for a WhatsApp pack: Opus in Ogg where available, otherwise AAC in M4A without an edit list.</summary>
    Task<PackSoundFile> EncodePackSoundAsync(short[] samples, int sampleRate, bool m4a = false, CancellationToken cancellationToken = default);

    /// <summary>Whether this host can open WhatsApp after saving a video.</summary>
    bool CanOpenWhatsApp { get; }
    /// <summary>Opens WhatsApp (or WhatsApp Business). False when neither is installed.</summary>
    Task<bool> OpenWhatsAppAsync();
}

/// <summary>Microphone permission. Ask only when the person taps Record.</summary>
public interface IMicrophoneAccess
{
    Task<DeviceAccess> CheckAsync();
    Task<DeviceAccess> RequestAsync();
    /// <summary>Whether <see cref="OpenSettings"/> can take the person to this app's settings.</summary>
    bool CanOpenSettings { get; }
    void OpenSettings();
}
