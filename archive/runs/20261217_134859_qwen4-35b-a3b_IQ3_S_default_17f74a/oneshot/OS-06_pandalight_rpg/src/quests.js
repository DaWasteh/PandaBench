/** Repeatable, procedurally parameterised quests. Pure logic, no DOM. */
import { ENEMY_TYPES } from './config.js';

export const QUEST_TYPES = ['kill', 'collect', 'depth'];

const RELIC_NAMES = [
  'Warden Sigil', 'Emberheart', 'Hollow Fang', 'Void Glass',
  'Mossbound Relic', 'Sunken Idol', 'Cinder Key', 'Pale Lantern',
];

const QUEST_FLAVOUR = {
  kill: [
    'The tunnels crawl with {name}. Thin them out — {need} of them.',
    'Word is the {name} packs the lower halls. Bring me {need} proof.',
  ],
  collect: [
    'Diggers keep finding {name} down there. Recover {need} for my archive.',
    'The {name} hums with old magic. I need {need} intact.',
  ],
  depth: [
    'Prove your nerve: reach depth {need} of the Emberdeep.',
    'Go where the light dies. Reach depth {need} and mark the map.',
  ],
};

let questSeq = 1;

export function resetQuestSeq() { questSeq = 1; }

export function generateQuest(rng, ctx = {}) {
  const playerLevel = Math.max(1, ctx.playerLevel || 1);
  const depth = Math.max(1, ctx.depth || 1);
  const type = rng.pick(QUEST_TYPES);
  const q = {
    id: 'q' + (questSeq++) + '-' + Math.floor(rng.next() * 1e6).toString(36),
    type,
    need: 1,
    progress: 0,
    target: null,
    title: '',
    text: '',
    level: playerLevel,
    reward: { gold: 0, xp: 0, itemChance: 0.45, ilvl: Math.max(1, playerLevel) },
  };

  if (type === 'kill') {
    const pool = ['grubmaw', 'spitter', 'cinderling'];
    if (depth >= 5) pool.push('grubmaw', 'spitter');
    const typeId = rng.pick(pool);
    const def = ENEMY_TYPES[typeId];
    q.target = { kind: 'enemy', id: typeId, name: def.name };
    q.need = Math.min(18, 5 + Math.floor(playerLevel * 0.8) + rng.int(0, 3));
  } else if (type === 'collect') {
    const name = rng.pick(RELIC_NAMES);
    q.target = { kind: 'relic', id: name, name };
    q.need = Math.min(9, 3 + Math.floor(playerLevel / 3) + rng.int(0, 2));
  } else {
    const target = Math.max(2, depth + rng.int(1, 2) + Math.floor(playerLevel / 4));
    q.target = { kind: 'depth', id: 'depth', name: 'Depth ' + target };
    q.need = target;
  }

  const flavour = rng.pick(QUEST_FLAVOUR[type])
    .replace('{name}', q.target ? q.target.name : '')
    .replace('{need}', String(q.need));
  q.title = type === 'kill' ? `Cull the ${q.target.name}`
    : type === 'collect' ? `Recover ${q.need} ${q.target.name}${q.need > 1 ? 's' : ''}`
    : `Delve to Depth ${q.need}`;
  q.text = flavour;

  const scale = 1 + (playerLevel - 1) * 0.35 + (q.need - 1) * 0.08;
  q.reward.gold = Math.round((55 + 22 * playerLevel) * scale);
  q.reward.xp = Math.round((60 + 26 * playerLevel) * scale);
  return q;
}

export function isQuestComplete(q) {
  if (!q) return false;
  return q.progress >= q.need;
}

export function questProgressText(q) {
  if (!q) return '';
  return `${Math.min(q.progress, q.need)} / ${q.need}`;
}

export function onKill(q, enemyTypeId) {
  if (!q || q.type !== 'kill') return false;
  if (!q.target || q.target.id !== enemyTypeId) return false;
  if (isQuestComplete(q)) return false;
  q.progress++;
  return true;
}

export function onCollect(q) {
  if (!q || q.type !== 'collect') return false;
  if (isQuestComplete(q)) return false;
  q.progress++;
  return true;
}

export function onDepth(q, depth) {
  if (!q || q.type !== 'depth') return false;
  if (depth <= q.progress) return false;
  q.progress = depth;
  return true;
}

export function questRewardText(q) {
  if (!q) return '';
  return `${q.reward.gold} gold · ${q.reward.xp} XP · chance of magic item`;
}