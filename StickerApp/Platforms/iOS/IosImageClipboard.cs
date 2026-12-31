using Foundation;
using StickerApp.Shared.Services;
using UIKit;

namespace StickerApp.Services;

/// <summary>iOS's own clipboard, which keeps GIF and WebP files as they are.</summary>
public sealed class IosImageClipboard : IImageClipboard
{
    private static readonly (string Mime, string Type)[] Types =
        [("image/gif", "com.compuserve.gif"), ("image/webp", "org.webmproject.webp"), ("image/png", "public.png"), ("image/jpeg", "public.jpeg")];
    public bool KeepsAnimation => true;

    public Task<byte[]?> ReadAsync(long maxBytes) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        var board = UIPasteboard.General;
        if (!board.HasImages && !board.Contains(Types.Select(item => item.Type).ToArray())) return null;
        NSData? data = null;
        foreach (var (_, type) in Types)
            if ((data = board.DataForPasteboardType(type)) is not null) break;
        // HEIC and similar: the phone can show them, the editor cannot.
        data ??= board.Image?.AsPNG();
        if (data is null) throw new InvalidOperationException(ImageClipboardMessages.ReadFailed);
        if ((long)data.Length > maxBytes) throw new InvalidDataException(ImageClipboardMessages.TooLarge);
        return (byte[]?)data.ToArray();
    });

    public Task WriteAsync(byte[] image, string mimeType) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        using var data = NSData.FromArray(image);
        UIPasteboard.General.SetData(data, Types.First(item => item.Mime == mimeType).Type);
    });
}
