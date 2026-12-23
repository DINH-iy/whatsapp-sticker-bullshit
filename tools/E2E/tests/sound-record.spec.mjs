import { test, expect } from '../fixtures.mjs';
import { soundPack } from '../sounds.mjs';

const sticker = async (app, name) => (await app.library()).Stickers.find(item => item.Name === name);

/** A browser microphone that plays a tone, with the permission state and answer the test chooses. */
async function fakeMicrophone(page, { state = 'prompt', answer = 'allow' } = {}) {
    await page.addInitScript(({ state, answer }) => {
        const query = navigator.permissions.query.bind(navigator.permissions);
        navigator.permissions.query = descriptor => descriptor?.name === 'microphone' ? Promise.resolve({ state }) : query(descriptor);
        navigator.mediaDevices.getUserMedia = async () => {
            if (answer !== 'allow') throw new DOMException('No microphone for you', 'NotAllowedError');
            const context = new AudioContext(), tone = context.createOscillator(), output = context.createMediaStreamDestination();
            tone.frequency.value = 330; tone.connect(output); tone.start();
            window.__microphoneOpen = (window.__microphoneOpen ?? 0) + 1;
            const stream = output.stream;
            stream.getTracks().forEach(track => { const stop = track.stop.bind(track); track.stop = () => { window.__microphoneOpen--; stop(); context.close(); }; });
            return stream;
        };
    }, { state, answer });
}

async function openEditor(page, app, packId) {
    await page.goto(`${app.url}/packs/${packId}`);
    await page.getByRole('button', { name: 'Quiet', exact: true }).click();
    await page.getByRole('link', { name: 'Add a sound to Quiet', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Add sound', exact: true })).toBeVisible();
}

test('recording asks first, stops by itself at 5 seconds, can be saved to my sounds and is kept on the sticker', async ({ page, app }) => {
    await fakeMicrophone(page);
    const packId = await soundPack(page, app);
    await openEditor(page, app, packId);
    await page.getByRole('button', { name: 'Record', exact: true }).click();
    await page.getByRole('button', { name: 'Start recording', exact: true }).click();

    const ask = page.getByRole('dialog', { name: 'Can we use the microphone?', exact: true });
    await expect(ask).toContainText('The recording stays on this phone.');
    await ask.getByRole('button', { name: 'Allow microphone', exact: true }).click();
    await expect(ask).toBeHidden();
    await expect(page.getByRole('button', { name: 'Stop recording', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Use this sound', exact: true })).toBeDisabled();
    await expect(page.locator('.sound-record-label')).toHaveText(/^[1-4]\.\d s$/, { timeout: 4000 });

    // Nobody taps stop: it ends at 5 seconds and the microphone is let go.
    await expect(page.getByRole('button', { name: 'Record again', exact: true })).toBeVisible({ timeout: 9000 });
    expect(await page.evaluate(() => window.__microphoneOpen)).toBe(0);
    const trim = page.getByRole('region', { name: 'Trim sound', exact: true });
    await expect(trim).toContainText('Your recording');
    await expect(trim).toContainText(/[45]\.\d s of 5 s max/);
    await expect(page.locator('.sound-record-label')).toHaveText('Tap to record again');

    await page.getByRole('button', { name: 'Save to my sounds', exact: true }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Saved to my sounds' })).toBeVisible();
    await expect.poll(async () => (await app.library()).Sounds?.length ?? 0).toBe(1);
    expect((await app.library()).Sounds[0]).toMatchObject({ Name: 'Your recording', BundledId: null });

    await page.getByRole('button', { name: 'Use this sound', exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/packs/${packId}$`));
    await expect.poll(async () => (await sticker(app, 'Quiet'))?.SoundEdit?.Source).toBe('recording');
    const saved = await sticker(app, 'Quiet');
    expect(saved.SoundName).toBe('Your recording');
    expect(saved.SoundSourceFileName).toMatch(/\.sound-source\.wav$/);

    await page.getByRole('button', { name: 'Quiet, play sound', exact: true }).click();
    await page.getByRole('link', { name: 'Change the sound of Quiet', exact: true }).click();
    await expect(page.getByRole('button', { name: 'Record', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByRole('button', { name: 'Record again', exact: true })).toBeVisible();
    await expect(page.getByRole('region', { name: 'Trim sound', exact: true })).toContainText('Your recording');
});

test('a tapped stop keeps what was heard, and the meme sound library opens the Record tab', async ({ page, app }) => {
    await fakeMicrophone(page, { state: 'granted' });
    const packId = await soundPack(page, app);
    await openEditor(page, app, packId);
    await page.getByRole('link', { name: /^All \d+ meme sounds$/ }).click();
    await page.getByRole('link', { name: /^Record it/ }).click();
    await expect(page.getByRole('button', { name: 'Record', exact: true })).toHaveAttribute('aria-pressed', 'true');

    // Already allowed: no question, recording starts at once.
    await page.getByRole('button', { name: 'Start recording', exact: true }).click();
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await expect(page.locator('.sound-record-label')).toHaveText(/^[1-4]\.\d s$/, { timeout: 4000 });
    await page.getByRole('button', { name: 'Stop recording', exact: true }).click();
    const trim = page.getByRole('region', { name: 'Trim sound', exact: true });
    await expect(trim).toContainText(/[1-4]\.\d s of 5 s max/);
    expect(await page.evaluate(() => window.__microphoneOpen)).toBe(0);
});

test('a microphone that was refused explains what to do and offers a ready-made sound instead', async ({ page, app }) => {
    await fakeMicrophone(page, { state: 'prompt', answer: 'deny' });
    const packId = await soundPack(page, app);
    await openEditor(page, app, packId);
    await page.getByRole('button', { name: 'Record', exact: true }).click();
    await page.getByRole('button', { name: 'Start recording', exact: true }).click();
    await page.getByRole('dialog', { name: 'Can we use the microphone?', exact: true }).getByRole('button', { name: 'Allow microphone', exact: true }).click();

    // The browser said no: this host cannot open settings, so it only explains and offers a sound.
    const blocked = page.getByRole('dialog', { name: 'Microphone is off', exact: true });
    await expect(blocked).toContainText('browser’s site settings');
    await expect(blocked.getByRole('button', { name: 'Open phone settings' })).toHaveCount(0);
    await blocked.getByRole('button', { name: 'Pick a sound', exact: true }).click();
    await expect(blocked).toBeHidden();
    await expect(page.getByRole('button', { name: 'Sounds', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByRole('group', { name: 'Meme sounds', exact: true })).toBeVisible();
});
