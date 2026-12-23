using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StickerApp.Core;
using StickerApp.Shared.Services;

namespace StickerApp.Shared.Pages.Sounds;

/// <summary>
/// Sends stickers with sound to WhatsApp: one sticker as a short video finished in WhatsApp's own sticker maker,
/// or the whole pack, where sounds go along through WhatsApp's sticker sound API.
/// </summary>
public partial class SendToWhatsApp
{
    [Parameter] public Guid PackId { get; set; }
    [SupplyParameterFromQuery(Name = "sticker")] public Guid? StickerRequested { get; set; }
    [Inject] private LibraryStore Store { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private ISoundStickerExporter Exporter { get; set; } = default!;
    [Inject] private IWhatsAppExporter WhatsApp { get; set; } = default!;
    [Inject] private IMicrophoneAccess Microphone { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private AppLog Log { get; set; } = default!;

    private StickerPack? pack;
    private List<Sticker> stickers = [], soundStickers = [];
    private IReadOnlyList<string> problems = [];
    private Sticker? chosen;
    private bool missing, busy, wholePack, photosBlocked;
    private string? notice, error;

    private int SoundCount => soundStickers.Count;
    /// <summary>Stickers whose sound cannot go with the pack on this host.</summary>
    private int LostCount => Exporter.CanEncodePackSounds && WhatsApp.IsAvailable ? lostAfterSend : SoundCount;
    private int lostAfterSend;

    private string PackSummary => SoundCount == 0
        ? L.Format("{0} stickers, silent", stickers.Count)
        : L.Format("{0} stickers, {1} with sound", stickers.Count, SoundCount);

    private string VideoName => FileName(chosen?.Name);

    protected override async Task OnParametersSetAsync()
    {
        var library = await Store.ReadAsync();
        pack = library.Packs.FirstOrDefault(item => item.Id == PackId);
        missing = pack is null;
        if (pack is null) return;
        stickers = pack.StickerIds.Select(id => library.Stickers.FirstOrDefault(item => item.Id == id)).OfType<Sticker>().ToList();
        soundStickers = stickers.Where(item => item.HasSound).ToList();
        chosen = soundStickers.FirstOrDefault(item => item.Id == StickerRequested) ?? soundStickers.FirstOrDefault();
        wholePack = chosen is null || StickerRequested is null;
        problems = PackRules.Validate(pack, stickers);
    }

    private void Choose(Sticker sticker) { chosen = sticker; notice = error = null; }

    private static string FileName(string? name)
    {
        var clean = new string((name ?? "").Where(character => !Path.GetInvalidFileNameChars().Contains(character) && character is not ('/' or '\\')).ToArray()).Trim();
        return (clean.Length > 0 ? clean[..Math.Min(clean.Length, 60)] : "Sticker") + ".mp4";
    }

    private Task SendVideo(bool openWhatsApp) => Run(async () =>
    {
        if (chosen is not { } sticker) return;
        var image = await File.ReadAllBytesAsync(Store.MediaPath(sticker.FileName));
        var sound = await Store.ReadStickerSoundAsync(sticker) ?? throw new InvalidOperationException("The sound file is missing.");
        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/media/sound/sound-video.js");
        var imageUrl = $"data:{(string.IsNullOrEmpty(sticker.MimeType) ? "image/webp" : sticker.MimeType)};base64,{Convert.ToBase64String(image)}";
        var soundUrl = $"data:audio/wav;base64,{Convert.ToBase64String(sound)}";
        var bundle = await module.InvokeAsync<byte[]>("prepare", imageUrl, new { dataUrl = soundUrl }, "#ffffff");
        var request = SoundVideoBundle.Read(bundle, VideoName);
        var video = await Exporter.CreateVideoAsync(request);
        switch (await Exporter.SaveVideoAsync(video, VideoName))
        {
            case DeviceAccess.Granted:
                notice = Exporter.Destination == SoundVideoDestination.Photos ? "Saved to your photos." : "Video ready. Check your downloads.";
                if (openWhatsApp && !await Exporter.OpenWhatsAppAsync()) notice = "Saved to your photos. Install WhatsApp to make the sticker.";
                break;
            case DeviceAccess.Blocked:
                photosBlocked = true;
                error = "Stik-er-in may not save to your photos. Allow it in your phone’s settings.";
                break;
            default:
                error = "The video was not saved.";
                break;
        }
    });

    private Task SendPack() => Run(async () =>
    {
        if (pack is null) return;
        var result = await WhatsApp.ExportAsync(pack, stickers);
        lostAfterSend = result.LostSound;
        notice = result.LostSound > 0 ? "Pack updated. Some stickers went without their sound." : "Pack updated. Open WhatsApp’s sticker picker to use it.";
    });

    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true; notice = error = null; photosBlocked = false;
        try { await action(); }
        catch (Exception exception) when (exception is JSException or InvalidOperationException or InvalidDataException or IOException or NotSupportedException or OperationCanceledException)
        {
            Log.Error("Send to WhatsApp", exception);
            error = exception is JSException ? exception.Message.Split('\n')[0] : exception.Message;
        }
        finally { busy = false; }
    }
}
