using System.Buffers.Binary;
using System.Text;

namespace StickerApp.Core;

/// <summary>What an MP4 or M4A file contains: enough to check encoder output without a media framework.</summary>
/// <param name="Fragmented">Samples live in movie fragments (moof), as browsers' MediaRecorder writes them; track sample counts are then 0.</param>
public sealed record Mp4Info(string MajorBrand, double DurationSeconds, IReadOnlyList<Mp4Track> Tracks, bool Fragmented = false)
{
    public Mp4Track? Video => Tracks.FirstOrDefault(track => track.Handler == "vide");
    public Mp4Track? Audio => Tracks.FirstOrDefault(track => track.Handler == "soun");
    public bool HasEditList => Tracks.Any(track => track.HasEditList);
}

public sealed record Mp4Track(string Handler, string Codec, int Width, int Height, uint Timescale, double DurationSeconds, int Samples, bool HasEditList, int SampleRate, int Channels);

/// <summary>Reads MP4 boxes, and removes edit lists (WhatsApp rejects .m4a pack sounds that have them).</summary>
public static class Mp4Inspector
{
    private static readonly HashSet<string> Containers = ["moov", "trak", "mdia", "minf", "stbl", "edts", "dinf", "udta"];

    private readonly record struct Box(string Type, int Start, int HeaderLength, int Length)
    {
        public int End => Start + Length;
        public int ContentStart => Start + HeaderLength;
    }

    private static IEnumerable<Box> Children(byte[] data, int start, int end)
    {
        var offset = start;
        while (offset + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            var type = Encoding.ASCII.GetString(data, offset + 4, 4);
            var header = 8;
            if (size == 1)
            {
                if (offset + 16 > end) throw new InvalidDataException("MP4 box header is incomplete.");
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset + 8));
                header = 16;
            }
            else if (size == 0) size = end - offset;
            if (size < header || offset + size > end) throw new InvalidDataException($"MP4 box '{type}' has an invalid size.");
            yield return new Box(type, offset, header, (int)size);
            offset += (int)size;
        }
    }

    private static Box? Find(byte[] data, Box parent, params string[] path)
    {
        Box? current = parent;
        foreach (var name in path)
        {
            current = Children(data, current.Value.ContentStart, current.Value.End).Cast<Box?>().FirstOrDefault(box => box!.Value.Type == name);
            if (current is null) return null;
        }
        return current;
    }

    public static Mp4Info Inspect(byte[] data)
    {
        var top = Children(data, 0, data.Length).ToList();
        var ftyp = top.FirstOrDefault(box => box.Type == "ftyp");
        var brand = ftyp.Length >= 12 ? Encoding.ASCII.GetString(data, ftyp.ContentStart, 4) : "";
        var moov = top.FirstOrDefault(box => box.Type == "moov");
        if (moov.Length == 0) throw new InvalidDataException("This MP4 has no movie header.");
        double movieDuration = 0;
        if (Find(data, moov, "mvhd") is { } mvhd) movieDuration = ReadDuration(data, mvhd);
        var tracks = new List<Mp4Track>();
        foreach (var trak in Children(data, moov.ContentStart, moov.End).Where(box => box.Type == "trak"))
        {
            var handler = Find(data, trak, "mdia", "hdlr") is { } hdlr ? Encoding.ASCII.GetString(data, hdlr.ContentStart + 8, 4) : "";
            var mdhd = Find(data, trak, "mdia", "mdhd");
            uint timescale = 0; double duration = 0;
            if (mdhd is { } header)
            {
                var version = data[header.ContentStart];
                timescale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(header.ContentStart + (version == 1 ? 20 : 12)));
                duration = ReadDuration(data, header);
            }
            string codec = ""; int width = 0, height = 0, sampleRate = 0, channels = 0;
            if (Find(data, trak, "mdia", "minf", "stbl", "stsd") is { } stsd && stsd.Length >= stsd.HeaderLength + 16)
            {
                var entry = stsd.ContentStart + 8;
                codec = Encoding.ASCII.GetString(data, entry + 4, 4);
                if (handler == "vide" && entry + 36 <= stsd.End)
                {
                    width = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entry + 32));
                    height = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entry + 34));
                }
                if (handler == "soun" && entry + 36 <= stsd.End)
                {
                    channels = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entry + 24));
                    sampleRate = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entry + 32));
                    // The sample entry often says 2 channels for AAC; the decoder config says what is really there.
                    var entryEnd = Math.Min(stsd.End, entry + (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entry)));
                    if (entry + 36 < entryEnd && Children(data, entry + 36, entryEnd).Cast<Box?>().FirstOrDefault(box => box!.Value.Type == "esds") is { } esds
                        && AacChannels(data, esds.ContentStart + 4, esds.End) is { } aacChannels)
                        channels = aacChannels;
                }
            }
            var samples = Find(data, trak, "mdia", "minf", "stbl", "stsz") is { } stsz ? (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(stsz.ContentStart + 8)) : 0;
            var hasEditList = Find(data, trak, "edts") is not null;
            tracks.Add(new Mp4Track(handler, codec, width, height, timescale, duration, samples, hasEditList, sampleRate, channels));
        }
        return new Mp4Info(brand, movieDuration, tracks, top.Any(box => box.Type == "moof"));
    }

    /// <summary>Channel configuration from the AudioSpecificConfig inside an esds descriptor, if present.</summary>
    private static int? AacChannels(byte[] data, int offset, int end)
    {
        while (offset + 2 <= end)
        {
            var tag = data[offset++];
            var length = 0;
            for (var i = 0; i < 4 && offset < end; i++)
            {
                var b = data[offset++];
                length = (length << 7) | (b & 0x7f);
                if ((b & 0x80) == 0) break;
            }
            switch (tag)
            {
                case 0x03: offset += 3; continue; // ES descriptor: id + flags (no optional fields from these encoders)
                case 0x04: offset += 13; continue; // DecoderConfig: object type, stream type, buffer, bit rates
                case 0x05 when length >= 2 && offset + 2 <= end:
                    // 5 bits object type, 4 bits frequency index, then 4 bits channel configuration.
                    return (data[offset + 1] >> 3) & 0x0f;
                default: offset += length; continue;
            }
        }
        return null;
    }

    // mvhd and mdhd share the layout: version, flags, times, timescale, duration.
    private static double ReadDuration(byte[] data, Box box)
    {
        var start = box.ContentStart;
        if (data[start] == 1)
        {
            var timescale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 20));
            var duration = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(start + 24));
            return timescale == 0 ? 0 : duration / (double)timescale;
        }
        var scale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 12));
        var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 16));
        return scale == 0 ? 0 : length / (double)scale;
    }

    /// <summary>
    /// Returns a copy without 'edts' boxes. If the movie header comes before the media data,
    /// chunk offsets are moved back by the number of bytes removed.
    /// </summary>
    public static byte[] RemoveEditLists(byte[] data)
    {
        var top = Children(data, 0, data.Length).ToList();
        var moovIndex = top.FindIndex(box => box.Type == "moov");
        if (moovIndex < 0) throw new InvalidDataException("This MP4 has no movie header.");
        var moov = top[moovIndex];
        var rebuilt = Rebuild(data, moov, out var removed);
        if (removed == 0) return data;
        var mediaAfterMovie = top.Skip(moovIndex + 1).Any(box => box.Type == "mdat");
        if (mediaAfterMovie) ShiftChunkOffsets(rebuilt, -removed);
        using var output = new MemoryStream(data.Length - removed);
        foreach (var box in top)
        {
            if (box.Start == moov.Start) output.Write(rebuilt);
            else output.Write(data, box.Start, box.Length);
        }
        return output.ToArray();
    }

    private static byte[] Rebuild(byte[] data, Box box, out int removed)
    {
        removed = 0;
        if (box.Type is not ("moov" or "trak")) return data.AsSpan(box.Start, box.Length).ToArray();
        using var content = new MemoryStream();
        foreach (var child in Children(data, box.ContentStart, box.End))
        {
            if (child.Type == "edts") { removed += child.Length; continue; }
            var bytes = Rebuild(data, child, out var inner);
            removed += inner;
            content.Write(bytes);
        }
        if (box.HeaderLength != 8) throw new InvalidDataException("Large movie headers are not supported.");
        var result = new byte[8 + content.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)result.Length);
        Encoding.ASCII.GetBytes(box.Type, result.AsSpan(4));
        content.ToArray().CopyTo(result, 8);
        return result;
    }

    private static void ShiftChunkOffsets(byte[] moov, int delta)
    {
        var root = new Box("moov", 0, 8, moov.Length);
        foreach (var trak in Children(moov, root.ContentStart, root.End).Where(box => box.Type == "trak"))
        {
            var stbl = Find(moov, trak, "mdia", "minf", "stbl");
            if (stbl is null) continue;
            foreach (var table in Children(moov, stbl.Value.ContentStart, stbl.Value.End))
            {
                if (table.Type is not ("stco" or "co64")) continue;
                var count = (int)BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(table.ContentStart + 4));
                for (var i = 0; i < count; i++)
                {
                    if (table.Type == "stco")
                    {
                        var at = table.ContentStart + 8 + i * 4;
                        BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(at), (uint)(BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(at)) + delta));
                    }
                    else
                    {
                        var at = table.ContentStart + 8 + i * 8;
                        BinaryPrimitives.WriteUInt64BigEndian(moov.AsSpan(at), (ulong)((long)BinaryPrimitives.ReadUInt64BigEndian(moov.AsSpan(at)) + delta));
                    }
                }
            }
        }
    }
}
