using Microsoft.JSInterop;
using StickerApp.Shared.Services;

namespace StickerApp.Web.Services;

public sealed class BrowserLinkSharer(IJSRuntime js) : ILinkSharer
{
    public async Task<bool> ShareAsync(string title, string url)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/StickerApp.Shared/js/packs/pack-sharing.js");
        return await module.InvokeAsync<bool>("shareLink", title, url);
    }
}
