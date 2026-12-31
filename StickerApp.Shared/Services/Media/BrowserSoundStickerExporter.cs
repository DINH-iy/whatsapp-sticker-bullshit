using Microsoft.JSInterop;
using StickerApp.Core;

namespace StickerApp.Shared.Services;

/// <summary>
/// Browser host: records the video with MediaRecorder where the browser supports MP4 (in real time), then downloads it.
/// Packs with sound need the phone apps, so pack sounds are not encoded here.
/// </summary>
public sealed class BrowserSoundStickerExporter(IJSRuntime js, IPackFileSaver saver) : ISoundStickerExporter
{
    private const string Module = "./_content/StickerApp.Shared/js/media/sound/sound-video.js";

    public SoundVideoDestination Destination => SoundVideoDestination.Download;
    public string EncoderName => "Browser MediaRecorder";
    public bool CanEncodePackSounds => false;

    public async Task<byte[]> CreateVideoAsync(SoundVideoRequest request, CancellationToken cancellationToken = default)
    {
        request.Validate();
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", cancellationToken, Module);
        using var bundle = new DotNetStreamReference(new MemoryStream(SoundVideoBundle.Write(request)));
        var result = await module.InvokeAsync<IJSStreamReference>("recordInBrowser", cancellationToken, bundle);
        await using var stream = await result.OpenReadStreamAsync(32 * 1024 * 1024, cancellationToken);
        using var output = new MemoryStream();
        await stream.CopyToAsync(output, cancellationToken);
        return output.ToArray();
    }

    public async Task<DeviceAccess> SaveVideoAsync(byte[] mp4, string fileName, CancellationToken cancellationToken = default)
    {
        await saver.SaveAsync(fileName, new MemoryStream(mp4), "video/mp4");
        return DeviceAccess.Granted;
    }

    public Task<PackSoundFile> EncodePackSoundAsync(short[] samples, int sampleRate, bool m4a = false, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Open the Android or iPhone app to add packs with sound to WhatsApp.");

    public bool CanOpenWhatsApp => false;
    public Task<bool> OpenWhatsAppAsync() => Task.FromResult(false);
}

/// <summary>Browser microphone: the browser shows its own prompt when recording starts.</summary>
public sealed class BrowserMicrophoneAccess(IJSRuntime js) : IMicrophoneAccess
{
    public bool CanOpenSettings => false;
    public void OpenSettings() { }
    public Task<DeviceAccess> RequestAsync() => CheckAsync(granting: true);
    public Task<DeviceAccess> CheckAsync() => CheckAsync(granting: false);

    private async Task<DeviceAccess> CheckAsync(bool granting)
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/media/sound/sound-video.js");
            var state = await module.InvokeAsync<string>("microphoneState");
            return state switch
            {
                "granted" => DeviceAccess.Granted,
                "denied" => DeviceAccess.Blocked,
                // The browser asks when recording starts.
                _ => granting ? DeviceAccess.Granted : DeviceAccess.Denied,
            };
        }
        catch (JSException) { return DeviceAccess.Unavailable; }
    }
}
