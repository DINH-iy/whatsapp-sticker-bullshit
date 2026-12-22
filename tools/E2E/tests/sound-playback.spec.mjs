import { test, expect, openLibrary } from '../fixtures.mjs';
import { watchAudio, audio, soundPack } from '../sounds.mjs';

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
