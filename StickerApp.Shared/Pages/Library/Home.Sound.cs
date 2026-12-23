using Microsoft.AspNetCore.Components;
using StickerApp.Core;
using StickerApp.Shared.Services.Media;

namespace StickerApp.Shared.Pages.Library;

/// <summary>Sticker sounds on the library and pack screens: tap a sticker in a pack to hear it.</summary>
public partial class Home
{
    [Inject] private StickerSoundPlayer SoundPlayer { get; set; } = default!;
    private bool soundPrepared;

    private void StartSound() { if (SoundPlayer is not null) SoundPlayer.Changed += OnSoundChanged; }

    private void OnSoundChanged() => _ = InvokeAsync(() => { if (!disposed) StateHasChanged(); });

    private bool PackHasSound => PackImages.Any(image => image.HasSound);

    private async Task PrepareSoundAsync()
    {
        if (soundPrepared || !PackHasSound) return;
        soundPrepared = true;
        await SoundPlayer.PrepareAsync();
    }

    /// <summary>A tap in a pack: a sticker with sound plays (or stops); a silent one is picked or let go.</summary>
    private async Task ActivatePackImage(Sticker image)
    {
        // "Play when I tap a sticker" off: taps only pick, so the app stays quiet.
        if (image.HasSound && Store.PlaySoundOnTap)
        {
            focusedId = image.Id;
            try { await SoundPlayer.ToggleAsync(image); }
            catch (InvalidOperationException) { notice = "This sound could not be played."; }
            return;
        }
        focusedId = focusedId == image.Id ? null : image.Id;
        await SoundPlayer.StopAsync();
    }

    private (string Value, string Label, int Count)[] PackSoundChips
    {
        get
        {
            var images = PackImages;
            var withSound = images.Count(image => image.HasSound);
            return [("all", "All {0}", images.Count), ("sound", "With sound {0}", withSound), ("silent", "Silent {0}", images.Count - withSound)];
        }
    }

    private string SoundStatus(Sticker image) => SoundPlayer.IsPlaying(image.Id)
        ? L.Format("Playing {0} of {1}", SoundPlayer.Play, StickerSoundPlayer.Plays)
        : Store.PlaySoundOnTap ? L.Format("{0}, tap to play", Seconds(image.SoundDurationMs)) : Seconds(image.SoundDurationMs);

    private string PackTileLabel(Sticker image) => !image.HasSound || !Store.PlaySoundOnTap ? image.Name
        : SoundPlayer.IsPlaying(image.Id) ? L.Format("{0}, stop sound", image.Name) : L.Format("{0}, play sound", image.Name);

    private void StopSound()
    {
        if (SoundPlayer is null) return;
        SoundPlayer.Changed -= OnSoundChanged;
        _ = SoundPlayer.StopAsync();
    }
}
