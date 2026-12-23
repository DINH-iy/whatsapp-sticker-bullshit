using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StickerApp.Core;
using StickerApp.Shared.Services;
using StickerApp.Shared.Services.Media;

namespace StickerApp.Shared.Pages.Sounds;

/// <summary>Gives a sticker a sound: pick a meme sound or a file, trim it to 5 seconds, set the volume and fade, hear it, keep it.</summary>
public partial class SoundEditor
{
    [Parameter] public Guid StickerId { get; set; }
    /// <summary>A video shared from another app, when only its sound is kept (sounds/new?shared=1).</summary>
    [SupplyParameterFromQuery(Name = "shared")] public int? SharedRequested { get; set; }
    [SupplyParameterFromQuery(Name = "from")] public string? FromRequested { get; set; }
    /// <summary>A meme sound or saved sound chosen in the sound library.</summary>
    [SupplyParameterFromQuery(Name = "pick")] public string? PickRequested { get; set; }
    [SupplyParameterFromQuery(Name = "saved")] public Guid? SavedRequested { get; set; }
    /// <summary>Opens on one source tab, such as record from the sound library.</summary>
    [SupplyParameterFromQuery(Name = "tab")] public string? TabRequested { get; set; }
    [Inject] private IMicrophoneAccess Microphone { get; set; } = default!;
    [Inject] private LibraryStore Store { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private BundledSounds Bundled { get; set; } = default!;
    [Inject] private AppLog Log { get; set; } = default!;

    private const int Bars = 54, MinClipMs = 100, QuickCount = 6;
    private Sticker? sticker;
    private bool missing, busy, fade, previewing, catalogLoaded, recording, savedOwn, loud;
    private SharedVideo? sharedVideo;
    private ElementReference videoInput;
    private int recordMs;
    /// <summary>"ask" before the first recording, "blocked" when only Settings can allow the microphone.</summary>
    private string? micSheet;
    private string tab = "sounds";
    private string? source, sourceId, soundName, notice, error, previewKey;
    private int durationMs, startMs, endMs, volume = 100, previewPlay;
    private IReadOnlyList<double> peaks = [];
    private IReadOnlyList<BundledSound> catalog = [];
    private ElementReference fileInput, startInput, endInput;
    // The trim handles keep their own position while they are dragged; the page sets them only after a load or a push.
    private bool syncHandles, opened;
    private IJSObjectReference? module, editor;
    private DotNetObjectReference<SoundEditor>? reference;

    /// <summary>No sticker: the sound is only kept in my sounds.</summary>
    private bool SoundOnly => StickerId == Guid.Empty;
    private string Title => SoundOnly ? "Sound from a video" : sticker?.HasSound == true ? "Change sound" : "Add sound";
    /// <summary>Bundled meme sounds are already even; everything else can be made loud enough.</summary>
    private bool CanMatchLoudness => source is not ("library" or null);
    private bool Loud => loud && CanMatchLoudness;
    private bool CanSaveOwn => source is "recording" or "file" or "video" or "original";
    private bool HasClip => durationMs > 0;

    /// <summary>Only pages inside the app: the library or a pack.</summary>
    private string From => FromRequested is { } from && Regex.IsMatch(from, "^(library|packs/[0-9a-fA-F-]{36})(\\?[A-Za-z0-9=&-]*)?$") ? from : "library";

    private static readonly (string Value, string Label)[] AllSources = [("original", "Original"), ("sounds", "Sounds"), ("record", "Record"), ("file", "File")];
    /// <summary>Original is there only for a sticker made from a video with its sound.</summary>
    private IEnumerable<(string Value, string Label)> Sources => AllSources.Where(item => item.Value != "original" || HasOriginal);
    private bool HasOriginal => sticker?.SoundEdit?.Source == "original" && sticker.SoundSourceFileName is not null;

    private IEnumerable<BundledSound> QuickSounds
    {
        get
        {
            var picked = catalog.FirstOrDefault(sound => source == "library" && sound.Id == sourceId);
            var quick = catalog.Take(QuickCount).ToList();
            if (picked is not null && !quick.Contains(picked)) quick[^1] = picked;
            return quick;
        }
    }

    private static string Seconds(int ms) => string.Create(CultureInfo.InvariantCulture, $"{ms / 1000.0:0.0} s");
    private static string Value(int ms) => (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    protected override async Task OnParametersSetAsync()
    {
        if (SoundOnly)
        {
            sharedVideo = SharedRequested is 1 ? VideoShareInbox.Peek() : null;
            missing = sharedVideo is null;
            return;
        }
        var library = await Store.ReadAsync();
        sticker = library.Stickers.FirstOrDefault(item => item.Id == StickerId);
        missing = sticker is null;
    }

    protected override async Task OnAfterRenderInteropAsync(bool firstRender)
    {
        if (syncHandles && module is not null && HasClip)
        {
            syncHandles = false;
            await module.InvokeVoidAsync("setHandles", startInput, Value(startMs), endInput, Value(endMs));
        }
        // The sticker may still be loading on the first render: open the editor once it is there.
        if (opened || (sticker is null && sharedVideo is null)) return;
        opened = true;
        module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/media/sound/sound-editor.js");
        reference = DotNetObjectReference.Create(this);
        editor = await module.InvokeAsync<IJSObjectReference>("open", reference);
        try { catalog = await Bundled.ReadAsync(); }
        catch (Exception exception) when (exception is JSException or System.Text.Json.JsonException) { Log.Write("Warning", "Sounds", "The meme sound list could not be read.", exception); }
        catalogLoaded = true;
        if (sharedVideo is { } shared) await LoadSharedAsync(shared);
        else if (!await LoadPickedAsync()) await LoadCurrentAsync();
        if (TabRequested is { } requested && Sources.Any(item => item.Value == requested)) tab = requested;
        if (tab == "original" && !HasOriginal) tab = "sounds";
        StateHasChanged();
    }

    /// <summary>A sound chosen in the library opens ready to trim; it was just heard there, so it does not play again.</summary>
    private async Task<bool> LoadPickedAsync()
    {
        if (editor is null) return false;
        if (PickRequested is { } id && catalog.FirstOrDefault(sound => sound.Id == id) is { } bundled)
        {
            tab = "sounds";
            await Work(() => LoadAsync(() => editor.InvokeAsync<LoadResult>("loadUrl", BundledSounds.Url(bundled)), "library", bundled.Id, bundled.Name));
            return true;
        }
        if (SavedRequested is { } savedId && (await Store.ReadAsync()).Sounds.FirstOrDefault(sound => sound.Id == savedId) is { FileName: not null } saved)
        {
            tab = "sounds";
            await Work(async () =>
            {
                var bytes = await Store.ReadSavedSoundAsync(saved) ?? throw new InvalidOperationException("The sound file is missing.");
                using var stream = new DotNetStreamReference(new MemoryStream(bytes));
                await LoadAsync(() => editor.InvokeAsync<LoadResult>("loadStream", stream), "saved", saved.Id.ToString(), saved.Name);
            });
            return true;
        }
        return false;
    }

    private Task LoadSharedAsync(SharedVideo shared) => Work(async () =>
    {
        await using var file = File.OpenRead(shared.Path);
        using var stream = new DotNetStreamReference(file, leaveOpen: true);
        await LoadAsync(() => editor!.InvokeAsync<LoadResult>("loadVideoStream", stream), "video", null, Path.GetFileNameWithoutExtension(shared.Name));
    });

    /// <summary>A sticker that has a sound opens on it, with its trim, so it can be changed.</summary>
    private async Task LoadCurrentAsync()
    {
        if (sticker is not { HasSound: true } current || editor is null) return;
        var edit = current.SoundEdit;
        await Work(async () =>
        {
            if (edit is { Source: "library", SourceId: { } id } && catalog.FirstOrDefault(sound => sound.Id == id) is { } bundled)
            {
                tab = "sounds";
                await LoadAsync(() => editor.InvokeAsync<LoadResult>("loadUrl", BundledSounds.Url(bundled)), "library", id, current.SoundName ?? bundled.Name, edit);
                return;
            }
            var hasSource = current.SoundSourceFileName is not null;
            var bytes = await Store.ReadStickerSoundAsync(current, hasSource) ?? throw new InvalidOperationException("The sound file is missing.");
            using var stream = new DotNetStreamReference(new MemoryStream(bytes));
            tab = edit?.Source switch { "saved" => "sounds", "recording" => "record", "original" => "original", _ => "file" };
            await LoadAsync(() => editor.InvokeAsync<LoadResult>("loadStream", stream), hasSource ? edit?.Source ?? "file" : "current", edit?.SourceId,
                current.SoundName ?? "Sound", hasSource ? edit : null);
        });
    }

    private sealed record LoadResult(int DurationMs, bool Longer, string? Name);

    private async Task LoadAsync(Func<ValueTask<LoadResult>> load, string kind, string? id, string name, SoundEdit? edit = null)
    {
        await StopPreviewAsync();
        var result = await load();
        peaks = await editor!.InvokeAsync<double[]>("peaks", Bars);
        durationMs = result.DurationMs;
        source = kind; sourceId = id; soundName = result.Name ?? name;
        startMs = Math.Clamp(edit?.StartMs ?? 0, 0, durationMs);
        endMs = Math.Clamp(edit is { EndMs: > 0 } ? edit.EndMs : Math.Min(durationMs, SoundRules.MaxSoundMs), startMs, durationMs);
        if (endMs - startMs > SoundRules.MaxSoundMs) endMs = startMs + SoundRules.MaxSoundMs;
        volume = edit is null ? 100 : (int)Math.Round(Math.Clamp(edit.Volume, 0, 1) * 100);
        fade = edit?.FadeOut ?? false;
        loud = edit?.MatchLoudness ?? Store.MatchSoundLoudness;
        notice = result.Longer ? "Only the first 30 seconds can be trimmed." : null;
        savedOwn = false;
        syncHandles = true;
    }

    private Task PickBundled(BundledSound sound) => Work(async () =>
    {
        await LoadAsync(() => editor!.InvokeAsync<LoadResult>("loadUrl", BundledSounds.Url(sound)), "library", sound.Id, sound.Name);
        await StartPreviewAsync();
    });

    private Task FileChosen(ChangeEventArgs args) => Work(async () =>
    {
        await LoadAsync(() => editor!.InvokeAsync<LoadResult>("loadFile", fileInput), "file", null, "Sound");
        await StartPreviewAsync();
    });

    private Task VideoChosen(ChangeEventArgs args) => Work(async () =>
    {
        await LoadAsync(() => editor!.InvokeAsync<LoadResult>("loadVideoFile", videoInput), "video", null, "Video sound");
        await StartPreviewAsync();
    });

    private void ToggleLoud(ChangeEventArgs args)
    {
        loud = args.Value is true || args.Value?.ToString() == "true";
        savedOwn = false;
        _ = StopPreviewAsync();
    }

    private void SetName(ChangeEventArgs args)
    {
        var value = args.Value?.ToString()?.Trim() ?? "";
        soundName = value.Length > 60 ? value[..60] : value;
        savedOwn = false;
    }

    private void SetStart(ChangeEventArgs args)
    {
        if (!TryMs(args, out var ms)) return;
        var end = endMs;
        startMs = Math.Clamp(ms, 0, Math.Max(0, durationMs - MinClipMs));
        if (endMs - startMs < MinClipMs) endMs = Math.Min(durationMs, startMs + MinClipMs);
        if (endMs - startMs > SoundRules.MaxSoundMs) endMs = startMs + SoundRules.MaxSoundMs;
        syncHandles = startMs != ms || endMs != end;
        _ = StopPreviewAsync();
    }

    private void SetEnd(ChangeEventArgs args)
    {
        if (!TryMs(args, out var ms)) return;
        var start = startMs;
        endMs = Math.Clamp(ms, MinClipMs, durationMs);
        if (endMs - startMs < MinClipMs) startMs = Math.Max(0, endMs - MinClipMs);
        if (endMs - startMs > SoundRules.MaxSoundMs) startMs = endMs - SoundRules.MaxSoundMs;
        syncHandles = endMs != ms || startMs != start;
        _ = StopPreviewAsync();
    }

    private void SetVolume(ChangeEventArgs args)
    {
        if (int.TryParse(args.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) volume = Math.Clamp(value, 0, 100);
    }

    private static bool TryMs(ChangeEventArgs args, out int ms)
    {
        ms = 0;
        if (!double.TryParse(args.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return false;
        ms = (int)Math.Round(seconds * 1000);
        return true;
    }

    private Task TogglePreview() => previewing ? StopPreviewAsync() : Work(StartPreviewAsync);

    private async Task StartPreviewAsync()
    {
        if (editor is null || !HasClip) return;
        previewing = true; previewPlay = 1;
        previewKey = await editor.InvokeAsync<string>("preview", startMs, endMs, volume / 100.0, fade, Loud);
    }

    private async Task StopPreviewAsync()
    {
        if (!previewing) return;
        previewing = false; previewKey = null;
        if (editor is not null)
        {
            try { await editor.InvokeVoidAsync("stop"); }
            catch (Exception exception) when (exception is JSException or JSDisconnectedException or TaskCanceledException) { }
        }
    }

    [JSInvokable] public Task SoundProgress(string key, int play) => InvokeAsync(() => { if (key == previewKey || previewKey is null) { previewPlay = play; StateHasChanged(); } });
    [JSInvokable] public Task SoundEnded(string key) => InvokeAsync(() => EndPreview(key));
    [JSInvokable] public Task SoundStopped(string key) => InvokeAsync(() => EndPreview(key));

    private void EndPreview(string key)
    {
        if (previewKey is not null && key != previewKey) return;
        previewing = false; previewKey = null;
        if (!IsDisposed) StateHasChanged();
    }

    private async Task SelectTab(string value)
    {
        if (recording) await FinishRecordingAsync();
        tab = value;
    }

    /// <summary>Back to the sound that came with the video, after trying another one.</summary>
    private Task UseOriginal() => Work(async () =>
    {
        if (sticker is not { SoundSourceFileName: not null } current || editor is null) return;
        var bytes = await Store.ReadStickerSoundAsync(current, true) ?? throw new InvalidOperationException("The sound file is missing.");
        using var stream = new DotNetStreamReference(new MemoryStream(bytes));
        await LoadAsync(() => editor.InvokeAsync<LoadResult>("loadStream", stream), "original", null, current.SoundName ?? "Original sound", current.SoundEdit);
        await StartPreviewAsync();
    });

    private async Task ToggleRecording()
    {
        if (recording) { await FinishRecordingAsync(); return; }
        if (busy || editor is null) return;
        error = null;
        switch (await Microphone.CheckAsync())
        {
            case DeviceAccess.Granted: await StartRecordingAsync(); break;
            case DeviceAccess.Blocked: micSheet = "blocked"; break;
            case DeviceAccess.Unavailable: error = "Recording does not work here. Use a file or a meme sound."; break;
            default: micSheet = "ask"; break;
        }
    }

    private async Task AllowMicrophone()
    {
        micSheet = null;
        switch (await Microphone.RequestAsync())
        {
            case DeviceAccess.Granted: await StartRecordingAsync(); break;
            case DeviceAccess.Blocked: micSheet = "blocked"; break;
            case DeviceAccess.Unavailable: error = "Recording does not work here. Use a file or a meme sound."; break;
        }
    }

    private void OpenSettings() { micSheet = null; Microphone.OpenSettings(); }

    private void PickASound() { micSheet = null; tab = "sounds"; }

    private async Task StartRecordingAsync()
    {
        if (editor is null || recording) return;
        await StopPreviewAsync();
        string state;
        try { state = await editor.InvokeAsync<string>("startRecording", SoundRules.MaxSoundMs); }
        catch (JSException exception) { Log.Write("Warning", "Sounds", "Recording could not start.", exception); state = "unavailable"; }
        switch (state)
        {
            case "recording": recording = true; recordMs = 0; break;
            case "denied": micSheet = "blocked"; break;
            default: error = "Recording does not work here. Use a file or a meme sound."; break;
        }
    }

    /// <summary>Stops the microphone and opens the recording for trimming. Runs once, whether the person tapped stop or 5 seconds passed.</summary>
    private async Task FinishRecordingAsync()
    {
        if (!recording || editor is null) return;
        recording = false;
        await Work(() => LoadAsync(() => editor.InvokeAsync<LoadResult>("stopRecording"), "recording", null, L["Your recording"]));
    }

    [JSInvokable] public Task RecordProgress(int ms) => InvokeAsync(() => { if (recording) { recordMs = ms; StateHasChanged(); } });
    [JSInvokable] public Task RecordFinished() => InvokeAsync(async () => { await FinishRecordingAsync(); if (!IsDisposed) StateHasChanged(); });

    private Task SaveOwn() => Work(async () =>
    {
        if (editor is null) return;
        await StopPreviewAsync();
        var wav = await ReadBlobAsync("result", startMs, endMs, volume / 100.0, fade, Loud);
        await Store.SaveOwnSoundAsync(SoundName, wav);
        savedOwn = true;
        if (SoundOnly && sharedVideo is { } shared)
        {
            VideoShareInbox.Remove(shared.Path);
            sharedVideo = null;
        }
    });

    private string SoundName => string.IsNullOrWhiteSpace(soundName) ? "Sound" : soundName;

    /// <summary>Cancel on a shared video throws it away; elsewhere it only goes back.</summary>
    private void Cancel()
    {
        if (SoundOnly && sharedVideo is { } shared && !savedOwn) VideoShareInbox.Remove(shared.Path);
        Navigation.NavigateTo(From);
    }

    private Task UseSound() => Work(async () =>
    {
        if (editor is null || sticker is null) return;
        await StopPreviewAsync();
        var wav = await ReadBlobAsync("result", startMs, endMs, volume / 100.0, fade, Loud);
        // Meme sounds can be loaded again from the app; other sources are kept so the trim can change later.
        var kept = source is "library" ? null : await ReadBlobAsync("source");
        var edit = new SoundEdit { Source = source ?? "file", SourceId = sourceId, StartMs = startMs, EndMs = endMs, Volume = volume / 100.0, FadeOut = fade, MatchLoudness = Loud };
        if (kept is not null && kept.Length > SoundRules.MaxSourceFileBytes) kept = null;
        await Store.SetStickerSoundAsync(sticker.Id, wav, SoundName, kept is null && source is not "library" ? null : edit, kept);
        Navigation.NavigateTo(From);
    });

    private Task RemoveSound() => Work(async () =>
    {
        if (sticker is null) return;
        await StopPreviewAsync();
        await Store.RemoveStickerSoundAsync(sticker.Id);
        Navigation.NavigateTo(From);
    });

    private async Task<byte[]> ReadBlobAsync(string method, params object[] args)
    {
        await using var blob = await editor!.InvokeAsync<IJSStreamReference>(method, args);
        await using var stream = await blob.OpenReadStreamAsync(SoundRules.MaxSourceFileBytes + 1024);
        using var output = new MemoryStream();
        await stream.CopyToAsync(output);
        return output.ToArray();
    }

    private async Task Work(Func<Task> action)
    {
        if (busy) return;
        busy = true; error = null;
        try { await action(); }
        catch (JSException exception) { error = exception.Message.Split('\n')[0]; previewing = false; }
        catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or IOException)
        {
            error = exception.Message; previewing = false;
            Log.Write("Warning", "Sounds", "A sticker sound could not be changed.", exception);
        }
        finally { busy = false; }
    }

    protected override async ValueTask DisposeInteropAsync()
    {
        if (editor is not null)
        {
            try { await editor.InvokeVoidAsync("dispose"); await editor.DisposeAsync(); }
            catch (Exception exception) when (exception is JSException or JSDisconnectedException or TaskCanceledException) { }
        }
        if (module is not null)
        {
            try { await module.DisposeAsync(); } catch (JSDisconnectedException) { }
        }
        reference?.Dispose();
    }
}
