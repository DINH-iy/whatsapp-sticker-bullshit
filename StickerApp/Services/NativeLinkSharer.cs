using StickerApp.Shared.Services;

namespace StickerApp.Services;

public sealed class NativeLinkSharer : ILinkSharer
{
    public async Task<bool> ShareAsync(string title, string url)
    {
        await MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareTextRequest { Title = title, Uri = url }));
        return true;
    }
}
