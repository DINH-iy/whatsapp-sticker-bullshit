import { test, expect, openLibrary, openAddSheet } from '../fixtures.mjs';
import { png } from '../media.mjs';

const count = (layers, number) => expect(layers.getByText(`Layers (${number}) · top is front`, { exact: true })).toBeVisible();

test('images are pasted into and copied out of the layer editor, by button and keyboard', async ({ page, app, context }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write'], { origin: app.url });
    await openLibrary(page, app); await openAddSheet(page);
    await page.getByRole('dialog', { name: 'New sticker', exact: true }).getByRole('button', { name: /^Layers/ }).click();
    const layers = page.getByRole('dialog', { name: 'Layer editor', exact: true });
    await count(layers, 0);
    const paste = layers.getByRole('button', { name: 'Paste image', exact: true });
    const openTools = () => layers.getByRole('tab', { name: 'Layers', exact: true }).or(layers.getByRole('button', { name: 'Layers', exact: true })).first().click();
    await openTools();

    // Text on the clipboard is not a picture: the reason is shown and nothing is added.
    await page.evaluate(() => navigator.clipboard.writeText('no picture'));
    await paste.last().click();
    await expect(layers.getByRole('alert')).toContainText('There is no copied image.');
    await count(layers, 0);

    await page.evaluate(async bytes => navigator.clipboard.write([new ClipboardItem({ 'image/png': new Blob([new Uint8Array(bytes)], { type: 'image/png' }) })]), [...png()]);
    await paste.last().click();
    await count(layers, 1);
    await expect(layers.getByRole('alert')).toHaveCount(0);
    await openTools();
    await expect(layers.locator('.layer-stack-item', { hasText: 'Pasted image' })).toBeVisible();
    await page.screenshot({ path: test.info().outputPath('pasted.png') });

    // Copy replaces the clipboard with the layer's own PNG, which pastes back with the keyboard.
    await page.evaluate(() => navigator.clipboard.writeText('replaced'));
    await layers.getByRole('button', { name: 'Copy image', exact: true }).click();
    await expect(layers.getByText('Image copied.', { exact: true })).toBeVisible();
    expect(await page.evaluate(async () => (await navigator.clipboard.read())[0].types)).toContain('image/png');
    await page.keyboard.press('ControlOrMeta+v');
    await count(layers, 2);
    await page.evaluate(() => navigator.clipboard.writeText('replaced again'));
    await page.keyboard.press('ControlOrMeta+c');
    await expect.poll(() => page.evaluate(async () => (await navigator.clipboard.read())[0].types)).toContain('image/png');

    await layers.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(layers).not.toBeVisible({ timeout: 60_000 });
    const saved = (await app.library()).Stickers[0];
    expect((await app.document(saved)).Layers).toHaveLength(2);
});
