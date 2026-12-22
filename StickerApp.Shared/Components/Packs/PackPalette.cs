namespace StickerApp.Shared.Components.Packs;

/// <summary>Each pack gets one of the six pack colours (themes.css --pack-1..6), the same one every time.</summary>
public static class PackPalette
{
    public const int Count = 6;
    public static int Index(Guid id) => id.ToByteArray()[0] % Count + 1;
    public static string Color(Guid id) => $"var(--pack-{Index(id)})";
    public static string Style(Guid id) => $"--pack-color:{Color(id)}";
}
