// utils.js — math + helpers shared across modules

export const clamp = (v, lo, hi) => v < lo ? lo : v > hi ? hi : v;
export const lerp = (a, b, t) => a + (b - a) * t;
export const expDecay = (a, b, k, dt) => b + (a - b) * Math.exp(-k * dt);
export const remap = (v, a, b, c, d) => c + (v - a) * (d - c) / (b - a);
export const randRange = (lo, hi) => lo + Math.random() * (hi - lo);
export const randInt = (lo, hi) => Math.floor(lo + Math.random() * (hi - lo + 1));
export const choice = arr => arr[(Math.random() * arr.length) | 0];

// Seeded PRNG (mulberry32)
export function rng(seed) {
  let a = seed | 0;
  return function() {
    a |= 0; a = (a + 0x6D2B79F5) | 0;
    let t = a; t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

// 2D smooth noise (good enough for terrain)
export function noise2d(seed) {
  const r = rng(seed);
  const grid = new Float32Array(257 * 257);
  for (let i = 0; i < grid.length; i++) grid[i] = r() * 2 - 1;
  const fade = t => t * t * t * (t * (t * 6 - 15) + 10);
  return function(x, y) {
    const xi = Math.floor(x) & 255, yi = Math.floor(y) & 255;
    const xf = x - Math.floor(x), yf = y - Math.floor(y);
    const a = grid[xi + yi * 257];
    const b = grid[(xi + 1) + yi * 257];
    const c = grid[xi + (yi + 1) * 257];
    const d = grid[(xi + 1) + (yi + 1) * 257];
    const u = fade(xf), v = fade(yf);
    return lerp(lerp(a, b, u), lerp(c, d, u), v);
  };
}

// Fractal Brownian motion — stack octaves for richer terrain.
export function fbm2d(seed, octaves = 4, lacunarity = 2.0, gain = 0.5) {
  const noises = [];
  for (let i = 0; i < octaves; i++) noises.push(noise2d(seed + i * 13));
  return function(x, y) {
    let amp = 1, freq = 1, sum = 0, norm = 0;
    for (let i = 0; i < octaves; i++) {
      sum += amp * noises[i](x * freq, y * freq);
      norm += amp;
      amp *= gain;
      freq *= lacunarity;
    }
    return sum / norm;
  };
}

// Simple typed event bus (used by UI <-> game).
export class EventBus {
  constructor() { this.h = new Map(); }
  on(type, fn) {
    if (!this.h.has(type)) this.h.set(type, []);
    this.h.get(type).push(fn);
  }
  off(type, fn) {
    const list = this.h.get(type); if (!list) return;
    const i = list.indexOf(fn); if (i >= 0) list.splice(i, 1);
  }
  emit(type, payload) {
    const list = this.h.get(type); if (!list) return;
    for (let i = 0; i < list.length; i++) try { list[i](payload); } catch (e) { console.error(e); }
  }
}
export const bus = new EventBus();

// HSV→RGB used by the lighting pass.
export function hsv(h, s, v) {
  const c = v * s, x = c * (1 - Math.abs(((h * 6) % 2) - 1)), m = v - c;
  let r = 0, g = 0, b = 0;
  const i = Math.floor(h * 6) % 6;
  if (i === 0) [r, g, b] = [c, x, 0];
  else if (i === 1) [r, g, b] = [x, c, 0];
  else if (i === 2) [r, g, b] = [0, c, x];
  else if (i === 3) [r, g, b] = [0, x, c];
  else if (i === 4) [r, g, b] = [x, 0, c];
  else              [r, g, b] = [c, 0, x];
  return [(r + m), (g + m), (b + m)];
}
