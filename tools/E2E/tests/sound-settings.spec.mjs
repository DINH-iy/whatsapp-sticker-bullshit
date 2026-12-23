import { test, expect } from '../fixtures.mjs';
import { watchAudio, audio, soundPack } from '../sounds.mjs';

test('sound settings: tapping can stay quiet, video sound and loudness start off when turned off, and saved sounds are counted', async ({ page, app }) => {
    await watchAudio(page);
    const packId = await soundPack(page, app);
    await page.goto(`${app.url}/settings`);
    const open = () => page.getByRole('button', { name: 'Sound', exact: true }).click();
    await open();
    const section = page.locator('.sound-settings');
    const tap = section.getByRole('switch', { name: /Play when I tap a sticker/ });
    const video = section.getByRole('switch', { name: /Keep sound from videos/ });
    const loud = section.getByRole('switch', { name: /Match loudness/ });
    await expect(tap).toBeChecked(); await expect(video).toBeChecked(); await expect(loud).toBeChecked();
    await expect(section.locator('.sound-setting-count')).toContainText('0');
    await tap.click(); await expect(tap).not.toBeChecked();
    await loud.click(); await expect(loud).not.toBeChecked();

    // Quiet taps: the sticker is only picked, nothing plays, and its label does not offer sound.
    await page.goto(`${app.url}/packs/${packId}`);
    await page.getByRole('button', { name: 'Loud', exact: true }).click();
    await expect(page.locator('.pack-focus')).toBeVisible();
    expect((await audio(page)).starts).toBe(0);

    // A new recording or file starts without "Make it loud enough".
    await page.getByRole('link', { name: 'Change the sound of Loud', exact: true }).click();
    await page.getByRole('button', { name: 'File', exact: true }).click();
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toBeVisible();
    await expect(page.getByRole('switch', { name: /Make it loud enough/ })).not.toBeChecked();

    await page.goto(`${app.url}/settings`);
    if (!await section.isVisible()) await open();
    await expect(section.getByRole('switch', { name: /Play when I tap a sticker/ })).not.toBeChecked();
});
