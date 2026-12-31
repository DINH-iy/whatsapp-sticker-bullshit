using Android.Content;
using Android.Graphics;
using StickerApp.Core;
using StickerApp.Shared.Services;
using Path = System.IO.Path;

namespace StickerApp.Services;

/// <summary>Android's own clipboard: a WebView page may not read pictures from it.</summary>
public sealed class AndroidImageClipboard(AppLog log) : IImageClipboard
{
    private static readonly string[] Readable = ["image/png", "image/jpeg", "image/webp", "image/gif"];
    public bool KeepsAnimation => true;

    private static ClipboardManager Manager => Platform.AppContext.GetSystemService(Context.ClipboardService) as ClipboardManager
        ?? throw new InvalidOperationException(ImageClipboardMessages.ReadFailed);

    public async Task<byte[]?> ReadAsync(long maxBytes)
    {
        try
        {
            // Android only shows the clipboard to the app in front, on its main thread.
            var uri = await MainThread.InvokeOnMainThreadAsync(FindImage);
            return uri is null ? null : await Task.Run(() => Load(uri, maxBytes));
        }
        catch (Exception exception) when (exception is not InvalidDataException)
        {
            log.Error("Read clipboard image", exception);
            throw new InvalidOperationException(ImageClipboardMessages.ReadFailed, exception);
        }
    }

    private static Android.Net.Uri? FindImage()
    {
        if (Manager.PrimaryClip is not { } clip) return null;
        for (var i = 0; i < clip.ItemCount; i++)
            if (clip.GetItemAt(i)?.Uri is { } uri && (Platform.AppContext.ContentResolver?.GetType(uri) ?? clip.Description?.GetMimeType(0))?.StartsWith("image/", StringComparison.Ordinal) == true)
                return uri;
        return null;
    }

    private static byte[] Load(Android.Net.Uri uri, long maxBytes)
    {
        var resolver = Platform.AppContext.ContentResolver!;
        using var input = resolver.OpenInputStream(uri) ?? throw new IOException("The clipboard image did not open.");
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = input.Read(buffer, 0, buffer.Length)) > 0;)
        {
            if (memory.Length + read > maxBytes) throw new InvalidDataException(ImageClipboardMessages.TooLarge);
            memory.Write(buffer, 0, read);
        }
        var bytes = memory.ToArray();
        if (resolver.GetType(uri) is { } type && Readable.Contains(type)) return bytes;
        // HEIC and similar: the phone can show them, the editor cannot.
        using var bitmap = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
        if (bitmap is null) return bytes;
        using var png = new MemoryStream();
        bitmap.Compress(Bitmap.CompressFormat.Png!, 100, png);
        return png.ToArray();
    }

    public async Task WriteAsync(byte[] image, string mimeType)
    {
        try
        {
            // The clipboard holds a link to this file, so it stays until the next copy.
            var folder = Path.Combine(FileSystem.CacheDirectory, "sharing-root", "clipboard");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, Guid.NewGuid().ToString("N") + mimeType switch { "image/gif" => ".gif", "image/webp" => ".webp", _ => ".png" });
            await File.WriteAllBytesAsync(file, image);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var context = Platform.AppContext;
                var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, context.PackageName + ".fileProvider", new Java.IO.File(file));
                Manager.PrimaryClip = ClipData.NewUri(context.ContentResolver, "Sticker", uri);
            });
        }
        catch (Exception exception)
        {
            log.Error("Copy image to clipboard", exception);
            throw new InvalidOperationException(ImageClipboardMessages.WriteFailed, exception);
        }
    }
}
