// Sticker + sound -> video. The WebView prepares frames (drawn on a solid background, since MP4 has no
// transparency) and mono PCM; native code encodes them (Android MediaCodec, iOS AVAssetWriter). The browser
// can record the same data with MediaRecorder where it supports MP4.
import { openAnimation } from '../animation/animation-reader.js';

const SAMPLE_RATE = 44100, MAX_MS = 5000, SIZE = 512, MAX_FRAMES = 1000;
let lastRecording = null;

const canvasOf = (width, height) => {
    if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(width, height);
    const canvas = document.createElement('canvas'); canvas.width = width; canvas.height = height; return canvas;
};
const toBlob = canvas => canvas.convertToBlob ? canvas.convertToBlob({ type: 'image/png' }) : new Promise(resolve => canvas.toBlob(resolve, 'image/png'));

/** What this WebView or browser can do, for the spike report and to choose a path. */
export function probe() {
    const types = ['video/mp4;codecs=avc1.42E01E,mp4a.40.2', 'video/mp4', 'video/webm;codecs=vp9,opus', 'audio/mp4', 'audio/ogg;codecs=opus', 'audio/webm;codecs=opus'];
    const recorder = typeof MediaRecorder !== 'undefined';
    return {
        userAgent: navigator.userAgent,
        mediaRecorder: recorder,
        recorderTypes: recorder ? types.filter(type => MediaRecorder.isTypeSupported(type)) : [],
        webCodecsVideo: typeof VideoEncoder !== 'undefined',
        webCodecsAudio: typeof AudioEncoder !== 'undefined',
        getUserMedia: !!navigator.mediaDevices?.getUserMedia,
        captureStream: typeof HTMLCanvasElement !== 'undefined' && !!HTMLCanvasElement.prototype.captureStream,
    };
}

/** Draws every frame of a still or animated sticker on the background colour, fitted into 512 x 512. */
async function stickerFrames(source, background) {
    const canvas = canvasOf(SIZE, SIZE), context = canvas.getContext('2d');
    const draw = image => {
        context.fillStyle = background; context.fillRect(0, 0, SIZE, SIZE);
        const scale = Math.min(SIZE / image.width, SIZE / image.height, 1);
        const width = image.width * scale, height = image.height * scale;
        context.drawImage(image, (SIZE - width) / 2, (SIZE - height) / 2, width, height);
    };
    const frames = [];
    let reader = null;
    const start = source.indexOf(',') + 1;
    const animated = source.startsWith('data:image/gif') || (source.startsWith('data:image/webp') && atob(source.slice(start, start + 4000)).includes('ANMF'));
    if (animated) reader = await openAnimation(source);
    try {
        if (reader && reader.frameDurations.length > 1) {
            let time = 0;
            for (const duration of reader.frameDurations.slice(0, MAX_FRAMES)) {
                draw(reader.at(time)); time += duration;
                frames.push({ duration, bytes: new Uint8Array(await (await toBlob(canvas)).arrayBuffer()) });
            }
        } else {
            const image = reader ? reader.at(0) : await createImageBitmap(await (await fetch(source)).blob());
            draw(image);
            frames.push({ duration: 1000, bytes: new Uint8Array(await (await toBlob(canvas)).arrayBuffer()) });
            image.close?.();
        }
    } finally { reader?.dispose?.(); }
    return frames;
}

/** Decodes any supported audio and resamples it to mono 44.1 kHz 16-bit, at most 5 seconds. */
async function monoPcm(arrayBuffer) {
    const Context = window.AudioContext || window.webkitAudioContext;
    const decoder = new Context();
    let decoded;
    try { decoded = await decoder.decodeAudioData(arrayBuffer.slice(0)); }
    catch { throw new Error('This sound could not be read. Try an MP3, M4A, WAV or OGG file.'); }
    finally { decoder.close?.(); }
    const length = Math.max(1, Math.min(Math.ceil(decoded.duration * SAMPLE_RATE), SAMPLE_RATE * MAX_MS / 1000));
    const offline = new OfflineAudioContext(1, length, SAMPLE_RATE);
    const node = offline.createBufferSource(); node.buffer = decoded; node.connect(offline.destination); node.start();
    const rendered = (await offline.startRendering()).getChannelData(0);
    const samples = new Int16Array(rendered.length);
    for (let i = 0; i < rendered.length; i++) samples[i] = Math.max(-32768, Math.min(32767, Math.round(rendered[i] * 32767)));
    return samples;
}

async function soundBytes(sound) {
    if (sound?.recording) { if (!lastRecording) throw new Error('Record a sound first.'); return lastRecording.arrayBuffer(); }
    if (sound?.url) { const response = await fetch(sound.url); if (!response.ok) throw new Error('The sound file is missing.'); return response.arrayBuffer(); }
    if (sound?.dataUrl) return (await fetch(sound.dataUrl)).arrayBuffer();
    throw new Error('Choose a sound.');
}

function writeBundle(frames, samples) {
    const total = 20 + frames.reduce((sum, frame) => sum + 8 + frame.bytes.length, 0) + samples.length * 2;
    const bytes = new Uint8Array(total), view = new DataView(bytes.buffer);
    let offset = 0; const u32 = value => { view.setUint32(offset, value, true); offset += 4; };
    u32(0x56535453); u32(1); u32(SAMPLE_RATE); u32(samples.length); u32(frames.length);
    for (const frame of frames) { u32(frame.duration); u32(frame.bytes.length); bytes.set(frame.bytes, offset); offset += frame.bytes.length; }
    for (let i = 0; i < samples.length; i++, offset += 2) view.setInt16(offset, samples[i], true);
    return bytes;
}

function readBundle(bytes) {
    const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    let offset = 0; const u32 = () => { const value = view.getUint32(offset, true); offset += 4; return value; };
    if (u32() !== 0x56535453 || u32() !== 1) throw new Error('This is not sticker video data.');
    const sampleRate = u32(), sampleCount = u32(), frameCount = u32(), frames = [];
    for (let i = 0; i < frameCount; i++) { const duration = u32(), length = u32(); frames.push({ duration, bytes: bytes.subarray(offset, offset + length) }); offset += length; }
    const samples = new Int16Array(sampleCount);
    for (let i = 0; i < sampleCount; i++, offset += 2) samples[i] = view.getInt16(offset, true);
    return { sampleRate, frames, samples };
}

/** Sticker (data URL) + sound ({url} | {dataUrl} | {recording: true}) -> bundle bytes for native encoders. */
export async function prepare(stickerSource, sound, background = '#ffffff') {
    const [frames, samples] = await Promise.all([stickerFrames(stickerSource, background), soundBytes(sound).then(monoPcm)]);
    return writeBundle(frames, samples);
}

/** Bundle -> MP4 Blob with MediaRecorder, in real time. Throws when this browser cannot record MP4. */
export async function recordInBrowser(streamReference) {
    const mimeType = ['video/mp4;codecs=avc1.42E01E,mp4a.40.2', 'video/mp4'].find(type => typeof MediaRecorder !== 'undefined' && MediaRecorder.isTypeSupported(type));
    if (!mimeType) throw new Error('This browser cannot make MP4 videos. Use the Android or iPhone app to save a sticker with sound.');
    const bundle = readBundle(new Uint8Array(await streamReference.arrayBuffer()));
    const images = await Promise.all(bundle.frames.map(async frame => createImageBitmap(new Blob([frame.bytes], { type: 'image/png' }))));
    const soundMs = bundle.samples.length * 1000 / bundle.sampleRate;
    const animationMs = bundle.frames.reduce((sum, frame) => sum + frame.duration, 0);
    const duration = Math.min(MAX_MS, Math.max(500, soundMs, images.length > 1 ? animationMs : 0));
    const canvas = document.createElement('canvas'); canvas.width = SIZE; canvas.height = SIZE;
    const context = canvas.getContext('2d');
    const audio = new (window.AudioContext || window.webkitAudioContext)({ sampleRate: bundle.sampleRate });
    const buffer = audio.createBuffer(1, Math.max(1, bundle.samples.length), bundle.sampleRate);
    const channel = buffer.getChannelData(0); for (let i = 0; i < bundle.samples.length; i++) channel[i] = bundle.samples[i] / 32768;
    const destination = audio.createMediaStreamDestination(), source = audio.createBufferSource();
    source.buffer = buffer; source.connect(destination);
    const stream = new MediaStream([...canvas.captureStream(30).getVideoTracks(), ...destination.stream.getAudioTracks()]);
    const recorder = new MediaRecorder(stream, { mimeType, videoBitsPerSecond: 2_000_000, audioBitsPerSecond: 96_000 });
    const chunks = []; recorder.ondataavailable = event => event.data.size && chunks.push(event.data);
    const done = new Promise((resolve, reject) => { recorder.onstop = resolve; recorder.onerror = event => reject(event.error ?? new Error('Recording failed.')); });
    context.drawImage(images[0], 0, 0);
    recorder.start(); source.start();
    const started = performance.now();
    await new Promise(resolve => {
        const tick = () => {
            const elapsed = performance.now() - started;
            if (elapsed >= duration) return resolve();
            let time = images.length > 1 ? elapsed % animationMs : 0, index = 0;
            while (index < bundle.frames.length - 1 && time >= bundle.frames[index].duration) { time -= bundle.frames[index].duration; index++; }
            context.drawImage(images[index], 0, 0);
            requestAnimationFrame(tick);
        };
        tick();
    });
    recorder.stop(); source.stop(); await done;
    stream.getTracks().forEach(track => track.stop()); audio.close?.(); images.forEach(image => image.close?.());
    return new Blob(chunks, { type: 'video/mp4' });
}

/** Records up to `ms` from the microphone; the result can be used as {recording: true}. Returns 'granted' | 'denied' | 'unavailable'. */
export async function recordMicrophone(ms = 2000) {
    if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') return 'unavailable';
    let stream;
    try { stream = await navigator.mediaDevices.getUserMedia({ audio: true }); }
    catch (error) { return error?.name === 'NotAllowedError' || error?.name === 'SecurityError' ? 'denied' : 'unavailable'; }
    try {
        const recorder = new MediaRecorder(stream), chunks = [];
        recorder.ondataavailable = event => event.data.size && chunks.push(event.data);
        const done = new Promise(resolve => recorder.onstop = resolve);
        recorder.start(); await new Promise(resolve => setTimeout(resolve, Math.min(ms, MAX_MS))); recorder.stop(); await done;
        lastRecording = new Blob(chunks, { type: recorder.mimeType || 'audio/webm' });
        return 'granted';
    } finally { stream.getTracks().forEach(track => track.stop()); }
}

/** The browser's own microphone permission state, without prompting. */
export async function microphoneState() {
    try { const status = await navigator.permissions?.query({ name: 'microphone' }); return status?.state ?? 'prompt'; }
    catch { return 'prompt'; }
}

/** Shows a finished video in a <video> element. */
export async function preview(video, streamReference) {
    const blob = new Blob([await streamReference.arrayBuffer()], { type: 'video/mp4' });
    if (video.dataset.url) URL.revokeObjectURL(video.dataset.url);
    video.dataset.url = URL.createObjectURL(blob); video.src = video.dataset.url;
}

export function release(video) { if (video?.dataset.url) { URL.revokeObjectURL(video.dataset.url); delete video.dataset.url; video.removeAttribute('src'); } }

export async function dataUrl(url) {
    const blob = await (await fetch(url)).blob();
    return new Promise((resolve, reject) => { const reader = new FileReader(); reader.onload = () => resolve(reader.result); reader.onerror = () => reject(reader.error); reader.readAsDataURL(blob); });
}

/** Reads a bundled text file such as sounds.json. */
export async function text(url) {
    const response = await fetch(url);
    if (!response.ok) throw new Error(`Missing bundled file: ${url}`);
    return response.text();
}
