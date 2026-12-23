using System.Security.Cryptography;
using System.Text.Json;

namespace StickerApp.Core;

/// <summary>
/// More meme sounds from a sounds.json on a server. Switched off until an address is chosen
/// (<see cref="Address"/> is null). Each file is checked against the SHA-256 in the list before it is kept,
/// and kept files are reused, so the app downloads a sound once and still works offline.
/// </summary>
public static class RemoteSoundCatalog
{
    /// <summary>Where the remote sounds.json lives. Null: switched off.</summary>
    public static Uri? Address { get; set; }
    public const string DirectoryName = "remote-sounds";
    public const int MaxSounds = 30;
    public const int MaxFileBytes = 256 * 1024;
    public const int MaxListBytes = 64 * 1024;
    private const string CatalogFile = "catalog.json";
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>One line in the remote list: like a bundled sound, plus where to download it and its SHA-256.</summary>
    public sealed record RemoteSound(string Id, string Name, string Category, double Seconds, string Url, string Sha256, string Source, string Licence);

    /// <summary>Lines that break the rules are left out: https only, a 64-character SHA-256, a known audio type, unique ids.</summary>
    public static IReadOnlyList<RemoteSound> Parse(string json)
    {
        var entries = JsonSerializer.Deserialize<List<RemoteSound?>>(json, Json) ?? [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        return entries.OfType<RemoteSound>().Where(sound => IsValid(sound) && ids.Add(sound.Id)).Take(MaxSounds).ToList();
    }

    private static bool IsValid(RemoteSound sound) =>
        sound.Id is { Length: > 0 and <= 64 } && sound.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
        sound.Name is { Length: > 0 and <= 64 } && sound.Category is { Length: > 0 and <= 32 } &&
        sound.Seconds is > 0 and <= SoundRules.MaxSoundMs / 1000.0 &&
        Uri.TryCreate(sound.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && Extension(url) is not null &&
        sound.Sha256 is { Length: 64 } && sound.Sha256.All(Uri.IsHexDigit) &&
        !string.IsNullOrWhiteSpace(sound.Source) && !string.IsNullOrWhiteSpace(sound.Licence);

    private static string? Extension(Uri url)
    {
        var extension = Path.GetExtension(url.AbsolutePath).ToLowerInvariant();
        return extension is ".m4a" or ".mp3" or ".ogg" or ".wav" ? extension : null;
    }

    /// <summary>
    /// Reads the list and downloads what is new. A file whose SHA-256 does not match is not kept. Files no longer listed are removed.
    /// Returns how many sounds are ready.
    /// </summary>
    public static async Task<int> UpdateAsync(Uri address, HttpClient http, string folder, CancellationToken cancellationToken = default)
    {
        if (address.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Sound updates need an https address.");
        var list = Parse(await ReadTextAsync(http, address, MaxListBytes, cancellationToken));
        Directory.CreateDirectory(folder);
        var ready = new List<BundledSound>();
        foreach (var sound in list)
        {
            var file = sound.Sha256.ToLowerInvariant() + Extension(new Uri(sound.Url));
            var path = Path.Combine(folder, file);
            if (!File.Exists(path) || !Matches(await File.ReadAllBytesAsync(path, cancellationToken), sound.Sha256))
            {
                byte[] bytes;
                try { bytes = await ReadBytesAsync(http, new Uri(sound.Url), MaxFileBytes, cancellationToken); }
                catch (Exception exception) when (exception is HttpRequestException or InvalidDataException) { continue; }
                if (!Matches(bytes, sound.Sha256)) continue;
                await File.WriteAllBytesAsync(path + ".tmp", bytes, cancellationToken);
                File.Move(path + ".tmp", path, true);
            }
            ready.Add(new BundledSound(sound.Id, sound.Name, sound.Category, sound.Seconds, file, sound.Source, sound.Licence));
        }
        await File.WriteAllTextAsync(Path.Combine(folder, CatalogFile + ".tmp"), JsonSerializer.Serialize(ready), cancellationToken);
        File.Move(Path.Combine(folder, CatalogFile + ".tmp"), Path.Combine(folder, CatalogFile), true);
        var kept = ready.Select(sound => sound.File).Append(CatalogFile).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in Directory.EnumerateFiles(folder).Where(path => !kept.Contains(Path.GetFileName(path))))
            try { File.Delete(stale); } catch (IOException) { }
        return ready.Count;
    }

    /// <summary>The sounds already downloaded; their File is a name in <paramref name="folder"/>.</summary>
    public static IReadOnlyList<BundledSound> ReadCached(string folder)
    {
        var catalog = Path.Combine(folder, CatalogFile);
        if (!File.Exists(catalog)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<BundledSound>>(File.ReadAllText(catalog)) ?? [])
                .Where(sound => sound.File == Path.GetFileName(sound.File) && File.Exists(Path.Combine(folder, sound.File))).Take(MaxSounds).ToList();
        }
        catch (Exception exception) when (exception is JsonException or IOException) { return []; }
    }

    private static bool Matches(byte[] bytes, string sha256) => Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha256, StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ReadTextAsync(HttpClient http, Uri url, int limit, CancellationToken cancellationToken) =>
        System.Text.Encoding.UTF8.GetString(await ReadBytesAsync(http, url, limit, cancellationToken));

    private static async Task<byte[]> ReadBytesAsync(HttpClient http, Uri url, int limit, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("The download is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[16384]; int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("The download is too large.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
