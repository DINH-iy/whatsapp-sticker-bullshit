using System.Buffers.Binary;

namespace StickerApp.Core;

/// <summary>
/// WhatsApp's documented checks for a sound in a sticker pack. WhatsApp rejects the whole pack when one sound fails,
/// so a sound is checked here first and only its own sticker goes silent.
/// </summary>
public static class PackSoundFileCheck
{
    private const int OpusRate = 48000;

    /// <summary>Returns the sound's length in milliseconds, or throws <see cref="InvalidDataException"/> with the reason.</summary>
    public static double Validate(byte[] bytes, string extension)
    {
        if (bytes.Length == 0) throw new InvalidDataException("The encoded sound is empty.");
        if (bytes.Length > SoundRules.MaxPackSoundBytes) throw new InvalidDataException("The encoded sound is larger than 256 KB.");
        var ms = extension switch
        {
            ".opus" => OpusDurationMs(bytes),
            ".m4a" => M4aDurationMs(bytes),
            _ => throw new InvalidDataException($"WhatsApp does not read {extension} sounds.")
        };
        if (ms <= 0) throw new InvalidDataException("The encoded sound has no readable duration.");
        if (ms > SoundRules.MaxPackSoundMs) throw new InvalidDataException($"The encoded sound lasts {ms:0} ms; WhatsApp allows {SoundRules.MaxPackSoundMs} ms.");
        return ms;
    }

    private static double M4aDurationMs(byte[] bytes)
    {
        if (bytes.Length < 12 || !bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8)) throw new InvalidDataException("The encoded sound is not an M4A file.");
        var info = Mp4Inspector.Inspect(bytes);
        if (info.HasEditList) throw new InvalidDataException("The encoded M4A sound has an edit list, which WhatsApp rejects.");
        return (info.Audio ?? throw new InvalidDataException("The encoded M4A file has no audio track.")).DurationSeconds * 1000;
    }

    private static double OpusDurationMs(byte[] bytes)
    {
        if (bytes.Length < 47 || !bytes.AsSpan(0, 4).SequenceEqual("OggS"u8) || !bytes.AsSpan(28, 8).SequenceEqual("OpusHead"u8))
            throw new InvalidDataException("The encoded sound is not Opus audio in an Ogg file.");
        var preSkip = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(38));
        long last = -1;
        int offset = 0, completed = 0;
        long pending = 0; // Samples in packets finished since the last page with a position.
        bool packetStart = true, ended = false;
        while (offset < bytes.Length)
        {
            if (offset + 27 > bytes.Length || !bytes.AsSpan(offset, 4).SequenceEqual("OggS"u8)) throw new InvalidDataException("The encoded Ogg file is damaged.");
            var granule = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset + 6));
            int segments = bytes[offset + 26], body = offset + 27 + segments;
            if (body > bytes.Length) throw new InvalidDataException("The encoded Ogg file is incomplete.");
            ended = (bytes[offset + 5] & 4) != 0;
            var finished = false;
            for (var i = 0; i < segments; i++)
            {
                int size = bytes[offset + 27 + i];
                if (body + size > bytes.Length) throw new InvalidDataException("The encoded Ogg file is incomplete.");
                // Packets 0 and 1 are the headers.
                if (packetStart && completed >= 2 && size > 0) pending += PacketSamples(bytes.AsSpan(body, size));
                body += size;
                packetStart = size < 255;
                if (packetStart) { completed++; finished = true; }
            }
            if (finished && completed > 2)
            {
                // Allow 1 ms for encoders that round positions.
                if (last >= 0 && granule - last > pending + OpusRate / 1000)
                    throw new InvalidDataException($"The encoded Opus sound has a gap in its timestamps ({granule - last} samples for {pending}).");
                last = granule;
                pending = 0;
            }
            offset = body;
        }
        if (!ended) throw new InvalidDataException("The encoded Opus sound has no end-of-stream mark.");
        return (last - preSkip) * 1000.0 / OpusRate;
    }

    /// <summary>Length of one Opus packet at 48 kHz (RFC 6716, section 3.1).</summary>
    internal static int PacketSamples(ReadOnlySpan<byte> packet)
    {
        var config = packet[0] >> 3;
        var frame = config < 12 ? new[] { 480, 960, 1920, 2880 }[config & 3] : config < 16 ? 480 << (config & 1) : 120 << (config & 3);
        var frames = (packet[0] & 3) switch { 0 => 1, 3 => packet.Length > 1 ? packet[1] & 63 : 0, _ => 2 };
        return frame * frames;
    }
}
