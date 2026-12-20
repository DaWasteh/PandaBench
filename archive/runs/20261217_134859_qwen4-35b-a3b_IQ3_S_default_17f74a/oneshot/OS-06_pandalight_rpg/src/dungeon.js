/**
 * Seeded endless dungeon generation. Pure logic (no DOM) → unit-testable.
 * Determinism: identical (seed, floor) always yields the identical layout.
 */
import { RNG, hashTiles } from './rng.js';
import { THEMES, TILE, BOSS_INTERVAL, ENEMY_TYPES } from './config.js';

export const T_ROCK = 0;
export const T_FLOOR = 1;
export const T_WALL = 2;

export function inBounds(map, tx, ty) {
  return tx >= 0 && ty >= 0 && tx < map.w && ty < map.h;
}

export function isSolidTile(map, tx, ty) {
  if (!inBounds(map, tx, ty)) return true;
  return map.tiles[ty * map.w + tx] !== T_FLOOR;
}

export function solidAt(map, px, py) {
  return isSolidTile(map, Math.floor(px / TILE), Math.floor(py / TILE));
}

export function bfsFrom(map, sx, sy) {
  const dist = new Int32Array(map.w * map.h).fill(-1);
  if (isSolidTile(map, sx, sy)) return dist;
  const start = sy * map.w + sx;
  dist[start] = 0;
  const queue = [start];
  let head = 0;
  while (head < queue.length) {
    const i = queue[head++];
    const x = i % map.w;
    const y = (i - x) / map.w;
    const d = dist[i];
    if (x > 0) { const n = i - 1; if (dist[n] === -1 && map.tiles[n] === T_FLOOR) { dist[n] = d + 1; queue.push(n); } }
    if (x < map.w - 1) { const n = i + 1; if (dist[n] === -1 && map.tiles[n] === T_FLOOR) { dist[n] = d + 1; queue.push(n); } }
    if (y > 0) { const n = i - map.w; if (dist[n] === -1 && map.tiles[n] === T_FLOOR) { dist[n] = d + 1; queue.push(n); } }
    if (y < map.h - 1) { const n = i + map.w; if (dist[n] === -1 && map.tiles[n] === T_FLOOR) { dist[n] = d + 1; queue.push(n); } }
  }
  return dist;
}

export function isBossFloor(floor) {
  return floor > 0 && floor % BOSS_INTERVAL === 0;
}

export function generateFloor(opts) {
  const seed = String(opts.seed == null ? 'default' : opts.seed);
  const floor = Math.max(1, Math.floor(opts.floor || 1));
  const rng = new RNG(`emberdeep|${seed}|f${floor}`);
  const theme = floor % 5 === 0 ? THEMES[floor % THEMES.length] : THEMES[(floor + Math.floor(rng.next() * 3)) % THEMES.length];

  const w = Math.min(140, 74 + floor * 2 + rng.int(0, 14));
  const h = Math.min(110, 56 + Math.floor(floor * 1.4) + rng.int(0, 10));
  const tiles = new Uint8Array(w * h); // all ROCK

  const setFloor = (x, y) => {
    if (x >= 1 && y >= 1 && x < w - 1 && y < h - 1) tiles[y * w + x] = T_FLOOR;
  };
  const carveRect = (x, y, rw, rh) => {
    for (let j = y; j < y + rh; j++) for (let i = x; i < x + rw; i++) setFloor(i, j);
  };
  const carveH = (x0, x1, y, thick) => {
    const a = Math.max(1, Math.min(x0, x1)), b = Math.min(w - 2, Math.max(x0, x1));
    for (let x = a; x <= b; x++) for (let k = 0; k < thick; k++) setFloor(x, y + k);
  };
  const carveV = (y0, y1, x, thick) => {
    const a = Math.max(1, Math.min(y0, y1)), b = Math.min(h - 2, Math.max(y0, y1));
    for (let y = a; y <= b; y++) for (let k = 0; k < thick; k++) setFloor(x + k, y);
  };
  const corridor = (x0, y0, x1, y1) => {
    if (rng.chance(0.5)) { carveH(x0, x1, y0, 2); carveV(y0, y1, x1, 2); }
    else { carveV(y0, y1, x0, 2); carveH(x0, x1, y1, 2); }
  };

  /* ---- rooms on a coarse grid: guarantees no overlap ---- */
  const cellW = 20, cellH = 16;
  const cols = Math.max(2, Math.floor((w - 6) / cellW));
  const rows = Math.max(2, Math.floor((h - 6) / cellH));
  const cells = [];
  for (let cy = 0; cy < rows; cy++) for (let cx = 0; cx < cols; cx++) cells.push({ cx, cy });
  rng.shuffle(cells);
  const roomCount = Math.max(4, Math.min(cells.length, 5 + Math.floor(floor * 0.7) + rng.int(0, 3)));
  const rooms = [];
  for (let i = 0; i < roomCount; i++) {
    const cell = cells[i];
    const maxW = Math.min(13, cellW - 5), minW = Math.min(6, maxW);
    const maxH = Math.min(11, cellH - 4), minH = Math.min(5, maxH);
    const rw = rng.int(minW, maxW);
    const rh = rng.int(minH, maxH);
    const ox = rng.int(0, Math.max(0, cellW - rw - 3));
    const oy = rng.int(0, Math.max(0, cellH - rh - 3));
    const rx = Math.min(w - rw - 2, 3 + cell.cx * cellW + ox);
    const ry = Math.min(h - rh - 2, 3 + cell.cy * cellH + oy);
    rooms.push({ x: rx, y: ry, w: rw, h: rh, cx: Math.floor(rx + rw / 2), cy: Math.floor(ry + rh / 2) });
    carveRect(rx, ry, rw, rh);
  }

  /* ---- connect chain (guarantees connectivity) + loops ---- */
  for (let i = 1; i < rooms.length; i++) {
    corridor(rooms[i - 1].cx, rooms[i - 1].cy, rooms[i].cx, rooms[i].cy);
  }
  const extra = rng.int(1, 3);
  for (let i = 0; i < extra; i++) {
    const a = rng.int(0, rooms.length - 1);
    const b = rng.int(0, rooms.length - 1);
    if (a !== b) corridor(rooms[a].cx, rooms[a].cy, rooms[b].cx, rooms[b].cy);
  }

  /* ---- walls ---- */
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      if (tiles[y * w + x] !== T_ROCK) continue;
      let near = false;
      for (let j = -1; j <= 1 && !near; j++) {
        for (let i = -1; i <= 1 && !near; i++) {
          const nx = x + i, ny = y + j;
          if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
          if (tiles[ny * w + nx] === T_FLOOR) near = true;
        }
      }
      if (near) tiles[y * w + x] = T_WALL;
    }
  }

  const map = { w, h, tiles };

  /* ---- entrance / exit ---- */
  const entranceRoom = rooms[0];
  const dist = bfsFrom(map, entranceRoom.cx, entranceRoom.cy);
  let exitRoom = null, best = -1;
  for (const r of rooms) {
    if (r === entranceRoom) continue;
    const d = dist[r.cy * w + r.cx];
    if (d > best) { best = d; exitRoom = r; }
  }
  if (!exitRoom) {
    // extremely defensive fallback: pick room farthest by manhattan distance
    let bm = -1;
    for (const r of rooms) {
      if (r === entranceRoom) continue;
      const md = Math.abs(r.cx - entranceRoom.cx) + Math.abs(r.cy - entranceRoom.cy);
      if (md > bm) { bm = md; exitRoom = r; }
    }
    if (!exitRoom) exitRoom = rooms[rooms.length - 1];
  }

  const spawn = { x: (entranceRoom.cx + 0.5) * TILE, y: (entranceRoom.cy + 0.5) * TILE };
  const exit = { x: (exitRoom.cx + 0.5) * TILE, y: (exitRoom.cy + 0.5) * TILE };

  /* ---- safety: if the exit is somehow unreachable, carve a direct path ---- */
  if (dist[exitRoom.cy * w + exitRoom.cx] < 0) {
    corridor(entranceRoom.cx, entranceRoom.cy, exitRoom.cx, exitRoom.cy);
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      if (tiles[y * w + x] === T_ROCK) {
        let near = false;
        for (let j = -1; j <= 1 && !near; j++) for (let i = -1; i <= 1 && !near; i++) {
          const nx = x + i, ny = y + j;
          if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
          if (tiles[ny * w + nx] === T_FLOOR) near = true;
        }
        if (near) tiles[y * w + x] = T_WALL;
      }
    }
  }

  /* ---- props ---- */
  const props = [];
  let torchCount = 0;
  for (let y = 1; y < h - 1; y++) {
    for (let x = 1; x < w - 1; x++) {
      if (tiles[y * w + x] !== T_WALL) continue;
      if (tiles[(y + 1) * w + x] === T_FLOOR && x % 3 === 1 && rng.chance(0.16) && torchCount < 70) {
        props.push({ kind: 'torch', x: (x + 0.5) * TILE, y: (y + 1) * TILE - 2, variant: rng.int(0, 2), light: theme.glow });
        torchCount++;
      }
    }
  }

  const floorTilesIn = (r) => {
    const out = [];
    for (let y = r.y; y < r.y + r.h; y++) for (let x = r.x; x < r.x + r.w; x++) {
      if (tiles[y * w + x] === T_FLOOR) out.push({ x, y });
    }
    return out;
  };

  const blockers = [];
  for (let i = 0; i < rooms.length; i++) {
    const r = rooms[i];
    const spots = floorTilesIn(r);
    if (!spots.length) continue;
    const decor = rng.int(1, 4);
    for (let k = 0; k < decor; k++) {
      const s = rng.pick(spots);
      const kind = rng.pick(theme.props);
      props.push({ kind, x: (s.x + 0.5) * TILE + rng.int(-6, 6), y: (s.y + 0.9) * TILE, variant: rng.int(0, 2) });
      if (kind === 'pillar' || kind === 'statue') blockers.push({ x: (s.x + 0.5) * TILE, y: (s.y + 0.6) * TILE, r: 10 });
    }
  }

  /* ---- hazards ---- */
  const hazards = [];
  const hazardRooms = rooms.slice(1);
  const ventCount = Math.min(10, 1 + Math.floor(floor * 0.5) + rng.int(0, 2));
  const spikeCount = Math.min(10, Math.floor(floor * 0.35) + rng.int(0, 2));
  for (let i = 0; i < ventCount && hazardRooms.length; i++) {
    const r = hazardRooms[i % hazardRooms.length];
    const spots = floorTilesIn(r);
    if (!spots.length) continue;
    const s = rng.pick(spots);
    hazards.push({ kind: 'vent', x: (s.x + 0.5) * TILE, y: (s.y + 0.5) * TILE, r: 40, damage: 8 + floor * 1.6, phase: rng.range(0, 3), period: 2.6 });
  }
  for (let i = 0; i < spikeCount && hazardRooms.length; i++) {
    const r = hazardRooms[(i * 3 + 1) % hazardRooms.length];
    const spots = floorTilesIn(r);
    if (!spots.length) continue;
    const s = rng.pick(spots);
    hazards.push({ kind: 'spikes', x: (s.x + 0.5) * TILE, y: (s.y + 0.5) * TILE, r: 22, damage: 10 + floor * 1.8, timer: 0 });
  }

  /* ---- crates ---- */
  const crates = [];
  const crateCount = Math.min(8, 2 + Math.floor(floor / 3) + rng.int(0, 2));
  for (let i = 0; i < crateCount; i++) {
    const r = rng.chance(0.5) ? rooms[0] : rng.pick(rooms);
    const spots = floorTilesIn(r);
    if (!spots.length) continue;
    const s = rng.pick(spots);
    const prop = { kind: 'crate', x: (s.x + 0.5) * TILE, y: (s.y + 0.85) * TILE, variant: 0 };
    props.push(prop);
    crates.push(prop);
  }

  /* ---- enemy spawns ---- */
  const spawns = [];
  const densityMul = 1 + floor * 0.07;
  const eliteChance = Math.min(0.24, 0.02 + floor * 0.018);
  for (let i = 1; i < rooms.length; i++) {
    const r = rooms[i];
    const area = r.w * r.h;
    let count = Math.max(1, Math.round(area * 0.05 * densityMul));
    count = Math.min(count, 9);
    const spots = floorTilesIn(r);
    if (!spots.length) continue;
    for (let k = 0; k < count; k++) {
      const s = rng.pick(spots);
      const type = pickEnemyType(rng, floor);
      spawns.push({
        type,
        x: (s.x + 0.5) * TILE + rng.int(-5, 5),
        y: (s.y + 0.5) * TILE + rng.int(-5, 5),
        elite: rng.chance(eliteChance),
      });
    }
  }

  let boss = null;
  if (isBossFloor(floor)) {
    const spot = floorTilesIn(exitRoom);
    const s = spot.length ? spot[Math.floor(spot.length / 2)] : { x: exitRoom.cx, y: exitRoom.cy };
    boss = { type: 'warden', x: (s.x + 0.5) * TILE, y: (s.y + 0.5) * TILE, elite: false };
    spawns.push(boss);
  }

  props.sort((a, b) => a.y - b.y);

  return {
    seed, floor, w, h, tiles, rooms, theme,
    spawn, exit, entranceRoom, exitRoom,
    props, hazards, crates, spawns,
    blockers,
    boss: isBossFloor(floor),
    hash: hashTiles(tiles, w, h),
  };
}

function pickEnemyType(rng, floor) {
  const entries = [
    { id: 'grubmaw', w: 1.0 + floor * 0.02 },
    { id: 'spitter', w: 0.35 + floor * 0.05 },
    { id: 'cinderling', w: 0.55 + floor * 0.04 },
  ];
  return rng.weighted(entries, (e) => e.w).id;
}

export function enemyDef(type) { return ENEMY_TYPES[type]; }