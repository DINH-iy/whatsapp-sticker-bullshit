using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Provider;
using StickerApp.Core;
using StickerApp.Shared.Services;
using Encoding = System.Text.Encoding;

namespace StickerApp.Services;

/// <summary>
/// Android: H.264 + AAC with MediaCodec, written by MediaMuxer. Videos go to Movies/Stik-er-in in the gallery.
/// Pack sounds are Opus in Ogg on Android 10+ and AAC in M4A (edit list removed) on older versions.
/// </summary>
public sealed class AndroidSoundStickerExporter : ISoundStickerExporter
{
    private const int Fps = 30, VideoBitRate = 2_000_000, AudioBitRate = 96_000, TimeoutUs = 10_000;

    public SoundVideoDestination Destination => SoundVideoDestination.Photos;
    public string EncoderName => "Android MediaCodec";
    public bool CanEncodePackSounds => true;
    public bool CanOpenWhatsApp => true;

    public Task<bool> OpenWhatsAppAsync() => MainThread.InvokeOnMainThreadAsync(() =>
    {
        var context = global::Android.App.Application.Context;
        foreach (var package in new[] { "com.whatsapp", "com.whatsapp.w4b" })
        {
            if (context.PackageManager?.GetLaunchIntentForPackage(package) is not { } intent) continue;
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
            return true;
        }
        return false;
    });

    public Task<byte[]> CreateVideoAsync(SoundVideoRequest request, CancellationToken cancellationToken = default)
    {
        request.Validate();
        return Task.Run(() => EncodeVideo(request, cancellationToken), cancellationToken);
    }

    private static byte[] EncodeVideo(SoundVideoRequest request, CancellationToken cancellationToken)
    {
        var size = SoundRules.VideoSize;
        var planes = request.Frames.Select(frame => ToYuv(frame.Png, size)).ToArray();
        var timeline = request.Timeline().ToArray();
        var frameCount = Math.Max(1, (int)Math.Ceiling(request.DurationMs * Fps / 1000.0));

        var videoFormat = MediaFormat.CreateVideoFormat(MediaFormat.MimetypeVideoAvc, size, size);
        videoFormat.SetInteger(MediaFormat.KeyColorFormat, (int)MediaCodecCapabilities.Formatyuv420flexible);
        videoFormat.SetInteger(MediaFormat.KeyBitRate, VideoBitRate);
        videoFormat.SetInteger(MediaFormat.KeyFrameRate, Fps);
        videoFormat.SetInteger(MediaFormat.KeyIFrameInterval, 1);
        var video = Encode(MediaFormat.MimetypeVideoAvc, videoFormat, cancellationToken, (codec, index, queued) =>
        {
            if (queued >= frameCount) return null;
            var timeMs = queued * 1000L / Fps;
            var frame = FrameAt(timeline, timeMs);
            using var image = codec.GetInputImage(index) ?? throw new InvalidOperationException("The video encoder gave no input image.");
            WritePlanes(image, planes[frame], size);
            return (size * size * 3 / 2, timeMs * 1000);
        });

        var samples = request.SamplesForVideo();
        var audio = EncodeAudio(MediaFormat.MimetypeAudioAac, samples, request.SampleRate, AudioBitRate, cancellationToken);

        var path = TempFile(".mp4");
        try
        {
            using (var muxer = new MediaMuxer(path, MuxerOutputType.Mpeg4))
            {
                var videoTrack = muxer.AddTrack(video.Format);
                var audioTrack = muxer.AddTrack(audio.Format);
                muxer.Start();
                foreach (var (track, sample) in video.Samples.Select(sample => (videoTrack, sample)).Concat(audio.Samples.Select(sample => (audioTrack, sample))).OrderBy(item => item.sample.TimeUs))
                    WriteSample(muxer, track, sample);
                muxer.Stop();
            }
            return File.ReadAllBytes(path);
        }
        finally { TryDelete(path); }
    }

    public Task<PackSoundFile> EncodePackSoundAsync(short[] samples, int sampleRate, bool m4a = false, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var limit = (long)sampleRate * SoundRules.MaxPackSoundMs / 1000;
            if (samples.Length == 0 || samples.Length > limit) throw new InvalidDataException("Pack sounds must be between 0 and 10 seconds.");
            return !m4a && OperatingSystem.IsAndroidVersionAtLeast(29) ? EncodeOpus(samples, sampleRate, cancellationToken) : EncodeM4a(samples, sampleRate, cancellationToken);
        }, cancellationToken);

    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    private static PackSoundFile EncodeOpus(short[] samples, int sampleRate, CancellationToken cancellationToken)
    {
        // Opus works at 48 kHz.
        var resampled = Resample(samples, sampleRate, 48000);
        var encoded = EncodeAudio(MediaFormat.MimetypeAudioOpus, resampled, 48000, 32_000, cancellationToken);
        // The encoder's OpusHead says how many samples to skip; some phones wrap it in Android's own header.
        var preSkip = 312;
        if (encoded.Format.GetByteBuffer("csd-0") is { } header)
        {
            var bytes = new byte[header.Remaining()];
            header.Duplicate()!.Get(bytes);
            var at = bytes.AsSpan().IndexOf("OpusHead"u8);
            if (at >= 0 && bytes.Length >= at + 12) preSkip = bytes[at + 10] | bytes[at + 11] << 8;
        }
        var packets = encoded.Samples.Select(sample => sample.Data)
            .Where(data => !data.AsSpan().StartsWith("OpusHead"u8) && !data.AsSpan().StartsWith("AOPUS"u8)).ToList();
        return new PackSoundFile(OggOpusWriter.Write(packets, preSkip, resampled.Length), ".opus", "Android MediaCodec Opus + app Ogg writer");
    }

    private static PackSoundFile EncodeM4a(short[] samples, int sampleRate, CancellationToken cancellationToken)
    {
        var encoded = EncodeAudio(MediaFormat.MimetypeAudioAac, samples, sampleRate, 64_000, cancellationToken);
        var path = TempFile(".m4a");
        try
        {
            using (var muxer = new MediaMuxer(path, MuxerOutputType.Mpeg4))
            {
                var track = muxer.AddTrack(encoded.Format);
                muxer.Start();
                foreach (var sample in encoded.Samples) WriteSample(muxer, track, sample);
                muxer.Stop();
            }
            return new PackSoundFile(Mp4Inspector.RemoveEditLists(File.ReadAllBytes(path)), ".m4a", "Android MediaCodec AAC + MediaMuxer MP4");
        }
        finally { TryDelete(path); }
    }

    private sealed record EncodedSample(byte[] Data, long TimeUs, MediaCodecBufferFlags Flags);
    private sealed record EncodedStream(MediaFormat Format, List<EncodedSample> Samples);

    private static EncodedStream EncodeAudio(string mime, short[] samples, int sampleRate, int bitRate, CancellationToken cancellationToken)
    {
        var format = MediaFormat.CreateAudioFormat(mime, sampleRate, 1);
        format.SetInteger(MediaFormat.KeyBitRate, bitRate);
        if (mime == MediaFormat.MimetypeAudioAac) format.SetInteger(MediaFormat.KeyAacProfile, (int)MediaCodecProfileType.Aacobjectlc);
        format.SetInteger(MediaFormat.KeyMaxInputSize, 16384);
        const int chunk = 1024;
        return Encode(mime, format, cancellationToken, (codec, index, queued) =>
        {
            var start = queued * chunk;
            if (start >= samples.Length) return null;
            var count = Math.Min(chunk, samples.Length - start);
            var bytes = new byte[count * 2];
            Buffer.BlockCopy(samples, start * 2, bytes, 0, bytes.Length);
            var buffer = codec.GetInputBuffer(index)!;
            buffer.Clear();
            buffer.Put(bytes);
            return (bytes.Length, start * 1_000_000L / sampleRate);
        });
    }

    /// <summary>
    /// Runs one encoder to the end. <paramref name="fill"/> fills input buffer <c>index</c> for the n-th input and returns
    /// its size and time, or null when there is no more input.
    /// </summary>
    private static EncodedStream Encode(string mime, MediaFormat format, CancellationToken cancellationToken, Func<MediaCodec, int, int, (int Size, long TimeUs)?> fill)
    {
        using var codec = MediaCodec.CreateEncoderByType(mime);
        codec.Configure(format, null, null, MediaCodecConfigFlags.Encode);
        codec.Start();
        var samples = new List<EncodedSample>();
        MediaFormat? outputFormat = null;
        var info = new MediaCodec.BufferInfo();
        int queued = 0;
        bool inputDone = false, outputDone = false;
        try
        {
            while (!outputDone)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!inputDone)
                {
                    var index = codec.DequeueInputBuffer(TimeoutUs);
                    if (index >= 0)
                    {
                        var next = fill(codec, index, queued);
                        if (next is { } input) { codec.QueueInputBuffer(index, 0, input.Size, input.TimeUs, 0); queued++; }
                        else { codec.QueueInputBuffer(index, 0, 0, 0, MediaCodecBufferFlags.EndOfStream); inputDone = true; }
                    }
                }
                var output = codec.DequeueOutputBuffer(info, TimeoutUs);
                if (output == (int)MediaCodecInfoState.OutputFormatChanged) outputFormat = codec.OutputFormat;
                else if (output >= 0)
                {
                    if (info.Size > 0 && !info.Flags.HasFlag(MediaCodecBufferFlags.CodecConfig))
                    {
                        var buffer = codec.GetOutputBuffer(output)!;
                        buffer.Position(info.Offset);
                        buffer.Limit(info.Offset + info.Size);
                        var data = new byte[info.Size];
                        buffer.Get(data);
                        samples.Add(new EncodedSample(data, info.PresentationTimeUs, info.Flags & ~MediaCodecBufferFlags.EndOfStream));
                    }
                    codec.ReleaseOutputBuffer(output, false);
                    if (info.Flags.HasFlag(MediaCodecBufferFlags.EndOfStream)) outputDone = true;
                }
            }
        }
        finally { codec.Stop(); codec.Release(); }
        return new EncodedStream(outputFormat ?? throw new InvalidOperationException($"The {mime} encoder produced no output format."), samples);
    }

    private static void WriteSample(MediaMuxer muxer, int track, EncodedSample sample)
    {
        using var buffer = Java.Nio.ByteBuffer.Wrap(sample.Data);
        var info = new MediaCodec.BufferInfo();
        info.Set(0, sample.Data.Length, sample.TimeUs, sample.Flags);
        muxer.WriteSampleData(track, buffer, info);
    }

    private static int FrameAt((int Frame, int StartMs, int DurationMs)[] timeline, long timeMs)
    {
        foreach (var entry in timeline) if (timeMs < entry.StartMs + entry.DurationMs) return entry.Frame;
        return timeline[^1].Frame;
    }

    private sealed record Yuv(byte[] Y, byte[] U, byte[] V);

    /// <summary>PNG -> BT.601 limited-range Y, U, V planes (chroma at half resolution).</summary>
    private static Yuv ToYuv(byte[] png, int size)
    {
        using var decoded = BitmapFactory.DecodeByteArray(png, 0, png.Length) ?? throw new InvalidDataException("A sticker frame could not be decoded.");
        using var bitmap = decoded.Width == size && decoded.Height == size ? decoded.Copy(Bitmap.Config.Argb8888!, false)! : Bitmap.CreateScaledBitmap(decoded, size, size, true)!;
        var pixels = new int[size * size];
        bitmap.GetPixels(pixels, 0, size, 0, 0, size, size);
        var y = new byte[size * size];
        var half = size / 2;
        var u = new byte[half * half];
        var v = new byte[half * half];
        for (var row = 0; row < size; row++)
        for (var column = 0; column < size; column++)
        {
            var color = pixels[row * size + column];
            int r = (color >> 16) & 255, g = (color >> 8) & 255, b = color & 255;
            y[row * size + column] = (byte)Math.Clamp(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16, 0, 255);
            if (row % 2 == 0 && column % 2 == 0)
            {
                var index = row / 2 * half + column / 2;
                u[index] = (byte)Math.Clamp(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128, 0, 255);
                v[index] = (byte)Math.Clamp(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128, 0, 255);
            }
        }
        return new Yuv(y, u, v);
    }

    /// <summary>
    /// Writes planes into the encoder's image whatever its layout (I420, NV12, NV21). Chroma planes may share memory,
    /// so each plane is read, updated at its own positions, and written back in one bulk copy.
    /// </summary>
    private static void WritePlanes(Android.Media.Image image, Yuv yuv, int size)
    {
        var planes = image.GetPlanes()!;
        Write(planes[0], yuv.Y, size);
        Write(planes[1], yuv.U, size / 2);
        Write(planes[2], yuv.V, size / 2);

        static void Write(Android.Media.Image.Plane plane, byte[] values, int width)
        {
            var buffer = plane.Buffer!;
            int rowStride = plane.RowStride, pixelStride = plane.PixelStride;
            buffer.Rewind();
            var target = new byte[buffer.Remaining()];
            buffer.Get(target);
            for (var row = 0; row < width; row++)
            for (var column = 0; column < width; column++)
            {
                var at = row * rowStride + column * pixelStride;
                if (at < target.Length) target[at] = values[row * width + column];
            }
            buffer.Rewind();
            buffer.Put(target);
        }
    }

    private static short[] Resample(short[] samples, int from, int to)
    {
        if (from == to) return samples;
        var result = new short[(int)((long)samples.Length * to / from)];
        for (var i = 0; i < result.Length; i++)
        {
            var position = (double)i * from / to;
            var index = (int)position;
            var fraction = position - index;
            var a = samples[Math.Min(index, samples.Length - 1)];
            var b = samples[Math.Min(index + 1, samples.Length - 1)];
            result[i] = (short)Math.Round(a + (b - a) * fraction);
        }
        return result;
    }

    public async Task<DeviceAccess> SaveVideoAsync(byte[] mp4, string fileName, CancellationToken cancellationToken = default)
    {
        var context = Platform.AppContext;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            // Android 10+: the app may add its own files to the shared Movies folder without a permission.
            var values = new ContentValues();
            values.Put(MediaStore.IMediaColumns.DisplayName, fileName);
            values.Put(MediaStore.IMediaColumns.MimeType, "video/mp4");
            values.Put(MediaStore.IMediaColumns.RelativePath, Android.OS.Environment.DirectoryMovies + "/Stik-er-in");
            values.Put(MediaStore.IMediaColumns.IsPending, 1);
            var resolver = context.ContentResolver!;
            var uri = resolver.Insert(MediaStore.Video.Media.GetContentUri(MediaStore.VolumeExternalPrimary)!, values) ?? throw new IOException("The gallery did not accept the video.");
            try
            {
                await using (var output = resolver.OpenOutputStream(uri) ?? throw new IOException("The gallery did not accept the video."))
                    await output.WriteAsync(mp4, cancellationToken);
                values.Clear();
                values.Put(MediaStore.IMediaColumns.IsPending, 0);
                resolver.Update(uri, values, null, null);
                return DeviceAccess.Granted;
            }
            catch { resolver.Delete(uri, null, null); throw; }
        }

        // Android 7-9: writing to shared storage needs a permission, asked only now.
        var status = await MainThread.InvokeOnMainThreadAsync(Permissions.CheckStatusAsync<Permissions.StorageWrite>);
        if (status != PermissionStatus.Granted)
        {
            status = await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.StorageWrite>);
            if (status != PermissionStatus.Granted)
                return Permissions.ShouldShowRationale<Permissions.StorageWrite>() ? DeviceAccess.Denied : DeviceAccess.Blocked;
        }
#pragma warning disable CA1422 // Used only below Android 10.
        var folder = System.IO.Path.Combine(Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryMovies)!.AbsolutePath, "Stik-er-in");
#pragma warning restore CA1422
        Directory.CreateDirectory(folder);
        var file = System.IO.Path.Combine(folder, fileName);
        await File.WriteAllBytesAsync(file, mp4, cancellationToken);
        MediaScannerConnection.ScanFile(context, [file], ["video/mp4"], null);
        return DeviceAccess.Granted;
    }

    private static string TempFile(string extension)
    {
        var folder = System.IO.Path.Combine(FileSystem.CacheDirectory, "sound-video");
        Directory.CreateDirectory(folder);
        return System.IO.Path.Combine(folder, Guid.NewGuid().ToString("N") + extension);
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } }
}
