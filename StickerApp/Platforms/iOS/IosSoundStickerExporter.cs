using AVFoundation;
using CoreGraphics;
using CoreMedia;
using CoreVideo;
using Foundation;
using Photos;
using StickerApp.Core;
using StickerApp.Shared.Services;

namespace StickerApp.Services;

/// <summary>
/// iOS: H.264 + AAC with AVAssetWriter. Video frames come from the sticker PNGs; the sound is read back from a
/// temporary WAV so AVFoundation does the AAC encoding. Videos are saved with add-only Photos access.
/// Pack sounds are AAC in M4A with the edit list removed (WhatsApp rejects edit lists).
/// </summary>
public sealed class IosSoundStickerExporter : ISoundStickerExporter
{
    private const int Fps = 30;

    public SoundVideoDestination Destination => SoundVideoDestination.Photos;
    public string EncoderName => "iOS AVAssetWriter";
    public bool CanEncodePackSounds => true;
    public bool CanOpenWhatsApp => true;

    public Task<bool> OpenWhatsAppAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        using var url = new NSUrl("whatsapp://");
        return UIKit.UIApplication.SharedApplication.CanOpenUrl(url)
            && await UIKit.UIApplication.SharedApplication.OpenUrlAsync(url, new UIKit.UIApplicationOpenUrlOptions());
    });

    public async Task<byte[]> CreateVideoAsync(SoundVideoRequest request, CancellationToken cancellationToken = default)
    {
        request.Validate();
        var size = SoundRules.VideoSize;
        var output = TempFile(".mp4");
        var wav = TempFile(".wav");
        var buffers = new List<CVPixelBuffer>();
        try
        {
            await File.WriteAllBytesAsync(wav, WavFile.Write(request.SamplesForVideo(), request.SampleRate), cancellationToken);
            foreach (var frame in request.Frames) buffers.Add(ToPixelBuffer(frame.Png, size));
            var timeline = request.Timeline().ToArray();
            var frameCount = Math.Max(1, (int)Math.Ceiling(request.DurationMs * Fps / 1000.0));

            using var writer = CreateWriter(output, AVFileTypes.Mpeg4);
            var videoSettings = new AVVideoSettingsCompressed
            {
                Codec = AVVideoCodec.H264,
                Width = size,
                Height = size,
                CodecSettings = new AVVideoCodecSettings { AverageBitRate = 2_000_000, MaxKeyFrameInterval = Fps },
            };
            using var videoInput = new AVAssetWriterInput(AVMediaTypes.Video.GetConstant()!, videoSettings) { ExpectsMediaDataInRealTime = false };
            using var adaptor = AVAssetWriterInputPixelBufferAdaptor.Create(videoInput, new CVPixelBufferAttributes { PixelFormatType = CVPixelFormatType.CV32BGRA, Width = size, Height = size });
            using var audioInput = AudioInput(96_000, request.SampleRate);
            Add(writer, videoInput);
            Add(writer, audioInput);

            using var reader = AudioReader(wav, out var readerOutput);
            if (!writer.StartWriting()) throw Failure("start writing", writer.Error);
            writer.StartSessionAtSourceTime(CMTime.Zero);
            if (!reader.StartReading()) throw Failure("read the sound", reader.Error);

            var nextFrame = 0;
            var video = Feed(videoInput, "video", () =>
            {
                if (nextFrame >= frameCount) return false;
                var timeMs = nextFrame * 1000L / Fps;
                var buffer = buffers[FrameAt(timeline, timeMs)];
                if (!adaptor.AppendPixelBufferWithPresentationTime(buffer, new CMTime(nextFrame, Fps))) throw Failure("add a video frame", writer.Error);
                nextFrame++;
                return true;
            }, cancellationToken);
            var audio = Feed(audioInput, "audio", () => CopyAudio(readerOutput, audioInput, writer), cancellationToken);
            await Task.WhenAll(video, audio);

            writer.EndSessionAtSourceTime(new CMTime(request.DurationMs, 1000));
            await Finish(writer);
            return await File.ReadAllBytesAsync(output, cancellationToken);
        }
        finally
        {
            foreach (var buffer in buffers) buffer.Dispose();
            TryDelete(output);
            TryDelete(wav);
        }
    }

    public async Task<PackSoundFile> EncodePackSoundAsync(short[] samples, int sampleRate, bool m4a = false, CancellationToken cancellationToken = default)
    {
        var limit = (long)sampleRate * SoundRules.MaxPackSoundMs / 1000;
        if (samples.Length == 0 || samples.Length > limit) throw new InvalidDataException("Pack sounds must be between 0 and 10 seconds.");
        var output = TempFile(".m4a");
        var wav = TempFile(".wav");
        try
        {
            await File.WriteAllBytesAsync(wav, WavFile.Write(samples, sampleRate), cancellationToken);
            using var writer = CreateWriter(output, AVFileTypes.AppleM4a);
            using var input = AudioInput(64_000, sampleRate);
            Add(writer, input);
            using var reader = AudioReader(wav, out var readerOutput);
            if (!writer.StartWriting()) throw Failure("start writing", writer.Error);
            writer.StartSessionAtSourceTime(CMTime.Zero);
            if (!reader.StartReading()) throw Failure("read the sound", reader.Error);
            await Feed(input, "audio", () => CopyAudio(readerOutput, input, writer), cancellationToken);
            await Finish(writer);
            var bytes = Mp4Inspector.RemoveEditLists(await File.ReadAllBytesAsync(output, cancellationToken));
            return new PackSoundFile(bytes, ".m4a", "iOS AVAssetWriter AAC");
        }
        finally { TryDelete(output); TryDelete(wav); }
    }

    public async Task<DeviceAccess> SaveVideoAsync(byte[] mp4, string fileName, CancellationToken cancellationToken = default)
    {
        var status = PHPhotoLibrary.GetAuthorizationStatus(PHAccessLevel.AddOnly);
        if (status == PHAuthorizationStatus.NotDetermined)
            status = await PHPhotoLibrary.RequestAuthorizationAsync(PHAccessLevel.AddOnly);
        if (status is PHAuthorizationStatus.Denied) return DeviceAccess.Blocked;
        if (status is PHAuthorizationStatus.Restricted) return DeviceAccess.Unavailable;

        var file = Path.Combine(Path.GetTempPath(), "sound-video", Path.GetFileName(fileName));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, mp4, cancellationToken);
        try
        {
            var done = new TaskCompletionSource<NSError?>(TaskCreationOptions.RunContinuationsAsynchronously);
            PHPhotoLibrary.SharedPhotoLibrary.PerformChanges(
                () => PHAssetChangeRequest.FromVideo(NSUrl.FromFilename(file)),
                (success, error) => done.TrySetResult(success ? null : error ?? new NSError(new NSString("StickerApp"), 1)));
            if (await done.Task is { } failure) throw new NSErrorException(failure);
            return DeviceAccess.Granted;
        }
        finally { TryDelete(file); }
    }

    private static AVAssetWriter CreateWriter(string path, AVFileTypes type)
    {
        var writer = AVAssetWriter.FromUrl(NSUrl.FromFilename(path), type.GetConstant()!, out var error);
        return writer ?? throw Failure("create the file", error);
    }

    private static AVAssetWriterInput AudioInput(int bitRate, int sampleRate) =>
        new(AVMediaTypes.Audio.GetConstant()!, new AudioSettings
        {
            Format = AudioToolbox.AudioFormatType.MPEG4AAC,
            SampleRate = sampleRate,
            NumberChannels = 1,
            EncoderBitRate = bitRate,
        }) { ExpectsMediaDataInRealTime = false };

    private static void Add(AVAssetWriter writer, AVAssetWriterInput input)
    {
        if (!writer.CanAddInput(input)) throw new InvalidOperationException($"The encoder does not accept {input.MediaType}.");
        writer.AddInput(input);
    }

    private static AVAssetReader AudioReader(string wav, out AVAssetReaderTrackOutput output)
    {
        using var asset = AVUrlAsset.Create(NSUrl.FromFilename(wav));
#pragma warning disable CA1422 // The async track loader needs iOS 15.4+; this file is local and loads at once.
        var track = asset.TracksWithMediaType(AVMediaTypes.Audio.GetConstant()!).FirstOrDefault() ?? throw new InvalidDataException("The sound has no audio track.");
#pragma warning restore CA1422
        var reader = AVAssetReader.FromAsset(asset, out var error) ?? throw Failure("read the sound", error);
        output = new AVAssetReaderTrackOutput(track, (NSDictionary?)null) { AlwaysCopiesSampleData = false };
        reader.AddOutput(output);
        return reader;
    }

    private static bool CopyAudio(AVAssetReaderTrackOutput output, AVAssetWriterInput input, AVAssetWriter writer)
    {
        using var sample = output.CopyNextSampleBuffer();
        if (sample is null) return false;
        if (!input.AppendSampleBuffer(sample)) throw Failure("add sound", writer.Error);
        return true;
    }

    /// <summary>Feeds one input on its own queue until <paramref name="next"/> returns false, then marks it finished.</summary>
    private static Task Feed(AVAssetWriterInput input, string name, Func<bool> next, CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = false;
        input.RequestMediaData(new CoreFoundation.DispatchQueue("stik-er-in.sound-video." + name), () =>
        {
            if (finished) return;
            try
            {
                while (input.ReadyForMoreMediaData)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (next()) continue;
                    finished = true;
                    input.MarkAsFinished();
                    done.TrySetResult();
                    return;
                }
            }
            catch (Exception exception)
            {
                finished = true;
                input.MarkAsFinished();
                done.TrySetException(exception);
            }
        });
        return done.Task;
    }

    private static async Task Finish(AVAssetWriter writer)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        writer.FinishWriting(() => done.TrySetResult());
        await done.Task;
        if (writer.Status != AVAssetWriterStatus.Completed) throw Failure("finish the file", writer.Error);
    }

    private static int FrameAt((int Frame, int StartMs, int DurationMs)[] timeline, long timeMs)
    {
        foreach (var entry in timeline) if (timeMs < entry.StartMs + entry.DurationMs) return entry.Frame;
        return timeline[^1].Frame;
    }

    private static CVPixelBuffer ToPixelBuffer(byte[] png, int size)
    {
        using var data = NSData.FromArray(png);
        using var provider = new CGDataProvider(data);
        using var image = CGImage.FromPNG(provider, null, false, CGColorRenderingIntent.Default) ?? throw new InvalidDataException("A sticker frame could not be decoded.");
        var buffer = new CVPixelBuffer(size, size, CVPixelFormatType.CV32BGRA, new CVPixelBufferAttributes());
        buffer.Lock(CVPixelBufferLock.None);
        try
        {
            using var colorSpace = CGColorSpace.CreateDeviceRGB();
            using var context = new CGBitmapContext(buffer.BaseAddress, size, size, 8, buffer.BytesPerRow, colorSpace, CGBitmapFlags.PremultipliedFirst | CGBitmapFlags.ByteOrder32Little);
            context.DrawImage(new CGRect(0, 0, size, size), image);
        }
        finally { buffer.Unlock(CVPixelBufferLock.None); }
        return buffer;
    }

    private static Exception Failure(string step, NSError? error) =>
        new InvalidOperationException($"Could not {step} for the sticker video{(error is null ? "." : ": " + error.LocalizedDescription)}");

    private static string TempFile(string extension)
    {
        var folder = Path.Combine(Path.GetTempPath(), "sound-video");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, Guid.NewGuid().ToString("N") + extension);
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } }
}
