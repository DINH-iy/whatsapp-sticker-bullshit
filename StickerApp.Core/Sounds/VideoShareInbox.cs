namespace StickerApp.Core;

/// <summary>A video another app shared with this one, waiting for the person to choose what to make from it.</summary>
public sealed record SharedVideo(string Path, string Name, long Bytes);

/// <summary>
/// Videos shared into the app (Android share sheet, iOS share extension). Each one is copied while the platform
/// permission is valid, so it survives a restart; the app shows one at a time and removes it once used or discarded.
/// Only files are taken: a shared link is never downloaded.
/// </summary>
public static class VideoShareInbox
{
    public const string DirectoryName = "VideoInbox";
    public const int MaxPending = 5;
    // The same 20 MB as LibraryStore.MaxVideoImportBytes; kept here so the iOS share extension can compile this file alone.
    public const int MaxVideoBytes = 20 * 1024 * 1024;
    private static readonly string[] Extensions = [".mp4", ".mov", ".m4v", ".webm", ".3gp"];

    public static event Action? Changed;
    public static string? Folder { get; set; }
    public static string? Error { get; private set; }

    /// <summary>The oldest waiting video, if any.</summary>
    public static SharedVideo? Peek()
    {
        if (Folder is not { } folder || !Directory.Exists(folder)) return null;
        foreach (var path in Directory.EnumerateFiles(folder, "*.video").Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(path);
            if (info.Length is 0 || info.Length > MaxVideoBytes) { TryDelete(path); continue; }
            var label = System.IO.Path.ChangeExtension(path, ".name");
            var name = File.Exists(label) && new FileInfo(label).Length < 1024 ? File.ReadAllText(label).Trim() : "";
            return new SharedVideo(path, name.Length > 0 ? name : "Shared video", info.Length);
        }
        return null;
    }

    /// <summary>Copies a shared video into the inbox. <paramref name="name"/> is the file name the other app gave, if any.</summary>
    public static Task ReceiveAsync(Stream source, string? name, string? mimeType = null) =>
        SaveAsync(Folder ?? throw new InvalidOperationException("Shared videos are not ready."), source, name, mimeType);

    /// <summary>Writes into a given inbox folder; the iOS share extension uses this with the app group folder.</summary>
    public static async Task SaveAsync(string folder, Stream source, string? name, string? mimeType = null)
    {
        if (!LooksLikeVideo(name, mimeType)) throw new InvalidDataException("Share a video file. Links and other files can’t be used here.");
        Directory.CreateDirectory(folder);
        if (Directory.EnumerateFiles(folder, "*.video").Take(MaxPending).Count() >= MaxPending)
            throw new IOException("Open Stickers and use or discard the videos you shared before sharing more.");
        var stem = System.IO.Path.Combine(folder, $"{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}");
        try
        {
            await using (var output = File.Create(stem + ".tmp"))
            {
                var buffer = new byte[81920]; long total = 0; int read;
                while ((read = await source.ReadAsync(buffer)) > 0)
                {
                    total += read;
                    if (total > MaxVideoBytes) throw new InvalidDataException("This video is larger than 20 MB. Trim it in your gallery first, then share it again.");
                    await output.WriteAsync(buffer.AsMemory(0, read));
                }
                if (total == 0) throw new InvalidDataException("This video is empty.");
            }
            await File.WriteAllTextAsync(stem + ".name", CleanName(name));
            File.Move(stem + ".tmp", stem + ".video");
            if (folder == Folder) { Error = null; Changed?.Invoke(); }
        }
        catch
        {
            TryDelete(stem + ".name");
            throw;
        }
        finally { TryDelete(stem + ".tmp"); }
    }

    public static bool LooksLikeVideo(string? name, string? mimeType) =>
        mimeType?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true
        || Extensions.Contains(System.IO.Path.GetExtension(name ?? "").ToLowerInvariant());

    /// <summary>The file name without folders or extension, short enough to show.</summary>
    public static string CleanName(string? name)
    {
        var clean = System.IO.Path.GetFileName((name ?? "").Replace('\\', '/').Split('/')[^1]).Trim();
        clean = new string(clean.Where(character => !char.IsControl(character)).ToArray());
        if (clean.Length > 80) clean = clean[..80];
        return clean.Length > 0 ? clean : "Shared video";
    }

    public static void Remove(string path)
    {
        if (Folder is { } folder && Directory.Exists(folder)
            && Directory.EnumerateFiles(folder, "*.video").Contains(path, StringComparer.Ordinal))
        {
            TryDelete(path);
            TryDelete(System.IO.Path.ChangeExtension(path, ".name"));
        }
        Changed?.Invoke();
    }

    public static void ReportError(string message) { Error = message; Changed?.Invoke(); }
    public static void ClearError() { Error = null; Changed?.Invoke(); }
    /// <summary>Tells the page to look again, for example when the app returns to the foreground.</summary>
    public static void Check() => Changed?.Invoke();

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
