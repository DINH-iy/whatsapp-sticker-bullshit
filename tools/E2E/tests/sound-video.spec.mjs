import { test, expect } from '../fixtures.mjs';
import { soundPack, videoWithSound, shareVideo } from '../sounds.mjs';
import { readdir } from 'node:fs/promises';

const sticker = async (app, name) => (await app.library()).Stickers.find(item => item.Name === name);
const waiting = async folder => (await readdir(folder).catch(() => [])).length;

test('the sound of a video is trimmed, named, made loud enough and kept on the sticker', async ({ page, app }) => {
    const packId = await soundPack(page, app);
    const video = await videoWithSound(page);
    await page.goto(`${app.url}/packs/${packId}`);
    await page.getByRole('button', { name: 'Quiet', exact: true }).click();
    await page.getByRole('link', { name: 'Add a sound to Quiet', exact: true }).click();
    await page.getByRole('button', { name: 'File', exact: true }).click();
    await page.getByLabel('Choose a video for its sound', { exact: true }).setInputFiles({ name: 'goose park.webm', mimeType: 'video/webm', buffer: video });

    const trim = page.getByRole('region', { name: 'Trim sound', exact: true });
    await expect(trim).toContainText(/1\.\d s of 5 s max/);
    const name = trim.getByRole('textbox', { name: 'Name', exact: true });
    await expect(name).toHaveValue('goose park');
    await expect(trim.getByRole('switch', { name: /Make it loud enough/ })).toBeChecked();
    await name.fill('Goose honk');
    await name.press('Tab');
    await expect(page.getByRole('button', { name: 'Pick another video' })).toHaveCount(0);
    await expect(page.getByText('Pick another video', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Use this sound', exact: true }).click();

    await expect(page).toHaveURL(new RegExp(`/packs/${packId}$`));
    await expect.poll(async () => (await sticker(app, 'Quiet'))?.SoundEdit?.Source).toBe('video');
    const saved = await sticker(app, 'Quiet');
    expect(saved).toMatchObject({ SoundName: 'Goose honk', SoundEdit: { MatchLoudness: true } });
    expect(saved.SoundSourceFileName).toMatch(/\.sound-source\.wav$/);
    // Loud enough evens sounds out: the full-scale test tone comes down to about -14 dBFS RMS (a sine peak near 9,300).
    const bytes = await app.bytes(saved.SoundFileName);
    let peak = 0; for (let i = 44; i + 1 < bytes.length; i += 2) peak = Math.max(peak, Math.abs(bytes.readInt16LE(i)));
    expect(peak).toBeGreaterThan(7000);
    expect(peak).toBeLessThan(12000);
});

test('a shared video becomes only a sound in my sounds, and the waiting video is then gone', async ({ page, app }) => {
    await soundPack(page, app);
    const folder = await shareVideo(app, await videoWithSound(page), 'goose-park.mp4');
    await page.goto(`${app.url}/library`);
    const sheet = page.getByRole('dialog', { name: 'Use this video', exact: true });
    await expect(sheet).toContainText('goose-park.mp4');
    await expect(sheet).toContainText(/Video, \d+ KB/);
    await sheet.getByRole('link', { name: /^Only the sound/ }).click();

    await expect(page.getByRole('heading', { name: 'Sound from a video', exact: true })).toBeVisible();
    await expect(page.getByRole('dialog', { name: 'Use this video' })).toHaveCount(0);
    const trim = page.getByRole('region', { name: 'Trim sound', exact: true });
    await expect(trim).toContainText(/1\.\d s of 5 s max/);
    await expect(trim.getByRole('textbox', { name: 'Name', exact: true })).toHaveValue('goose-park');
    await page.getByRole('button', { name: 'Save to my sounds', exact: true }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Saved to my sounds.' })).toBeVisible();
    await expect.poll(async () => (await app.library()).Sounds?.length ?? 0).toBe(1);
    expect((await app.library()).Sounds[0].Name).toBe('goose-park');
    expect(await waiting(folder)).toBe(0);
    await page.getByRole('link', { name: 'Done', exact: true }).click();
    await expect(page).toHaveURL(/\/library$/);
    await expect(page.getByRole('dialog', { name: 'Use this video' })).toHaveCount(0);
});

test('a shared video opens as a sticker, closing the sheet keeps it, and Discard throws it away', async ({ page, app }) => {
    await soundPack(page, app);
    const video = await videoWithSound(page, 800);
    const folder = await shareVideo(app, video, 'first.mp4');
    await page.goto(`${app.url}/library`);
    const sheet = page.getByRole('dialog', { name: 'Use this video', exact: true });
    await sheet.getByRole('link', { name: /^Silent sticker/ }).click();
    const importer = page.getByRole('dialog', { name: 'Video to sticker', exact: true });
    await expect(importer).toBeVisible();
    await expect(page.getByRole('dialog', { name: 'Use this video' })).toHaveCount(0);
    await importer.getByRole('button', { name: 'Cancel', exact: true }).first().click();
    await expect(importer).toBeHidden();
    // Choosing and then cancelling uses the video up: it does not come back.
    await expect.poll(() => waiting(folder)).toBe(0);
    await expect(page.getByRole('dialog', { name: 'Use this video' })).toHaveCount(0);

    await shareVideo(app, video, 'second.mp4');
    await page.goto(`${app.url}/library`);
    await expect(sheet).toContainText('second.mp4');
    await sheet.getByRole('button', { name: 'Close', exact: true }).click();
    await expect(sheet).toBeHidden();
    expect(await waiting(folder)).toBe(2);
    await page.goto(`${app.url}/library`);
    await expect(sheet).toContainText('second.mp4');
    await sheet.getByRole('button', { name: 'Discard video', exact: true }).click();
    await expect(sheet).toBeHidden();
    expect(await waiting(folder)).toBe(0);
});
