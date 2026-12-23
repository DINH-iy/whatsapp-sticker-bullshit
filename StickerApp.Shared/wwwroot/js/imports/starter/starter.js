// Ready-made stickers ship with the app under _content/StickerApp.Shared/starter/, so they work offline.
export async function text(url) {
    const response = await fetch(url, { cache: 'no-cache' });
    if (!response.ok) throw new Error('The sticker library could not be read.');
    return await response.text();
}

export async function bytes(url) {
    const response = await fetch(url);
    if (!response.ok) throw new Error('This sticker could not be read.');
    return new Uint8Array(await response.arrayBuffer());
}
