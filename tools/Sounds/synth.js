const LIB = [['horn','Air horn',1.4,'win'],['boom','Deep boom',1.8,'drama'],['trombone','Sad trombone',2.6,'fail'],['rim','Ba-dum tss',1.3,'funny'],['dundun','Dun dun duuun',2.4,'drama'],['scratch','Record scratch',0.8,'funny'],['buzzer','Wrong buzzer',0.9,'fail'],['crickets','Crickets',2.4,'animals'],['fart','Fart',0.9,'funny'],['tada','Ta-da',1.5,'win'],['boing','Boing',0.9,'funny'],['clang','Metal clang',1.6,'fail'],['kaching','Ka-ching',1.1,'win'],['up','Slide up',0.9,'funny'],['down','Slide down',1.1,'fail'],['heart','Heartbeat',1.9,'drama'],['riser','Suspense',2.6,'drama'],['level','Level up',0.9,'win'],['pop','Pop',0.3,'funny'],['squeak','Squeaky toy',0.7,'funny'],['power','Power down',1.6,'fail'],['drum','Drum roll',2.2,'win'],['honk','Goose honk',1.4,'animals'],['croak','Croak',0.9,'animals'],['kettle','Kettle scream',2.4,'animals'],['ding','Ding',1.2,'win'],['thunder','Thunder',2.6,'drama'],['bark','Bark bark',0.9,'animals']];
function synth(c, k) {
const E = 0.0001, ex = (p, v, t) => p.exponentialRampToValueAtTime(Math.max(v, E), t);
const T = (type, a, b, t, d, g, o) => { const { vib = 0, dep = 0.06, cut = 8000, att = 0.01, hold = 0.6 } = o || {};
const s = c.createOscillator(), v = c.createGain(), f = c.createBiquadFilter(); s.type = type; s.frequency.setValueAtTime(a, t); ex(s.frequency, b, t + d); f.type = 'lowpass'; f.frequency.value = cut;
v.gain.setValueAtTime(E, t); ex(v.gain, g, t + att); if (hold) v.gain.setValueAtTime(g, t + Math.max(att, d * hold)); ex(v.gain, E, t + d);
if (vib) { const l = c.createOscillator(), m = c.createGain(); l.frequency.value = vib; m.gain.value = a * dep; l.connect(m); m.connect(s.frequency); l.start(t); l.stop(t + d); }
s.connect(f); f.connect(v); v.connect(c.destination); s.start(t); s.stop(t + d); };
const N = (t, d, g, type, f0, f1, q, att, pw) => { const n = Math.ceil(d * c.sampleRate), b = c.createBuffer(1, n, c.sampleRate), x = b.getChannelData(0), an = (att || 0.002) * c.sampleRate;
for (let i = 0; i < n; i++) x[i] = (Math.random() * 2 - 1) * Math.min(1, i / an) * Math.pow(1 - i / n, pw || 2) * g;
const s = c.createBufferSource(), f = c.createBiquadFilter(); s.buffer = b; f.type = type; f.Q.value = q || 0.7; f.frequency.setValueAtTime(f0, t); ex(f.frequency, f1 || f0, t + d); s.connect(f); f.connect(c.destination); s.start(t); };
const bell = (f, t, d, g) => [[1, 1], [2.01, 0.5], [2.76, 0.35], [5.4, 0.18]].forEach(([m, w]) => T('sine', f * m, f * m, t, d / Math.sqrt(m), g * w, { hold: 0, att: 0.003, cut: 16000 }));
({
horn: () => [[0.03, 0.18], [0.27, 0.18], [0.52, 0.85]].forEach(([t, d]) => [466, 587, 698].forEach((f) => T('sawtooth', f, f * 0.985, t, d, 0.2, { cut: 4200 }))),
boom: () => { T('sine', 120, 32, 0.01, 1.7, 1, { hold: 0, att: 0.004 }); T('triangle', 220, 45, 0.01, 0.5, 0.5, { hold: 0, att: 0.003 }); N(0.01, 0.16, 0.8, 'lowpass', 1800, 200); N(0.03, 1.6, 0.35, 'lowpass', 260, 70); },
trombone: () => [[311, 0.03, 0.42], [294, 0.5, 0.42], [277, 0.97, 0.42], [262, 1.44, 1.1]].forEach(([f, t, d]) => T('sawtooth', f, f * 0.94, t, d, 0.4, { vib: 5, cut: 1200, dep: d > 1 ? 0.05 : 0.015, att: 0.04 })),
rim: () => { T('sine', 190, 90, 0.02, 0.18, 0.8, { hold: 0 }); T('sine', 150, 70, 0.22, 0.2, 0.8, { hold: 0 }); N(0.02, 0.06, 0.4, 'highpass', 2500); N(0.22, 0.06, 0.4, 'highpass', 2000); N(0.5, 0.78, 0.6, 'highpass', 6000); },
dundun: () => [[0.02, 0.32, 147], [0.4, 0.32, 139], [0.8, 1.55, 104]].forEach(([t, d, f]) => [1, 1.2, 1.414, 2].forEach((m) => T('sawtooth', f * m, f * m, t, d, 0.22, { cut: 1500, vib: d > 1 ? 6 : 0, dep: 0.012, att: 0.015 }))),
scratch: () => { N(0.01, 0.16, 0.9, 'bandpass', 700, 3400, 3, 0.02, 0.6); N(0.18, 0.2, 1, 'bandpass', 3800, 500, 3, 0.01, 0.6); N(0.42, 0.34, 1, 'bandpass', 500, 4200, 4, 0.03, 0.8); T('sawtooth', 300, 1500, 0.42, 0.3, 0.12, { cut: 3000 }); },
buzzer: () => [98, 104, 196].forEach((f) => T('square', f, f, 0.02, 0.85, 0.25, { cut: 1800, hold: 0.92 })),
crickets: () => { for (let i = 0; i < 4; i++) for (let j = 0; j < 4; j++) T('sine', 4300 + i * 20, 4350, 0.08 + i * 0.6 + j * 0.055, 0.04, 0.5, { cut: 16000, hold: 0 }); },
fart: () => { T('sawtooth', 105, 62, 0.02, 0.85, 0.6, { vib: 27, dep: 0.35, cut: 620, att: 0.02 }); T('square', 78, 46, 0.02, 0.85, 0.3, { vib: 19, dep: 0.4, cut: 420 }); N(0.02, 0.8, 0.12, 'bandpass', 500, 220, 2); },
tada: () => { [392, 494, 587].forEach((f) => T('sawtooth', f, f, 0.02, 0.16, 0.2, { cut: 3200 })); [523, 659, 784, 1047].forEach((f) => T('sawtooth', f, f, 0.22, 1.2, 0.18, { cut: 3600, vib: 6, dep: 0.006 })); N(0.22, 1.1, 0.16, 'highpass', 6000); },
boing: () => T('triangle', 160, 620, 0.02, 0.85, 0.7, { vib: 18, dep: 0.22, hold: 0.2 }),
clang: () => { [[211, 1], [523, 0.8], [847, 0.7], [1310, 0.6], [2090, 0.4], [3170, 0.3]].forEach(([f, g]) => T('sine', f, f * 0.995, 0.01, 1.55, g * 0.4, { hold: 0, att: 0.002, cut: 16000 })); N(0.01, 0.05, 0.9, 'highpass', 1500); [523, 1310, 2090].forEach((f) => T('sine', f, f, 0.42, 0.9, 0.18, { hold: 0, att: 0.002, cut: 16000 })); },
kaching: () => { N(0.01, 0.07, 0.8, 'bandpass', 2500, 1500, 1.5); N(0.12, 0.05, 0.5, 'highpass', 3000); bell(1760, 0.16, 0.9, 0.4); bell(2217, 0.23, 0.85, 0.35); },
up: () => T('sine', 320, 1700, 0.02, 0.82, 0.7, { vib: 7, dep: 0.03, att: 0.05, hold: 0.85 }),
down: () => T('sine', 1500, 190, 0.02, 1.02, 0.7, { vib: 7, dep: 0.03, att: 0.05, hold: 0.85 }),
heart: () => [0.03, 0.92].forEach((t) => { T('sine', 75, 42, t, 0.22, 1, { hold: 0 }); T('triangle', 150, 60, t, 0.09, 0.3, { hold: 0 }); T('sine', 62, 38, t + 0.28, 0.26, 0.8, { hold: 0 }); T('triangle', 120, 55, t + 0.28, 0.09, 0.22, { hold: 0 }); }),
riser: () => [110, 116.5, 220].forEach((f) => T('sawtooth', f, f * 3.6, 0.02, 2.5, 0.25, { vib: 9, dep: 0.03, cut: 2200, att: 2.1, hold: 0.94 })),
level: () => [523, 659, 784, 1047].forEach((f, i) => T('square', f, f, 0.02 + i * 0.1, i === 3 ? 0.5 : 0.11, 0.3, { cut: 5000 })),
pop: () => { T('sine', 280, 1250, 0.01, 0.09, 1, { hold: 0.3, att: 0.004 }); N(0.01, 0.03, 0.3, 'highpass', 2000); },
squeak: () => { T('triangle', 900, 1550, 0.02, 0.22, 0.6, { vib: 38, dep: 0.05 }); T('triangle', 1500, 780, 0.28, 0.34, 0.6, { vib: 34, dep: 0.06 }); },
power: () => { T('sawtooth', 420, 38, 0.02, 1.5, 0.5, { cut: 1500, hold: 0.75 }); T('sawtooth', 424, 37, 0.02, 1.5, 0.4, { cut: 1500, hold: 0.75 }); },
drum: () => { let t = 0.01, i = 0; while (t < 1.75) { N(t, 0.07, 0.25 + 0.4 * t / 1.75, 'bandpass', 1900 + (i % 2) * 300, 1700, 0.8); T('sine', 190, 150, t, 0.06, 0.18, { hold: 0 }); t += 0.045; i++; } N(1.8, 0.38, 0.9, 'highpass', 5000); T('sine', 120, 60, 1.8, 0.3, 0.9, { hold: 0 }); },
honk: () => { T('sawtooth', 340, 250, 0.03, 0.36, 0.5, { cut: 1500 }); T('sawtooth', 365, 220, 0.52, 0.8, 0.55, { vib: 9, cut: 1700 }); T('square', 690, 460, 0.52, 0.7, 0.12, { cut: 2600 }); },
croak: () => { for (let i = 0; i < 9; i++) T('square', 120 + i * 5, 70, 0.03 + i * 0.085, 0.07, 0.5, { cut: 900 }); },
kettle: () => { T('sine', 700, 2500, 0.02, 2.3, 0.45, { vib: 14, dep: 0.04, att: 0.3, hold: 0.85 }); N(0.02, 2.3, 0.14, 'bandpass', 1500, 5000, 2, 0.8, 0.5); },
ding: () => bell(1319, 0.01, 1.15, 0.6),
thunder: () => { N(0.01, 0.35, 1, 'lowpass', 3500, 300, 0.7, 0.004, 1.4); N(0.12, 2.4, 1, 'lowpass', 420, 90, 0.7, 0.2, 1.3); N(0.7, 1.6, 0.8, 'lowpass', 260, 70, 0.7, 0.3, 1.5); },
bark: () => [0.02, 0.45].forEach((t) => { T('sawtooth', 520, 210, t, 0.2, 0.6, { cut: 1700, att: 0.015, hold: 0.3 }); N(t, 0.18, 0.5, 'bandpass', 1300, 600, 1.5, 0.01, 1.2); })
})[k]();
}
async function render(k) { const d = LIB.find((s) => s[0] === k)[2], off = new OfflineAudioContext(1, Math.ceil(d * 44100), 44100); synth(off, k); const b = await off.startRendering(), x = b.getChannelData(0); let m = 0; for (const v of x) m = Math.max(m, Math.abs(v)); const g = 0.89 / (m || 1), e = x.length, f = 441; for (let i = 0; i < e; i++) x[i] *= g * Math.min(1, (e - i) / f); return b; }
