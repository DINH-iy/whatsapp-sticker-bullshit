using StickerApp.Core;
using StickerApp.Shared.Services;
using StickerApp.Shared.Services.Media;

/// <summary>Sounds for a WhatsApp pack: encoded where the host can, and a sound that cannot go leaves only its sticker silent.</summary>
internal static class PackSoundChecks
{
    public static async Task<int> RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "stik-pack-sounds-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LibraryStore(root);
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==");
            var loud = await store.ImportAsync("Loud", png);
            var long_ = await store.ImportAsync("Long", png);
            var quiet = await store.ImportAsync("Quiet", png);
            short[] Tone(int ms) => Enumerable.Range(0, 44100 * ms / 1000).Select(i => (short)(Math.Sin(i / 10.0) * 5000)).ToArray();
            await store.SetStickerSoundAsync(loud, WavFile.Write(Tone(1000), 44100), "Honk");
            await store.SetStickerSoundAsync(long_, WavFile.Write(Tone(4000), 44100), "Long honk");
            var stickers = (await store.ReadAsync()).Stickers;

            var (none, lostAll) = await PackSounds.EncodeAsync(store, new FakeEncoder(false), stickers);
            Require(none.Count == 0 && lostAll == 2, "A host without pack sounds did not count both sounds as lost");

            var encoder = new FakeEncoder(true);
            var (sounds, lost) = await PackSounds.EncodeAsync(store, encoder, stickers);
            Require(lost == 0 && sounds.Select(sound => sound.Sticker.Id).Order().SequenceEqual(new[] { loud, long_ }.Order()), "Both sounds were not encoded");
            Require(encoder.Calls.All(call => call.Rate == 44100) && encoder.Calls.Select(call => call.Samples).Order().SequenceEqual(new[] { 44100, 176400 }), "The encoder did not get each sticker's own samples");
            Require(!sounds.Any(sound => sound.Sticker.Id == quiet), "A silent sticker got a sound");

            var (tooBig, lostBig) = await PackSounds.EncodeAsync(store, new FakeEncoder(true, bytesPerSecond: 100 * 1024), stickers);
            Require(tooBig.Count == 1 && tooBig[0].Sticker.Id == loud && lostBig == 1, "A sound over 256 KB was not left out on its own");

            var (failed, lostFailed) = await PackSounds.EncodeAsync(store, new FakeEncoder(true, fail: true), stickers);
            Require(failed.Count == 0 && lostFailed == 2, "An encoder failure stopped the pack instead of leaving stickers silent");
            Console.WriteLine("PASS pack sounds are encoded per sticker; too big or failed sounds leave only that sticker silent");
            return 1;
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    private sealed class FakeEncoder(bool canEncode, int bytesPerSecond = 4 * 1024, bool fail = false) : ISoundStickerExporter
    {
        public List<(int Samples, int Rate)> Calls { get; } = [];
        public SoundVideoDestination Destination => SoundVideoDestination.None;
        public string EncoderName => "Fake";
        public bool CanEncodePackSounds => canEncode;
        public bool CanOpenWhatsApp => false;
        public Task<bool> OpenWhatsAppAsync() => Task.FromResult(false);
        public Task<byte[]> CreateVideoAsync(SoundVideoRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceAccess> SaveVideoAsync(byte[] mp4, string fileName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PackSoundFile> EncodePackSoundAsync(short[] samples, int sampleRate, CancellationToken cancellationToken = default)
        {
            if (fail) throw new InvalidOperationException("No encoder.");
            Calls.Add((samples.Length, sampleRate));
            return Task.FromResult(new PackSoundFile(new byte[samples.Length / sampleRate * bytesPerSecond + 10], ".opus", "Fake"));
        }
    }
}
