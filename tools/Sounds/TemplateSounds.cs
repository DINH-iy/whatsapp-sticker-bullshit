// Build step for StickerApp.Shared: turns the files in template_sounds/ into the app's meme sound list.
// Drop an .mp3, .m4a or .wav in that folder (or in a subfolder, which becomes its category) and the next
// build includes it. The name comes from the file name; the length is read from the file itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

public sealed class TemplateSounds : Task
{
    [Required] public string SourceFolder { get; set; } = "";
    [Required] public string OutputFolder { get; set; } = "";
    [Output] public ITaskItem[] Files { get; set; } = Array.Empty<ITaskItem>();

    private const double MaxSeconds = 300;
    private static readonly string[] Extensions = { ".mp3", ".m4a", ".wav" };
    private static readonly HashSet<string> TrailingWords = new(StringComparer.OrdinalIgnoreCase) { "meme", "sound", "effect", "sfx", "hd" };

    public override bool Execute()
    {
        Directory.CreateDirectory(OutputFolder);
        var entries = new List<Dictionary<string, object>>();
        var written = new List<ITaskItem>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        var files = Directory.Exists(SourceFolder)
            ? Directory.EnumerateFiles(SourceFolder, "*", SearchOption.AllDirectories)
                .Where(path => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        foreach (var path in files)
        {
            var bytes = File.ReadAllBytes(path);
            if (!hashes.Add(Hash(bytes)))
            {
                Log.LogMessage(MessageImportance.High, $"template_sounds: skipped {Path.GetFileName(path)}, it is a copy of another sound.");
                continue;
            }
            double seconds;
            try { seconds = Duration(bytes, Path.GetExtension(path).ToLowerInvariant()); }
            catch (Exception exception) when (exception is InvalidDataException or IndexOutOfRangeException or ArgumentException)
            {
                Log.LogWarning($"template_sounds: skipped {Path.GetFileName(path)}, its length could not be read ({exception.Message}).");
                continue;
            }
            if (seconds <= 0 || seconds > MaxSeconds)
            {
                Log.LogWarning($"template_sounds: skipped {Path.GetFileName(path)}, sounds must be between 0 and {MaxSeconds} seconds long.");
                continue;
            }
            var words = Words(Path.GetFileNameWithoutExtension(path));
            if (words.Count == 0) words.Add("sound");
            var id = Slug(words);
            for (var n = 2; !ids.Add(id); n++) id = Slug(words) + "-" + n;
            var root = Path.GetFullPath(SourceFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var relative = Path.GetFullPath(Path.GetDirectoryName(path)!).Length + 1 > root.Length ? Path.GetFullPath(Path.GetDirectoryName(path)!).Substring(root.Length) : "";
            var category = relative.Length == 0 ? "meme" : Slug(Words(relative.Split(Path.DirectorySeparatorChar)[0]));
            var file = id + Path.GetExtension(path).ToLowerInvariant();
            var target = Path.Combine(OutputFolder, file);
            if (!File.Exists(target) || !File.ReadAllBytes(target).SequenceEqual(bytes)) File.WriteAllBytes(target, bytes);
            written.Add(new TaskItem(target, new Dictionary<string, string> { ["SoundFile"] = file }));
            entries.Add(new Dictionary<string, object>
            {
                ["id"] = id,
                ["name"] = Name(words),
                ["category"] = category.Length == 0 ? "meme" : category.Substring(0, Math.Min(32, category.Length)),
                ["seconds"] = Math.Round(seconds, 3),
                ["file"] = file,
                ["source"] = "template_sounds folder",
                ["licence"] = "Added by the app owner"
            });
        }
        var json = Path.Combine(OutputFolder, "sounds.json");
        var text = Json(entries);
        if (!File.Exists(json) || File.ReadAllText(json) != text) File.WriteAllText(json, text);
        written.Add(new TaskItem(json, new Dictionary<string, string> { ["SoundFile"] = "sounds.json" }));
        foreach (var stale in Directory.EnumerateFiles(OutputFolder).Where(path => written.All(item => item.ItemSpec != path))) File.Delete(stale);
        Files = written.ToArray();
        Log.LogMessage(MessageImportance.High, $"template_sounds: {entries.Count} meme sounds.");
        return !Log.HasLoggedErrors;
    }

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes));
    }

    private static string Json(List<Dictionary<string, object>> entries)
    {
        static string Text(string value)
        {
            var text = new StringBuilder("\"");
            foreach (var c in value)
                text.Append(c switch { '"' => "\\\"", '\\' => "\\\\", < ' ' => "\\u" + ((int)c).ToString("x4"), _ => c.ToString() });
            return text.Append('"').ToString();
        }
        var json = new StringBuilder("[");
        for (var i = 0; i < entries.Count; i++)
        {
            json.Append(i == 0 ? "\n  {" : ",\n  {");
            json.Append(string.Join(", ", entries[i].Select(pair => Text(pair.Key) + ": " + (pair.Value is double number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : Text((string)pair.Value)))));
            json.Append('}');
        }
        return json.Append(entries.Count == 0 ? "]\n" : "\n]\n").ToString();
    }

    /// <summary>"bark-fart_XRsy1HE" becomes [bark, fart]; site ids, copy marks and trailing "meme" or "sound effect" go.</summary>
    private static List<string> Words(string stem)
    {
        stem = Regex.Replace(stem, @"\(\d+\)$", "");
        stem = Regex.Replace(stem, @"_[A-Za-z0-9]{7}$", "");
        var words = Regex.Split(stem, @"[\s_\-.]+").Where(word => word.Length > 0).ToList();
        while (words.Count > 1 && TrailingWords.Contains(words[words.Count - 1])) words.RemoveAt(words.Count - 1);
        return words;
    }

    private static string Slug(List<string> words)
    {
        var slug = Regex.Replace(string.Join("-", words).ToLowerInvariant(), "[^a-z0-9-]", "");
        slug = Regex.Replace(slug, "-+", "-").Trim('-');
        if (slug.Length > 56) slug = slug.Substring(0, 56).TrimEnd('-');
        return slug.Length == 0 ? "sound" : slug;
    }

    private static string Name(List<string> words)
    {
        var name = new StringBuilder();
        foreach (var word in words)
        {
            if (name.Length + word.Length + 1 > 64) break;
            if (name.Length > 0) name.Append(' ');
            name.Append(word);
        }
        var text = name.Length == 0 ? words[0].Substring(0, Math.Min(64, words[0].Length)) : name.ToString();
        return char.ToUpperInvariant(text[0]) + text.Substring(1);
    }

    private static double Duration(byte[] data, string extension) => extension switch
    {
        ".wav" => WavSeconds(data),
        ".m4a" => Mp4Seconds(data),
        _ => Mp3Seconds(data)
    };

    private static double WavSeconds(byte[] data)
    {
        if (Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "WAVE") throw new InvalidDataException("not a WAV file");
        int byteRate = 0; long dataBytes = 0;
        for (var at = 12; at + 8 <= data.Length;)
        {
            var id = Encoding.ASCII.GetString(data, at, 4); var size = BitConverter.ToInt32(data, at + 4);
            if (id == "fmt ") byteRate = BitConverter.ToInt32(data, at + 16);
            if (id == "data") dataBytes = Math.Min(size, data.Length - at - 8);
            at += 8 + size + (size & 1);
        }
        if (byteRate <= 0) throw new InvalidDataException("no WAV format block");
        return (double)dataBytes / byteRate;
    }

    private static double Mp4Seconds(byte[] data)
    {
        static int Find(byte[] data, int start, int end, string type)
        {
            for (var at = start; at + 8 <= end;)
            {
                var size = (int)ReadUInt32(data, at);
                if (Encoding.ASCII.GetString(data, at + 4, 4) == type) return at;
                if (size < 8) break;
                at += size;
            }
            return -1;
        }
        var moov = Find(data, 0, data.Length, "moov");
        if (moov < 0) throw new InvalidDataException("no moov box");
        var mvhd = Find(data, moov + 8, moov + (int)ReadUInt32(data, moov), "mvhd");
        if (mvhd < 0) throw new InvalidDataException("no mvhd box");
        var version = data[mvhd + 8];
        var timescale = ReadUInt32(data, mvhd + (version == 1 ? 28 : 20));
        double duration = version == 1 ? (double)ReadUInt32(data, mvhd + 32) * 4294967296.0 + ReadUInt32(data, mvhd + 36) : ReadUInt32(data, mvhd + 24);
        if (timescale == 0) throw new InvalidDataException("no timescale");
        return duration / timescale;
    }

    private static uint ReadUInt32(byte[] data, int at) => (uint)(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]);

    private static readonly int[] Mpeg1Rates = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 };
    private static readonly int[] Mpeg2Rates = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 };

    /// <summary>Adds up every MPEG layer III frame, so variable bit rate files are measured right too.</summary>
    private static double Mp3Seconds(byte[] data)
    {
        var at = 0;
        if (data.Length > 10 && data[0] == 'I' && data[1] == 'D' && data[2] == '3')
            at = 10 + (data[6] << 21 | data[7] << 14 | data[8] << 7 | data[9]) + ((data[5] & 0x10) != 0 ? 10 : 0);
        double seconds = 0; var frames = 0;
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF || (data[at + 1] & 0xE0) != 0xE0) { at++; continue; }
            var version = (data[at + 1] >> 3) & 3; var layer = (data[at + 1] >> 1) & 3;
            var rateIndex = data[at + 2] >> 4; var sampleIndex = (data[at + 2] >> 2) & 3; var padding = (data[at + 2] >> 1) & 1;
            if (version == 1 || layer != 1 || rateIndex is 0 or 15 || sampleIndex == 3) { at++; continue; }
            var mpeg1 = version == 3;
            var sampleRate = new[] { 44100, 48000, 32000 }[sampleIndex] / (version == 3 ? 1 : version == 2 ? 2 : 4);
            var bitRate = (mpeg1 ? Mpeg1Rates : Mpeg2Rates)[rateIndex] * 1000;
            var samples = mpeg1 ? 1152 : 576;
            var length = samples / 8 * bitRate / sampleRate + padding;
            if (length < 4) { at++; continue; }
            seconds += (double)samples / sampleRate; frames++;
            at += length;
        }
        if (frames == 0) throw new InvalidDataException("no MP3 frames");
        return seconds;
    }
}
