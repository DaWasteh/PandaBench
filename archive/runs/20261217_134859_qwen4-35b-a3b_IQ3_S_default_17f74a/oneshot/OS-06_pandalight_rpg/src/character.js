/** Character progression maths. Pure logic, no DOM. */
import { PLAYER } from './config.js';
import { itemPower } from './items.js';

export function xpForLevel(level) {
  const lv = Math.max(1, level | 0);
  return Math.floor(45 + 34 * Math.pow(lv, 1.45));
}

export function computeStats(level, equipment) {
  const lv = Math.max(1, level | 0);
  const s = {
    maxHp: PLAYER.baseHp + PLAYER.hpPerLevel * (lv - 1),
    maxMana: PLAYER.baseMana + PLAYER.manaPerLevel * (lv - 1),
    dmgMin: PLAYER.baseDamage[0],
    dmgMax: PLAYER.baseDamage[1],
    armor: 0,
    crit: 5,
    speed: 0,
    regen: 0,
    power: 10,
  };
  const slots = ['weapon', 'armor', 'accessory'];
  for (const slot of slots) {
    const item = equipment && equipment[slot];
    if (!item) continue;
    s.dmgMin += item.stats.dmgMin;
    s.dmgMax += item.stats.dmgMax;
    s.armor += item.stats.armor;
    s.maxHp += item.stats.hp;
    s.maxMana += item.stats.mana;
    s.crit += item.stats.crit;
    s.speed += item.stats.speed;
    s.regen += item.stats.regen;
    s.power += itemPower(item);
  }
  s.dmgMin = Math.max(1, Math.round(s.dmgMin));
  s.dmgMax = Math.max(s.dmgMin + 1, Math.round(s.dmgMax));
  s.armor = Math.max(0, Math.round(s.armor));
  s.crit = Math.max(0, Math.min(75, Math.round(s.crit)));
  s.maxHp = Math.max(1, Math.round(s.maxHp));
  s.maxMana = Math.max(1, Math.round(s.maxMana));
  return s;
}

export function armorReduction(armor) {
  const a = Math.max(0, armor);
  return a / (a + 70);
}

export function levelFromXp(xp) {
  let level = 1;
  let rest = Math.max(0, xp | 0);
  let guard = 0;
  while (rest >= xpForLevel(level) && guard < 500) {
    rest -= xpForLevel(level);
    level++;
    guard++;
  }
  return { level, xp: rest };
}