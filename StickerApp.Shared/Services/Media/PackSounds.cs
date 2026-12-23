using StickerApp.Core;
using StickerApp.Shared.Services;

namespace StickerApp.Shared.Services.Media;

/// <summary>
/// Encodes sticker sounds for a WhatsApp pack (WhatsApp's sticker sound API: .opus or .m4a, at most 10 s and 256 KB).
/// A sound that cannot be encoded, or comes out too big, leaves its sticker silent rather than failing the pack.
/// </summary>
public static class PackSounds
{
    public sealed record Encoded(Sticker Sticker, PackSoundFile File);

    public static async Task<(List<Encoded> Sounds, int Lost)> EncodeAsync(LibraryStore store, ISoundStickerExporter encoder, IEnumerable<Sticker> stickers,
        AppLog? log = null, CancellationToken cancellationToken = default)
    {
        var sounds = new List<Encoded>();
        var lost = 0;
        foreach (var sticker in stickers.Where(sticker => sticker.HasSound))
        {
            if (!encoder.CanEncodePackSounds) { lost++; continue; }
            try
            {
                var wav = await store.ReadStickerSoundAsync(sticker) ?? throw new InvalidDataException("The sound file is missing.");
                var pcm = WavReader.Read(wav);
                var file = await encoder.EncodePackSoundAsync(pcm.Samples, pcm.SampleRate, cancellationToken);
                if (file.Bytes.Length > SoundRules.MaxPackSoundBytes) throw new InvalidDataException("The encoded sound is larger than 256 KB.");
                sounds.Add(new Encoded(sticker, file));
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or InvalidOperationException or NotSupportedException)
            {
                log?.Write("Warning", "WhatsApp pack", $"The sound of one sticker could not be sent and it goes silent.", exception);
                lost++;
            }
        }
        return (sounds, lost);
    }
}
