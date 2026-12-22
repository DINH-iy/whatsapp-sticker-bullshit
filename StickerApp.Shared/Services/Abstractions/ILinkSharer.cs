namespace StickerApp.Shared.Services;

/// <summary>Opens the system share sheet for a link.</summary>
public interface ILinkSharer
{
    /// <summary>Returns false when this device has no share sheet, so the caller can copy the link instead.</summary>
    Task<bool> ShareAsync(string title, string url);
}
