// Plays one sticker sound at a time, three times through, like WhatsApp does when a sound sticker is tapped.
// Playback stops when another sound starts, when stop() is called, and when the app leaves the foreground.
import { onForegroundChanged } from '../../ui/foreground.js';

export const PLAYS = 3;
let context = null;
let current = null;
const decoded = new Map(); // key -> AudioBuffer, a few recent sounds so a second tap starts at once
const MAX_CACHED = 12;

function audioContext() {
    context ??= new (window.AudioContext || window.webkitAudioContext)();
    return context;
}

// WebKit only lets audio start from a tap. The tap reaches .NET first, so the sound starts a moment later,
// outside the tap; resuming the context during the tap itself keeps later playback allowed.
function unlock() {
    try {
        const audio = audioContext();
        if (audio.state !== 'running') audio.resume().catch(() => {});
    } catch { /* No Web Audio: play() reports it. */ }
}
let listening = false;
export function prepare() {
    if (listening) return;
    listening = true;
    for (const type of ['pointerdown', 'keydown', 'touchend']) document.addEventListener(type, unlock, { capture: true, passive: true });
}

onForegroundChanged(active => { if (!active) stop(); });

function finish(playback, ended) {
    if (current !== playback) return;
    current = null;
    playback.timers.forEach(clearTimeout);
    if (!ended) try { playback.source?.stop(); } catch { /* already stopped */ }
    playback.source?.disconnect();
    playback.reference?.invokeMethodAsync(ended ? 'SoundEnded' : 'SoundStopped', playback.key).catch(() => {});
}

export function stop() {
    if (current) finish(current, false);
}

async function decode(key, bytes) {
    if (decoded.has(key)) {
        const buffer = decoded.get(key);
        decoded.delete(key); decoded.set(key, buffer);
        return buffer;
    }
    const data = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const buffer = await audioContext().decodeAudioData(data.slice().buffer);
    decoded.set(key, buffer);
    while (decoded.size > MAX_CACHED) decoded.delete(decoded.keys().next().value);
    return buffer;
}

export function isCached(key) { return decoded.has(key); }

/** Plays a sound file the page can fetch, such as a bundled meme sound. */
export async function playUrl(key, url, reference, plays = 1) {
    let bytes = null;
    if (!decoded.has(key)) {
        const response = await fetch(url);
        if (!response.ok) throw new Error('The sound file is missing.');
        bytes = new Uint8Array(await response.arrayBuffer());
    }
    return play(key, bytes, reference, plays);
}

/** Small waveforms for sound tiles: `count` peaks (0–1) per URL, decoded once and kept. */
const waves = new Map();
export async function wave(url, count = 24) {
    const cacheKey = url + '#' + count;
    if (waves.has(cacheKey)) return waves.get(cacheKey);
    const response = await fetch(url);
    if (!response.ok) return [];
    const Context = window.OfflineAudioContext || window.webkitOfflineAudioContext;
    let buffer;
    try { buffer = await new Context(1, 1, 44100).decodeAudioData(await response.arrayBuffer()); } catch { return []; }
    const samples = buffer.getChannelData(0), size = samples.length / count, peaks = [];
    for (let bar = 0; bar < count; bar++) {
        let peak = 0;
        for (let i = Math.floor(bar * size), end = Math.floor((bar + 1) * size); i < end; i++) peak = Math.max(peak, Math.abs(samples[i]));
        peaks.push(peak);
    }
    const loudest = Math.max(...peaks, 0.0001), result = peaks.map(peak => Math.round(peak / loudest * 100) / 100);
    waves.set(cacheKey, result);
    return result;
}

/** Plays a WAV `bytes` (null when `key` is cached) `plays` times. Progress goes to reference.SoundProgress(key, play). */
export async function play(key, bytes, reference, plays = PLAYS) {
    stop();
    const playback = { key, reference, timers: [], source: null };
    current = playback;
    let buffer;
    try {
        const audio = audioContext();
        if (audio.state !== 'running') await audio.resume();
        buffer = await decode(key, bytes);
    } catch (error) {
        if (current === playback) current = null;
        throw new Error('This sound could not be played.');
    }
    if (current !== playback) return;
    const audio = audioContext();
    const source = audio.createBufferSource();
    source.buffer = buffer;
    source.loop = plays > 1;
    source.connect(audio.destination);
    playback.source = source;
    const length = buffer.duration * 1000;
    source.start();
    source.stop(audio.currentTime + buffer.duration * plays);
    source.onended = () => finish(playback, true);
    for (let play = 2; play <= plays; play++)
        playback.timers.push(setTimeout(() => { if (current === playback) reference?.invokeMethodAsync('SoundProgress', key, play).catch(() => {}); }, length * (play - 1)));
}
