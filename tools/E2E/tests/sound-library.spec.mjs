import { test, expect } from '../fixtures.mjs';
import { watchAudio, audio, soundPack, wav } from '../sounds.mjs';
import { readFile, writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { root } from '../setup.mjs';

const catalog = async () => JSON.parse(await readFile(path.join(root, 'StickerApp.Shared/obj/Debug/net10.0/template-sounds/sounds/sounds.json'), 'utf8'));

async function openLibraryFor(page, app, packId, name) {
    await page.goto(`${app.url}/packs/${packId}`);
    // A sticker that already has a sound is labelled for playing it.
    await page.getByRole('button', { name: new RegExp(`^${name}(, play sound)?$`) }).click();
    await page.getByRole('link', { name: new RegExp(`^(Add a sound to|Change the sound of) ${name}$`) }).click();
    const sounds = await catalog();
    await page.getByRole('link', { name: `All ${sounds.length} meme sounds`, exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Meme sounds', exact: true })).toBeVisible();
    return sounds;
}
const card = (page, name) => page.locator('.sound-card').filter({ has: page.getByText(name, { exact: true }) });

test('meme sounds: search finds category words, categories filter, a tap plays on the sticker, hearts save, Use this picks it', async ({ page, app }) => {
    await watchAudio(page);
    const packId = await soundPack(page, app);
    const sounds = await openLibraryFor(page, app, packId, 'Quiet');
    const categories = page.getByRole('group', { name: 'Category', exact: true });
    await expect(categories.getByRole('button', { name: 'Popular', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.locator('.sound-card')).toHaveCount(Math.min(10, sounds.length));

    const search = page.getByRole('searchbox', { name: 'Search sounds', exact: true });
    await search.fill('oops');
    await expect(card(page, 'Sad trombone')).toHaveCount(1);
    await expect(page.locator('.sound-card')).toHaveCount(sounds.filter(sound => sound.category === 'fail').length);
    await search.fill('zzzz');
    await expect(page.getByRole('heading', { name: 'No sound called that', exact: true })).toBeVisible();
    await search.fill('');

    await categories.getByRole('button', { name: 'Animals', exact: true }).click();
    await expect(page.locator('.sound-card')).toHaveCount(sounds.filter(sound => sound.category === 'animals').length);
    await categories.getByRole('button', { name: 'Saved', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Nothing saved yet', exact: true })).toBeVisible();

    await search.fill('Sad trombone');
    await page.getByRole('button', { name: 'Play Sad trombone', exact: true }).first().click();
    const bar = page.getByRole('region', { name: 'Your sticker', exact: true });
    await expect(bar).toContainText('Sad trombone');
    await expect(bar).toContainText('Playing on your sticker');
    await expect(bar.locator('.sticker-tile.is-playing')).toHaveCount(1);
    expect((await audio(page)).starts).toBe(1);
    await page.getByRole('button', { name: 'Stop Sad trombone', exact: true }).first().click();
    await expect(bar).toContainText('Tap a sound to hear it');
    expect((await audio(page)).stopped).toBe(1);
    await search.fill('');
    await categories.getByRole('button', { name: 'Popular', exact: true }).click();

    await page.getByRole('button', { name: 'Save Deep boom', exact: true }).click();
    await expect(page.getByRole('button', { name: 'Remove from saved: Deep boom', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect.poll(async () => (await app.library()).Sounds?.map(sound => sound.BundledId)).toEqual(['deep-boom']);
    await categories.getByRole('button', { name: 'Saved', exact: true }).click();
    await expect(page.locator('.sound-card')).toHaveCount(1);
    await page.getByRole('button', { name: 'Play Deep boom', exact: true }).first().click();
    await page.getByRole('link', { name: 'Use this', exact: true }).click();

    await expect(page).toHaveURL(/\/sound\?from=packs%2F[0-9a-f-]+&pick=deep-boom$/);
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toContainText('Deep boom');
    await expect(page.getByRole('group', { name: 'Meme sounds', exact: true }).getByRole('button', { name: /^Deep boom/ })).toHaveAttribute('aria-pressed', 'true');
    await page.getByRole('button', { name: 'Use this sound', exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}$`));
    await expect.poll(async () => (await app.library()).Stickers.find(sticker => sticker.Name === 'Quiet')?.SoundEdit?.SourceId).toBe('deep-boom');
});

test('saved sounds include your own, and deleting one keeps the sound on stickers that use it', async ({ page, app }) => {
    await watchAudio(page);
    const packId = await soundPack(page, app);
    const library = await app.library();
    const file = randomUUID().replaceAll('-', '') + '.sound.wav';
    await writeFile(path.join(app.data, 'media', file), wav(800, 330));
    library.Sounds = [{ Id: randomUUID(), Name: 'My laugh', FileName: file, DurationMs: 800, SavedUtc: new Date().toISOString() }];
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify(library));
    await openLibraryFor(page, app, packId, 'Quiet');
    await page.getByRole('group', { name: 'Category', exact: true }).getByRole('button', { name: 'Saved', exact: true }).click();
    await page.getByRole('button', { name: 'Play My laugh', exact: true }).first().click();
    await expect(page.getByRole('region', { name: 'Your sticker', exact: true })).toContainText('Playing on your sticker');
    await page.getByRole('link', { name: 'Use this', exact: true }).click();
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toContainText('My laugh');
    await page.getByRole('button', { name: 'Use this sound', exact: true }).click();
    await expect.poll(async () => (await app.library()).Stickers.find(sticker => sticker.Name === 'Quiet')?.SoundName).toBe('My laugh');

    await openLibraryFor(page, app, packId, 'Quiet');
    await page.getByRole('group', { name: 'Category', exact: true }).getByRole('button', { name: 'Saved', exact: true }).click();
    await page.getByRole('button', { name: 'Delete My laugh from my sounds', exact: true }).click();
    const sheet = page.getByRole('dialog', { name: 'Delete My laugh?', exact: true });
    await sheet.getByRole('button', { name: 'Delete sound', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Nothing saved yet', exact: true })).toBeVisible();
    const after = await app.library();
    expect(after.Sounds).toEqual([]);
    await expect(app.bytes(file)).rejects.toThrow();
    const quiet = after.Stickers.find(sticker => sticker.Name === 'Quiet');
    expect((await app.bytes(quiet.SoundFileName)).length).toBeGreaterThan(44);
});
