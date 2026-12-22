using StickerApp.Core;

// Sound sticker spike: the WebView -> native bundle, the frame timeline, WAV output and MP4 inspection.
// The MP4 and M4A fixtures were made by IosSoundStickerExporter on the iOS simulator.
static class SoundVideoChecks
{
    public static async Task<int> RunAsync(byte[] png)
    {
        var checks = 0;
        void Pass(string name) { checks++; Console.WriteLine($"PASS {name}"); }

        var samples = Enumerable.Range(0, 44100 * 2).Select(i => (short)(Math.Sin(i / 20.0) * 8000)).ToArray();
        var request = new SoundVideoRequest { Frames = [new(png, 300), new(png, 400)], Samples = samples, FileName = "a.mp4" };
        var copy = SoundVideoBundle.Read(SoundVideoBundle.Write(request), "a.mp4");
        Require(copy.Frames.Count == 2 && copy.Frames[1].DurationMs == 400 && copy.Frames[0].Png.SequenceEqual(png), "Bundle lost frames");
        Require(copy.Samples.SequenceEqual(samples) && copy.SampleRate == 44100, "Bundle lost sound samples");
        await using (var stream = new MemoryStream(SoundVideoBundle.Write(request)))
            Require((await SoundVideoBundle.ReadAsync(stream, "a.mp4")).Samples.Length == samples.Length, "Streamed bundle differs");
        var broken = SoundVideoBundle.Write(request);
        broken[0] ^= 0xff;
        Require(Rejects(() => SoundVideoBundle.Read(broken, "a.mp4")), "Bundle without magic was accepted");
        Require(Rejects(() => SoundVideoBundle.Read(SoundVideoBundle.Write(request).AsSpan(0, 40), "a.mp4")), "Truncated bundle was accepted");
        Pass("sound video bundle round-trips and rejects damaged data");

        // 2 s of sound over a 700 ms animation: frames loop and the last loop is cut at 2000 ms.
        Require(request.DurationMs == 2000, $"Expected a 2000 ms video, got {request.DurationMs}");
        var timeline = request.Timeline().ToList();
        Require(timeline.Sum(entry => entry.DurationMs) == 2000 && timeline[0].StartMs == 0 && timeline[^1].StartMs + timeline[^1].DurationMs == 2000, "Timeline does not cover the video");
        Require(timeline.Select(entry => entry.Frame).Take(4).SequenceEqual([0, 1, 0, 1]), "Animation does not loop");
        var still = new SoundVideoRequest { Frames = [new(png, 1000)], Samples = new short[44100 * 9], FileName = "b.mp4" };
        Require(still.DurationMs == SoundRules.MaxSoundMs && still.SamplesForVideo().Length == 44100 * 5, "Long sound is not cut to 5 seconds");
        var quiet = new SoundVideoRequest { Frames = [new(png, 1000)], Samples = new short[100], FileName = "c.mp4" };
        Require(quiet.DurationMs == SoundRules.MinVideoMs && quiet.SamplesForVideo().Length == 44100 / 2, "Short sound is not padded to the minimum video");
        Pass("sound video timeline loops animation, cuts at 5 s and pads short sounds");

        var wav = WavFile.Write([1, -2, 3], 44100);
        Require(wav.Length == 50 && wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) && wav.AsSpan(36, 4).SequenceEqual("data"u8) && BitConverter.ToInt16(wav, 46) == -2, "WAV layout is wrong");
        Pass("WAV writer makes mono 16-bit PCM");

        var folder = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var mp4 = await File.ReadAllBytesAsync(Path.Combine(folder, "sound-sticker-ios.mp4"));
        var info = Mp4Inspector.Inspect(mp4);
        Require(info.Video is { Codec: "avc1", Width: 512, Height: 512 } && info.Audio is { Codec: "mp4a", SampleRate: 44100, Channels: 1 }, $"Unexpected tracks: {string.Join(", ", info.Tracks)}");
        Require(Math.Abs(info.DurationSeconds - 1.417) < 0.01 && info.HasEditList, "Unexpected movie duration or edit list");
        var trimmed = Mp4Inspector.RemoveEditLists(mp4);
        var after = Mp4Inspector.Inspect(trimmed);
        Require(!after.HasEditList && after.Tracks.Count == 2 && trimmed.Length < mp4.Length, "Edit lists were not removed");
        Require(after.Audio!.Samples == info.Audio!.Samples && after.Video!.Samples == info.Video!.Samples, "Removing edit lists changed the samples");
        Require(ChunkOffsetsPointInsideMdat(trimmed), "Chunk offsets do not point into the media data after removing edit lists");
        // Same file with the movie header first ("fast start"), so removing boxes must move chunk offsets back.
        var fastStart = FastStart(mp4);
        var fastTrimmed = Mp4Inspector.RemoveEditLists(fastStart);
        Require(!Mp4Inspector.Inspect(fastTrimmed).HasEditList && ChunkOffsetsPointInsideMdat(fastStart) && ChunkOffsetsPointInsideMdat(fastTrimmed), "Fast-start chunk offsets are wrong after removing edit lists");
        Require(FirstChunks(fastTrimmed).SequenceEqual(FirstChunks(mp4)), "Fast-start chunk offsets no longer point at the same media bytes");
        var m4a = Mp4Inspector.Inspect(await File.ReadAllBytesAsync(Path.Combine(folder, "pack-sound-ios.m4a")));
        Require(m4a.Video is null && m4a.Audio is { Codec: "mp4a", Channels: 1 } && !m4a.HasEditList, "Pack sound fixture is not plain mono AAC");
        Require(Rejects(() => Mp4Inspector.Inspect([0, 0, 0, 9, 1, 2, 3, 4])), "Broken MP4 was accepted");
        Pass("MP4 inspector reads tracks and edit-list removal keeps media offsets valid");
        return checks;
    }

    private static bool ChunkOffsetsPointInsideMdat(byte[] data)
    {
        var mdat = IndexOf(data, "mdat"u8) - 4;
        long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(mdat));
        var header = 8;
        if (size == 1) { size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(mdat + 8)); header = 16; }
        var mdatEnd = mdat + size;
        var found = 0;
        for (var at = IndexOf(data, "stco"u8); at >= 0; at = IndexOf(data, "stco"u8, at + 4))
        {
            var count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 8));
            for (var i = 0; i < count; i++)
            {
                var offset = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 12 + i * 4));
                if (offset < mdat + header || offset >= mdatEnd) return false;
            }
            found++;
        }
        return found > 0;
    }

    private static IEnumerable<string> FirstChunks(byte[] data)
    {
        for (var at = IndexOf(data, "stco"u8); at >= 0; at = IndexOf(data, "stco"u8, at + 4))
        {
            var offset = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 12));
            yield return Convert.ToHexString(data, offset, 16);
        }
    }

    /// <summary>ftyp, mdat, moov -> ftyp, moov, mdat with every stco offset moved forward by the moov size.</summary>
    private static byte[] FastStart(byte[] data)
    {
        var ftypEnd = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data);
        var moov = IndexOf(data, "moov"u8) - 4;
        var moovLength = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(moov));
        Require(moov > ftypEnd && moov + moovLength == data.Length, "Fixture layout changed");
        var movie = data.AsSpan(moov, moovLength).ToArray();
        for (var at = IndexOf(movie, "stco"u8); at >= 0; at = IndexOf(movie, "stco"u8, at + 4))
        {
            var count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(at + 8));
            for (var i = 0; i < count; i++)
            {
                var slot = movie.AsSpan(at + 12 + i * 4);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(slot, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(slot) + (uint)moovLength);
            }
        }
        return [.. data.AsSpan(0, ftypEnd), .. movie, .. data.AsSpan(ftypEnd, moov - ftypEnd)];
    }

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> value, int start = 0)
    {
        var index = data.AsSpan(start).IndexOf(value);
        return index < 0 ? -1 : start + index;
    }

    private static bool Rejects(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
