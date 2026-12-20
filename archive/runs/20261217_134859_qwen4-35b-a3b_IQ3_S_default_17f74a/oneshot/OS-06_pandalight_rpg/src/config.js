/**
 * Emberdeep — central tuning + palette data.
 * Pure data only: safe to import from node-based tests (no DOM access).
 */

export const TILE = 32;
export const VIEW_W = 640;   // virtual view width in world units (16:9)
export const VIEW_H = 360;   // virtual view height in world units
export const SAVE_KEY = 'emberdeep.save.v1';
export const SAVE_VERSION = 1;
export const INVENTORY_SLOTS = 24;
export const STORAGE_SLOTS = 36;
export const BOSS_INTERVAL = 5;
export const MAX_PARTICLES = 900;
export const MAX_TEXTS = 80;

export const PALETTE = {
  ink: '#05070c',
  stoneDark: '#1e2230',
  stone: '#333a48',
  stoneLight: '#4b5468',
  wood: '#4b3524',
  woodLight: '#6d4c31',
  metal: '#8d97a8',
  moss: '#3d6b4a',
  ember: '#ff8a2b',
  emberHot: '#ffd36e',
  magic: '#71c8ff',
  magicHot: '#b98bff',
  blood: '#8e1f2c',
  gold: '#ffcf5c',
  parchment: '#e8dcc0',
};

export const PLAYER = {
  radius: 9,
  baseSpeed: 134,
  baseHp: 100,
  hpPerLevel: 13,
  baseMana: 60,
  manaPerLevel: 7,
  baseDamage: [7, 11],
  attackCooldown: 0.34,
  attackRange: 44,
  attackArc: 1.5,
  dashSpeed: 470,
  dashTime: 0.16,
  dashCooldown: 1.05,
  dashInvuln: 0.30,
  manaRegen: 4.5,
  potionHealFrac: 0.45,
  startPotions: 3,
  magic: {
    name: 'Emberlance',
    cost: 9,
    cooldown: 0.28,
    speed: 440,
    damage: 11,
    perLevel: 2.2,
    radius: 6,
    life: 0.85,
  },
};

export const ENEMY_TYPES = {
  grubmaw: {
    id: 'grubmaw', name: 'Grubmaw', role: 'melee',
    hp: 52, dmg: 13, speed: 62, radius: 13, xp: 13, gold: [2, 8],
    aggro: 300, attackRange: 38, windup: 0.42, cooldown: 1.05, reach: 46,
  },
  spitter: {
    id: 'spitter', name: 'Blightspitter', role: 'ranged',
    hp: 34, dmg: 12, speed: 52, radius: 11, xp: 15, gold: [3, 9],
    aggro: 380, keepMin: 150, keepMax: 250, windup: 0.55, cooldown: 1.7,
    proj: { speed: 210, radius: 5, life: 2.4, color: '#a8ff5c' },
  },
  cinderling: {
    id: 'cinderling', name: 'Cinderling', role: 'charger',
    hp: 26, dmg: 10, speed: 104, radius: 10, xp: 11, gold: [1, 5],
    aggro: 340, attackRange: 130, windup: 0.30, cooldown: 1.25,
    lungeSpeed: 330, lungeTime: 0.32,
  },
  warden: {
    id: 'warden', name: 'Ashen Warden', role: 'boss',
    hp: 560, dmg: 22, speed: 58, radius: 26, xp: 420, gold: [90, 170],
    aggro: 460, attackRange: 60, windup: 0.70, cooldown: 1.9,
  },
};

export const THEMES = [
  {
    id: 'crypt', name: 'Sunken Crypt',
    floor: ['#232833', '#2a3040'], grout: '#171b25',
    wall: ['#3a4252', '#272d3a'], wallTop: '#4a5468',
    accent: '#3f6f5a', glow: '#7fe0b8', fog: '#0a1018',
    props: ['pillar', 'bones', 'rubble', 'crystal', 'mushroom', 'statue'],
    ambient: 'rgba(6,9,16,0.90)',
  },
  {
    id: 'forge', name: 'Ember Forge',
    floor: ['#2c2320', '#352a26'], grout: '#1c1614',
    wall: ['#463430', '#2e2320'], wallTop: '#5c453a',
    accent: '#ff7a2a', glow: '#ffb066', fog: '#150b07',
    props: ['pillar', 'rubble', 'chains', 'emberpit', 'anvil', 'bones'],
    ambient: 'rgba(12,6,4,0.88)',
  },
  {
    id: 'crystal', name: 'Crystal Deep',
    floor: ['#20232f', '#272b3a'], grout: '#14161f',
    wall: ['#3a3550', '#282438'], wallTop: '#4c4470',
    accent: '#7f6bff', glow: '#b0a2ff', fog: '#0a0a16',
    props: ['pillar', 'crystal', 'statue', 'rubble', 'mushroom', 'bones'],
    ambient: 'rgba(7,6,18,0.90)',
  },
];

export const TOWN_THEME = {
  id: 'town', name: 'Emberhold',
  floor: ['#3a3527', '#433c2c'], grout: '#241f16',
  wall: ['#4a3a29', '#2e2419'], wallTop: '#6b543a',
  accent: '#ffb457', glow: '#ffd08a', fog: '#140f0a',
  ambient: 'rgba(10,8,6,0.55)',
};

export const CONTROLS_HINT =
  'WASD move · LMB attack · RMB Emberlance · SPACE dash · E interact · Q potion · I inventory · M map · ESC pause';