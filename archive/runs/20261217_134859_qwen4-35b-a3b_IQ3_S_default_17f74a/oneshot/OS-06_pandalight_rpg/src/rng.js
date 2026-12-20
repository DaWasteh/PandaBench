/** Deterministic pseudo-random number generation. Pure logic, no DOM. */

export function xmur3(str) {
  let h = 1779033703 ^ str.length;
  for (let i = 0; i < str.length; i++) {
    h = Math.imul(h ^ str.charCodeAt(i), 3432918353);
    h = (h << 13) | (h >>> 19);
  }
  return function () {
    h = Math.imul(h ^ (h >>> 16), 2246822507);
    h = Math.imul(h ^ (h >>> 13), 3266489909);
    h ^= h >>> 16;
    return h >>> 0;
  };
}

export function mulberry32(a) {
  return function () {
    a |= 0;
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

export class RNG {
  constructor(seed) {
    this.seedText = String(seed);
    const h = xmur3(this.seedText);
    this._next = mulberry32(h());
    this.calls = 0;
  }
  next() { this.calls++; return this._next(); }
  range(min, max) { return min + (max - min) * this.next(); }
  int(min, max) { return Math.floor(this.range(min, max + 1)); }
  chance(p) { return this.next() < p; }
  pick(list) { return list[Math.floor(this.next() * list.length)]; }
  shuffle(list) {
    for (let i = list.length - 1; i > 0; i--) {
      const j = Math.floor(this.next() * (i + 1));
      const t = list[i]; list[i] = list[j]; list[j] = t;
    }
    return list;
  }
  weighted(entries, weightOf) {
    let total = 0;
    for (const e of entries) total += Math.max(0, weightOf(e));
    if (total <= 0) return this.pick(entries);
    let r = this.next() * total;
    for (const e of entries) {
      r -= Math.max(0, weightOf(e));
      if (r <= 0) return e;
    }
    return entries[entries.length - 1];
  }
  fork(tag) { return new RNG(this.seedText + '/' + tag + '/' + this.calls); }
}

const SEED_ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';

export function randomSeedText() {
  let out = '';
  for (let i = 0; i < 8; i++) {
    out += SEED_ALPHABET[Math.floor(Math.random() * SEED_ALPHABET.length)];
  }
  return out;
}

export function cleanSeedText(input) {
  const s = String(input == null ? '' : input).trim().toUpperCase().replace(/[^A-Z0-9_-]/g, '');
  return s.length ? s.slice(0, 16) : randomSeedText();
}

/** Cheap layout checksum used by tests to compare generated floors. */
export function hashTiles(tiles, w, h) {
  let hsh = 2166136261;
  for (let i = 0; i < tiles.length; i++) {
    hsh ^= tiles[i];
    hsh = Math.imul(hsh, 16777619);
  }
  // mix in dimensions so different-size layouts never collide
  hsh ^= Math.imul(w, 2654435761);
  hsh ^= Math.imul(h, 40503);
  return (hsh >>> 0).toString(16);
}