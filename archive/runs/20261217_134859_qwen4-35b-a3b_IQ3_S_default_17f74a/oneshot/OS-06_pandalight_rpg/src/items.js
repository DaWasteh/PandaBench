/**
 * Item model + procedural item generation. Pure logic (no DOM) so it is testable.
 */
import { RNG } from './rng.js';

export const RARITIES = [
  { id: 'common', name: 'Common', color: '#c6ccd6', mult: 1.0, affixes: 0, weight: 52 },
  { id: 'fine', name: 'Fine', color: '#7ee08a', mult: 1.3, affixes: 1, weight: 26 },
  { id: 'rare', name: 'Rare', color: '#57a6ff', mult: 1.7, affixes: 2, weight: 14 },
  { id: 'epic', name: 'Epic', color: '#b06bff', mult: 2.2, affixes: 3, weight: 6 },
  { id: 'legendary', name: 'Legendary', color: '#ffa22b', mult: 3.0, affixes: 4, weight: 2 },
];

export const RARITY_BY_ID = Object.fromEntries(RARITIES.map((r) => [r.id, r]));

export const ITEM_KINDS = ['weapon', 'armor', 'accessory'];

export const STAT_LABELS = {
  dmgMin: 'Min Damage',
  dmgMax: 'Max Damage',
  armor: 'Armor',
  hp: 'Health',
  mana: 'Mana',
  crit: 'Crit Chance',
  speed: 'Move Speed',
  regen: 'Mana Regen',
};

export const STAT_UNITS = {
  dmgMin: '', dmgMax: '', armor: '', hp: ' HP', mana: ' MP',
  crit: '%', speed: '%', regen: '/s',
};

const BASE_NAMES = {
  weapon: ['Falchion', 'Cleaver', 'Saber', 'Warhook', 'Ashbrand', 'Runeblade'],
  armor: ['Jerkin', 'Hauberk', 'Wardplate', 'Mossweave', 'Bulwark', 'Cuirass'],
  accessory: ['Signet', 'Charm', 'Soulband', 'Whisper', 'Relic', 'Talisman'],
};

const PREFIXES = {
  common: ['Worn', 'Plain', 'Rough', 'Soldier\'s'],
  fine: ['Keen', 'Sturdy', 'Balanced', 'Polished'],
  rare: ['Runed', 'Emberbound', 'Frostmarked', 'Voidtouched'],
  epic: ['Wardenforged', 'Stormcaller', 'Abyssal', 'Dreadbound'],
  legendary: ['Ashen King\'s', 'Worldsplitter', 'Eternal', 'Firstflame'],
};

const SUFFIXES = [
  'of Cinders', 'of the Deep', 'of Hollow Echoes', 'of the Warden',
  'of Slow Ember', 'of the Buried Star', 'of Gnawing Frost', 'of Last Light',
];

const WEAPON_ICONS = ['blade', 'axe', 'staff'];
const ARMOR_ICONS = ['plate', 'cloak'];
const ACC_ICONS = ['ring', 'amulet'];

function emptyStats() {
  return { dmgMin: 0, dmgMax: 0, armor: 0, hp: 0, mana: 0, crit: 0, speed: 0, regen: 0 };
}

export function rollRarity(rng, luck = 0) {
  const entries = RARITIES.map((r) => ({
    r,
    w: r.weight * (1 + luck * (RARITIES.indexOf(r) / (RARITIES.length - 1))),
  }));
  return rng.weighted(entries, (e) => e.w).r;
}

function addAffix(rng, stats, ilvl, rarityMult) {
  const pool = ['armor', 'hp', 'mana', 'crit', 'speed', 'regen', 'dmgMin', 'dmgMax'];
  const stat = rng.pick(pool);
  let amount;
  switch (stat) {
    case 'armor': amount = Math.round((2 + ilvl * 0.7) * rarityMult); break;
    case 'hp': amount = Math.round((6 + ilvl * 1.8) * rarityMult); break;
    case 'mana': amount = Math.round((6 + ilvl * 2.2) * rarityMult); break;
    case 'crit': amount = Math.max(1, Math.round((1 + ilvl * 0.25) * rarityMult)); break;
    case 'speed': amount = Math.max(1, Math.round((2 + ilvl * 0.3) * rarityMult)); break;
    case 'regen': amount = Math.max(1, Math.round((1 + ilvl * 0.2) * rarityMult)); break;
    case 'dmgMin': amount = Math.max(1, Math.round((1 + ilvl * 0.45) * rarityMult)); break;
    default: amount = Math.max(1, Math.round((1 + ilvl * 0.55) * rarityMult)); break;
  }
  stats[stat] += amount;
  return stat;
}

export function generateItem(rng, opts = {}) {
  const ilvl = Math.max(1, Math.round(opts.ilvl == null ? 1 : opts.ilvl));
  const rarity = opts.rarity ? RARITY_BY_ID[opts.rarity] : rollRarity(rng, opts.luck || 0);
  const kind = ITEM_KINDS.includes(opts.kind) ? opts.kind : rng.pick(ITEM_KINDS);
  const stats = emptyStats();

  if (kind === 'weapon') {
    const min = Math.round((3 + ilvl * 1.5) * rarity.mult * rng.range(0.9, 1.1));
    stats.dmgMin = Math.max(1, min);
    stats.dmgMax = stats.dmgMin + Math.max(2, Math.round((3 + ilvl * 1.3) * rarity.mult * rng.range(0.85, 1.2)));
    if (rng.chance(0.55)) stats.crit += 2;
  } else if (kind === 'armor') {
    stats.armor = Math.max(1, Math.round((2 + ilvl * 1.15) * rarity.mult * rng.range(0.9, 1.15)));
    stats.hp = Math.max(1, Math.round((5 + ilvl * 2.2) * rarity.mult * rng.range(0.9, 1.1)));
  } else {
    stats.mana = Math.max(3, Math.round((8 + ilvl * 3) * rarity.mult * rng.range(0.9, 1.1)));
    stats.crit += Math.max(1, Math.round((1 + ilvl * 0.35) * rarity.mult));
    stats.speed += Math.max(1, Math.round(rng.range(1, 3) * rarity.mult));
    if (rng.chance(0.6)) stats.regen += Math.max(1, Math.round(rng.range(1, 3) * rarity.mult));
    stats.armor += Math.round(rng.range(0, 1 + ilvl * 0.2));
  }

  for (let i = 0; i < rarity.affixes; i++) addAffix(rng, stats, ilvl, rarity.mult);

  const icons = kind === 'weapon' ? WEAPON_ICONS : kind === 'armor' ? ARMOR_ICONS : ACC_ICONS;
  const icon = rng.pick(icons);
  const base = rng.pick(BASE_NAMES[kind]);
  const pre = rarity.id === 'common' ? rng.pick(PREFIXES.common) : rng.pick(PREFIXES[rarity.id]);
  const suffix = rarity.affixes >= 2 ? ' ' + rng.pick(SUFFIXES) : '';
  const name = `${pre} ${base}${suffix}`;

  const statValue = Object.values(stats).reduce((a, b) => a + b, 0);
  const price = Math.max(1, Math.round((12 + ilvl * 9) * rarity.mult * (1 + statValue * 0.02) * rng.range(0.9, 1.15)));

  return {
    id: `${rarity.id}-${kind}-${ilvl}-${Math.floor(rng.next() * 1e9).toString(36)}`,
    kind, name, icon,
    rarity: rarity.id,
    ilvl,
    stats,
    price,
  };
}

export function generateItemSet(rng, count, opts) {
  const out = [];
  for (let i = 0; i < count; i++) out.push(generateItem(rng, opts));
  return out;
}

export function sellValue(item) {
  if (!item) return 0;
  return Math.max(1, Math.round(item.price * 0.45));
}

export function potionPrice(playerLevel) {
  return 20 + playerLevel * 6;
}

export function itemPower(item) {
  if (!item) return 0;
  const s = item.stats;
  return (s.dmgMin + s.dmgMax) * 1.4 + s.armor * 1.6 + s.hp * 0.35 + s.mana * 0.3 + s.crit * 2 + s.speed * 2 + s.regen * 3;
}

export function rarityColor(id) {
  const r = RARITY_BY_ID[id];
  return r ? r.color : '#c6ccd6';
}

export function rarityName(id) {
  const r = RARITY_BY_ID[id];
  return r ? r.name : 'Unknown';
}

export function validateItem(item) {
  if (!item || typeof item !== 'object') return false;
  if (!ITEM_KINDS.includes(item.kind)) return false;
  if (!RARITY_BY_ID[item.rarity]) return false;
  if (typeof item.name !== 'string' || item.name.length === 0) return false;
  if (!Number.isFinite(item.ilvl) || item.ilvl < 1) return false;
  if (!Number.isFinite(item.price) || item.price < 1) return false;
  const s = item.stats;
  if (!s || typeof s !== 'object') return false;
  for (const key of Object.keys(STAT_LABELS)) {
    const v = s[key];
    if (!Number.isFinite(v) || v < 0) return false;
  }
  return true;
}

/** Build tooltip content for an item, optionally comparing against an equipped item. */
export function describeItem(item, compareItem) {
  const r = RARITY_BY_ID[item.rarity];
  const lines = [];
  for (const key of Object.keys(STAT_LABELS)) {
    const v = item.stats[key];
    if (v > 0) lines.push({ text: `${STAT_LABELS[key]} +${v}${STAT_UNITS[key]}`, key });
  }
  const kindLabel = item.kind === 'weapon' ? 'Weapon' : item.kind === 'armor' ? 'Armor' : 'Accessory';
  let cmp = null;
  if (compareItem && compareItem !== item) {
    cmp = [];
    for (const key of Object.keys(STAT_LABELS)) {
      const d = Math.round((item.stats[key] - compareItem.stats[key]) * 10) / 10;
      if (Math.abs(d) < 0.05) continue;
      cmp.push({
        text: `${STAT_LABELS[key]} ${d > 0 ? '+' : ''}${d}${STAT_UNITS[key]}`,
        cls: d > 0 ? 'delta-pos' : 'delta-neg',
      });
    }
  }
  return {
    name: item.name,
    nameClass: `t-${item.rarity}`,
    kind: `${kindLabel} · ${r ? r.name : '?'} · item lvl ${item.ilvl}`,
    lines,
    price: item.price,
    compare: cmp,
    compareName: compareItem ? compareItem.name : null,
  };
}

/** Deterministic helper used by tests / new game setup. */
export function starterLoadout(seedText) {
  const rng = new RNG(`loadout|${seedText}`);
  return {
    weapon: generateItem(rng, { ilvl: 1, kind: 'weapon', rarity: 'common' }),
    armor: generateItem(rng, { ilvl: 1, kind: 'armor', rarity: 'common' }),
    accessory: null,
  };
}