using System.Text.Json;

namespace StickerApp.Core;

/// <summary>One meme sound in sounds.json, with where it came from and its licence.</summary>
public sealed record BundledSound(string Id, string Name, string Category, double Seconds, string File, string Source, string Licence)
{
    public int DurationMs => (int)Math.Round(Seconds * 1000);
}

/// <summary>The bundled meme sound list. Entries that break the rules are left out, so one bad line never hides the rest.</summary>
public static class SoundCatalog
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    public const int MaxSounds = 500;
    /// <summary>A meme sound may be longer than a sticker allows; the sound editor picks the 5 seconds to use.</summary>
    public const double MaxSeconds = 300;

    public static IReadOnlyList<BundledSound> Parse(string json)
    {
        var entries = JsonSerializer.Deserialize<List<BundledSound?>>(json, Json) ?? [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        return entries.OfType<BundledSound>().Where(sound => IsValid(sound) && ids.Add(sound.Id)).Take(MaxSounds).ToList();
    }

    private static bool IsValid(BundledSound sound) =>
        sound.Id is { Length: > 0 and <= 64 } && sound.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
        sound.Name is { Length: > 0 and <= 64 } && sound.Category is { Length: > 0 and <= 32 } &&
        sound.Seconds is > 0 and <= MaxSeconds &&
        sound.File is { Length: > 0 and <= 128 } && sound.File == Path.GetFileName(sound.File) &&
        (sound.File.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) || sound.File.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
         sound.File.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || sound.File.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)) &&
        !string.IsNullOrWhiteSpace(sound.Source) && !string.IsNullOrWhiteSpace(sound.Licence);

    /// <summary>Words that find every sound in a category, so "oops" finds the fails and "party" the wins.</summary>
    public static readonly IReadOnlyDictionary<string, string> CategoryWords = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["fail"] = "fail wrong lose sad oops broken",
        ["drama"] = "drama scary suspense wow shock",
        ["funny"] = "funny silly joke lol haha weird",
        ["win"] = "win yes wow party celebrate correct money",
        ["animals"] = "animals animal pet farm"
    };

    /// <summary>Matches a search on the name, the id, the category or its words ("fail" finds the sad trombone).</summary>
    public static bool Matches(BundledSound sound, string search)
    {
        var text = search.Trim();
        return text.Length == 0 || sound.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            sound.Category.Contains(text, StringComparison.OrdinalIgnoreCase) || sound.Id.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            CategoryWords.TryGetValue(sound.Category, out var words) && words.Split(' ').Any(word => word.StartsWith(text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first sounds in the list, which is kept in the order people reach for them.</summary>
    public const int PopularCount = 10;
}
