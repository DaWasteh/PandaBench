/** Persistence layer. Works with localStorage, or an injected in-memory store (tests). */
import { SAVE_KEY, SAVE_VERSION, INVENTORY_SLOTS, STORAGE_SLOTS } from './config.js';
import { validateItem } from './items.js';
import { cleanSeedText } from './rng.js';
import { QUEST_TYPES } from './quests.js';

export function memoryStorage() {
  const map = new Map();
  return {
    getItem: (k) => (map.has(k) ? map.get(k) : null),
    setItem: (k, v) => { map.set(k, String(v)); },
    removeItem: (k) => { map.delete(k); },
  };
}

export function defaultStorage() {
  try {
    if (typeof globalThis !== 'undefined' && globalThis.localStorage) return globalThis.localStorage;
  } catch (e) { /* storage blocked (private mode) — fall back */ }
  return memoryStorage();
}

export function newSaveData(seedText) {
  return {
    version: SAVE_VERSION,
    seed: cleanSeedText(seedText),
    createdAt: Date.now(),
    updatedAt: Date.now(),
    player: {
      level: 1, xp: 0, gold: 60, potions: 3,
      hp: null, mana: null,
      inventory: [],
      equipment: { weapon: null, armor: null, accessory: null },
    },
    storage: [],
    deepest: 0,
    quest: null,
    merchant: { stock: [], stale: true },
    settings: { muted: false, showMap: true },
    stats: { kills: 0, deaths: 0, runs: 0, playtime: 0, questTurnIns: 0 },
  };
}

function num(v, def, min, max) {
  const n = Number(v);
  if (!Number.isFinite(n)) return def;
  return Math.max(min, Math.min(max, n));
}

function cleanItems(list, max) {
  if (!Array.isArray(list)) return [];
  return list.filter(validateItem).slice(0, max).map((it) => ({
    id: String(it.id), kind: it.kind, name: String(it.name), icon: String(it.icon),
    rarity: it.rarity, ilvl: Math.round(it.ilvl), price: Math.round(it.price),
    stats: {
      dmgMin: Math.round(it.stats.dmgMin), dmgMax: Math.round(it.stats.dmgMax),
      armor: Math.round(it.stats.armor), hp: Math.round(it.stats.hp),
      mana: Math.round(it.stats.mana), crit: Math.round(it.stats.crit),
      speed: Math.round(it.stats.speed), regen: Math.round(it.stats.regen),
    },
  }));
}

function cleanQuest(q) {
  if (!q || typeof q !== 'object') return null;
  if (!QUEST_TYPES.includes(q.type)) return null;
  const need = Math.round(num(q.need, 1, 1, 999));
  return {
    id: String(q.id || 'q0'),
    type: q.type,
    need,
    progress: Math.round(num(q.progress, 0, 0, need)),
    target: q.target && typeof q.target === 'object'
      ? { kind: String(q.target.kind || 'relic'), id: String(q.target.id || '?'), name: String(q.target.name || '?') }
      : { kind: 'relic', id: '?', name: '?' },
    title: String(q.title || 'Contract'),
    text: String(q.text || ''),
    level: Math.round(num(q.level, 1, 1, 999)),
    reward: {
      gold: Math.round(num(q.reward && q.reward.gold, 50, 0, 1e7)),
      xp: Math.round(num(q.reward && q.reward.xp, 50, 0, 1e7)),
      itemChance: num(q.reward && q.reward.itemChance, 0.45, 0, 1),
      ilvl: Math.round(num(q.reward && q.reward.ilvl, 1, 1, 999)),
    },
  };
}

/** Sanitises an unknown object into a valid save, or returns null when unusable. */
export function sanitizeSave(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const base = newSaveData(raw.seed);
  base.version = SAVE_VERSION;
  const p = raw.player && typeof raw.player === 'object' ? raw.player : {};
  base.seed = cleanSeedText(raw.seed);
  base.createdAt = num(raw.createdAt, Date.now(), 0, Number.MAX_SAFE_INTEGER);
  base.updatedAt = num(raw.updatedAt, Date.now(), 0, Number.MAX_SAFE_INTEGER);
  base.player.level = Math.round(num(p.level, 1, 1, 500));
  base.player.xp = Math.round(num(p.xp, 0, 0, 1e9));
  base.player.gold = Math.round(num(p.gold, base.player.gold, 0, 1e9));
  base.player.potions = Math.round(num(p.potions, 3, 0, 99));
  base.player.hp = p.hp == null ? null : num(p.hp, null, 0, 1e6);
  base.player.mana = p.mana == null ? null : num(p.mana, null, 0, 1e6);
  base.player.inventory = cleanItems(p.inventory, INVENTORY_SLOTS);
  const eq = p.equipment && typeof p.equipment === 'object' ? p.equipment : {};
  for (const slot of ['weapon', 'armor', 'accessory']) {
    base.player.equipment[slot] = validateItem(eq[slot]) ? cleanItems([eq[slot]], 1)[0] : null;
  }
  base.storage = cleanItems(raw.storage, STORAGE_SLOTS);
  base.deepest = Math.round(num(raw.deepest, 0, 0, 9999));
  base.quest = cleanQuest(raw.quest);
  base.merchant.stock = cleanItems(raw.merchant && raw.merchant.stock, 12);
  base.merchant.stale = !!(raw.merchant && raw.merchant.stale);
  const st = raw.settings && typeof raw.settings === 'object' ? raw.settings : {};
  base.settings.muted = !!st.muted;
  base.settings.showMap = st.showMap !== false;
  const stats = raw.stats && typeof raw.stats === 'object' ? raw.stats : {};
  base.stats.kills = Math.round(num(stats.kills, 0, 0, 1e9));
  base.stats.deaths = Math.round(num(stats.deaths, 0, 0, 1e9));
  base.stats.runs = Math.round(num(stats.runs, 0, 0, 1e9));
  base.stats.playtime = num(stats.playtime, 0, 0, 1e9);
  base.stats.questTurnIns = Math.round(num(stats.questTurnIns, 0, 0, 1e9));
  return base;
}

export function serializeSave(data) {
  return JSON.stringify(data);
}

export function deserializeSave(text) {
  if (typeof text !== 'string' || !text.length) return null;
  let raw;
  try { raw = JSON.parse(text); } catch (e) { return null; }
  if (!raw || typeof raw !== 'object' || raw.version !== SAVE_VERSION) return null;
  return sanitizeSave(raw);
}

export class SaveStore {
  constructor(storage) {
    this.storage = storage || defaultStorage();
    this.key = SAVE_KEY;
  }
  load() {
    let text = null;
    try { text = this.storage.getItem(this.key); } catch (e) { return null; }
    return deserializeSave(text);
  }
  write(data) {
    try {
      data.updatedAt = Date.now();
      this.storage.setItem(this.key, serializeSave(data));
      return true;
    } catch (e) { return false; }
  }
  clear() {
    try { this.storage.removeItem(this.key); } catch (e) { /* ignore */ }
  }
}