using System.Buffers.Binary;

namespace StickerApp.Core;

/// <summary>
/// Puts encoded Opus packets in an Ogg file (RFC 3533 and 7845), laid out as ffmpeg does. Android's MediaMuxer never marks
/// the last page as the end of the stream and writes one page per packet; WhatsApp refused packs with such sounds.
/// </summary>
public static class OggOpusWriter
{
    private const int PacketsPerPage = 50, SampleRate = 48000;
    private static readonly uint[] Crc = CreateCrc();

    /// <param name="packets">Mono Opus packets in order.</param>
    /// <param name="preSkip">48 kHz samples the decoder drops at the start (from the encoder's OpusHead).</param>
    /// <param name="samples">Length of the original sound in 48 kHz samples; padding after it is trimmed.</param>
    public static byte[] Write(IReadOnlyList<byte[]> packets, int preSkip, long samples)
    {
        if (packets.Count == 0 || packets.Any(packet => packet.Length == 0)) throw new InvalidDataException("The Opus encoder produced no sound.");
        var end = preSkip + samples;
        long total = 0;
        var kept = 0;
        while (kept < packets.Count && total < end) total += PackSoundFileCheck.PacketSamples(packets[kept++]);

        using var output = new MemoryStream();
        uint sequence = 0;
        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1; head[9] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), checked((ushort)preSkip));
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(12), SampleRate);
        WritePage(output, [head], 0, 2, sequence++);
        WritePage(output, [[.. "OpusTags"u8, 9, 0, 0, 0, .. "Stikerin "u8, 0, 0, 0, 0]], 0, 0, sequence++);

        long position = 0;
        for (var index = 0; index < kept;)
        {
            List<byte[]> page = [];
            for (var segments = 0; index < kept && page.Count < PacketsPerPage; index++)
            {
                segments += packets[index].Length / 255 + 1;
                if (segments > 255) break;
                page.Add(packets[index]);
                position += PackSoundFileCheck.PacketSamples(packets[index]);
            }
            if (page.Count == 0) throw new InvalidDataException("An Opus packet is too large.");
            var last = index == kept;
            WritePage(output, page, last ? Math.Min(position, end) : position, (byte)(last ? 4 : 0), sequence++);
        }
        return output.ToArray();
    }

    private static void WritePage(MemoryStream output, IReadOnlyList<byte[]> packets, long position, byte flags, uint sequence)
    {
        var lacing = packets.SelectMany(packet => Enumerable.Repeat((byte)255, packet.Length / 255).Append((byte)(packet.Length % 255))).ToArray();
        byte[] page = [.. "OggS"u8, .. new byte[22], (byte)lacing.Length, .. lacing, .. packets.SelectMany(packet => packet)];
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), position);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), Checksum(page));
        output.Write(page);
    }

    /// <summary>Ogg's CRC of a page whose own checksum field is zero.</summary>
    internal static uint Checksum(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        foreach (var value in page) crc = (crc << 8) ^ Crc[(crc >> 24) ^ value];
        return crc;
    }

    private static uint[] CreateCrc()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i << 24;
            for (var bit = 0; bit < 8; bit++) value = (value & 0x80000000) != 0 ? (value << 1) ^ 0x04c11db7 : value << 1;
            table[i] = value;
        }
        return table;
    }
}
