using System.Buffers.Binary;

namespace StickerApp.Core;

/// <summary>Limits for stickers with sound.</summary>
public static class SoundRules
{
    /// <summary>Longest sound a sticker keeps (WhatsApp's reported limit for video sounds and recordings).</summary>
    public const int MaxSoundMs = 5000;
    /// <summary>Shortest video worth making; very short sounds are padded with silence.</summary>
    public const int MinVideoMs = 500;
    public const int VideoSize = 512;
    public const int SampleRate = 44100;
    /// <summary>WhatsApp's documented limits for a sound inside a third-party sticker pack.</summary>
    public const int MaxPackSoundMs = 10_000;
    public const int MaxPackSoundBytes = 256 * 1024;
    public const int MaxVideoFrames = 1000;
    public const int MaxFrameBytes = 4 * 1024 * 1024;
    /// <summary>A stored sticker sound: 5 seconds of mono 16-bit audio at up to 48 kHz, plus headers.</summary>
    public const int MaxSoundFileBytes = 512 * 1024;
    /// <summary>The untrimmed sound a sticker sound was cut from, kept so the trim can change later.</summary>
    public const int MaxSourceSoundMs = 30_000;
    public const int MaxSourceFileBytes = 3 * 1024 * 1024;
    public const int MaxSavedSounds = 200;

    /// <summary>Checks a finished sticker sound and returns its length in milliseconds.</summary>
    public static int ValidateSound(byte[] wav)
    {
        if (wav.Length > MaxSoundFileBytes) throw new InvalidDataException("The sound is too large.");
        var pcm = WavReader.Read(wav);
        if (pcm.Samples.Length == 0) throw new InvalidDataException("The sound is empty.");
        // A few milliseconds of rounding from the trim are fine; more is a sound that WhatsApp would cut.
        if (pcm.DurationMs > MaxSoundMs + 20) throw new InvalidDataException("Sounds can be up to 5 seconds long.");
        return Math.Min(pcm.DurationMs, MaxSoundMs);
    }

    public static int ValidateSource(byte[] wav)
    {
        if (wav.Length > MaxSourceFileBytes) throw new InvalidDataException("The sound is too large.");
        var pcm = WavReader.Read(wav);
        if (pcm.DurationMs > MaxSourceSoundMs + 20) throw new InvalidDataException("Choose a sound up to 30 seconds long.");
        return pcm.DurationMs;
    }
}

/// <summary>One picture of a sticker, already drawn on the video background, shown for <paramref name="DurationMs"/>.</summary>
public sealed record SoundVideoFrame(byte[] Png, int DurationMs);

/// <summary>A sticker plus its sound, ready for a video encoder. The animation loops for the length of the video.</summary>
public sealed class SoundVideoRequest
{
    public required IReadOnlyList<SoundVideoFrame> Frames { get; init; }
    /// <summary>Mono 16-bit PCM.</summary>
    public required short[] Samples { get; init; }
    public int SampleRate { get; init; } = SoundRules.SampleRate;
    public string FileName { get; init; } = "sticker.mp4";

    public int AnimationMs => Frames.Sum(frame => frame.DurationMs);
    public int SoundMs => (int)Math.Round(Samples.Length * 1000.0 / SampleRate);

    /// <summary>The sound's length, or one pass of a longer animation, within 0.5 to 5 seconds.</summary>
    public int DurationMs => Math.Clamp(Math.Max(SoundMs, Frames.Count > 1 ? AnimationMs : 0), SoundRules.MinVideoMs, SoundRules.MaxSoundMs);

    public void Validate()
    {
        if (Frames.Count == 0) throw new InvalidDataException("The sticker has no pictures.");
        if (Frames.Count > SoundRules.MaxVideoFrames) throw new InvalidDataException("The sticker has too many frames for a video.");
        if (Frames.Any(frame => frame.DurationMs <= 0 || frame.Png.Length == 0 || frame.Png.Length > SoundRules.MaxFrameBytes))
            throw new InvalidDataException("A sticker frame is empty or too large.");
        if (SampleRate is < 8000 or > 48000) throw new InvalidDataException("Unsupported sound sample rate.");
        if (Samples.Length > (long)SampleRate * SoundRules.MaxSoundMs / 1000 + SampleRate / 10)
            throw new InvalidDataException("The sound is longer than 5 seconds.");
    }

    /// <summary>Which frame to show when: the animation repeats until the video ends; the last entry is cut to fit.</summary>
    public IEnumerable<(int Frame, int StartMs, int DurationMs)> Timeline()
    {
        var total = DurationMs;
        if (Frames.Count == 1) { yield return (0, 0, total); yield break; }
        for (int start = 0, index = 0; start < total; index = (index + 1) % Frames.Count)
        {
            var length = Math.Min(Frames[index].DurationMs, total - start);
            yield return (index, start, length);
            start += length;
        }
    }

    /// <summary>Samples padded with silence (or cut) to the video length.</summary>
    public short[] SamplesForVideo()
    {
        var count = (int)((long)DurationMs * SampleRate / 1000);
        var result = new short[count];
        Array.Copy(Samples, result, Math.Min(count, Samples.Length));
        return result;
    }
}

/// <summary>
/// The binary form the WebView sends to native code: "STSV", version, sample rate, sample count, frame count,
/// then per frame its duration, length and PNG bytes, then little-endian 16-bit samples.
/// </summary>
public static class SoundVideoBundle
{
    private const uint Magic = 0x56535453; // "STSV" little-endian
    public const int MaxBytes = 64 * 1024 * 1024;

    public static async Task<SoundVideoRequest> ReadAsync(Stream input, string fileName, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBytes) throw new InvalidDataException("The sticker video data is too large.");
            buffer.Write(chunk, 0, read);
        }
        return Read(buffer.ToArray(), fileName);
    }

    public static SoundVideoRequest Read(ReadOnlySpan<byte> data, string fileName)
    {
        var offset = 0;
        uint U32(ReadOnlySpan<byte> span)
        {
            if (offset + 4 > span.Length) throw new InvalidDataException("The sticker video data is incomplete.");
            var value = BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
            offset += 4;
            return value;
        }
        if (U32(data) != Magic || U32(data) != 1) throw new InvalidDataException("This is not sticker video data.");
        var sampleRate = (int)U32(data);
        var sampleCount = U32(data);
        var frameCount = U32(data);
        if (frameCount is 0 or > SoundRules.MaxVideoFrames || sampleCount > 48000u * 6) throw new InvalidDataException("The sticker video data is out of range.");
        var frames = new List<SoundVideoFrame>((int)frameCount);
        for (var i = 0; i < frameCount; i++)
        {
            var duration = (int)U32(data);
            var length = (int)U32(data);
            if (length <= 0 || length > SoundRules.MaxFrameBytes || offset + length > data.Length) throw new InvalidDataException("A sticker frame is incomplete.");
            frames.Add(new SoundVideoFrame(data.Slice(offset, length).ToArray(), duration));
            offset += length;
        }
        if (offset + sampleCount * 2 != data.Length) throw new InvalidDataException("The sticker sound data is incomplete.");
        var samples = new short[sampleCount];
        for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(offset + i * 2)..]);
        var request = new SoundVideoRequest { Frames = frames, Samples = samples, SampleRate = sampleRate, FileName = fileName };
        request.Validate();
        return request;
    }

    public static byte[] Write(SoundVideoRequest request)
    {
        var length = 20 + request.Frames.Sum(frame => 8 + frame.Png.Length) + request.Samples.Length * 2;
        var bytes = new byte[length];
        var offset = 0;
        void U32(uint value) { BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value); offset += 4; }
        U32(Magic); U32(1); U32((uint)request.SampleRate); U32((uint)request.Samples.Length); U32((uint)request.Frames.Count);
        foreach (var frame in request.Frames)
        {
            U32((uint)frame.DurationMs); U32((uint)frame.Png.Length);
            frame.Png.CopyTo(bytes, offset); offset += frame.Png.Length;
        }
        foreach (var value in request.Samples) { BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset), value); offset += 2; }
        return bytes;
    }
}

/// <summary>Writes mono 16-bit PCM as a WAV file (used by native encoders that read audio from a file).</summary>
public static class WavFile
{
    public static byte[] Write(short[] samples, int sampleRate)
    {
        var data = samples.Length * 2;
        var bytes = new byte[44 + data];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span); BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + data); "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]); BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate); BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2); BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]); BinaryPrimitives.WriteInt32LittleEndian(span[40..], data);
        for (var i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..], samples[i]);
        return bytes;
    }
}

/// <summary>Reads the mono 16-bit PCM WAV files the app stores for sticker sounds.</summary>
public static class WavReader
{
    public sealed record Pcm(short[] Samples, int SampleRate)
    {
        public int DurationMs => (int)Math.Round(Samples.Length * 1000.0 / SampleRate);
    }

    /// <summary>Parses and validates a sound file: RIFF/WAVE, PCM, one channel, 16 bits, 8–48 kHz. Other chunks are skipped.</summary>
    public static Pcm Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 44 || !data[..4].SequenceEqual("RIFF"u8) || !data[8..12].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("This sound is not a WAV file.");
        int? sampleRate = null;
        var offset = 12;
        while (offset + 8 <= data.Length)
        {
            var id = data.Slice(offset, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 4)..]);
            if (size < 0 || offset + 8 + (long)size > data.Length) throw new InvalidDataException("The sound file is damaged.");
            var body = data.Slice(offset + 8, size);
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || BinaryPrimitives.ReadInt16LittleEndian(body) != 1 || BinaryPrimitives.ReadInt16LittleEndian(body[2..]) != 1 ||
                    BinaryPrimitives.ReadInt16LittleEndian(body[14..]) != 16)
                    throw new InvalidDataException("Sounds must be mono 16-bit PCM.");
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                if (sampleRate is < 8000 or > 48000) throw new InvalidDataException("The sound has an unsupported sample rate.");
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (sampleRate is null) throw new InvalidDataException("The sound file is damaged.");
                var samples = new short[size / 2];
                for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(i * 2)..]);
                return new Pcm(samples, sampleRate.Value);
            }
            offset += 8 + size + (size & 1);
        }
        throw new InvalidDataException("The sound file has no audio.");
    }
}
