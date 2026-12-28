using Microsoft.JSInterop;
using StickerApp.Core;

namespace StickerApp.Shared.Services;

public static class PackImportMedia
{
    public static async Task<byte[]> NormalizeAsync(IJSRuntime js, byte[] bytes)
    {
        // GIF metadata lacks frame timings; only WebP wrappers need classification here.
        if (MediaInspector.Inspect(bytes).MimeType != "image/webp")
            return bytes;
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/media/animation/classify-sticker.js");
        var still = await module.InvokeAsync<string?>("stillFrame", "data:image/webp;base64," + Convert.ToBase64String(bytes));
        return still is null ? bytes : Convert.FromBase64String(still[(still.IndexOf(',') + 1)..]);
    }

    private static readonly string[] PackExtensions = [".wastickers", ".wasstickers", ".zip"];

    // Android's document picker matches MIME types only and greys out everything for bare extensions.
    // Unknown extensions such as .wastickers are reported there as generic binary files.
    private const string AndroidArchiveTypes = ",application/zip,application/x-zip-compressed,application/octet-stream";

    public static string PickerAccept(IFormFactor formFactor) => string.Join(',', PackExtensions) + ArchiveTypes(formFactor);
    public static string BackupPickerAccept(IFormFactor formFactor) => ".zip" + ArchiveTypes(formFactor);
    private static string ArchiveTypes(IFormFactor formFactor) =>
        formFactor.GetPlatform().StartsWith("Android", StringComparison.Ordinal) ? AndroidArchiveTypes : "";

    public static void RequirePackFile(string fileName)
    {
        if (!PackExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .wastickers or .zip pack file.");
    }
}
