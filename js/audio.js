// audio.js — procedural sounds via WebAudio. No external assets.

export class Audio {
  constructor() {
    this.ctx = null;
    this.master = null;
    this.ambient = null;
    this.muted = false;
  }
  init() {
    if (this.ctx) return;
    this.ctx = new (window.AudioContext || window.webkitAudioContext)();
    this.master = this.ctx.createGain();
    this.master.gain.value = 0.5;
    this.master.connect(this.ctx.destination);
  }
  _env(node, peak, attack, decay) {
    const t = this.ctx.currentTime;
    node.gain.setValueAtTime(0, t);
    node.gain.linearRampToValueAtTime(peak, t + attack);
    node.gain.exponentialRampToValueAtTime(0.0001, t + attack + decay);
  }
  shot() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    // Body: short noise burst + low sine thump.
    const buf = this.ctx.createBuffer(1, this.ctx.sampleRate * 0.18, this.ctx.sampleRate);
    const data = buf.getChannelData(0);
    for (let i = 0; i < data.length; i++) data[i] = (Math.random() * 2 - 1) * Math.exp(-i / 1400);
    const src = this.ctx.createBufferSource(); src.buffer = buf;
    const bp = this.ctx.createBiquadFilter(); bp.type = 'bandpass'; bp.frequency.value = 1500; bp.Q.value = 0.8;
    const g = this.ctx.createGain(); this._env(g, 0.7, 0.005, 0.18);
    src.connect(bp).connect(g).connect(this.master); src.start();

    const thump = this.ctx.createOscillator(); thump.type = 'sine'; thump.frequency.setValueAtTime(120, t);
    thump.frequency.exponentialRampToValueAtTime(40, t + 0.12);
    const tg = this.ctx.createGain(); this._env(tg, 0.6, 0.001, 0.12);
    thump.connect(tg).connect(this.master); thump.start(); thump.stop(t + 0.15);
  }
  chop() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const o = this.ctx.createOscillator(); o.type = 'square'; o.frequency.value = 220;
    const g = this.ctx.createGain(); this._env(g, 0.25, 0.005, 0.12);
    const bp = this.ctx.createBiquadFilter(); bp.type = 'lowpass'; bp.frequency.value = 800;
    o.connect(bp).connect(g).connect(this.master);
    o.start(); o.stop(t + 0.14);
  }
  mine() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const buf = this.ctx.createBuffer(1, this.ctx.sampleRate * 0.08, this.ctx.sampleRate);
    const d = buf.getChannelData(0);
    for (let i = 0; i < d.length; i++) d[i] = (Math.random() * 2 - 1) * Math.exp(-i / 400);
    const src = this.ctx.createBufferSource(); src.buffer = buf;
    const bp = this.ctx.createBiquadFilter(); bp.type = 'bandpass'; bp.frequency.value = 3000; bp.Q.value = 2;
    const g = this.ctx.createGain(); this._env(g, 0.5, 0.001, 0.08);
    src.connect(bp).connect(g).connect(this.master); src.start();
  }
  hit() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const o = this.ctx.createOscillator(); o.type = 'triangle';
    o.frequency.setValueAtTime(900, t); o.frequency.exponentialRampToValueAtTime(300, t + 0.08);
    const g = this.ctx.createGain(); this._env(g, 0.3, 0.001, 0.08);
    o.connect(g).connect(this.master); o.start(); o.stop(t + 0.1);
  }
  hurt() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const o = this.ctx.createOscillator(); o.type = 'sawtooth';
    o.frequency.setValueAtTime(180, t); o.frequency.exponentialRampToValueAtTime(60, t + 0.25);
    const g = this.ctx.createGain(); this._env(g, 0.45, 0.001, 0.25);
    o.connect(g).connect(this.master); o.start(); o.stop(t + 0.28);
  }
  pickup() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const o = this.ctx.createOscillator(); o.type = 'sine';
    o.frequency.setValueAtTime(660, t); o.frequency.exponentialRampToValueAtTime(990, t + 0.1);
    const g = this.ctx.createGain(); this._env(g, 0.2, 0.001, 0.12);
    o.connect(g).connect(this.master); o.start(); o.stop(t + 0.13);
  }
  place() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const o = this.ctx.createOscillator(); o.type = 'square';
    o.frequency.setValueAtTime(440, t); o.frequency.exponentialRampToValueAtTime(220, t + 0.08);
    const g = this.ctx.createGain(); this._env(g, 0.3, 0.005, 0.1);
    o.connect(g).connect(this.master); o.start(); o.stop(t + 0.12);
  }
  deny() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const o = this.ctx.createOscillator(); o.type = 'square'; o.frequency.value = 110;
    const g = this.ctx.createGain(); this._env(g, 0.25, 0.001, 0.12);
    o.connect(g).connect(this.master); o.start(); o.stop(t + 0.15);
  }
  zombie() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const o = this.ctx.createOscillator(); o.type = 'sawtooth';
    o.frequency.setValueAtTime(140 + Math.random() * 30, t);
    o.frequency.exponentialRampToValueAtTime(60, t + 0.7);
    const g = this.ctx.createGain(); this._env(g, 0.18, 0.05, 0.7);
    const bp = this.ctx.createBiquadFilter(); bp.type = 'lowpass'; bp.frequency.value = 800;
    o.connect(bp).connect(g).connect(this.master); o.start(); o.stop(t + 0.8);
  }
  jump() {
    if (!this.ctx) return;
    const t = this.ctx.currentTime;
    const buf = this.ctx.createBuffer(1, this.ctx.sampleRate * 0.05, this.ctx.sampleRate);
    const d = buf.getChannelData(0);
    for (let i = 0; i < d.length; i++) d[i] = (Math.random() * 2 - 1) * Math.exp(-i / 200);
    const src = this.ctx.createBufferSource(); src.buffer = buf;
    const bp = this.ctx.createBiquadFilter(); bp.type = 'highpass'; bp.frequency.value = 200;
    const g = this.ctx.createGain(); this._env(g, 0.15, 0.001, 0.05);
    src.connect(bp).connect(g).connect(this.master); src.start();
  }
}
export const audio = new Audio();
