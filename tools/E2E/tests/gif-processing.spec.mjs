import { test, expect, openLibrary, importImage, waitReady, clickEdit } from '../fixtures.mjs';
import { noisyGif, movingGif } from '../media.mjs';

async function watchProgress(page) {
    await page.evaluate(() => {
        window.e2eProgress = [];
        window.e2eProgressObserver = new MutationObserver(() => {
            const meter = document.querySelector('.sticker-processing-overlay progress');
            if (!meter) return;
            const detail = meter.parentElement.textContent;
            const percent = Number(meter.getAttribute('value'));
            const key = percent + ':' + detail;
            if (window.e2eProgress.at(-1)?.key !== key) window.e2eProgress.push({ key, percent, detail, stage: meter.dataset.stage, encodedFrames: Number(meter.dataset.encodedFrames), skippedAttempts: Number(meter.dataset.skippedAttempts) });
        });
        window.e2eProgressObserver.observe(document.body, { subtree: true, childList: true, characterData: true, attributes: true });
    });
}
for (const fallback of [false, true]) {
    test(`oversized GIF compresses without trimming and publishes real progress (${fallback ? 'main-thread fallback' : 'worker'})`, async ({ page, app }, testInfo) => {
        if (fallback) await page.addInitScript(() => { Object.defineProperty(window, 'OffscreenCanvas', { value: undefined, configurable: true }); });
        await openLibrary(page, app); await watchProgress(page);
        const name = await importImage(page, app, { name: 'Noisy.gif', mimeType: 'image/gif', buffer: noisyGif() });
        await waitReady(page, app, name);
        const image = (await app.library()).Stickers[0];
        expect(image.Animated).toBe(true); expect(image.DurationMs).toBe(960);
        expect(image.Bytes).toBeLessThanOrEqual(500 * 1024);
        expect(image.MinimumFrameMs).toBe(80);
        expect((await app.bytes(image.OriginalFileName)).subarray(0, 6).toString()).toMatch(/^GIF8[79]a$/);
        const samples = await page.evaluate(() => { window.e2eProgressObserver.disconnect(); return window.e2eProgress; });
        await testInfo.attach('gif-progress', { body: Buffer.from(JSON.stringify({ image, samples }, null, 2)), contentType: 'application/json' });
        expect(samples.some(sample => sample.percent > 0 && sample.percent < 100), 'intermediate progress reaches the rendered library card').toBe(true);
        expect(samples.some(sample => sample.stage === 'sampling')).toBe(true);
        expect(Math.max(...samples.map(sample => sample.encodedFrames))).toBeLessThanOrEqual(36);
        expect(samples.some(sample => sample.skippedAttempts >= 1)).toBe(true);
        expect(samples.every(sample => sample.percent >= 0 && sample.percent <= 100)).toBe(true);
        expect(samples.some(sample => /Encoding frames.*compression setting [5-8]\/8/.test(sample.detail)), 'detail-reduction retries reach the rendered UI').toBe(true);
        await page.reload();
        await expect(page.locator('.image-card')).toHaveCount(1);
        await expect(page.locator('.sticker-processing-overlay')).toHaveCount(0);
        expect((await app.library()).Stickers[0].DurationMs).toBe(960);
    });
}

test('stopping GIF preparation keeps its source and can resume to completion', async ({ page, app }, testInfo) => {
    await openLibrary(page, app);
    await importImage(page, app, { name: 'Stopped.gif', mimeType: 'image/gif', buffer: noisyGif() });
    const tile = page.locator('.sticker-processing-tile');
    await expect(tile.locator('progress')).toBeVisible();
    // The tile's progress stays inside its own card: nothing spills over the header or the stickers below.
    const layout = await tile.evaluate(element => {
        const card = element.closest('.image-card').getBoundingClientRect();
        const parts = [element, ...element.querySelectorAll(':scope > :not(.visually-hidden)')].map(part => part.getBoundingClientRect());
        return { width: card.width, contained: parts.every(part => part.left >= card.left - 1 && part.right <= card.right + 1 && part.top >= card.top - 1 && part.bottom <= card.bottom + 1) };
    });
    expect(layout.contained, JSON.stringify(layout)).toBe(true);
    await testInfo.attach('processing-tile', { body: await page.screenshot({ path: testInfo.outputPath('tile.png') }), contentType: 'image/png' });
    await tile.click();
    const sheet = page.getByRole('dialog', { name: 'Stopped', exact: true });
    const stop = sheet.getByRole('button', { name: 'Stop processing', exact: true });
    await expect(stop).toBeVisible();
    await page.screenshot({ path: testInfo.outputPath('sheet.png') });
    await stop.click();
    await expect(sheet.getByRole('button', { name: 'Resume processing', exact: true })).toBeVisible();
    const stopped = (await app.library()).Stickers[0];
    expect(stopped.MimeType).toBe('image/gif'); expect((await app.bytes(stopped.FileName)).length).toBeGreaterThan(0);
    await sheet.getByRole('button', { name: 'Resume processing', exact: true }).click();
    await sheet.getByRole('button', { name: 'Close sticker details', exact: true }).click();
    await waitReady(page, app, 'Stopped');
    expect((await app.library()).Stickers[0].DurationMs).toBe(960);
});

test('animated meme copy retains the full animation and editable source on reopen', async ({ page, app }) => {
    await openLibrary(page, app);
    await importImage(page, app, { name: 'Animated-template.gif', mimeType: 'image/gif', buffer: movingGif() });
    await waitReady(page, app, 'Animated-template');
    const original = (await app.library()).Stickers[0];
    await clickEdit(page, 'Animated-template');
    const editor = page.getByRole('dialog', { name: /Edit (GIF|animated image)/ });
    await editor.getByRole('button', { name: 'Layers', exact: true }).click();
    await editor.getByRole('button', { name: 'Add meme template', exact: true }).click();
        await page.getByRole('dialog', { name: 'Meme text position', exact: true }).getByRole('button', { name: 'Above and below', exact: true }).click();
    const layers = page.getByRole('dialog', { name: 'Layer editor', exact: true });
    await expect(layers.getByText('Layers (5) · top is front', { exact: true })).toBeVisible();
    await layers.getByRole('button', { name: 'Save a copy', exact: true }).click();
    await expect(layers).not.toBeVisible({ timeout: 120_000 });
    const saved = (await app.library()).Stickers.find(image => image.Id !== original.Id), document = await app.document(saved);
    expect(saved.Animated).toBe(true); expect(saved.DurationMs).toBe(160); expect(saved.Bytes).toBeLessThanOrEqual(500 * 1024);
    expect(document.Layers[0].GifSource).toMatch(/^data:image\/webp;base64,/);
    await page.reload();
    await clickEdit(page, 'Animated-template');
    await expect(page.getByRole('dialog', { name: 'Layer editor', exact: true }).getByText('Layers (5) · top is front', { exact: true })).toBeVisible();
});
