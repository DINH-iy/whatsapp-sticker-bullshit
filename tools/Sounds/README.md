# Meme sounds

The meme sounds in the app come from the `template_sounds/` folder at the top of the repository.

- Put an `.mp3`, `.m4a` or `.wav` file in that folder. The next build (web, Android or iOS) includes it.
- The file name becomes the name in the app: `vine-boom-meme_cCCpxZG.mp3` shows as "Vine boom". Dashes and underscores become spaces, and download-site codes like `_cCCpxZG`, copy marks like `(1)` and a trailing "meme" or "sound effect" are dropped. Rename the file to change the name.
- Files directly in the folder go in the "Meme" category. To make another category, put files in a subfolder: `template_sounds/animals/duck.mp3` goes under "Animals".
- Sounds may be up to 5 minutes long. A sticker sound can be at most 5 seconds, so whoever uses a longer one picks which 5 seconds in the sound editor.
- An exact copy of another file is skipped. A file whose length can't be read is skipped with a build warning.
- The list is sorted by file name. The first 10 show under "Popular".

`TemplateSounds.cs` is the build step that does this. `StickerApp.Shared.csproj` runs it, and it writes the files and `sounds.json` to `StickerApp.Shared/obj/.../template-sounds/`. Never edit those by hand.

Only add sounds you are allowed to share. The app ships these files inside every APK, and a pack that uses one sends it to WhatsApp.
