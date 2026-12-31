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
        AppLog? log = null, bool m4a = false, CancellationToken cancellationToken = default)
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
                var file = await encoder.EncodePackSoundAsync(pcm.Samples, pcm.SampleRate, m4a, cancellationToken);
                var ms = PackSoundFileCheck.Validate(file.Bytes, file.Extension);
                log?.Info("WhatsApp pack", $"Sound of sticker {sticker.Id}: {file.Extension}; {file.Bytes.Length} bytes; {ms:0} ms; {file.Encoder}.");
                sounds.Add(new Encoded(sticker, file));
            }
            // Phone encoders also throw Java exceptions, which share no .NET type with the usual ones.
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                log?.Write("Warning", "WhatsApp pack", $"The sound of sticker {sticker.Id} could not be sent and it goes silent. {exception.Message}", exception);
                lost++;
            }
        }
        return (sounds, lost);
    }
}
