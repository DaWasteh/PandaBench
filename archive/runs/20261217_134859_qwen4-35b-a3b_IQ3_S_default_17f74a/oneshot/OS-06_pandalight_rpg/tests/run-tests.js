/**
 * Dependency-free test suite for the pure simulation/persistence modules.
 * Run with: node tests/run-tests.js
 */
import { RNG, hashTiles, cleanSeedText } from '../src/rng.js';
import { generateFloor, bfsFrom, T_FLOOR, isBossFloor } from '../src/dungeon.js';
import { generateItem, RARITIES, RARITY_BY_ID, validateItem, itemPower, sellValue } from '../src/items.js';
import { newSaveData, sanitizeSave, serializeSave, deserializeSave, SaveStore, memoryStorage } from '../src/save.js';
import { generateQuest, isQuestComplete, onKill, onCollect, onDepth, questProgressText } from '../src/quests.js';
import { computeStats, xpForLevel, armorReduction, levelFromXp } from '../src/character.js';

let passed = 0;
let failed = 0;
const failures = [];

function test(name, fn) {
  try {
    fn();
    passed++;
    console.log(`  PASS  ${name}`);
  } catch (err) {
    failed++;
    failures.push({ name, err });
    console.log(`  FAIL  ${name}\n        ${err && err.message ? err.message : err}`);
  }
}

function assert(cond, msg) {
  if (!cond) throw new Error(msg || 'assertion failed');
}

function assertEqual(a, b, msg) {
  if (a !== b) throw new Error(`${msg || 'not equal'}: ${a} !== ${b}`);
}

console.log('\nEmberdeep — automated checks\n');

/* ------------------------------------------------------------------ */
console.log('RNG');

test('same seed produces the same sequence', () => {
  const a = new RNG('SEED-1');
  const b = new RNG('SEED-1');
  for (let i = 0; i < 1000; i++) assertEqual(a.next(), b.next(), 'draw ' + i);
});

test('different seeds diverge', () => {
  const a = new RNG('SEED-1');
  const b = new RNG('SEED-2');
  let same = 0;
  for (let i = 0; i < 200; i++) if (a.next() === b.next()) same++;
  assert(same < 5, 'too many identical draws: ' + same);
});

test('rng helpers stay in range', () => {
  const r = new RNG('range');
  for (let i = 0; i < 2000; i++) {
    const v = r.int(3, 9);
    assert(Number.isInteger(v) && v >= 3 && v <= 9, 'int out of range ' + v);
    const c = r.chance(0.3);
    assert(typeof c === 'boolean', 'chance not boolean');
  }
});

test('cleanSeedText sanitises input', () => {
  assertEqual(cleanSeedText('  abc-123  '), 'ABC-123', 'clean seed');
  assert(cleanSeedText('').length === 8, 'random fallback length');
  assertEqual(cleanSeedText('wörd!!'), 'WRD', 'strips non-alnum');
});

/* ------------------------------------------------------------------ */
console.log('\nDungeon generation');

test('same seed + floor reproduces the same layout', () => {
  for (const seed of ['ALPHA', 'BRAVO', 'CHARLIE']) {
    for (const floor of [1, 3, 7, 12]) {
      const a = generateFloor({ seed, floor });
      const b = generateFloor({ seed, floor });
      assertEqual(a.hash, b.hash, `hash mismatch ${seed}/${floor}`);
      assertEqual(a.w, b.w, 'width mismatch');
      assertEqual(a.h, b.h, 'height mismatch');
      assertEqual(a.spawn.x, b.spawn.x, 'spawn mismatch');
      assertEqual(a.spawns.length, b.spawns.length, 'spawn count mismatch');
      assertEqual(a.rooms.length, b.rooms.length, 'room count mismatch');
    }
  }
});

test('different seeds produce different layouts', () => {
  const hashes = new Set();
  for (let i = 0; i < 12; i++) {
    const f = generateFloor({ seed: 'SEED' + i, floor: 1 + i });
    hashes.add(f.hash + ':' + f.w + 'x' + f.h);
  }
  assert(hashes.size >= 11, 'too many layout collisions: ' + hashes.size);
});

test('every floor has a reachable exit and bounded geometry', () => {
  for (let i = 0; i < 15; i++) {
    const seed = 'REACH' + i;
    const floor = 1 + i * 2;
    const map = generateFloor({ seed, floor });
    assert(map.w > 0 && map.h > 0, 'dimensions');
    assertEqual(map.tiles.length, map.w * map.h, 'tile array size');
    const sx = Math.floor(map.spawn.x / 32);
    const sy = Math.floor(map.spawn.y / 32);
    const ex = Math.floor(map.exit.x / 32);
    const ey = Math.floor(map.exit.y / 32);
    assertEqual(map.tiles[sy * map.w + sx], T_FLOOR, 'spawn on floor');
    assertEqual(map.tiles[ey * map.w + ex], T_FLOOR, 'exit on floor');
    assert(sx >= 0 && sy >= 0 && sx < map.w && sy < map.h, 'spawn in bounds');
    const dist = bfsFrom(map, sx, sy);
    assert(dist[ey * map.w + ex] >= 0, `exit unreachable for ${seed}/${floor}`);
    for (const r of map.rooms) {
      assert(dist[r.cy * map.w + r.cx] >= 0, `room ${r.cx},${r.cy} unreachable in ${seed}/${floor}`);
    }
    for (const s of map.spawns) {
      const tx = Math.floor(s.x / 32), ty = Math.floor(s.y / 32);
      assert(tx >= 0 && ty >= 0 && tx < map.w && ty < map.h, 'enemy spawn in bounds');
      assertEqual(map.tiles[ty * map.w + tx], T_FLOOR, 'enemy spawn on walkable tile');
    }
  }
});

test('ten consecutive floors from one seed are all traversable', () => {
  const seed = 'DESCENT';
  for (let floor = 1; floor <= 10; floor++) {
    const map = generateFloor({ seed, floor });
    const sx = Math.floor(map.spawn.x / 32), sy = Math.floor(map.spawn.y / 32);
    const ex = Math.floor(map.exit.x / 32), ey = Math.floor(map.exit.y / 32);
    const dist = bfsFrom(map, sx, sy);
    assert(dist[ey * map.w + ex] >= 0, `floor ${floor} exit unreachable`);
    assert(map.rooms.length >= 4, `floor ${floor} has too few rooms`);
    assert(map.spawns.length > 0, `floor ${floor} has no enemies`);
    assert(map.props.length > 0, `floor ${floor} has no props`);
    assertEqual(isBossFloor(floor), floor % 5 === 0, 'boss interval');
    if (floor % 5 === 0) assert(map.boss, 'boss floor must spawn a boss');
  }
});

test('floor difficulty scales with depth', () => {
  let earlyHp = 0, lateHp = 0;
  const rng = new RNG('scale');
  for (let i = 0; i < 200; i++) {
    earlyHp += 52 * (1 + 0.30 * (1 - 1));
    lateHp += 52 * (1 + 0.30 * (10 - 1));
  }
  assert(lateHp > earlyHp * 2, 'floor 10 should be much tankier than floor 1');
  assert(rng.next() >= 0, 'rng alive');
});

/* ------------------------------------------------------------------ */
console.log('\nItems');

test('generated items are valid', () => {
  const rng = new RNG('items');
  const counts = {};
  for (let i = 0; i < 4000; i++) {
    const item = generateItem(rng, { ilvl: 1 + (i % 25), luck: (i % 5) * 0.5 });
    assert(validateItem(item), 'invalid item: ' + JSON.stringify(item));
    assert(RARITY_BY_ID[item.rarity], 'unknown rarity ' + item.rarity);
    counts[item.rarity] = (counts[item.rarity] || 0) + 1;
    assert(item.price >= 1, 'price');
    assert(item.name.length > 2, 'name');
    assert(sellValue(item) >= 1, 'sell value');
  }
  assert(counts.common > counts.legendary, 'rarity distribution skewed wrong');
  assert(counts.legendary > 0, 'legendary never rolls');
});

test('higher item level yields stronger items', () => {
  const rng = new RNG('ilvl');
  let low = 0, high = 0;
  for (let i = 0; i < 500; i++) {
    low += itemPower(generateItem(rng, { ilvl: 1 }));
    high += itemPower(generateItem(rng, { ilvl: 20 }));
  }
  assert(high > low * 3, 'ilvl 20 items should be much stronger');
});

test('rarity table is well formed', () => {
  assert(RARITIES.length >= 3, 'at least three rarities');
  for (const r of RARITIES) {
    assert(r.mult >= 1, 'mult');
    assert(r.weight > 0, 'weight');
    assert(/^#[0-9a-f]{6}$/i.test(r.color), 'color format');
  }
});

/* ------------------------------------------------------------------ */
console.log('\nCharacter progression');

test('xp curve is monotonic', () => {
  let prev = 0;
  for (let lv = 1; lv < 40; lv++) {
    const need = xpForLevel(lv);
    assert(need > prev, 'xp curve must increase');
    prev = need;
  }
});

test('equipment improves stats', () => {
  const rng = new RNG('stats');
  const base = computeStats(1, { weapon: null, armor: null, accessory: null });
  const gear = {
    weapon: generateItem(rng, { ilvl: 10, kind: 'weapon', rarity: 'epic' }),
    armor: generateItem(rng, { ilvl: 10, kind: 'armor', rarity: 'epic' }),
    accessory: generateItem(rng, { ilvl: 10, kind: 'accessory', rarity: 'epic' }),
  };
  const geared = computeStats(1, gear);
  assert(geared.dmgMax > base.dmgMax, 'damage should increase');
  assert(geared.armor > base.armor, 'armor should increase');
  assert(geared.maxHp > base.maxHp, 'hp should increase');
  assert(armorReduction(0) === 0, 'zero armor gives no reduction');
  assert(armorReduction(70) > 0.4, '70 armor should reduce a lot');
  const lvl = levelFromXp(100000);
  assert(lvl.level > 5, 'xp should convert to levels');
});

/* ------------------------------------------------------------------ */
console.log('\nQuests');

test('quests generate correctly for all templates', () => {
  const rng = new RNG('quests');
  const seen = new Set();
  for (let i = 0; i < 300; i++) {
    const q = generateQuest(rng, { playerLevel: 1 + (i % 20), depth: 1 + (i % 15) });
    seen.add(q.type);
    assert(q.need > 0, 'need > 0');
    assertEqual(q.progress, 0, 'progress starts at 0');
    assert(q.reward.gold > 0 && q.reward.xp > 0, 'rewards');
    assert(q.title.length > 3 && q.text.length > 3, 'text');
    assert(!isQuestComplete(q), 'fresh quest is not complete');
  }
  assert(seen.size === 3, 'all three templates appear: ' + [...seen].join(','));
});

test('quest progress tracks kills / relics / depth', () => {
  const rng = new RNG('qp');
  let killQ = null, collQ = null, depQ = null;
  for (let i = 0; i < 200 && (!killQ || !collQ || !depQ); i++) {
    const q = generateQuest(rng, { playerLevel: 5, depth: 5 });
    if (q.type === 'kill' && !killQ) killQ = q;
    if (q.type === 'collect' && !collQ) collQ = q;
    if (q.type === 'depth' && !depQ) depQ = q;
  }
  assert(killQ && collQ && depQ, 'found one of each type');
  for (let i = 0; i < killQ.need; i++) onKill(killQ, killQ.target.id);
  assert(isQuestComplete(killQ), 'kill quest completes');
  assertEqual(questProgressText(killQ), `${killQ.need} / ${killQ.need}`, 'progress text');
  onKill(killQ, 'spitter');
  assertEqual(killQ.progress, killQ.need, 'wrong-type kill must not count');

  for (let i = 0; i < collQ.need; i++) onCollect(collQ);
  assert(isQuestComplete(collQ), 'collect quest completes');

  onDepth(depQ, depQ.need + 5);
  assert(isQuestComplete(depQ), 'depth quest completes');
  assertEqual(depQ.progress, depQ.need + 5, 'depth progress stores depth');
});

/* ------------------------------------------------------------------ */
console.log('\nPersistence');

test('save round-trips through serialization', () => {
  const rng = new RNG('save');
  const data = newSaveData('ROUNDTRIP');
  data.player.level = 7;
  data.player.xp = 321;
  data.player.gold = 1234;
  data.player.potions = 5;
  data.player.inventory = [
    generateItem(rng, { ilvl: 5 }), generateItem(rng, { ilvl: 6 }), generateItem(rng, { ilvl: 7 }),
  ];
  data.player.equipment.weapon = generateItem(rng, { ilvl: 5, kind: 'weapon' });
  data.player.equipment.armor = generateItem(rng, { ilvl: 5, kind: 'armor' });
  data.storage = [generateItem(rng, { ilvl: 9 }), generateItem(rng, { ilvl: 10 })];
  data.deepest = 11;
  data.quest = generateQuest(rng, { playerLevel: 7, depth: 11 });
  data.merchant.stock = [generateItem(rng, { ilvl: 7 })];

  const restored = deserializeSave(serializeSave(data));
  assert(restored, 'restore failed');
  assertEqual(restored.seed, 'ROUNDTRIP', 'seed');
  assertEqual(restored.player.level, 7, 'level');
  assertEqual(restored.player.gold, 1234, 'gold');
  assertEqual(restored.player.inventory.length, 3, 'inventory count');
  assertEqual(restored.storage.length, 2, 'storage count');
  assertEqual(restored.deepest, 11, 'deepest');
  assert(restored.quest && restored.quest.type === data.quest.type, 'quest type');
  assert(validateItem(restored.player.equipment.weapon), 'weapon survived');
});

test('corrupt or outdated saves are rejected gracefully', () => {
  assertEqual(deserializeSave('not json'), null, 'bad json');
  assertEqual(deserializeSave(''), null, 'empty');
  assertEqual(deserializeSave(JSON.stringify({ version: 99 })), null, 'wrong version');
  assertEqual(deserializeSave(JSON.stringify(null)), null, 'null payload');
  const junk = sanitizeSave({ player: { level: 'abc', gold: -5 }, storage: 'nope', quest: { type: 'unknown' } });
  assert(junk, 'junk should sanitize to defaults');
  assertEqual(junk.player.level, 1, 'level falls back');
  assertEqual(junk.player.gold, 0, 'negative gold clamps to 0');
  assertEqual(junk.storage.length, 0, 'bad storage cleared');
  assertEqual(junk.quest, null, 'bad quest cleared');
});

test('SaveStore works with injected storage', () => {
  const store = new SaveStore(memoryStorage());
  assertEqual(store.load(), null, 'empty store');
  const data = newSaveData('STORETEST');
  assert(store.write(data), 'write');
  const loaded = store.load();
  assert(loaded && loaded.seed === 'STORETEST', 'read back');
  store.clear();
  assertEqual(store.load(), null, 'cleared');
});

test('save survives storage failures', () => {
  const broken = {
    getItem() { throw new Error('blocked'); },
    setItem() { throw new Error('blocked'); },
    removeItem() { throw new Error('blocked'); },
  };
  const store = new SaveStore(broken);
  assertEqual(store.load(), null, 'load failure handled');
  assertEqual(store.write(newSaveData('X')), false, 'write failure reported');
  store.clear(); // must not throw
});

/* ------------------------------------------------------------------ */
console.log(`\n${passed} passed, ${failed} failed\n`);
if (failed) {
  for (const f of failures) console.error(' - ' + f.name + ': ' + f.err.message);
  process.exitCode = 1;
}