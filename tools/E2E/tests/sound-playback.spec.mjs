import { test, expect, openLibrary, importImage, waitReady } from '../fixtures.mjs';
import { png } from '../media.mjs';
import { writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

// A mono 16-bit WAV, the format the app stores sticker sounds in.
function wav(ms, frequency = 440) {
    const samples = Math.round(44100 * ms / 1000), bytes = Buffer.alloc(44 + samples * 2);
    bytes.write('RIFF', 0); bytes.writeUInt32LE(36 + samples * 2, 4); bytes.write('WAVE', 8);
    bytes.write('fmt ', 12); bytes.writeUInt32LE(16, 16); bytes.writeUInt16LE(1, 20); bytes.writeUInt16LE(1, 22);
    bytes.writeUInt32LE(44100, 24); bytes.writeUInt32LE(88200, 28); bytes.writeUInt16LE(2, 32); bytes.writeUInt16LE(16, 34);
    bytes.write('data', 36); bytes.writeUInt32LE(samples * 2, 40);
    for (let i = 0; i < samples; i++) bytes.writeInt16LE(Math.round(Math.sin(i * frequency * 2 * Math.PI / 44100) * 6000), 44 + i * 2);
    return bytes;
}

// Counts sounds that start, and sounds stopped early (stop() without a time), without hearing anything.
async function watchAudio(page) {
    await page.addInitScript(() => {
        const audio = window.__audio = { starts: 0, stopped: 0, loop: null };
        const { start, stop } = AudioBufferSourceNode.prototype;
        AudioBufferSourceNode.prototype.start = function (...args) { audio.starts++; audio.loop = this.loop; return start.apply(this, args); };
        AudioBufferSourceNode.prototype.stop = function (...args) { if (args.length === 0) audio.stopped++; return stop.apply(this, args); };
    });
}
const audio = page => page.evaluate(() => ({ ...window.__audio }));

/** Two ready stickers in one pack; "Loud" gets a sound written beside it the way the app stores one. */
async function soundPack(page, app) {
    await openLibrary(page, app);
    await importImage(page, app, { name: 'Loud.png', buffer: png() });
    await waitReady(page, app, 'Loud');
    await importImage(page, app, { name: 'Quiet.png', buffer: png(512, 512, { x: 64, y: 64, width: 300, height: 120 }) });
    await waitReady(page, app, 'Quiet');
    const library = await app.library();
    const file = randomUUID().replaceAll('-', '') + '.sound.wav';
    await writeFile(path.join(app.data, 'media', file), wav(450));
    Object.assign(library.Stickers.find(sticker => sticker.Name === 'Loud'), { SoundFileName: file, SoundDurationMs: 450, SoundName: 'Beep' });
    const id = randomUUID();
    library.Packs.push({ Id: id, Name: 'Loud pack', Publisher: 'E2E', StickerIds: library.Stickers.map(sticker => sticker.Id) });
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify(library));
    return id;
}

test('a tap in a pack plays the sound three times, a second tap stops it, and silent stickers stay quiet', async ({ page, app }) => {
    await watchAudio(page);
    const packId = await soundPack(page, app);
    await page.goto(`${app.url}/packs/${packId}`);
    const loud = page.getByRole('button', { name: 'Loud, play sound', exact: true });
    await expect(loud).toBeVisible();
    await expect(page.locator('.image-card').filter({ hasText: 'Loud' }).locator('.sticker-tile.has-sound')).toHaveCount(1);
    await expect(page.locator('.image-card').filter({ hasText: 'Quiet' }).locator('.sticker-tile.is-silent')).toHaveCount(1);

    await loud.click();
    const status = page.locator('.pack-sound-status');
    await expect(page.getByRole('button', { name: 'Loud, stop sound', exact: true })).toBeVisible();
    await expect(status).toContainText('Playing 1 of 3');
    await expect(status).toContainText('Playing 2 of 3');
    await expect(status).toContainText('Playing 3 of 3');
    await expect(status).toContainText('0.5 s, tap to play', { timeout: 5_000 });
    expect(await audio(page)).toMatchObject({ starts: 1, loop: true, stopped: 0 });

    await loud.click();
    await expect(status).toContainText('Playing 1 of 3');
    await page.getByRole('button', { name: 'Loud, stop sound', exact: true }).click();
    await expect(status).toContainText('0.5 s, tap to play');
    expect((await audio(page)).stopped).toBe(1);

    await page.getByRole('button', { name: 'Quiet', exact: true }).click();
    await expect(page.locator('.pack-focus-text')).toContainText('No sound yet');
    expect((await audio(page)).starts).toBe(2);

    // One sound at a time: a hidden app stops it, and leaving the screen stops it.
    await page.getByRole('button', { name: 'Loud, play sound', exact: true }).click();
    await expect(status).toContainText('Playing');
    await page.evaluate(() => { Object.defineProperty(document, 'hidden', { value: true, configurable: true }); document.dispatchEvent(new Event('visibilitychange')); });
    await expect(page.getByRole('button', { name: 'Loud, play sound', exact: true })).toBeVisible();
    expect((await audio(page)).stopped).toBe(2);
    await page.evaluate(() => { Object.defineProperty(document, 'hidden', { value: false, configurable: true }); document.dispatchEvent(new Event('visibilitychange')); });
    await page.getByRole('button', { name: 'Loud, play sound', exact: true }).click();
    await expect(status).toContainText('Playing');
    await page.getByRole('link', { name: 'Back to packs', exact: true }).click();
    await expect.poll(async () => (await audio(page)).stopped).toBe(3);
});

test('sound filters in a pack and the library, and the sound in sticker details', async ({ page, app }) => {
    await watchAudio(page);
    const packId = await soundPack(page, app);
    await page.goto(`${app.url}/packs/${packId}`);
    const chips = page.getByRole('group', { name: 'Show stickers', exact: true });
    await chips.getByRole('button', { name: 'With sound 1', exact: true }).click();
    await expect(page.locator('.image-card')).toHaveCount(1);
    await expect(page.locator('.image-card')).toContainText('Loud');
    await chips.getByRole('button', { name: 'Silent 1', exact: true }).click();
    await expect(page.locator('.image-card')).toHaveCount(1);
    await expect(page.locator('.image-card')).toContainText('Quiet');
    await chips.getByRole('button', { name: 'All 2', exact: true }).click();
    await expect(page.locator('.image-card')).toHaveCount(2);

    await openLibrary(page, app);
    await page.getByRole('group', { name: 'Type', exact: true }).getByRole('button', { name: 'Sound', exact: true }).click();
    await expect(page.locator('.image-card')).toHaveCount(1);
    await page.getByRole('button', { name: 'Details for Loud', exact: true }).click();
    const details = page.getByRole('dialog', { name: 'Loud', exact: true });
    await expect(details.locator('.row-item').filter({ hasText: 'Sound' })).toContainText('Beep, 0.5 s');
    await details.getByRole('button', { name: 'Play', exact: true }).click();
    await expect(details.getByRole('button', { name: 'Stop', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await details.getByRole('button', { name: 'Stop', exact: true }).click();
    await expect(details.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
    expect(await audio(page)).toMatchObject({ starts: 1, stopped: 1 });
});
