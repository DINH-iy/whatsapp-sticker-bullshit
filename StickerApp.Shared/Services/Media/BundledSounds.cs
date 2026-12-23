using Microsoft.JSInterop;
using StickerApp.Core;

namespace StickerApp.Shared.Services.Media;

/// <summary>
/// The meme sounds that ship with the app, read once from sounds.json. They work offline.
/// When <see cref="RemoteSoundCatalog.Address"/> is set, sounds already downloaded from it are added after them
/// and the list is refreshed in the background at most once a day. It is switched off (null) until an address is chosen.
/// </summary>
public sealed class BundledSounds(IJSRuntime js, LibraryStore store, AppLog log)
{
    public const string Root = "_content/StickerApp.Shared/sounds/";
    private IReadOnlyList<BundledSound>? sounds;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private string RemoteFolder => Path.Combine(store.DefaultRoot, RemoteSoundCatalog.DirectoryName);

    public async Task<IReadOnlyList<BundledSound>> ReadAsync()
    {
        if (sounds is not null) return sounds;
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/media/sound/sound-video.js");
        var bundled = SoundCatalog.Parse(await module.InvokeAsync<string>("text", Root + "sounds.json"));
        if (RemoteSoundCatalog.Address is not { } address) return sounds = bundled;
        _ = RefreshAsync(address);
        var ids = bundled.Select(sound => sound.Id).ToHashSet(StringComparer.Ordinal);
        // Downloaded files are not served by the page, so they travel as data URLs (at most 30 small files).
        var remote = RemoteSoundCatalog.ReadCached(RemoteFolder).Where(sound => !ids.Contains(sound.Id)).Select(sound => sound with
        {
            File = $"data:{Mime(sound.File)};base64,{Convert.ToBase64String(File.ReadAllBytes(Path.Combine(RemoteFolder, sound.File)))}"
        });
        return sounds = [.. bundled, .. remote];
    }

    private async Task RefreshAsync(Uri address)
    {
        var stamp = Path.Combine(RemoteFolder, "checked");
        if (File.Exists(stamp) && DateTime.UtcNow - File.GetLastWriteTimeUtc(stamp) < TimeSpan.FromDays(1)) return;
        try
        {
            await RemoteSoundCatalog.UpdateAsync(address, Http, RemoteFolder);
            await File.WriteAllTextAsync(stamp, DateTime.UtcNow.ToString("O"));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.Write("Warning", "Sound updates", "The remote sound list could not be read.", exception);
        }
    }

    private static string Mime(string file) => Path.GetExtension(file) switch { ".mp3" => "audio/mpeg", ".ogg" => "audio/ogg", ".wav" => "audio/wav", _ => "audio/mp4" };

    public static string Url(BundledSound sound) => sound.File.StartsWith("data:", StringComparison.Ordinal) ? sound.File : Root + sound.File;
}
