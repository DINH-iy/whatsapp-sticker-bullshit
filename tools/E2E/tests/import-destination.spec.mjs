import { test, expect, openLibrary, openAddSheet, importImage, waitReady } from '../fixtures.mjs';
import { png, noisyGif } from '../media.mjs';
import { writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

test('device imports use the open pack and offer a destination only in My Library', async ({ page, app }) => {
    const packId = randomUUID();
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify({ Stickers: [], Packs: [{ Id: packId, Name: 'Import destination', Publisher: 'Fixture', StickerIds: [] }], Folders: [] }));
    await page.goto(`${app.url}/packs/${packId}`);
    await expectImportsTarget(page, packId, 'Import destination');
    await page.getByRole('button', { name: 'Add stickers', exact: true }).click();
    await page.getByLabel('Choose image files', { exact: true }).filter({ visible: true }).setInputFiles({ name: 'In pack.png', mimeType: 'image/png', buffer: png() });
    const dialog = page.getByRole('dialog', { name: 'Check your files', exact: true });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByRole('combobox', { name: 'Goes in', exact: true })).toHaveCount(0);
    await dialog.getByRole('button', { name: 'Add 1 files', exact: true }).click();
    await expect.poll(async () => (await app.library()).Packs[0].StickerIds.length).toBe(1);
    await waitReady(page, app, 'In pack');
    await openLibrary(page, app);
    await openAddSheet(page);
    await page.getByLabel('Choose image files', { exact: true }).filter({ visible: true }).setInputFiles({ name: 'Chosen pack.png', mimeType: 'image/png', buffer: png() });
    await dialog.getByRole('combobox', { name: 'Goes in', exact: true }).selectOption(packId);
    await dialog.getByRole('button', { name: 'Add 1 files', exact: true }).click();
    await expect.poll(async () => (await app.library()).Packs[0].StickerIds.length).toBe(2);
});

test('only the processing list row grows to contain its buttons', async ({ page, app }, testInfo) => {
    await openLibrary(page, app);
    await importImage(page, app, { name: 'Ready.png', buffer: png() });
    await waitReady(page, app, 'Ready');
    await page.getByRole('switch', { name: 'List view', exact: true }).click();
    await expect(page.locator('.image-grid')).toHaveClass(/library-list-view/);
    const ready = page.locator('.image-card').filter({ has: page.locator('strong', { hasText: 'Ready' }) });
    const height = (await ready.boundingBox()).height;
    await importImage(page, app, { name: 'Processing.gif', mimeType: 'image/gif', buffer: noisyGif() });
    const row = page.locator('.image-card-processing');
    await expect(row).toHaveCount(1);
    await expect(row.getByRole('button', { name: 'Stop processing', exact: true })).toBeVisible();
    const bounds = await row.evaluate(element => {
        const rect = element.getBoundingClientRect();
        return { height: rect.height, contained: [...element.querySelectorAll('.processing-actions button')].every(button => {
            const b = button.getBoundingClientRect();
            return b.top >= rect.top && b.bottom <= rect.bottom && b.left >= rect.left && b.right <= rect.right;
        }) };
    });
    expect(bounds.contained).toBe(true);
    expect(bounds.height).toBeGreaterThan(height);
    expect((await ready.boundingBox()).height).toBeCloseTo(height, 0);
    await testInfo.attach('processing-list-row', { body: await page.screenshot(), contentType: 'image/png' });
    await row.getByRole('button', { name: 'Stop processing', exact: true }).click();
    await expect(page.locator('.image-card-processing')).toHaveCount(0);
});

test('GIF search imports straight into the open pack without a pack picker', async ({ page, app }) => {
    const packId = randomUUID();
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify({ Stickers: [], Packs: [{ Id: packId, Name: 'GIF destination', Publisher: 'Fixture', StickerIds: [] }], Folders: [] }));
    await page.addInitScript(() => localStorage.setItem('stickers.klipyApiKey', 'fixture-key'));
    const source = 'https://static.klipy.com/destination.gif';
    await page.route('https://api.klipy.com/**', route => route.fulfill({ json: {
        result: true, data: { data: [{ slug: 'destination', title: 'Destination GIF', file: { hd: { gif: { url: source, size: 42 } } } }], has_next: false }
    } }));
    await page.route(source, route => route.fulfill({ contentType: 'image/gif', body: Buffer.from('R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7', 'base64') }));
    await page.goto(`${app.url}/packs/${packId}`);
    await expectImportsTarget(page, packId, 'GIF destination');
    await page.getByRole('button', { name: 'Add stickers', exact: true }).click();
    await page.getByRole('button', { name: /^GIF search/ }).click();
    for (const count of [1, 2]) {
        if (count === 2) await page.goto(`${app.url}/gifs?pack=${packId}`);
        await page.getByRole('textbox', { name: 'Search KLIPY GIFs', exact: true }).fill('cat');
        await page.getByRole('button', { name: 'Search', exact: true }).click();
        await page.getByRole('button', { name: 'Import Destination GIF', exact: true }).click();
        await page.getByRole('button', { name: 'Add GIF', exact: true }).click();
        await expect.poll(async () => (await app.library()).Packs[0].StickerIds.length).toBe(count);
        const library = await app.library();
        expect(new Set(library.Packs[0].StickerIds)).toEqual(new Set(library.Stickers.map(image => image.Id)));
        await expect(page.getByRole('dialog', { name: 'Add imported GIF to a pack?', exact: true })).toHaveCount(0);
    }
});

// Imports moved from the old menu to the + sheet; each one must still target the open pack.
async function expectImportsTarget(page, packId, packName) {
    await page.getByRole('link', { name: /^(Add a sticker|New sticker)$/ }).filter({ visible: true }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}\\?add=1$`));
    const sheet = page.getByRole('dialog', { name: 'New sticker', exact: true });
    await expect(sheet).toBeVisible();
    await expect(sheet).toContainText(`Goes in ${packName}`);
    for (const [name, route] of [['Pinterest', 'pinterest'], ['Imgur', 'imgur'], ['Discord favourites', 'discord']]) {
        await expect(sheet.getByRole('link', { name: new RegExp(`^${name}`) })).toHaveAttribute('href', `${route}?pack=${packId}`);
    }
    await expect(sheet.getByRole('button', { name: /^GIF search/ })).toBeVisible();
    await sheet.getByRole('button', { name: 'Close', exact: true }).click();
    await expect(sheet).toBeHidden();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}$`));
}

test('Change in the add sheet moves imports to another pack or the library', async ({ page, app }) => {
    const first = randomUUID(), second = randomUUID();
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify({ Stickers: [], Packs: [
        { Id: first, Name: 'First destination', Publisher: 'Fixture', StickerIds: [] },
        { Id: second, Name: 'Second destination', Publisher: 'Fixture', StickerIds: [] }], Folders: [] }));
    await page.goto(`${app.url}/packs/${first}?add=1`);
    const sheet = page.getByRole('dialog', { name: 'New sticker', exact: true });
    await expect(sheet).toContainText('Goes in First destination');
    await sheet.getByRole('button', { name: 'Change', exact: true }).click();
    const choices = sheet.getByRole('group', { name: 'Where new stickers go', exact: true });
    await expect(choices.getByRole('button', { name: /^First destination/ })).toHaveCount(0);
    await choices.getByRole('button', { name: /^Second destination/ }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${second}\\?add=1$`));
    await expect(sheet).toContainText('Goes in Second destination');
    await sheet.getByLabel('Choose image files', { exact: true }).setInputFiles({ name: 'Moved.png', mimeType: 'image/png', buffer: png() });
    const review = page.getByRole('dialog', { name: 'Check your files', exact: true });
    await review.getByRole('button', { name: 'Add 1 files', exact: true }).click();
    await expect.poll(async () => (await app.library()).Packs.find(pack => pack.Id === second).StickerIds.length).toBe(1);
    expect((await app.library()).Packs.find(pack => pack.Id === first).StickerIds).toHaveLength(0);
    await page.goto(`${app.url}/packs/${first}?add=1`);
    await sheet.getByRole('button', { name: 'Change', exact: true }).click();
    await sheet.getByRole('group', { name: 'Where new stickers go', exact: true }).getByRole('button', { name: /^Your library/ }).click();
    await expect(page).toHaveURL(/\/library\?add=1$/);
    await expect(sheet).toContainText('Goes in your library');
});

test('the back arrow on an import page returns to where you came from', async ({ page, app }) => {
    for (const route of ['imgur', 'discord', 'pinterest', 'gifs']) {
        await page.goto(`${app.url}/library`);
        await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
        await page.evaluate(route => { history.pushState(null, '', '/' + route); dispatchEvent(new PopStateEvent('popstate')); }, route);
        await expect(page).toHaveURL(new RegExp(`/${route}$`));
        await page.getByRole('button', { name: 'Back', exact: true }).first().click();
        await expect(page).toHaveURL(/\/library$/);
    }
});
