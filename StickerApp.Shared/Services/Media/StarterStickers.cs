using System.Text.Json;
using Microsoft.JSInterop;

namespace StickerApp.Shared.Services.Media;

public sealed record StarterSticker(string Id, string Name, string Category, string Description);

/// <summary>
/// The ready-made sticker library that ships with the app (starter/stickers.json and its WebP files).
/// It works offline. Adding one makes a normal, editable sticker through the usual batch import.
/// </summary>
public sealed class StarterStickers(IJSRuntime js)
{
    public const string Root = "_content/StickerApp.Shared/starter/";
    private const string Module = "./_content/StickerApp.Shared/js/imports/starter/starter.js";
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
    private IReadOnlyList<StarterSticker>? stickers;

    /// <summary>Category order and the title each card shows; categories not listed here follow in file order.</summary>
    public static readonly IReadOnlyList<(string Category, string Title)> Collections =
    [
        ("Moods", "Every mood"), ("Holidays", "Holidays and parties"), ("Animals", "Moody animals"), ("Food", "Food with feelings"),
        ("Dutch", "Very Dutch"), ("Stuff", "Stuff at home"), ("Words", "Short answers"),
    ];

    public async Task<IReadOnlyList<StarterSticker>> ReadAsync()
    {
        if (stickers is not null) return stickers;
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", Module);
        var list = JsonSerializer.Deserialize<List<StarterSticker>>(await module.InvokeAsync<string>("text", Root + "stickers.json"), Options) ?? [];
        return stickers = list.Where(sticker => IsSafeId(sticker.Id) && !string.IsNullOrWhiteSpace(sticker.Name)).ToList();
    }

    public static IReadOnlyList<string> CategoriesOf(IReadOnlyList<StarterSticker> all)
    {
        var present = all.Select(sticker => sticker.Category).Distinct().ToList();
        return [.. Collections.Select(c => c.Category).Where(present.Contains), .. present.Where(c => Collections.All(known => known.Category != c))];
    }

    public static string TitleOf(string category) => Collections.FirstOrDefault(c => c.Category == category).Title ?? category;

    public static string ImageUrl(StarterSticker sticker) => Root + sticker.Id + ".webp";

    public async Task<byte[]> ReadImageAsync(StarterSticker sticker, CancellationToken token)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", token, Module);
        return await module.InvokeAsync<byte[]>("bytes", token, ImageUrl(sticker));
    }

    private static bool IsSafeId(string? id) => !string.IsNullOrEmpty(id) && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}
