using Microsoft.JSInterop;

namespace StickerApp.Shared.Services;

/// <summary>Pictures on the device's clipboard. Failures are InvalidOperationException with a message for the person.</summary>
public interface IImageClipboard
{
    /// <summary>Whether a copied GIF or animated WebP keeps moving; browsers only accept a still PNG.</summary>
    bool KeepsAnimation { get; }
    /// <summary>The copied picture's file bytes, or null when the clipboard holds no picture.</summary>
    Task<byte[]?> ReadAsync(long maxBytes);
    Task WriteAsync(byte[] image, string mimeType);
}

public static class ImageClipboardMessages
{
    public const string TooLarge = "The copied image is too large.";
    public const string ReadFailed = "The copied image could not be read. Copy it again, or add it as a file.";
    public const string WriteFailed = "This image could not be copied.";
}

public sealed class BrowserImageClipboard(IJSRuntime js) : IImageClipboard
{
    private const string Module = "./_content/StickerApp.Shared/js/ui/image-clipboard.js";
    public bool KeepsAnimation => false;

    public async Task<byte[]?> ReadAsync(long maxBytes)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", Module);
        return await module.InvokeAsync<byte[]?>("read", maxBytes);
    }

    public async Task WriteAsync(byte[] image, string mimeType)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", Module);
        await module.InvokeVoidAsync("write", image, mimeType);
    }
}
