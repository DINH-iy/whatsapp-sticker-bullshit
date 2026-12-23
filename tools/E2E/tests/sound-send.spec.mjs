import { test, expect } from '../fixtures.mjs';
import { soundPack } from '../sounds.mjs';

test('a pack with sound opens the send page: one sticker becomes a video, the whole pack warns which stickers go silent', async ({ page, app }) => {
    const packId = await soundPack(page, app);
    await page.goto(`${app.url}/packs/${packId}`);
    await page.getByRole('link', { name: 'Send to WhatsApp', exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}/send$`));
    await expect(page.getByRole('heading', { name: 'Send to WhatsApp', exact: true })).toBeVisible();

    const choice = page.getByRole('radiogroup', { name: 'What to send', exact: true });
    const whole = choice.getByRole('radio', { name: /^Whole pack/ });
    await expect(whole).toHaveAttribute('aria-checked', 'true');
    await expect(whole).toContainText('2 stickers, 1 with sound');
    // In a browser packs cannot carry sound, so the one sticker with sound is counted.
    await expect(page.getByRole('heading', { name: 'One of these loses its sound', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Add pack to WhatsApp' })).toHaveCount(0);

    await choice.getByRole('radio', { name: /^Loud/ }).click();
    const steps = page.getByRole('region', { name: 'You finish this one in WhatsApp', exact: true });
    await expect(steps).toContainText('We download Loud.mp4, sound included.');
    await expect(steps).toContainText('In a chat, open stickers, tap Create and pick Loud.mp4.');
    await expect(steps).toContainText('Tap the sound button and choose Original sound.');
    await expect(page.getByRole('button', { name: 'Save and open WhatsApp' })).toHaveCount(0);
    const download = page.waitForEvent('download', { timeout: 60_000 });
    await page.getByRole('button', { name: 'Download the video', exact: true }).click();
    const file = await download;
    expect(file.suggestedFilename()).toBe('Loud.mp4');
    await expect(page.getByRole('status').filter({ hasText: 'Video ready. Check your downloads.' })).toBeVisible();

    await whole.click();
    await page.getByRole('link', { name: 'Share as a file or link', exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}\\?share=1$`));
    await expect(page.locator('dialog.share-pack-sheet[open]')).toBeVisible();
});

test('a focused sticker with sound opens the send page on that sticker, and a silent pack keeps the direct export', async ({ page, app }) => {
    const packId = await soundPack(page, app);
    await page.goto(`${app.url}/packs/${packId}`);
    await page.getByRole('button', { name: 'Loud, play sound', exact: true }).click();
    await page.getByRole('link', { name: 'Send to WhatsApp', exact: true }).click();
    await expect(page).toHaveURL(/\/send\?sticker=[0-9a-f-]{36}$/);
    await expect(page.getByRole('radio', { name: /^Loud/ })).toHaveAttribute('aria-checked', 'true');

    const library = await app.library();
    library.Stickers.forEach(sticker => { delete sticker.SoundFileName; });
    const { writeFile } = await import('node:fs/promises');
    const path = (await import('node:path')).default;
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify(library));
    await page.goto(`${app.url}/packs/${packId}`);
    await expect(page.getByRole('button', { name: /Export pack/ })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Send to WhatsApp' })).toHaveCount(0);
});
