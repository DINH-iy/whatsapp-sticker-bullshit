using Microsoft.JSInterop;
using StickerApp.Core;

namespace StickerApp.Shared.Services.Media;

/// <summary>The meme sounds that ship with the app, read once from sounds.json. They work offline.</summary>
public sealed class BundledSounds(IJSRuntime js)
{
    public const string Root = "_content/StickerApp.Shared/sounds/";
    private IReadOnlyList<BundledSound>? sounds;

    public async Task<IReadOnlyList<BundledSound>> ReadAsync()
    {
        if (sounds is not null) return sounds;
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/media/sound/sound-video.js");
        return sounds = SoundCatalog.Parse(await module.InvokeAsync<string>("text", Root + "sounds.json"));
    }

    public static string Url(BundledSound sound) => Root + sound.File;
}
