import { test, expect, openLibrary, importImage, waitReady } from '../fixtures.mjs';
import { png } from '../media.mjs';
import { writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

/** Sort and filters share one sheet: open it from the toolbar, close it with its Show / Done button. */
async function openSheet(page, label) {
    await page.getByRole('button', { name: label, exact: true }).click();
    const sheet = page.getByRole('dialog', { name: 'Sort and filter', exact: true });
    await expect(sheet).toBeVisible();
    return sheet;
}
async function closeSheet(page) {
    const sheet = page.getByRole('dialog', { name: 'Sort and filter', exact: true });
    await sheet.getByRole('button', { name: /^(Show \d+|Done)$/ }).click();
    await expect(sheet).toHaveCount(0);
}
const chip = (scope, group, name) => scope.getByRole('group', { name: group, exact: true }).getByRole('button', { name, exact: true });
async function saved(page, scope, key, value) {
    await expect.poll(() => page.evaluate(([scope, key]) => JSON.parse(localStorage.getItem('stickers.browse.' + scope) || '{}')[key], [scope, key])).toBe(value);
}
async function reopen(page, url) { await page.goto(url); }

test('sort and filters survive reopening independently for packs, library and pack stickers; reset persists', async ({ page, app }) => {
    await openLibrary(page, app);
    const name = await importImage(page, app, { buffer: png() }); await waitReady(page, app, name);
    const library = await app.library(), packId = randomUUID(), folderId = randomUUID();
    library.Folders = [{ Id: folderId, Name: 'Remembered folder' }];
    library.Stickers[0].FolderId = folderId;
    library.Packs = [{ Id: packId, Name: 'Remembered pack', Publisher: 'Fixture', StickerIds: [library.Stickers[0].Id] }];
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify(library));
    await page.reload();
    await chip(page, 'Type', 'Still').click();
    let sheet = await openSheet(page, 'Sort and filter stickers');
    await sheet.getByRole('combobox', { name: 'Sort images', exact: true }).selectOption('oldest');
    await sheet.locator('summary').filter({ hasText: 'File format and size' }).click();
    await sheet.getByRole('combobox', { name: 'Filter image format', exact: true }).selectOption('webp');
    await sheet.getByRole('combobox', { name: 'Folder', exact: true }).selectOption(folderId);
    await closeSheet(page);
    await saved(page, 'library', 'folder', folderId);
    await reopen(page, app.url + '/library');
    await expect(page.getByRole('button', { name: 'Stop showing only Remembered folder', exact: true })).toBeVisible();
    await expect(chip(page, 'Type', 'Still')).toHaveAttribute('aria-pressed', 'true');
    sheet = await openSheet(page, 'Sort and filter stickers');
    await expect(sheet.getByRole('combobox', { name: 'Folder', exact: true })).toHaveValue(folderId);
    await expect(sheet.getByRole('combobox', { name: 'Sort images', exact: true })).toHaveValue('oldest');
    await sheet.locator('summary').filter({ hasText: 'File format and size' }).click();
    await expect(sheet.getByRole('combobox', { name: 'Filter image format', exact: true })).toHaveValue('webp');
    await closeSheet(page);

    await page.goto(app.url + '/');
    sheet = await openSheet(page, 'Sort and filter packs');
    await sheet.getByRole('combobox', { name: 'Sort packs', exact: true }).selectOption('newest');
    await sheet.getByRole('combobox', { name: 'Visibility', exact: true }).selectOption('private');
    await sheet.getByRole('combobox', { name: 'Filter pack type', exact: true }).selectOption('still');
    await closeSheet(page);
    await saved(page, 'packs', 'visibility', 'private');
    await reopen(page, app.url + '/');
    sheet = await openSheet(page, 'Sort and filter packs');
    await expect(sheet.getByRole('combobox', { name: 'Sort packs', exact: true })).toHaveValue('newest');
    await expect(sheet.getByRole('combobox', { name: 'Visibility', exact: true })).toHaveValue('private');
    await expect(sheet.getByRole('combobox', { name: 'Filter pack type', exact: true })).toHaveValue('still');
    await closeSheet(page);

    await page.goto(`${app.url}/packs/${packId}`);
    sheet = await openSheet(page, 'Sort and filter stickers');
    await sheet.getByRole('combobox', { name: 'Sort images', exact: true }).selectOption('newest');
    await chip(sheet, 'Favourites', 'Not favourites').click();
    await closeSheet(page);
    await saved(page, 'pack-stickers', 'favorites', 'no');
    await reopen(page, `${app.url}/packs/${packId}`);
    sheet = await openSheet(page, 'Sort and filter stickers');
    await expect(sheet.getByRole('combobox', { name: 'Sort images', exact: true })).toHaveValue('newest');
    await expect(chip(sheet, 'Favourites', 'Not favourites')).toHaveAttribute('aria-pressed', 'true');
    await expect(chip(sheet, 'Type', 'All')).toHaveAttribute('aria-pressed', 'true');
    await closeSheet(page);

    await page.goto(app.url + '/library');
    await expect(chip(page, 'Type', 'Still')).toHaveAttribute('aria-pressed', 'true');
    sheet = await openSheet(page, 'Sort and filter stickers');
    await sheet.getByRole('button', { name: 'Reset', exact: true }).click();
    await saved(page, 'library', 'type', 'all');
    await closeSheet(page);
    await reopen(page, app.url + '/library');
    await expect(chip(page, 'Type', 'All')).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByRole('button', { name: /^Stop showing only/ })).toHaveCount(0);
    sheet = await openSheet(page, 'Sort and filter stickers');
    await expect(sheet.getByRole('combobox', { name: 'Folder', exact: true })).toHaveValue('all');
    await closeSheet(page);
    // An old folder filter must not leave a reopened library looking empty.
    await page.evaluate(folder => localStorage.setItem('stickers.browse.library', JSON.stringify({ folder, sort: 'obsolete-sort' })), randomUUID());
    await reopen(page, app.url + '/library');
    await saved(page, 'library', 'folder', 'all');
    sheet = await openSheet(page, 'Sort and filter stickers');
    await expect(sheet.getByRole('combobox', { name: 'Folder', exact: true })).toHaveValue('all');
    await expect(sheet.getByRole('combobox', { name: 'Sort images', exact: true })).toHaveValue('default');
});
