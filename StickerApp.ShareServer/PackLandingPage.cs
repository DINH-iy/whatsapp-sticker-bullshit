using System.Text.Encodings.Web;

namespace StickerApp.ShareServer;

public static class PackLandingPage
{
    public static string Render(PackRepository.PackDetails pack)
    {
        var name = HtmlEncoder.Default.Encode(pack.Name);
        var size = pack.Bytes >= 1024 * 1024
            ? $"{(pack.Bytes / 1024d / 1024d).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} MB"
            : $"{Math.Max(1, Math.Ceiling(pack.Bytes / 1024d))} KB";
        var imageLabel = pack.ImageCount == 1 ? "image" : "images";
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width,initial-scale=1">
                <meta name="color-scheme" content="light dark">
                <title>{{name}} · Shared sticker pack</title>
                <style>
                    :root { color-scheme: light dark; --bg: #eef2f0; --text: #151719; --muted: #4d5752; --card: #8ec5ff; --link: #0b6b4a; }
                    @media (prefers-color-scheme: dark) { :root { --bg: #151719; --text: #f1f5f3; --muted: #a9b2ae; --link: #71d9ad; } }
                    body { margin: 0; background: var(--bg); color: var(--text); font: 16px/1.45 "Instrument Sans", system-ui, sans-serif; }
                    main { box-sizing: border-box; max-width: 560px; margin: 0 auto; padding: 40px 20px; display: flex; flex-direction: column; gap: 18px; }
                    .brand { margin: 0; font: 800 22px/1.2 Gabarito, system-ui, sans-serif; }
                    .pack { display: flex; flex-direction: column; gap: 14px; padding: 22px; border-radius: 28px; background: var(--card); color: #151719; }
                    .pack p { margin: 0; }
                    h1 { margin: 0; font: 800 44px/1.02 Gabarito, system-ui, sans-serif; letter-spacing: -0.02em; overflow-wrap: anywhere; }
                    .download { display: flex; align-items: center; justify-content: center; min-height: 52px; padding: 0 16px; border-radius: 16px; background: #151719; color: #ffffff; font-weight: 700; text-decoration: none; }
                    .download:focus-visible, summary:focus-visible { outline: 3px solid var(--text); outline-offset: 3px; }
                    p { margin: 0; text-wrap: pretty; }
                    details p { color: var(--muted); }
                    summary { min-height: 44px; display: flex; align-items: center; color: var(--link); font-weight: 600; cursor: pointer; }
                    code { display: block; margin-top: 8px; overflow-wrap: anywhere; font-size: 12px; }
                </style>
            </head>
            <body>
                <main>
                    <p class="brand">Stik-er-in</p>
                    <section class="pack" aria-labelledby="pack-name">
                        <p>Shared sticker pack</p>
                        <h1 id="pack-name">{{name}}</h1>
                        <p>{{pack.ImageCount}} {{imageLabel}} · {{(pack.Animated ? "Animated" : "Static")}} · {{size}}</p>
                        <a class="download" href="/p/{{pack.Sha256}}/download">Download pack</a>
                    </section>
                    <p>Save the file, open Stik-er-in and tap <strong>Import pack</strong> on Packs. This is not a direct WhatsApp link.</p>
                    <details>
                        <summary>File fingerprint</summary>
                        <p>Helps you spot a changed file. It does not prove who made the pack.</p>
                        <code>SHA-256 {{pack.Sha256}}</code>
                    </details>
                </main>
            </body>
            </html>
            """;
    }
}
