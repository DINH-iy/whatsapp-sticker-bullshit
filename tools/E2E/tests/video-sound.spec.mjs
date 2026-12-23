import { test, expect } from '../fixtures.mjs';
import { soundPack, videoWithSound, shareVideo } from '../sounds.mjs';

const latest = async app => (await app.library()).Stickers.at(-1);

async function openShared(page, app, bytes, choice) {
    await shareVideo(app, bytes, 'goose-park.mp4');
    await page.goto(`${app.url}/library`);
    await page.getByRole('dialog', { name: 'Use this video', exact: true }).getByRole('link', { name: new RegExp(`^${choice}`) }).click();
    const importer = page.getByRole('dialog', { name: 'Video to sticker', exact: true });
    await expect(importer.getByRole('button', { name: /^(Next: sound|Create sticker)$/ })).toBeEnabled({ timeout: 60_000 });
    return importer;
}

test('a video keeps its sound by default and opens on the Original tab, ready to check or swap', async ({ page, app }) => {
    await soundPack(page, app);
    const before = (await app.library()).Stickers.length;
    const importer = await openShared(page, app, await videoWithSound(page, 1500), 'Sticker with sound');
    const keep = importer.getByRole('switch', { name: /Keep the video’s sound/ });
    await expect(keep).toBeChecked();
    await expect(importer).toContainText('You can swap it in the next step');
    await importer.getByRole('button', { name: 'Next: sound', exact: true }).click();

    await expect(page).toHaveURL(/\/stickers\/[0-9a-f-]{36}\/sound\?from=library$/, { timeout: 90_000 });
    await expect.poll(async () => (await app.library()).Stickers.length).toBe(before + 1);
    const sticker = await latest(app);
    expect(sticker).toMatchObject({ Name: 'goose-park', SoundEdit: { Source: 'original', StartMs: 0 } });
    expect(sticker.SoundDurationMs).toBeGreaterThan(900);
    expect(sticker.SoundSourceFileName).toMatch(/\.sound-source\.wav$/);
    await expect(page.getByRole('heading', { name: 'Change sound', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Original', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByText('The sound that came with your video')).toBeVisible();
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toContainText(/1\.\d s of 5 s max/);

    // Trying a meme sound, then going back to the original.
    await page.getByRole('button', { name: 'Sounds', exact: true }).click();
    await page.getByRole('group', { name: 'Meme sounds', exact: true }).getByRole('button', { name: /^Goose honk/ }).click();
    await page.getByRole('button', { name: 'Original', exact: true }).click();
    await page.getByRole('button', { name: 'Use the original sound', exact: true }).click();
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toContainText('goose-park');
    await expect(page.getByRole('button', { name: 'Use the original sound' })).toHaveCount(0);
});

test('switching the video’s sound off, or a video without sound, makes a silent sticker', async ({ page, app }) => {
    await soundPack(page, app);
    let importer = await openShared(page, app, await videoWithSound(page, 1000), 'Silent sticker');
    await expect(importer.getByRole('switch', { name: /Keep the video’s sound/ })).not.toBeChecked();
    await expect(importer).toContainText('This sticker will be silent');
    await importer.getByRole('button', { name: 'Create sticker', exact: true }).click();
    await expect(importer).toBeHidden({ timeout: 90_000 });
    await expect(page).toHaveURL(/\/library$/);
    expect((await latest(app)).SoundFileName ?? null).toBeNull();

    importer = await openShared(page, app, await videoWithSound(page, 1000, false), 'Sticker with sound');
    await importer.getByRole('button', { name: 'Next: sound', exact: true }).click();
    await expect(importer).toBeHidden({ timeout: 90_000 });
    await expect(page.getByText('This video has no sound we could use, so the sticker is silent.')).toBeVisible();
    await expect(page).toHaveURL(/\/library$/);
    expect((await latest(app)).SoundFileName ?? null).toBeNull();
});
