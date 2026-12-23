using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using StickerApp.Core;

// Sticker sounds: each is a WAV beside the sticker, kept through edits, backups and cleanup, and never sent in .wastickers.
static class SoundStorageChecks
{
    public static async Task<int> RunAsync(string root, byte[] png, byte[] webp)
    {
        var checks = 0;
        var count = 0;
        async Task Check(string name, Func<LibraryStore, Task> action)
        {
            await action(new LibraryStore(Path.Combine(root, "sound-" + ++count)));
            checks++;
            Console.WriteLine($"PASS {name}");
        }
        byte[] Tone(int ms, int frequency = 440) => WavFile.Write(Enumerable.Range(0, 44100 * ms / 1000)
            .Select(i => (short)(Math.Sin(i * frequency * 2 * Math.PI / 44100) * 6000)).ToArray(), 44100);
        string[] Media(LibraryStore store) => Directory.GetFiles(Path.Combine(store.Root, "media")).Select(Path.GetFileName).OfType<string>().ToArray();

        await Check("a library saved before sounds existed loads unchanged and stays silent", async store =>
        {
            var id = await store.ImportAsync("Old sticker", png);
            await store.CreatePackWithStickerAsync("Old pack", id);
            var index = Path.Combine(store.Root, "library.json");
            var json = JsonNode.Parse(await File.ReadAllTextAsync(index))!.AsObject();
            json.Remove("Sounds");
            foreach (var sticker in json["Stickers"]!.AsArray())
                foreach (var key in new[] { "SoundFileName", "SoundDurationMs", "SoundName", "SoundSourceFileName", "SoundEdit", "HasSound" })
                    sticker!.AsObject().Remove(key);
            var old = json.ToJsonString();
            Require(!old.Contains("Sound", StringComparison.Ordinal), "The fixture still mentions sound");
            await File.WriteAllTextAsync(index, old);
            var library = await new LibraryStore(store.DefaultRoot).ReadAsync();
            Require(library.Stickers.Single().Id == id && !library.Stickers.Single().HasSound && library.Sounds.Count == 0, "An old library did not load as silent");
            Require(library.Packs.Single().StickerIds.Single() == id, "An old library lost its pack");
            using var backup = new MemoryStream();
            await store.ExportPackAsync(library.Packs.Single().Id, backup);
            using var zip = new ZipArchive(backup, ZipArchiveMode.Read, leaveOpen: true);
            using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            Require(manifest.RootElement.GetProperty("Version").GetInt32() == 1, "A silent backup must stay version 1 so older versions open it");
        });

        await Check("a sound persists, survives a picture edit and is replaced or removed with its files", async store =>
        {
            var id = await store.ImportAsync("Loud", png);
            var first = Tone(1200);
            await store.SetStickerSoundAsync(id, first, "  Bruh  ", new SoundEdit { Source = "library", SourceId = "bruh", EndMs = 1200, Volume = 0.8 }, Tone(3000));
            var sticker = (await new LibraryStore(store.DefaultRoot).ReadAsync()).Stickers.Single();
            Require(sticker.HasSound && sticker.SoundName == "Bruh" && sticker.SoundDurationMs == 1200 && sticker.SoundEdit?.SourceId == "bruh", "The sound details were not saved");
            Require((await store.ReadStickerSoundAsync(sticker))!.SequenceEqual(first), "The sound bytes changed");
            var soundFile = sticker.SoundFileName!;
            var sourceFile = sticker.SoundSourceFileName!;
            await store.ReplaceImageAsync(id, webp);
            sticker = (await store.ReadAsync()).Stickers.Single();
            Require(sticker.SoundFileName == soundFile && File.Exists(store.MediaPath(soundFile)) && File.Exists(store.MediaPath(sourceFile)), "Editing the picture removed the sound");
            await store.SetStickerSoundAsync(id, Tone(800, 880), "Other");
            sticker = (await store.ReadAsync()).Stickers.Single();
            Require(!File.Exists(store.MediaPath(soundFile)) && !File.Exists(store.MediaPath(sourceFile)) && sticker.SoundSourceFileName is null, "A replaced sound left its files behind");
            await store.RemoveStickerSoundAsync(id);
            sticker = (await store.ReadAsync()).Stickers.Single();
            Require(!sticker.HasSound && sticker.SoundName is null && !Media(store).Any(file => file.Contains(".sound", StringComparison.Ordinal)), "Removing the sound left data behind");
        });

        await Check("invalid sounds are refused and leave nothing behind", async store =>
        {
            var id = await store.ImportAsync("Quiet", png);
            var before = Media(store);
            var stereo = Tone(500);
            stereo[22] = 2;
            foreach (var bad in new[] { Tone(5200), stereo, png, new byte[10] })
            {
                try { await store.SetStickerSoundAsync(id, bad, "Bad"); throw new Exception("An invalid sound was accepted"); }
                catch (InvalidDataException) { }
            }
            await Throws(() => store.SetStickerSoundAsync(Guid.NewGuid(), Tone(500), "Missing sticker"));
            Require(Media(store).SequenceEqual(before) && !(await store.ReadAsync()).Stickers.Single().HasSound, "A refused sound left a file or a reference");
            var filler = await store.ImportAsync("Filler", png.Concat(new byte[1024 * 1024 - 60_000]).ToArray());
            before = Media(store);
            await store.SetStorageLimitAsync(1024 * 1024);
            await Throws(() => store.SetStickerSoundAsync(id, Tone(2000), "Over the limit"));
            Require(Media(store).SequenceEqual(before) && !(await store.ReadAsync()).Stickers.Any(s => s.HasSound), "A sound over the storage limit left a file behind");
            await store.SetStickerSoundAsync(filler, Tone(200), "Fits");
        });

        await Check("deleting a sticker removes its sound and cleanup never removes a sound in use", async store =>
        {
            var keep = await store.ImportAsync("Keep", png);
            var gone = await store.ImportAsync("Gone", webp);
            await store.SetStickerSoundAsync(keep, Tone(600), "Keep sound", source: Tone(2000));
            await store.SetStickerSoundAsync(gone, Tone(700), "Gone sound", source: Tone(2000));
            var library = await store.ReadAsync();
            var goneFiles = new[] { library.Stickers.Single(s => s.Id == gone).SoundFileName!, library.Stickers.Single(s => s.Id == gone).SoundSourceFileName! };
            await store.DeleteStickersAsync([gone]);
            Require(goneFiles.All(file => !File.Exists(store.MediaPath(file))), "Deleting a sticker left its sound");
            var saved = await store.SaveOwnSoundAsync("My laugh", Tone(900));
            var orphan = $"{Guid.NewGuid():N}.sound.wav";
            await File.WriteAllBytesAsync(store.MediaPath(orphan), Tone(300));
            var scan = await store.ScanLibraryAsync();
            Require(scan.UnusedFiles.SequenceEqual([orphan]), "Cleanup must offer only the unreferenced sound");
            Require(await store.RemoveUnusedFilesAsync(store.Root, scan.UnusedFiles) > 0, "The unreferenced sound was not removed");
            library = await store.ReadAsync();
            var sticker = library.Stickers.Single();
            Require(File.Exists(store.MediaPath(sticker.SoundFileName!)) && File.Exists(store.MediaPath(sticker.SoundSourceFileName!)) &&
                File.Exists(store.MediaPath(library.Sounds.Single(s => s.Id == saved).FileName!)), "Cleanup removed a sound in use");
            var statistics = scan.Statistics;
            var soundBytes = Media(store).Where(file => file.Contains(".sound", StringComparison.Ordinal)).Sum(file => new FileInfo(store.MediaPath(file)).Length);
            Require(statistics.StickersWithSound == 1 && (await store.GetStatisticsAsync()).SoundBytes == soundBytes, "Sounds are not counted in storage");
        });

        await Check("saved sounds: hearts are not repeated, own sounds keep a file, stickers keep their copy", async store =>
        {
            var first = await store.SaveBundledSoundAsync("vine-boom", "Vine boom", 900);
            Require(await store.SaveBundledSoundAsync("vine-boom", "Vine boom", 900) == first && (await store.ReadAsync()).Sounds.Count == 1, "A hearted sound was saved twice");
            await store.UnsaveBundledSoundAsync("vine-boom");
            var own = Tone(1000);
            var ownId = await store.SaveOwnSoundAsync("Door", own);
            var saved = (await new LibraryStore(store.DefaultRoot).ReadAsync()).Sounds.Single();
            Require(saved.Id == ownId && saved.DurationMs == 1000 && (await store.ReadSavedSoundAsync(saved))!.SequenceEqual(own), "An own sound was not kept");
            var id = await store.ImportAsync("Door sticker", png);
            await store.SetStickerSoundAsync(id, own, saved.Name, new SoundEdit { Source = "saved", SourceId = ownId.ToString() });
            await store.RemoveSavedSoundAsync(ownId);
            var library = await store.ReadAsync();
            Require(library.Sounds.Count == 0 && !File.Exists(store.MediaPath(saved.FileName!)), "A removed saved sound left its file");
            Require(File.Exists(store.MediaPath(library.Stickers.Single().SoundFileName!)), "Removing a saved sound took the sticker's sound");
        });

        await Check("a backup with sound round-trips; .wastickers never contains audio", async store =>
        {
            var loud = await store.ImportAsync("Loud", webp);
            var silent = await store.ImportAsync("Silent", webp);
            await store.CreatePackWithStickerAsync("Mixed", loud);
            var packId = (await store.ReadAsync()).Packs.Single().Id;
            await store.AddToPackAsync(packId, [silent]);
            var sound = Tone(1500);
            await store.SetStickerSoundAsync(loud, sound, "Airhorn");
            using var backup = new MemoryStream();
            await store.ExportPackAsync(packId, backup);
            using (var zip = new ZipArchive(backup, ZipArchiveMode.Read, leaveOpen: true))
            {
                using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
                Require(manifest.RootElement.GetProperty("Version").GetInt32() == 3, "A backup with sound must be version 3");
                var entry = zip.GetEntry("sounds/00.wav") ?? throw new Exception("The backup has no sound file");
                using var stream = entry.Open();
                var hash = Convert.ToHexString(SHA256.HashData(stream));
                Require(manifest.RootElement.GetProperty("Images")[0].GetProperty("SoundSha256").GetString() == hash, "The sound checksum is wrong");
                Require(!manifest.RootElement.GetProperty("Images")[1].TryGetProperty("SoundFile", out _) && zip.Entries.Count == 4, "A silent sticker got a sound entry");
            }
            backup.Position = 0;
            var importedId = await store.ImportPackAsync(backup);
            var library = await store.ReadAsync();
            var restored = library.Packs.Single(p => p.Id == importedId).StickerIds.Select(id => library.Stickers.Single(s => s.Id == id)).ToList();
            Require(restored[0].HasSound && restored[0].SoundName == "Airhorn" && restored[0].SoundDurationMs == 1500 && !restored[1].HasSound, "The restored pack lost or moved a sound");
            Require((await store.ReadStickerSoundAsync(restored[0]))!.SequenceEqual(sound), "The restored sound changed");

            // Damaged archives are refused before anything is written.
            async Task Refuses(Action<ZipArchive, JsonObject> damage, string message)
            {
                backup.Position = 0;
                using var copy = new MemoryStream();
                await backup.CopyToAsync(copy);
                using (var zip = new ZipArchive(copy, ZipArchiveMode.Update, leaveOpen: true))
                {
                    var manifestEntry = zip.GetEntry("manifest.json")!;
                    JsonObject manifest;
                    using (var reader = manifestEntry.Open()) manifest = JsonNode.Parse(reader)!.AsObject();
                    manifestEntry.Delete();
                    damage(zip, manifest);
                    using var writer = zip.CreateEntry("manifest.json").Open();
                    await writer.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(manifest));
                }
                copy.Position = 0;
                try { await PackArchive.ReadAsync(copy); throw new Exception(message); }
                catch (InvalidDataException) { }
            }
            await Refuses((_, manifest) => manifest["Images"]![0]!["SoundSha256"] = new string('0', 64), "A sound with a wrong checksum was accepted");
            await Refuses((_, manifest) => manifest["Version"] = 2, "A sound in a version 2 backup was accepted");
            await Refuses((zip, _) => zip.CreateEntry("sounds/01.wav"), "An unlisted sound was accepted");
            await Refuses((_, manifest) => manifest["Images"]![0]!["SoundFile"] = "../escape.wav", "A sound outside its folder was accepted");

            var cover = (byte[])png.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(cover.AsSpan(16), 96);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(cover.AsSpan(20), 96);
            using var whatsApp = new MemoryStream();
            await store.ExportPackAsync(packId, whatsApp, cover);
            using (var zip = new ZipArchive(whatsApp, ZipArchiveMode.Read, leaveOpen: true))
            {
                Require(!zip.Entries.Any(entry => entry.FullName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || entry.FullName.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) || entry.FullName.EndsWith(".opus", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || entry.FullName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)), ".wastickers contains audio");
                foreach (var entry in zip.Entries)
                {
                    using var stream = entry.Open();
                    var head = new byte[12];
                    var read = await stream.ReadAtLeastAsync(head, 12, throwOnEndOfStream: false);
                    Require(read < 12 || !(head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && head.AsSpan(8, 4).SequenceEqual("WAVE"u8)), $".wastickers entry {entry.FullName} is a sound");
                }
            }
            whatsApp.Position = 0;
            Require((await PackArchive.ReadAsync(whatsApp)).IsWhatsAppFormat, "The silent export is not a WhatsApp pack");
        });

        await Check("moving the library folder and a factory reset handle sound files", async store =>
        {
            var id = await store.ImportAsync("Moving", png);
            await store.SetStickerSoundAsync(id, Tone(400), "Move me", source: Tone(1000));
            await store.SaveOwnSoundAsync("Mine", Tone(500));
            var destination = store.Root + "-moved";
            await store.ChangeFolderAsync(destination);
            var moved = new LibraryStore(store.DefaultRoot);
            var library = await moved.ReadAsync();
            Require(moved.Root == destination && File.Exists(moved.MediaPath(library.Stickers.Single().SoundFileName!)) &&
                File.Exists(moved.MediaPath(library.Stickers.Single().SoundSourceFileName!)) && File.Exists(moved.MediaPath(library.Sounds.Single().FileName!)), "Moving the folder lost a sound");
            await moved.FactoryResetAsync();
            Require(!Directory.Exists(Path.Combine(destination, "media")) || !Directory.GetFiles(Path.Combine(destination, "media"), "*.wav").Any(), "Factory reset left sounds behind");
        });

        {
            // The real list is built from template_sounds/ by the StickerApp.Shared build (tools/Sounds/TemplateSounds.cs).
            var generated = Path.Combine(FindRoot(), "StickerApp.Shared/obj/Debug/net10.0/template-sounds/sounds");
            if (File.Exists(Path.Combine(generated, "sounds.json")))
            {
                var built = SoundCatalog.Parse(await File.ReadAllTextAsync(Path.Combine(generated, "sounds.json")));
                Require(built.All(sound => File.Exists(Path.Combine(generated, sound.File))), "Every built meme sound must be listed with its file");
                Require(built.All(sound => sound.Licence.Length > 0 && sound.Source.Length > 0), "Every built meme sound needs its source and licence");
            }
            var sounds = SoundCatalog.Parse("""
                [{"id":"sad-trombone","name":"Sad trombone","category":"fail","seconds":2.6,"file":"sad-trombone.m4a","source":"Test","licence":"Test"},
                 {"id":"ta-da","name":"Ta-da","category":"win","seconds":1.5,"file":"ta-da.m4a","source":"Test","licence":"Test"},
                 {"id":"long","name":"Long song","category":"meme","seconds":73,"file":"long.mp3","source":"Test","licence":"Test"}]
                """);
            Require(sounds.Count == 3, "A meme sound may be longer than 5 seconds; the sound editor picks the part to use");
            Require(sounds.Where(sound => SoundCatalog.Matches(sound, "FAIL")).Select(sound => sound.Id).Contains("sad-trombone"), "Search must match the category word");
            Require(sounds.Where(sound => SoundCatalog.Matches(sound, "oops")).All(sound => sound.Category == "fail") &&
                sounds.Any(sound => SoundCatalog.Matches(sound, "oops")) && sounds.Any(sound => sound.Category == "win" && SoundCatalog.Matches(sound, "party")),
                "Search must match the words of a category, and only that category");
            var bad = SoundCatalog.Parse("""
                [{"id":"ok","name":"Ok","category":"win","seconds":1,"file":"ok.m4a","source":"Made here","licence":"Original"},
                 {"id":"ok","name":"Twice","category":"win","seconds":1,"file":"twice.m4a","source":"Made here","licence":"Original"},
                 {"id":"long","name":"Long","category":"win","seconds":301,"file":"long.m4a","source":"Made here","licence":"Original"},
                 {"id":"path","name":"Path","category":"win","seconds":1,"file":"../path.m4a","source":"Made here","licence":"Original"},
                 {"id":"free","name":"No licence","category":"win","seconds":1,"file":"free.m4a","source":"Made here","licence":""},
                 null]
                """);
            Require(bad.Select(sound => sound.Id).SequenceEqual(["ok"]), "Repeated, too long, unsafe or unlicensed sounds must be left out");
            checks++;
            Console.WriteLine("PASS the bundled sound list has a file, source and licence per sound and leaves out bad entries");
        }

        await Check("a shared video waits in the inbox with its name, oldest first, and links, empty and oversized files are refused", async store =>
        {
            var folder = Path.Combine(store.Root, VideoShareInbox.DirectoryName);
            var previous = VideoShareInbox.Folder;
            VideoShareInbox.Folder = folder;
            try
            {
                var changes = 0;
                void Count() => changes++;
                VideoShareInbox.Changed += Count;
                Require(VideoShareInbox.Peek() is null, "An empty inbox had a video");
                Require(VideoShareInbox.MaxVideoBytes == LibraryStore.MaxVideoImportBytes, "Shared videos and video imports have different limits");
                await VideoShareInbox.ReceiveAsync(new MemoryStream([1, 2, 3, 4]), "/storage/emulated/0/DCIM/goose park.mp4", "video/mp4");
                await Task.Delay(2);
                await VideoShareInbox.ReceiveAsync(new MemoryStream([5, 6]), null, "video/quicktime");
                var first = VideoShareInbox.Peek() ?? throw new InvalidOperationException("A shared video was not waiting");
                Require(first.Name == "goose park.mp4" && first.Bytes == 4, $"The shared video was {first.Name}, {first.Bytes} bytes");
                Require(changes == 2, "The page was not told a video arrived");
                await Throws<InvalidDataException>(() => VideoShareInbox.ReceiveAsync(new MemoryStream([1]), "https://www.tiktok.com/@goose/video/1", "text/plain"), "A link was taken as a video");
                await Throws<InvalidDataException>(() => VideoShareInbox.ReceiveAsync(new MemoryStream(), "empty.mp4", "video/mp4"), "An empty video was taken");
                await Throws<InvalidDataException>(() => VideoShareInbox.ReceiveAsync(new MemoryStream(new byte[VideoShareInbox.MaxVideoBytes + 1]), "big.mp4", "video/mp4"), "A video over 20 MB was taken");
                Require(Directory.GetFiles(folder).Length == 4, "A refused video left files behind: " + string.Join(", ", Directory.GetFiles(folder).Select(Path.GetFileName)));

                var outside = Path.Combine(store.Root, "outside.video");
                await File.WriteAllBytesAsync(outside, [1]);
                VideoShareInbox.Remove(outside);
                Require(File.Exists(outside), "Remove deleted a file outside the inbox");
                VideoShareInbox.Remove(first.Path);
                var second = VideoShareInbox.Peek() ?? throw new InvalidOperationException("The second video was lost");
                Require(second.Name == "Shared video" && second.Bytes == 2, "The second video was not next");
                for (var i = 0; i < VideoShareInbox.MaxPending - 1; i++) await VideoShareInbox.ReceiveAsync(new MemoryStream([9]), $"clip {i}.mov");
                await Throws<IOException>(() => VideoShareInbox.ReceiveAsync(new MemoryStream([9]), "one too many.mp4"), "More than five waiting videos were taken");
                Require(VideoShareInbox.CleanName("a\\b/c\u0007.mp4") == "c.mp4" && VideoShareInbox.CleanName("  ") == "Shared video", "Shared names were not cleaned");
                VideoShareInbox.Changed -= Count;
            }
            finally { VideoShareInbox.Folder = previous; }
        });

        await Check("remote sounds are off by default, keep only files whose SHA-256 matches, download once and drop what is no longer listed", async store =>
        {
            Require(RemoteSoundCatalog.Address is null, "Remote sounds are switched on without an address from the owner");
            byte[] honk = Tone(300), boing = Tone(200, 660);
            string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var files = new Dictionary<string, byte[]> { ["/honk.wav"] = honk, ["/boing.wav"] = boing, ["/liar.wav"] = honk };
            string List(params (string Id, string File, string Sha)[] items) => JsonSerializer.Serialize(items.Select(item => new
            {
                id = item.Id, name = item.Id, category = "funny", seconds = 0.3, url = "https://sounds.example" + item.File, sha256 = item.Sha, source = "Test", licence = "CC0"
            }));
            var list = List(("honk", "/honk.wav", Hash(honk)), ("boing", "/boing.wav", Hash(boing)), ("liar", "/liar.wav", Hash(Tone(100, 880))));
            var handler = new FakeHttp(path => path == "/sounds.json" ? System.Text.Encoding.UTF8.GetBytes(list) : files.GetValueOrDefault(path));
            using var http = new HttpClient(handler);
            var folder = Path.Combine(store.Root, RemoteSoundCatalog.DirectoryName);
            var address = new Uri("https://sounds.example/sounds.json");

            Require(await RemoteSoundCatalog.UpdateAsync(address, http, folder) == 2, "A file with the wrong SHA-256 was kept");
            var cached = RemoteSoundCatalog.ReadCached(folder);
            Require(cached.Select(sound => sound.Id).SequenceEqual(new[] { "honk", "boing" }), "The downloaded sounds were not listed in order");
            Require(File.ReadAllBytes(Path.Combine(folder, cached[0].File)).SequenceEqual(honk), "A downloaded sound was changed");
            var downloads = handler.Requests;
            Require(await RemoteSoundCatalog.UpdateAsync(address, http, folder) == 2 && handler.Requests - downloads == 2, "Kept sounds were downloaded again");

            list = List(("boing", "/boing.wav", Hash(boing)));
            Require(await RemoteSoundCatalog.UpdateAsync(address, http, folder) == 1, "The shorter list was not used");
            Require(!File.Exists(Path.Combine(folder, cached[0].File)), "A sound no longer listed was kept");

            Require(RemoteSoundCatalog.Parse(List(("plain", "/x.wav", Hash(honk)))).Count == 1, "A valid line was refused");
            var bad = JsonSerializer.Serialize(new object[]
            {
                new { id = "http", name = "x", category = "funny", seconds = 0.3, url = "http://sounds.example/x.wav", sha256 = Hash(honk), source = "s", licence = "l" },
                new { id = "short", name = "x", category = "funny", seconds = 0.3, url = "https://sounds.example/x.wav", sha256 = "abc", source = "s", licence = "l" },
                new { id = "exe", name = "x", category = "funny", seconds = 0.3, url = "https://sounds.example/x.exe", sha256 = Hash(honk), source = "s", licence = "l" },
                new { id = "long", name = "x", category = "funny", seconds = 9.0, url = "https://sounds.example/x.wav", sha256 = Hash(honk), source = "s", licence = "l" },
                new { id = "nolicence", name = "x", category = "funny", seconds = 0.3, url = "https://sounds.example/x.wav", sha256 = Hash(honk), source = "s", licence = "" },
            });
            Require(RemoteSoundCatalog.Parse(bad).Count == 0, "A line that breaks the rules was taken");
            await Throws<InvalidOperationException>(() => RemoteSoundCatalog.UpdateAsync(new Uri("http://sounds.example/sounds.json"), http, folder), "A plain http list was read");
        });

        return checks;
    }

    static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "StickerApp.Shared/StickerApp.Shared.csproj"))) return folder.FullName;
        return Directory.GetCurrentDirectory();
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static async Task Throws(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected the change to be refused");
    }

    sealed class FakeHttp(Func<string, byte[]?> files) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var bytes = files(request.RequestUri!.AbsolutePath);
            return Task.FromResult(bytes is null ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    static async Task Throws<T>(Func<Task> action, string message) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception(message);
    }
}
