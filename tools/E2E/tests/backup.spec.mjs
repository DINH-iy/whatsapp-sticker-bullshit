import { test, expect, openLibrary, importImage, waitReady, assertNoOverflow } from '../fixtures.mjs';
import { png } from '../media.mjs';
import { readFile, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';

const download = async (page, click) => { const [file] = await Promise.all([page.waitForEvent('download'), click()]); return { name: file.suggestedFilename(), buffer: await readFile(await file.path()) }; };

test('an exported pack ZIP imports again, and a full backup restores everything on an empty app', async ({ page, app }) => {
    await openLibrary(page, app);
    const name = await importImage(page, app, { buffer: png() }); await waitReady(page, app, name);
    // Give the library a pack through the store file: the pack dialogs have their own tests.
    const library = await app.library(), packId = '11111111-2222-4333-8444-555555555555';
    library.Packs.push({ Id: packId, Name: 'Holiday', Publisher: 'E2E', Version: 'v1', StickerIds: [library.Stickers[0].Id] });
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify(library));
    await page.goto(app.url + '/');

    await page.getByRole('button', { name: 'Pack options for Holiday', exact: true }).click();
    await page.getByRole('button', { name: 'Share or export', exact: true }).click();
    await page.getByRole('dialog', { name: 'Share pack', exact: true }).getByRole('radio', { name: 'Editable backup', exact: true }).check();
    const pack = await download(page, () => page.getByRole('button', { name: 'Export pack file' }).click());
    expect(pack.name).toBe('Holiday.stickerpack.zip');
    await page.goto(app.url + '/');
    await page.getByLabel('Import pack file', { exact: true }).setInputFiles({ name: pack.name, mimeType: 'application/zip', buffer: pack.buffer });
    await expect.poll(async () => (await app.library()).Packs.length).toBe(2);

    await page.evaluate(() => {
        localStorage.setItem('stickers.theme', 'dark');
        localStorage.setItem('stickers.klipyApiKey', 'secret-key');
    });
    await page.goto(app.url + '/');
    await page.getByRole('link', { name: 'Export all', exact: true }).click();
    const section = page.locator('#backup');
    await expect(section.getByRole('button', { name: 'Export backup', exact: true })).toBeVisible();
    await section.scrollIntoViewIfNeeded();
    await assertNoOverflow(page, section);
    await section.screenshot({ path: `test-results/backup-${page.viewportSize().width < 650 ? 'mobile' : 'desktop'}.png` });
    const backup = await download(page, () => section.getByRole('button', { name: 'Export backup', exact: true }).click());
    expect(backup.name).toMatch(/^stik-er-in-backup-.*\.zip$/);
    expect(backup.buffer.includes('secret-key')).toBe(false);
    await expect(section.getByText('Backup ready: 2 packs and 2 stickers.')).toBeVisible();
    const before = await app.library();

    // The new phone: no library, no profile name, no preferences.
    await rm(path.join(app.data, 'library.json'));
    await writeFile(path.join(app.data, 'profile.json'), JSON.stringify({ SetupComplete: true, Username: '', FirstName: '' }));
    await page.evaluate(() => { localStorage.removeItem('stickers.theme'); localStorage.removeItem('stickers.klipyApiKey'); });
    await page.goto(app.url + '/');
    await page.getByRole('link', { name: 'Restore a backup', exact: true }).click();
    await section.getByLabel('Choose backup file', { exact: true }).setInputFiles({ name: backup.name, mimeType: 'application/zip', buffer: backup.buffer });
    await expect(section.getByText('2 packs and 2 stickers')).toBeVisible();
    await section.screenshot({ path: `test-results/restore-${page.viewportSize().width < 650 ? 'mobile' : 'desktop'}.png` });
    await section.getByRole('button', { name: 'Restore backup', exact: true }).click();
    await expect(section.getByText('Added 2 packs and 2 stickers.')).toBeVisible();
    const after = await app.library();
    expect(after.Packs.map(pack => [pack.Id, pack.Name, pack.StickerIds])).toEqual(before.Packs.map(pack => [pack.Id, pack.Name, pack.StickerIds]));
    expect(JSON.parse(await readFile(path.join(app.data, 'profile.json'), 'utf8')).Username).toBe('E2E');
    await section.getByRole('button', { name: 'Reload app', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'My packs', exact: true })).toBeVisible();
    await expect(page.locator('.pack-card')).toHaveCount(2);
    expect(await page.evaluate(() => [localStorage.getItem('stickers.theme'), localStorage.getItem('stickers.klipyApiKey')])).toEqual(['dark', null]);
    await page.screenshot({ path: `test-results/packs-header-${page.viewportSize().width < 650 ? 'mobile' : 'desktop'}.png` });
});

test('a full backup chosen as a pack explains where to restore it, and a wrong file changes nothing', async ({ page, app }) => {
    await page.goto(app.url + '/settings#backup');
    const section = page.locator('#backup');
    const backup = await download(page, () => section.getByRole('button', { name: 'Export backup', exact: true }).click());
    await section.getByLabel('Choose backup file', { exact: true }).setInputFiles({ name: 'photo.zip', mimeType: 'application/zip', buffer: png() });
    await expect(section.getByRole('alert')).toBeVisible();
    await page.goto(app.url + '/');
    await page.getByLabel('Import pack file', { exact: true }).setInputFiles({ name: backup.name, mimeType: 'application/zip', buffer: backup.buffer });
    await expect(page.getByRole('alert')).toContainText('Restore it in Settings → Backup & transfer.');
    expect((await app.library()).Packs).toHaveLength(0);
});
