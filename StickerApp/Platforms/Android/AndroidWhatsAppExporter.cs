using Android.Graphics;
using Android.Database;
using Android.Widget;
using Path = System.IO.Path;
using StickerApp.Core;
using StickerApp.Shared.Services;
using StickerApp.Shared.Services.Media;
using System.Text.Json;

namespace StickerApp.Services;

/// <param name="Sounds">Sticker file name to its sound file in <paramref name="Folder"/>, for WhatsApp's sticker sound API.</param>
public sealed record ExportedPack(StickerPack Pack, List<Sticker> Stickers, string Folder, Dictionary<string, string>? Sounds = null);

public sealed class AndroidWhatsAppExporter(LibraryStore store, ISoundStickerExporter soundEncoder, AppLog log) : IWhatsAppExporter
{
    public const string Authority = "com.stickerstudio.app.stickers";
    public bool IsAvailable => true;
    internal static string ExportRoot => Path.Combine(FileSystem.AppDataDirectory, "exports");

    public async Task<PackExportResult> ExportAsync(StickerPack pack, IReadOnlyList<Sticker> stickers)
    {
        var errors = PackRules.Validate(pack, stickers);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
        // WhatsApp refuses a whole pack over one sound, before it asks the person anything. Its real checks are stricter than
        // the published ones, so try the recommended format, then the other one, and at worst add the pack without sounds.
        foreach (var format in new[] { SoundFormat.Opus, SoundFormat.M4a })
        {
            var (sounds, lost) = await PackSounds.EncodeAsync(store, soundEncoder, stickers, log, format == SoundFormat.M4a);
            if (await SendAsync(pack, stickers, sounds, lost, mayRetry: sounds.Count > 0) is { } result) return result;
            // Let this app come back to the front before opening WhatsApp again.
            await Task.Delay(500);
        }
        return (await SendAsync(pack, stickers, [], stickers.Count(sticker => sticker.HasSound), mayRetry: false))!;
    }

    private enum SoundFormat { Opus, M4a }

    /// <summary>Exports the pack and offers it to WhatsApp. Null when WhatsApp refused its sounds and another try makes sense.</summary>
    private async Task<PackExportResult?> SendAsync(StickerPack pack, IReadOnlyList<Sticker> stickers, List<PackSounds.Encoded> sounds, int lost, bool mayRetry)
    {
        // Keep immutable snapshots so WhatsApp never reads a half-edited pack.
        // A new version whenever the sounds change, so WhatsApp reads the pack again.
        var exportVersion = pack.Version + "-animated-v2" + (sounds.Count > 0 ? "-sound-v2-" + SoundVersion(sounds) : "");
        var folder = Path.Combine(ExportRoot, pack.Id.ToString("N"), exportVersion);
        Directory.CreateDirectory(folder);
        foreach (var s in stickers)
        {
            var bytes = await File.ReadAllBytesAsync(store.MediaPath(s.FileName));
            bytes = WhatsAppSticker.PrepareForExport(bytes);
            await File.WriteAllBytesAsync(Path.Combine(folder, s.FileName), bytes);
        }
        var soundFiles = new Dictionary<string, string>();
        foreach (var sound in sounds)
        {
            var name = Path.GetFileNameWithoutExtension(sound.Sticker.FileName) + sound.File.Extension;
            await File.WriteAllBytesAsync(Path.Combine(folder, name), sound.File.Bytes);
            soundFiles[sound.Sticker.FileName] = name;
        }
        var coverBytes = pack.CoverImage is null ? null : PackCover.ReadBytes(pack.CoverImage);
        using var image = (coverBytes is null
            ? await BitmapFactory.DecodeFileAsync(store.MediaPath(stickers[0].FileName))
            : await BitmapFactory.DecodeByteArrayAsync(coverBytes, 0, coverBytes.Length))
            ?? throw new InvalidOperationException("Android could not decode the first sticker for the pack icon.");
        using var icon = Bitmap.CreateScaledBitmap(image, 96, 96, true);
        using var output = new MemoryStream();
        icon.Compress(Bitmap.CompressFormat.Png!, 100, output);
        if (output.Length > 50 * 1024) throw new InvalidOperationException("The pack icon is too large. Choose a simpler first sticker.");
        await File.WriteAllBytesAsync(Path.Combine(folder, "tray.png"), output.ToArray());
        var manifest = Path.Combine(ExportRoot, pack.Id.ToString("N") + ".json");
        var exportedPack = new StickerPack
        {
            Id = pack.Id,
            Name = pack.Name,
            Publisher = pack.Publisher,
            Animated = true,
            Version = exportVersion,
            StickerIds = pack.StickerIds.ToList(),
            CoverImage = pack.CoverImage
        };
        await File.WriteAllTextAsync(manifest + ".tmp", JsonSerializer.Serialize(new ExportedPack(exportedPack, stickers.ToList(), folder, soundFiles)));
        File.Move(manifest + ".tmp", manifest, true);
        var result = await global::StickerApp.MainActivity.AddStickerPackAsync(pack.Id.ToString("N"), Authority, pack.Name);
        if (!result.Added)
        {
            log.Write("Warning", "WhatsApp pack", $"Refused pack {pack.Id:N}; {stickers.Count} stickers; {sounds.Count} with sound; {lost} sounds left out; result {result.ResultCode}; {WhatsAppVersions()}; reason: {result.Error ?? "none given"}");
            if (mayRetry && result.Error?.Contains("sound", StringComparison.OrdinalIgnoreCase) == true) return null;
            throw new InvalidOperationException(result.Error is { } reason
                ? $"WhatsApp refused the sticker pack: {reason}"
                : "WhatsApp closed without adding the sticker pack and gave no reason.");
        }

        var added = await MainThread.InvokeOnMainThreadAsync(() => IsWhitelisted(pack.Id.ToString("N")));
        if (!added)
            throw new InvalidOperationException("WhatsApp did not confirm that the sticker pack was added.");

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            var resolver = global::Android.App.Application.Context.ContentResolver;
            resolver?.NotifyChange(global::Android.Net.Uri.Parse($"content://{Authority}/metadata"), null);
            resolver?.NotifyChange(global::Android.Net.Uri.Parse($"content://{Authority}/metadata/{pack.Id:N}"), null);
            resolver?.NotifyChange(global::Android.Net.Uri.Parse($"content://{Authority}/stickers/{pack.Id:N}"), null);
            Toast.MakeText(global::Android.App.Application.Context, "Added to WhatsApp", ToastLength.Short)?.Show();
        });
        return new PackExportResult(sounds.Count, lost);
    }

    private static string SoundVersion(IEnumerable<PackSounds.Encoded> sounds)
    {
        var text = string.Join("|", sounds.Select(sound => sound.Sticker.SoundFileName + sound.File.Extension));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();
    }

    private static string WhatsAppVersions()
    {
        var found = new List<string>();
        foreach (var package in new[] { "com.whatsapp", "com.whatsapp.w4b" })
        {
            try { found.Add(package + " " + global::Android.App.Application.Context.PackageManager?.GetPackageInfo(package, 0)?.VersionName); }
            catch (global::Android.Content.PM.PackageManager.NameNotFoundException) { }
        }
        return found.Count > 0 ? string.Join(", ", found) : "WhatsApp not found";
    }

    private static bool IsWhitelisted(string identifier)
    {
        var resolver = global::Android.App.Application.Context.ContentResolver
            ?? throw new InvalidOperationException("Android content services are unavailable.");

        foreach (var package in new[] { "com.whatsapp", "com.whatsapp.w4b" })
        {
            var uri = global::Android.Net.Uri.Parse(
                $"content://{package}.provider.sticker_whitelist_check/is_whitelisted" +
                $"?authority='{Authority}'&identifier='{identifier}'");
            using var cursor = resolver.Query(uri, null, null, null, null);
            if (cursor is null || !cursor.MoveToFirst())
                continue;
            var resultColumn = cursor.GetColumnIndex("result");
            if (resultColumn >= 0 && cursor.GetInt(resultColumn) == 1)
                return true;
        }

        return false;
    }
}
