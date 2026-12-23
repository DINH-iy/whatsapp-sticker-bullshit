using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using StickerApp.Core;

namespace StickerApp.Shared.Services.Media;

/// <summary>
/// Plays sticker sounds for the whole app, one at a time and three times through.
/// It stops when the page changes and, in the script, when the app goes to the background.
/// </summary>
public sealed class StickerSoundPlayer : IAsyncDisposable
{
    private readonly IJSRuntime js;
    private readonly LibraryStore store;
    private readonly NavigationManager navigation;
    private IJSObjectReference? module;
    private DotNetObjectReference<StickerSoundPlayer>? reference;
    private string? playingKey;

    public StickerSoundPlayer(IJSRuntime js, LibraryStore store, NavigationManager navigation)
    {
        this.js = js;
        this.store = store;
        this.navigation = navigation;
        navigation.LocationChanged += OnLocationChanged;
    }

    /// <summary>The sticker whose sound is playing, if any.</summary>
    public Guid? PlayingId { get; private set; }
    /// <summary>Which of the three plays is under way (1–3), or 0 when nothing plays.</summary>
    public int Play { get; private set; }
    public const int Plays = 3;
    public event Action? Changed;

    public bool IsPlaying(Guid id) => PlayingId == id;
    /// <summary>The sound playing that is not a sticker's own, such as a meme sound being tried.</summary>
    public string? PlayingClip { get; private set; }

    /// <summary>Plays a meme sound (by URL) or saved sound (by bytes) once, or stops it when it is already playing.</summary>
    public async Task ToggleClipAsync(string key, string? url, Func<Task<byte[]?>>? bytes = null, int plays = 1)
    {
        if (PlayingClip == key) { await StopAsync(); return; }
        await StopAsync();
        PlayingClip = key; Play = 1; playingKey = key;
        Changed?.Invoke();
        try
        {
            var script = await ModuleAsync();
            reference ??= DotNetObjectReference.Create(this);
            if (url is not null) await script.InvokeVoidAsync("playUrl", key, url, reference, plays);
            else
            {
                var data = await script.InvokeAsync<bool>("isCached", key) ? null : bytes is null ? null : await bytes();
                if (playingKey != key) return;
                await script.InvokeVoidAsync("play", key, data, reference, plays);
            }
        }
        catch (Exception error) when (error is JSException or InvalidOperationException or IOException)
        {
            if (playingKey == key) Clear();
            throw new InvalidOperationException("This sound could not be played.", error);
        }
        catch (Exception error) when (error is JSDisconnectedException or TaskCanceledException)
        {
            if (playingKey == key) Clear();
        }
    }

    /// <summary>A small waveform for a sound tile, or none when the sound cannot be read here.</summary>
    public async Task<double[]> WaveAsync(string url, int count = 24)
    {
        try { return await (await ModuleAsync()).InvokeAsync<double[]>("wave", url, count); }
        catch (Exception error) when (error is JSException or JSDisconnectedException or TaskCanceledException) { return []; }
    }

    /// <summary>Loads the script early so the first tap can unlock audio on WebKit.</summary>
    public async Task PrepareAsync()
    {
        try { await (await ModuleAsync()).InvokeVoidAsync("prepare"); }
        catch (Exception error) when (error is JSException or JSDisconnectedException or TaskCanceledException or InvalidOperationException) { }
    }

    /// <summary>Plays the sticker's sound, or stops it when it is already playing. Silent stickers stop any sound.</summary>
    public async Task ToggleAsync(Sticker sticker)
    {
        if (PlayingId == sticker.Id) { await StopAsync(); return; }
        if (!sticker.HasSound) { await StopAsync(); return; }
        await PlayAsync(sticker);
    }

    public async Task PlayAsync(Sticker sticker)
    {
        if (sticker.SoundFileName is not { } file) return;
        var key = file;
        PlayingId = sticker.Id; PlayingClip = null; Play = 1; playingKey = key;
        Changed?.Invoke();
        try
        {
            var script = await ModuleAsync();
            var bytes = await script.InvokeAsync<bool>("isCached", key) ? null : await store.ReadStickerSoundAsync(sticker);
            if (playingKey != key) return;
            if (bytes is null && !await script.InvokeAsync<bool>("isCached", key)) throw new InvalidOperationException("The sound file is missing.");
            reference ??= DotNetObjectReference.Create(this);
            await script.InvokeVoidAsync("play", key, bytes, reference, Plays);
        }
        catch (Exception error) when (error is JSException or InvalidOperationException or IOException)
        {
            if (playingKey == key) Clear();
            throw new InvalidOperationException("This sound could not be played.", error);
        }
        catch (Exception error) when (error is JSDisconnectedException or TaskCanceledException)
        {
            if (playingKey == key) Clear();
        }
    }

    public async Task StopAsync()
    {
        if (PlayingId is null && PlayingClip is null) return;
        Clear();
        if (module is null) return;
        try { await module.InvokeVoidAsync("stop"); }
        catch (Exception error) when (error is JSException or JSDisconnectedException or TaskCanceledException or ObjectDisposedException) { }
    }

    [JSInvokable] public void SoundProgress(string key, int play)
    {
        if (key != playingKey) return;
        Play = Math.Clamp(play, 1, Plays);
        Changed?.Invoke();
    }

    [JSInvokable] public void SoundEnded(string key) { if (key == playingKey) Clear(); }
    [JSInvokable] public void SoundStopped(string key) { if (key == playingKey) Clear(); }

    private void Clear()
    {
        PlayingId = null; PlayingClip = null; Play = 0; playingKey = null;
        Changed?.Invoke();
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args) => _ = StopAsync();

    private async Task<IJSObjectReference> ModuleAsync() =>
        module ??= await js.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/media/sound/sticker-sound.js");

    public async ValueTask DisposeAsync()
    {
        navigation.LocationChanged -= OnLocationChanged;
        if (module is not null)
        {
            try { await module.InvokeVoidAsync("stop"); await module.DisposeAsync(); }
            catch (Exception error) when (error is JSException or JSDisconnectedException or TaskCanceledException or ObjectDisposedException) { }
        }
        reference?.Dispose();
    }
}
