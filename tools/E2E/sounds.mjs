import { expect, openLibrary, importImage, waitReady } from './fixtures.mjs';
import { png } from './media.mjs';
import { writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

// A mono 16-bit WAV, the format the app stores sticker sounds in.
export function wav(ms, frequency = 440) {
    const samples = Math.round(44100 * ms / 1000), bytes = Buffer.alloc(44 + samples * 2);
    bytes.write('RIFF', 0); bytes.writeUInt32LE(36 + samples * 2, 4); bytes.write('WAVE', 8);
    bytes.write('fmt ', 12); bytes.writeUInt32LE(16, 16); bytes.writeUInt16LE(1, 20); bytes.writeUInt16LE(1, 22);
    bytes.writeUInt32LE(44100, 24); bytes.writeUInt32LE(88200, 28); bytes.writeUInt16LE(2, 32); bytes.writeUInt16LE(16, 34);
    bytes.write('data', 36); bytes.writeUInt32LE(samples * 2, 40);
    for (let i = 0; i < samples; i++) bytes.writeInt16LE(Math.round(Math.sin(i * frequency * 2 * Math.PI / 44100) * 6000), 44 + i * 2);
    return bytes;
}

// Counts sounds that start, and sounds stopped early (stop() without a time), without hearing anything.
export async function watchAudio(page) {
    await page.addInitScript(() => {
        const audio = window.__audio = { starts: 0, stopped: 0, loop: null };
        const { start, stop } = AudioBufferSourceNode.prototype;
        AudioBufferSourceNode.prototype.start = function (...args) { if (!(this.context instanceof OfflineAudioContext)) audio.starts++; audio.loop = this.loop; return start.apply(this, args); };
        AudioBufferSourceNode.prototype.stop = function (...args) { if (args.length === 0) audio.stopped++; return stop.apply(this, args); };
    });
}
export const audio = page => page.evaluate(() => ({ ...window.__audio }));

/** Two ready stickers in one pack; "Loud" gets a sound written beside it the way the app stores one. */
export async function soundPack(page, app) {
    await openLibrary(page, app);
    await importImage(page, app, { name: 'Loud.png', buffer: png() });
    await waitReady(page, app, 'Loud');
    await importImage(page, app, { name: 'Quiet.png', buffer: png(512, 512, { x: 64, y: 64, width: 300, height: 120 }) });
    await waitReady(page, app, 'Quiet');
    const library = await app.library();
    const file = randomUUID().replaceAll('-', '') + '.sound.wav';
    await writeFile(path.join(app.data, 'media', file), wav(450));
    Object.assign(library.Stickers.find(sticker => sticker.Name === 'Loud'), { SoundFileName: file, SoundDurationMs: 450, SoundName: 'Beep' });
    const id = randomUUID();
    library.Packs.push({ Id: id, Name: 'Loud pack', Publisher: 'E2E', StickerIds: library.Stickers.map(sticker => sticker.Id) });
    await writeFile(path.join(app.data, 'library.json'), JSON.stringify(library));
    return id;
}


/** A real WebM video with a moving picture and a tone, made by the browser itself (no fixture files or ffmpeg). */
export async function videoWithSound(page, ms = 1500, withSound = true) {
    const bytes = await page.evaluate(async ([ms, withSound]) => {
        const canvas = Object.assign(document.createElement('canvas'), { width: 160, height: 120 }), context = canvas.getContext('2d');
        const audio = new AudioContext(), tone = audio.createOscillator(), output = audio.createMediaStreamDestination();
        tone.frequency.value = 520; tone.connect(output); tone.start();
        const stream = new MediaStream([...canvas.captureStream(30).getVideoTracks(), ...(withSound ? output.stream.getAudioTracks() : [])]);
        const recorder = new MediaRecorder(stream, { mimeType: withSound ? 'video/webm;codecs=vp8,opus' : 'video/webm;codecs=vp8' }), chunks = [];
        recorder.ondataavailable = event => event.data.size && chunks.push(event.data);
        const done = new Promise(resolve => recorder.onstop = resolve);
        let frame = 0; const draw = setInterval(() => { context.fillStyle = `hsl(${frame++ * 12} 70% 60%)`; context.fillRect(0, 0, 160, 120); }, 33);
        recorder.start(); await new Promise(resolve => setTimeout(resolve, ms)); recorder.stop(); await done;
        clearInterval(draw); tone.stop(); await audio.close();
        return [...new Uint8Array(await new Blob(chunks).arrayBuffer())];
    }, [ms, withSound]);
    return Buffer.from(bytes);
}

/** Puts a video in the shared-video inbox, as the Android share sheet or the iOS share extension would. */
export async function shareVideo(app, bytes, name) {
    const folder = path.join(app.data, 'VideoInbox'), stem = path.join(folder, `${String(Date.now() * 10000).padStart(19, '0')}-${randomUUID().replaceAll('-', '')}`);
    const { mkdir } = await import('node:fs/promises');
    await mkdir(folder, { recursive: true });
    await writeFile(stem + '.name', name);
    await writeFile(stem + '.video', bytes);
    return folder;
}
