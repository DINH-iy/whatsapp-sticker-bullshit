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

            // Android's encoder errors are Java exceptions: not InvalidOperationException, IOException or the like.
            var log = new AppLog(Path.Combine(root, "logs"));
            var (foreign, lostForeign) = await PackSounds.EncodeAsync(store, new FakeEncoder(true, failure: new ForeignException("codec died")), stickers, log);
            Require(foreign.Count == 0 && lostForeign == 2 && log.Read().Contains("codec died"), "An unusual encoder error was not caught and logged");

            Require(Math.Abs(PackSoundFileCheck.Validate(OggOpus(50), ".opus") - 993.5) < 1, "A good Opus sound has the wrong length");
            Rejects(OggOpus(50, gapAt: 20), ".opus", "gap");
            Rejects(OggOpus(50, ends: false), ".opus", "end-of-stream");
            // The app's own writer: exact length, an end mark, several pages and packets over 255 bytes.
            var written = OggOpusWriter.Write(Enumerable.Range(0, 130).Select(i => { var packet = new byte[200 + i]; packet[0] = 31 << 3; return packet; }).ToArray(), 312, 48000 * 2);
            Require(Math.Abs(PackSoundFileCheck.Validate(written, ".opus") - 2000) < 0.01, "The written Opus sound is not trimmed to the original length");
            Rejects(OggOpus(520), ".opus", "10000 ms");
            Rejects(OggOpus(50, header: "AOPUSHDR"), ".opus", "not Opus");
            Rejects(OggOpus(50)[..^5], ".opus", "incomplete");
            Rejects(OggOpus(50), ".m4a", "not an M4A");
            Rejects([], ".opus", "empty");
            Console.WriteLine("PASS pack sounds WhatsApp would refuse are found before the pack is sent, and the reason is logged");
            Console.WriteLine("PASS pack sounds are encoded per sticker; too big or failed sounds leave only that sticker silent");
            return 2;
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    private static void Rejects(byte[] bytes, string extension, string reason)
    {
        try { PackSoundFileCheck.Validate(bytes, extension); }
        catch (InvalidDataException exception) when (exception.Message.Contains(reason)) { return; }
        throw new Exception($"A bad pack sound was not rejected with '{reason}'");
    }

    private sealed class ForeignException(string message) : Exception(message);

    /// <summary>An Ogg Opus file of 20 ms packets, one per page, as Android writes it.</summary>
    private static byte[] OggOpus(int packets, int gapAt = -1, bool ends = true, string header = "OpusHead", int packetBytes = 80)
    {
        using var output = new MemoryStream();
        void Page(long position, byte[] packet, bool last = false)
        {
            var page = new byte[27];
            "OggS"u8.CopyTo(page);
            BitConverter.TryWriteBytes(page.AsSpan(6), position);
            page[5] = (byte)(last ? 4 : 0);
            page[26] = (byte)(packet.Length / 255 + 1);
            output.Write(page);
            for (var i = 0; i < packet.Length / 255; i++) output.WriteByte(255);
            output.WriteByte((byte)(packet.Length % 255));
            output.Write(packet);
        }
        var head = new byte[19];
        System.Text.Encoding.ASCII.GetBytes(header).CopyTo(head, 0);
        head[8] = head[9] = 1;
        BitConverter.TryWriteBytes(head.AsSpan(10), (ushort)312);
        Page(0, head);
        Page(0, [.. "OpusTags"u8, 0, 0, 0, 0, 0, 0, 0, 0]);
        long at = 0;
        for (var i = 0; i < packets; i++)
        {
            at += i == gapAt ? 4800 : 960;
            var packet = new byte[packetBytes];
            packet[0] = 31 << 3; // 20 ms, one frame.
            Page(at, packet, ends && i == packets - 1);
        }
        return output.ToArray();
    }

    private sealed class FakeEncoder(bool canEncode, int bytesPerSecond = 4 * 1024, bool fail = false, Exception? failure = null) : ISoundStickerExporter
    {
        public List<(int Samples, int Rate)> Calls { get; } = [];
        public SoundVideoDestination Destination => SoundVideoDestination.None;
        public string EncoderName => "Fake";
        public bool CanEncodePackSounds => canEncode;
        public bool CanOpenWhatsApp => false;
        public Task<bool> OpenWhatsAppAsync() => Task.FromResult(false);
        public Task<byte[]> CreateVideoAsync(SoundVideoRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceAccess> SaveVideoAsync(byte[] mp4, string fileName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PackSoundFile> EncodePackSoundAsync(short[] samples, int sampleRate, bool m4a = false, CancellationToken cancellationToken = default)
        {
            if (failure is not null) throw failure;
            if (fail) throw new InvalidOperationException("No encoder.");
            Calls.Add((samples.Length, sampleRate));
            return Task.FromResult(new PackSoundFile(OggOpus(samples.Length * 50 / sampleRate, packetBytes: bytesPerSecond / 50), ".opus", "Fake"));
        }
    }
}
