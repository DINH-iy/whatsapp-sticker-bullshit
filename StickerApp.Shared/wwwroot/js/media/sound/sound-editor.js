// The sound editor: decodes one source sound to mono 44.1 kHz, draws its waveform, previews a trim
// three times through the shared sticker player, and renders the finished 16-bit WAV.
import { play, stop as stopPlayback, prepare } from './sticker-sound.js';

export const SAMPLE_RATE = 44100;
export const MAX_SOUND_MS = 5000;
export const MAX_SOURCE_MS = 30_000;
export const MAX_FILE_BYTES = 20 * 1024 * 1024;
const FADE_MS = 300;
// "Make it loud enough": about -14 dBFS RMS, never past -1 dBFS peak, so quiet and shouty sounds end up alike.
const TARGET_RMS = 0.2, MAX_PEAK = 0.89, MIN_GAIN = 0.25, MAX_GAIN = 8;

function wav(samples) {
    const bytes = new Uint8Array(44 + samples.length * 2), view = new DataView(bytes.buffer);
    const text = (offset, value) => { for (let i = 0; i < value.length; i++) bytes[offset + i] = value.charCodeAt(i); };
    text(0, 'RIFF'); view.setUint32(4, 36 + samples.length * 2, true); text(8, 'WAVE');
    text(12, 'fmt '); view.setUint32(16, 16, true); view.setUint16(20, 1, true); view.setUint16(22, 1, true);
    view.setUint32(24, SAMPLE_RATE, true); view.setUint32(28, SAMPLE_RATE * 2, true); view.setUint16(32, 2, true); view.setUint16(34, 16, true);
    text(36, 'data'); view.setUint32(40, samples.length * 2, true);
    for (let i = 0; i < samples.length; i++) view.setInt16(44 + i * 2, samples[i], true);
    return bytes;
}

function toInt16(floats) {
    const samples = new Int16Array(floats.length);
    for (let i = 0; i < floats.length; i++) samples[i] = Math.max(-32768, Math.min(32767, Math.round(floats[i] * 32767)));
    return samples;
}

/** Any audio the platform can decode -> mono 44.1 kHz floats, at most 30 seconds. */
async function decode(arrayBuffer) {
    const Context = window.AudioContext || window.webkitAudioContext;
    const decoder = new Context();
    let decoded;
    try { decoded = await decoder.decodeAudioData(arrayBuffer.slice(0)); }
    catch { throw new Error('This sound could not be read. Try an MP3, M4A, WAV or OGG file.'); }
    finally { decoder.close?.(); }
    const length = Math.max(1, Math.min(Math.ceil(decoded.duration * SAMPLE_RATE), SAMPLE_RATE * MAX_SOURCE_MS / 1000));
    const offline = new OfflineAudioContext(1, length, SAMPLE_RATE);
    const node = offline.createBufferSource();
    node.buffer = decoded; node.connect(offline.destination); node.start();
    return { samples: (await offline.startRendering()).getChannelData(0), longer: decoded.duration * 1000 > MAX_SOURCE_MS + 20 };
}

/** Cuts, levels and fades a stretch of mono 44.1 kHz floats into 16-bit samples, at most 5 seconds. */
function clipSamples(samples, startMs, endMs, volume, fade, loud = false) {
    const from = Math.max(0, Math.round(startMs * SAMPLE_RATE / 1000));
    const to = Math.min(samples.length, from + Math.round(MAX_SOUND_MS * SAMPLE_RATE / 1000), Math.round(endMs * SAMPLE_RATE / 1000));
    if (to - from < SAMPLE_RATE / 10) throw new Error('Keep at least a tenth of a second.');
    const clip = samples.slice(from, to);
    let gain = Math.max(0, Math.min(1, volume));
    if (loud) {
        let peak = 0, sum = 0;
        for (let i = 0; i < clip.length; i++) { const value = Math.abs(clip[i]); sum += value * value; if (value > peak) peak = value; }
        const rms = Math.sqrt(sum / clip.length);
        if (peak > 0.0005) gain *= Math.max(MIN_GAIN, Math.min(MAX_GAIN, MAX_PEAK / peak, TARGET_RMS / Math.max(rms, 0.00001)));
    }
    const fadeLength = fade ? Math.min(Math.round(FADE_MS * SAMPLE_RATE / 1000), Math.floor(clip.length / 3)) : 0;
    for (let i = 0; i < clip.length; i++) {
        const left = clip.length - i;
        clip[i] *= gain * (left <= fadeLength ? left / fadeLength : 1);
    }
    return toInt16(clip);
}

/**
 * The sound under one stretch of a video (or any media file), for a sticker made from that stretch.
 * Returns an empty Blob when the file has no sound that can be decoded.
 */
export async function soundOfMedia(blob, startSeconds, endSeconds, loud = true) {
    const Context = window.AudioContext || window.webkitAudioContext;
    const decoder = new Context();
    let decoded;
    try { decoded = await decoder.decodeAudioData(await blob.arrayBuffer()); }
    catch { return new Blob([], { type: 'audio/wav' }); }
    finally { decoder.close?.(); }
    const start = Math.max(0, Math.min(startSeconds, decoded.duration)), length = Math.min(endSeconds, decoded.duration) - start;
    if (length < 0.1) return new Blob([], { type: 'audio/wav' });
    const offline = new OfflineAudioContext(1, Math.ceil(length * SAMPLE_RATE), SAMPLE_RATE);
    const node = offline.createBufferSource();
    node.buffer = decoded; node.connect(offline.destination); node.start(0, start, length);
    const samples = (await offline.startRendering()).getChannelData(0);
    let peak = 0; for (let i = 0; i < samples.length; i++) { const value = Math.abs(samples[i]); if (value > peak) peak = value; }
    // A silent audio track counts as no sound.
    if (peak < 0.002) return new Blob([], { type: 'audio/wav' });
    return new Blob([wav(clipSamples(samples, 0, length * 1000, 1, false, loud))], { type: 'audio/wav' });
}

class SoundEditor {
    constructor(reference) {
        this.reference = reference; this.samples = null; this.previews = 0; this.recording = null;
        // Leaving the app ends a recording and keeps what was heard so far.
        this.onHidden = () => { if (document.hidden && this.recording) this.#endRecording(true); };
        document.addEventListener('visibilitychange', this.onHidden);
        prepare();
    }

    async #use(arrayBuffer) {
        const { samples, longer } = await decode(arrayBuffer);
        this.samples = samples;
        return { durationMs: Math.round(samples.length * 1000 / SAMPLE_RATE), longer };
    }

    /** A bundled sound, by its URL under _content. */
    async loadUrl(url) {
        const response = await fetch(url);
        if (!response.ok) throw new Error('The sound file is missing.');
        return this.#use(await response.arrayBuffer());
    }

    /** The first file of a file input; the bytes stay in the page. */
    async loadFile(input) {
        const file = input?.files?.[0];
        if (!file) throw new Error('Choose a sound file.');
        if (file.size > MAX_FILE_BYTES) throw new Error('Choose a sound file up to 20 MB.');
        const result = await this.#use(await file.arrayBuffer());
        input.value = '';
        return { ...result, name: file.name.replace(/\.[^.]+$/, '') };
    }

    /** The sound of the first video in a file input; the picture is ignored. */
    async loadVideoFile(input) {
        const file = input?.files?.[0];
        if (!file) throw new Error('Choose a video.');
        if (file.size > MAX_FILE_BYTES) throw new Error('Choose a video up to 20 MB.');
        const result = await this.#useVideo(await file.arrayBuffer());
        input.value = '';
        return { ...result, name: file.name.replace(/\.[^.]+$/, '') };
    }

    /** A shared video that .NET has. */
    async loadVideoStream(streamReference) {
        return this.#useVideo(await streamReference.arrayBuffer());
    }

    async #useVideo(arrayBuffer) {
        try { return await this.#use(arrayBuffer); }
        catch { throw new Error('This video has no sound that can be used.'); }
    }

    /** A WAV that .NET already has, such as the sticker's kept source. */
    async loadStream(streamReference) {
        return this.#use(await streamReference.arrayBuffer());
    }

    /** Loudest sample in each of `count` equal slices, scaled so the loudest bar is 1. */
    peaks(count) {
        const samples = this.samples;
        if (!samples) return [];
        const bars = new Array(count).fill(0), size = samples.length / count;
        for (let bar = 0; bar < count; bar++) {
            let peak = 0;
            for (let i = Math.floor(bar * size), end = Math.min(samples.length, Math.floor((bar + 1) * size)); i < end; i++) {
                const value = Math.abs(samples[i]); if (value > peak) peak = value;
            }
            bars[bar] = peak;
        }
        const loudest = Math.max(...bars, 0.0001);
        return bars.map(value => Math.round(value / loudest * 1000) / 1000);
    }

    #clip(startMs, endMs, volume, fade, loud = false) {
        if (!this.samples) throw new Error('Choose a sound first.');
        return clipSamples(this.samples, startMs, endMs, volume, fade, loud);
    }

    /** Plays the trimmed sound three times. Progress goes to reference.SoundProgress / SoundEnded / SoundStopped. */
    async preview(startMs, endMs, volume, fade, loud = false) {
        const key = 'editor-preview-' + ++this.previews;
        await play(key, wav(this.#clip(startMs, endMs, volume, fade, loud)), this.reference, 3);
        return key;
    }

    stop() { stopPlayback(); }

    /** Starts the microphone. Returns 'recording', 'denied' (the person or the system said no) or 'unavailable'. */
    async startRecording(maxMs = MAX_SOUND_MS) {
        if (this.recording) return 'recording';
        if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') return 'unavailable';
        stopPlayback();
        let stream;
        try { stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false } }); }
        catch (error) { return error?.name === 'NotAllowedError' || error?.name === 'SecurityError' ? 'denied' : 'unavailable'; }
        let recorder;
        try { recorder = new MediaRecorder(stream); }
        catch { stream.getTracks().forEach(track => track.stop()); return 'unavailable'; }
        const chunks = [], started = performance.now();
        recorder.ondataavailable = event => event.data.size && chunks.push(event.data);
        const done = new Promise(resolve => recorder.onstop = () => resolve(new Blob(chunks, { type: recorder.mimeType || 'audio/webm' })));
        const elapsed = () => Math.min(maxMs, Math.round(performance.now() - started));
        const ticker = setInterval(() => this.reference.invokeMethodAsync('RecordProgress', elapsed()).catch(() => {}), 100);
        const timer = setTimeout(() => this.#endRecording(true), maxMs);
        this.recording = { stream, recorder, done, ticker, timer, elapsed };
        recorder.start();
        return 'recording';
    }

    #endRecording(tell) {
        const recording = this.recording;
        if (!recording || recording.ended) return;
        recording.ended = true;
        clearInterval(recording.ticker); clearTimeout(recording.timer);
        if (recording.recorder.state !== 'inactive') recording.recorder.stop();
        recording.stream.getTracks().forEach(track => track.stop());
        if (tell) this.reference.invokeMethodAsync('RecordFinished').catch(() => {});
    }

    /** Stops the microphone and loads what was recorded, ready to trim. */
    async stopRecording() {
        const recording = this.recording;
        if (!recording) throw new Error('Record a sound first.');
        this.#endRecording(false);
        this.recording = null;
        const blob = await recording.done;
        if (!blob.size) throw new Error('Nothing was recorded. Try again.');
        return this.#use(await blob.arrayBuffer());
    }

    /** Throws a recording away, for Cancel and when the page closes. */
    cancelRecording() {
        this.#endRecording(false);
        this.recording = null;
    }

    /** The finished sound as a WAV Blob. */
    result(startMs, endMs, volume, fade, loud = false) { return new Blob([wav(this.#clip(startMs, endMs, volume, fade, loud))], { type: 'audio/wav' }); }

    /** The whole source (up to 30 s) as a WAV Blob, kept so the trim can change later. */
    source() {
        if (!this.samples) throw new Error('Choose a sound first.');
        return new Blob([wav(toInt16(this.samples))], { type: 'audio/wav' });
    }

    dispose() {
        this.cancelRecording();
        document.removeEventListener('visibilitychange', this.onHidden);
        stopPlayback(); this.samples = null;
    }
}

export function open(reference) { return new SoundEditor(reference); }

/** Puts the trim handles where .NET wants them, after a load or when one handle pushes the other. */
export function setHandles(start, startValue, end, endValue) {
    if (start) start.value = startValue;
    if (end) end.value = endValue;
}
