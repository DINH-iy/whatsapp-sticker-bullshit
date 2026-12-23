import { test, expect, openLibrary, openAddSheet, assertNoOverflow } from '../fixtures.mjs';
import { writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

test('ready-made stickers are added to the open pack as normal stickers', async ({ page, app }) => {
    const packId = randomUUID();
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify({ Stickers: [], Packs: [{ Id: packId, Name: 'Starter pack', Publisher: 'Fixture', StickerIds: [] }], Folders: [] }));
    await page.goto(`${app.url}/packs/${packId}`);
    await page.getByRole('button', { name: 'Add stickers', exact: true }).click();
    await page.getByRole('link', { name: /^Sticker library/ }).click();
    await expect(page.getByRole('heading', { name: 'Sticker library', exact: true })).toBeVisible();
    await page.getByRole('link', { name: /^Moody animals/ }).click();
    await expect(page.getByRole('button', { name: 'Animals', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByText('Goes in Starter pack')).toBeVisible();
    const add = page.getByRole('button', { name: 'Pick stickers to add', exact: true });
    await expect(add).toBeDisabled();
    await page.getByRole('button', { name: 'Goose', exact: true }).click();
    await page.getByRole('button', { name: 'Cat', exact: true }).click();
    await expect(page.getByRole('button', { name: 'Goose', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await assertNoOverflow(page, page);
    await page.getByRole('button', { name: 'Add 2 stickers', exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}$`));
    await expect.poll(async () => (await app.library()).Packs[0].StickerIds.length, { timeout: 30_000 }).toBe(2);
    const library = await app.library();
    expect(library.Stickers.map(sticker => sticker.Name).sort()).toEqual(['Cat', 'Goose']);
});

test('the sticker library adds to My Library and stops at a pack’s free room', async ({ page, app }) => {
    const packId = randomUUID();
    const stickers = Array.from({ length: 29 }, () => randomUUID());
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify({ Stickers: [], Packs: [{ Id: packId, Name: 'Almost full', Publisher: 'Fixture', StickerIds: stickers }], Folders: [] }));
    await page.goto(`${app.url}/starter/pick?pack=${packId}`);
    await expect(page.getByText(/room for 1 more/)).toBeVisible();
    await page.getByRole('button', { name: 'Laughing', exact: true }).click();
    await expect(page.getByRole('button', { name: 'In love', exact: true })).toBeDisabled();
    await expect(page.getByText('That fills the pack. It holds up to 30 stickers.')).toBeVisible();

    await openLibrary(page, app);
    await openAddSheet(page);
    await page.getByRole('link', { name: /^Sticker library/ }).click();
    await page.getByRole('link', { name: /^Pick from all/ }).click();
    await expect(page.getByText('Goes in your library')).toBeVisible();
    await page.getByRole('button', { name: 'Words', exact: true }).click();
    await page.getByRole('button', { name: 'Hoi', exact: true }).click();
    await page.getByRole('button', { name: 'Add 1 sticker', exact: true }).click();
    await expect(page).toHaveURL(/\/library$/);
    await expect.poll(async () => (await app.library()).Stickers.some(sticker => sticker.Name === 'Hoi'), { timeout: 30_000 }).toBe(true);
});
