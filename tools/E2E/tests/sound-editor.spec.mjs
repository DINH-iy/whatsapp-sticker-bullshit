import { test, expect } from '../fixtures.mjs';
import { watchAudio, audio, soundPack, wav } from '../sounds.mjs';

const sticker = async (app, name) => (await app.library()).Stickers.find(item => item.Name === name);

test('a meme sound is picked, heard on the sticker, trimmed, kept, reopened with its trim and removed', async ({ page, app }) => {
    await watchAudio(page);
    const packId = await soundPack(page, app);
    await page.goto(`${app.url}/packs/${packId}`);
    await page.getByRole('button', { name: 'Quiet', exact: true }).click();
    await page.getByRole('link', { name: 'Add a sound to Quiet', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Add sound', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Use this sound', exact: true })).toBeDisabled();

    const tiles = page.getByRole('group', { name: 'Meme sounds', exact: true });
    await tiles.getByRole('button', { name: /^Goose honk/ }).click();
    await expect(tiles.getByRole('button', { name: /^Goose honk/ })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByRole('status').filter({ hasText: 'Playing' })).toBeVisible();
    expect((await audio(page)).starts).toBe(1);
    const trim = page.getByRole('region', { name: 'Trim sound', exact: true });
    await expect(trim).toContainText('Goose honk');
    await expect(trim).toContainText('1.4 s of 5 s max');

    // Keyboard trim: the end handle moves in 50 ms steps and the length follows.
    const end = page.getByRole('slider', { name: 'Trim end, seconds', exact: true });
    await end.focus();
    for (let i = 0; i < 8; i++) await end.press('ArrowLeft');
    await expect(trim).toContainText('1.0 s of 5 s max');
    await page.getByRole('button', { name: 'Fade out', exact: true }).click();
    await expect(page.getByRole('button', { name: 'Fade out', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await page.getByRole('button', { name: 'Use this sound', exact: true }).click();

    await expect(page).toHaveURL(new RegExp(`/packs/${packId}$`));
    await expect.poll(async () => (await sticker(app, 'Quiet'))?.SoundEdit?.SourceId).toBe('goose-honk');
    const saved = await sticker(app, 'Quiet');
    expect(saved).toMatchObject({ SoundName: 'Goose honk', SoundDurationMs: 1000, SoundSourceFileName: null, SoundEdit: { Source: 'library', StartMs: 0, EndMs: 1000, FadeOut: true } });
    expect((await app.bytes(saved.SoundFileName)).subarray(0, 4).toString()).toBe('RIFF');
    await expect(page.locator('.image-card').filter({ hasText: 'Quiet' }).locator('.sticker-tile.has-sound')).toHaveCount(1);

    await page.getByRole('button', { name: 'Quiet, play sound', exact: true }).click();
    await page.getByRole('link', { name: 'Change the sound of Quiet', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Change sound', exact: true })).toBeVisible();
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toContainText('1.0 s of 5 s max');
    await expect(page.getByRole('button', { name: 'Fade out', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await page.getByRole('button', { name: 'Remove sound', exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}$`));
    await expect.poll(async () => (await sticker(app, 'Quiet'))?.SoundFileName ?? null).toBeNull();
    expect(Object.keys(await app.library()).length).toBeGreaterThan(0);
});

test('a sound file is trimmed to 5 seconds and its source is kept for a later trim', async ({ page, app }) => {
    await watchAudio(page);
    await soundPack(page, app);
    await page.goto(`${app.url}/library`);
    await page.getByRole('button', { name: 'Details for Quiet', exact: true }).click();
    await page.getByRole('link', { name: 'Add a sound to Quiet', exact: true }).click();
    await page.getByRole('button', { name: 'File', exact: true }).click();
    await page.getByLabel('Choose a sound file', { exact: true }).setInputFiles({ name: 'Door slam.wav', mimeType: 'audio/wav', buffer: wav(7000, 220) });
    const trim = page.getByRole('region', { name: 'Trim sound', exact: true });
    await expect(trim).toContainText('Door slam');
    await expect(trim).toContainText('5.0 s of 5 s max');
    const start = page.getByRole('slider', { name: 'Trim start, seconds', exact: true });
    await start.focus();
    for (let i = 0; i < 20; i++) await start.press('ArrowRight');
    await expect(trim).toContainText('4.0 s of 5 s max');
    await page.getByRole('button', { name: 'Use this sound', exact: true }).click();
    await expect(page).toHaveURL(/\/library$/);
    await expect.poll(async () => (await sticker(app, 'Quiet'))?.SoundName).toBe('Door slam');
    const saved = await sticker(app, 'Quiet');
    expect(saved).toMatchObject({ SoundDurationMs: 4000, SoundEdit: { Source: 'file', StartMs: 1000, EndMs: 5000 } });
    expect(saved.SoundSourceFileName).toMatch(/\.sound-source\.wav$/);
    expect((await app.bytes(saved.SoundSourceFileName)).length).toBe(44 + 7 * 44100 * 2);

    await page.getByRole('button', { name: 'Details for Quiet', exact: true }).click();
    await expect(page.getByRole('dialog', { name: 'Quiet', exact: true }).locator('.row-item').filter({ hasText: 'Sound' })).toContainText('Door slam, 4 s');
    await page.getByRole('link', { name: 'Change the sound of Quiet', exact: true }).click();
    await expect(page.getByRole('button', { name: 'File', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toContainText('4.0 s of 5 s max');
    await expect(page.getByRole('slider', { name: 'Trim start, seconds', exact: true })).toHaveValue('1');
});
