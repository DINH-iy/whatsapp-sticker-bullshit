using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using StickerApp.Core;
using StickerApp.Shared.Services.Media;

namespace StickerApp.Shared.Pages.Sounds;

/// <summary>
/// The meme sound library for one sticker: search (names and category words), categories, hearts for saved sounds,
/// a tap plays the sound on the sticker, and "Use this" takes it back to the sound editor. Bundled sounds work offline.
/// </summary>
public partial class SoundLibrary
{
    [Parameter] public Guid StickerId { get; set; }
    [SupplyParameterFromQuery(Name = "from")] public string? FromRequested { get; set; }
    [Inject] private LibraryStore Store { get; set; } = default!;
    [Inject] private BundledSounds Bundled { get; set; } = default!;
    [Inject] private StickerSoundPlayer Player { get; set; } = default!;
    [Inject] private AppLog Log { get; set; } = default!;

    /// <summary>One tile: a bundled meme sound, or a sound the user saved from a recording or a video.</summary>
    private sealed record Item(string Key, string Name, string Category, int DurationMs, BundledSound? Sound, SavedSound? SavedSound, bool Saved)
    {
        public bool Own => SavedSound is { BundledId: null };
    }

    private Sticker? sticker;
    private StickerLibrary? library;
    private IReadOnlyList<BundledSound> catalog = [];
    private readonly Dictionary<string, double[]> waves = [];
    private bool missing, loaded, busy;
    private string search = "", category = "popular";
    private string? selectedKey, error;
    private Item? deleting;

    private string From => FromRequested is { } from && Regex.IsMatch(from, "^(library|packs/[0-9a-fA-F-]{36})(\\?[A-Za-z0-9=&-]*)?$") ? from : "library";
    private string EditorUrl => $"stickers/{StickerId}/sound?from={Uri.EscapeDataString(From)}";
    private string UseUrl(Item item) => EditorUrl + (item.Sound is { } sound ? $"&pick={Uri.EscapeDataString(sound.Id)}" : $"&saved={item.SavedSound!.Id}");

    private static readonly Dictionary<string, string> CategoryLabels = new(StringComparer.Ordinal)
    {
        ["fail"] = "Fail", ["drama"] = "Drama", ["funny"] = "Silly", ["win"] = "Win", ["animals"] = "Animals", ["meme"] = "Meme"
    };

    /// <summary>Popular and Saved, then every category in the list, in the order they first appear.</summary>
    private IEnumerable<(string Value, string Label)> Categories =>
        new[] { ("popular", "Popular"), ("saved", "Saved") }.Concat(catalog.Select(sound => sound.Category).Distinct()
            .Select(value => (value, CategoryLabels.GetValueOrDefault(value) ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value))));

    private IEnumerable<Item> AllItems
    {
        get
        {
            var saved = library?.Sounds ?? [];
            var hearts = saved.Where(sound => sound.BundledId is not null).Select(sound => sound.BundledId!).ToHashSet(StringComparer.Ordinal);
            foreach (var sound in catalog)
                yield return new(sound.Id, sound.Name, sound.Category, sound.DurationMs, sound, saved.FirstOrDefault(item => item.BundledId == sound.Id), hearts.Contains(sound.Id));
            foreach (var own in saved.Where(sound => sound.BundledId is null && sound.FileName is not null))
                yield return new("saved:" + own.Id, own.Name, "saved", own.DurationMs, null, own, true);
        }
    }

    private IReadOnlyList<Item> Items
    {
        get
        {
            var all = AllItems.ToList();
            var text = search.Trim();
            if (text.Length > 0)
                return all.Where(item => item.Sound is { } sound ? SoundCatalog.Matches(sound, text) : item.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
            return category switch
            {
                "popular" => all.Where(item => item.Sound is not null).Take(SoundCatalog.PopularCount).ToList(),
                // Newest saved first, the user's own sounds among them.
                "saved" => all.Where(item => item.Saved).OrderByDescending(item => item.SavedSound?.SavedUtc ?? DateTimeOffset.MinValue).ToList(),
                _ => all.Where(item => item.Sound?.Category == category).ToList()
            };
        }
    }

    private Item? Selected => AllItems.FirstOrDefault(item => item.Key == selectedKey) ?? Items.FirstOrDefault();

    private static string Seconds(int ms) => string.Create(CultureInfo.InvariantCulture, $"{ms / 1000.0:0.0} s");

    /// <summary>Bars mirrored around the middle line; a flat line until the waveform is read.</summary>
    private string WavePath(Item item)
    {
        if (item.Sound is null || !waves.TryGetValue(item.Key, out var peaks) || peaks.Length == 0) return "M2 16H98";
        var path = new StringBuilder();
        for (var bar = 0; bar < peaks.Length; bar++)
        {
            var x = 2 + (bar + 0.5) * 96 / peaks.Length;
            var height = Math.Max(1, peaks[bar] * 14);
            path.Append(CultureInfo.InvariantCulture, $"M{x:0.#} {16 - height:0.#}V{16 + height:0.#}");
        }
        return path.ToString();
    }

    protected override async Task OnParametersSetAsync()
    {
        library = await Store.ReadAsync();
        sticker = library.Stickers.FirstOrDefault(item => item.Id == StickerId);
        missing = sticker is null;
    }

    protected override void OnInitialized() => Player.Changed += PlayerChanged;
    private void PlayerChanged() => _ = InvokeAsync(() => { if (!IsDisposed) StateHasChanged(); });

    protected override async Task OnAfterRenderInteropAsync(bool firstRender)
    {
        if (!firstRender) return;
        try { catalog = await Bundled.ReadAsync(); }
        catch (Exception exception) when (exception is Microsoft.JSInterop.JSException or System.Text.Json.JsonException)
        {
            Log.Write("Warning", "Sounds", "The meme sound list could not be read.", exception);
            error = "The meme sounds could not be loaded.";
        }
        loaded = true;
        StateHasChanged();
        await Player.PrepareAsync();
        // Waveforms come in one by one; the tiles work before they arrive.
        foreach (var sound in catalog)
        {
            if (IsDisposed) return;
            waves[sound.Id] = await Player.WaveAsync(BundledSounds.Url(sound));
            if (waves.Count % 6 == 0 || waves.Count == catalog.Count) StateHasChanged();
        }
    }

    private void PickCategory(string value) { category = value; search = ""; }

    private Task Tap(Item item) => Work(async () =>
    {
        selectedKey = item.Key;
        if (item.Sound is { } sound) await Player.ToggleClipAsync(item.Key, BundledSounds.Url(sound));
        else await Player.ToggleClipAsync(item.Key, null, () => Store.ReadSavedSoundAsync(item.SavedSound!));
    });

    private Task ToggleSaved(Item item) => Work(async () =>
    {
        if (item.Sound is not { } sound) return;
        if (item.Saved) await Store.UnsaveBundledSoundAsync(sound.Id);
        else await Store.SaveBundledSoundAsync(sound.Id, sound.Name, sound.DurationMs);
        library = await Store.ReadAsync();
    });

    private Task DeleteOwn() => Work(async () =>
    {
        if (deleting?.SavedSound is not { } own) return;
        if (Player.PlayingClip == deleting.Key) await Player.StopAsync();
        await Store.RemoveSavedSoundAsync(own.Id);
        deleting = null;
        library = await Store.ReadAsync();
    });

    private async Task Work(Func<Task> action)
    {
        if (busy) return;
        busy = true; error = null;
        try { await action(); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException) { error = exception.Message; }
        finally { busy = false; }
    }

    protected override async ValueTask DisposeInteropAsync()
    {
        Player.Changed -= PlayerChanged;
        if (Player.PlayingClip is not null) await Player.StopAsync();
    }
}
