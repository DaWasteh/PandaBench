/** All procedural art: tile textures, props, icons, NPC + monster sprites. */
import { TILE, THEMES, TOWN_THEME } from './config.js';
import { RNG } from './rng.js';
import { fromMap, makeCanvas, mirror, whiteVersion } from './pixelart.js';
import { rarityColor } from './items.js';

/* ------------------------------------------------------------------ */
/* Character sprite maps                                               */
/* ------------------------------------------------------------------ */

const PLAYER_PALETTE = {
  o: '#141018', h: '#3b3357', H: '#544a7d', s: '#e0b089',
  e: '#8ff0ff', c: '#d0a447', b: '#2a2119', m: '#c9d2de',
};

const PLAYER_MAPS = {
  down: [
    ['...oooooo...', '..oHHHHHHo..', '.oHHHHHHHHo.', '.oHhhhhhhHo.', '.oHssssssHo.',
      '.oHseffesho.', '.oHffffffHo.', '.oHHccccHHo.', '.oHHHHHHHHo.', 'oHHHHmHHHHHo',
      'oHHHccccHHHo', '.oHHHHHHHHo.', '.obb....bbo.', '.obb....bbo.', '.obbo..obbo.'],
    ['...oooooo...', '..oHHHHHHo..', '.oHHHHHHHHo.', '.oHhhhhhhHo.', '.oHssssssHo.',
      '.oHseffesho.', '.oHffffffHo.', '.oHHccccHHo.', '.oHHHHHHHHo.', 'oHHHHmHHHHHo',
      'oHHHccccHHHo', '.oHHHHHHHHo.', '..obb..bbo..', '.obb....obb.', '.obbo...obbo'],
  ],
  up: [
    ['...oooooo...', '..oHHHHHHo..', '.oHHHHHHHHo.', '.oHhhhhhhHo.', '.oHhhhhhhHo.',
      '.oHhhhhhhHo.', '.oHhhhhhhHo.', '.oHHccccHHo.', '.oHHHHHHHHo.', 'oHHHHHHHHHHo',
      'oHHHccccHHHo', '.oHHHHHHHHo.', '.obb....bbo.', '.obb....bbo.', '.obbo..obbo.'],
    ['...oooooo...', '..oHHHHHHo..', '.oHHHHHHHHo.', '.oHhhhhhhHo.', '.oHhhhhhhHo.',
      '.oHhhhhhhHo.', '.oHhhhhhhHo.', '.oHHccccHHo.', '.oHHHHHHHHo.', 'oHHHHHHHHHHo',
      'oHHHccccHHHo', '.oHHHHHHHHo.', '..obb..bbo..', '.obb....obb.', '.obbo...obbo'],
  ],
  side: [
    ['...oooooo...', '..oHHHHHHo..', '.oHHHHHHHHo.', '.oHhhhhhsso.', '.oHhhhhseHo.',
      '.oHhhhhhso..', '.oHHccccHHo.', '.oHHHHHHHHo.', '.oHHHHHHHHo.', '..oHHHHHHo..',
      '..oHHHHHHo..', '..obb..bbo..', '..obb..bbo..', '...obbo.obbo', '....oo..oo..'],
    ['...oooooo...', '..oHHHHHHo..', '.oHHHHHHHHo.', '.oHhhhhhsso.', '.oHhhhhseHo.',
      '.oHhhhhhso..', '.oHHccccHHo.', '.oHHHHHHHHo.', '.oHHHHHHHHo.', '..oHHHHHHo..',
      '..oHHHHHHo..', '..obb..bbo..', '...obb.bbo..', '...obbo.obbo', '....oo..oo..'],
  ],
};

const GRUBMAW_MAP = [
  '..oooooooo..', '.oGGGGGGGGo.', 'ogGGGGGGGGgo', 'ogGeeGGeeGgo', 'ogGGGGGGGGgo',
  'ogGwwwwwwGgo', '.ogGGGGGGgo.', 'oaGGGGGGGGao', 'oaGGGGGGGGao', '.odGGGGGGdo.',
  '.odd....ddo.', '.ooo....ooo.',
];
const GRUBMAW_PALETTE = { o: '#131a11', g: '#4a6636', G: '#7fa85a', d: '#33452c', e: '#ffd45a', w: '#e6e0c4', a: '#5a7a44' };

const SPITTER_MAP = [
  '...oooo...', '..oBBBBo..', '.oBBBBBBo.', '.oBeBBeBo.', '.oBBBBBBo.',
  '..oBBBBo..', '.oSssssSo.', 'oSsssssssS', 'oSsssssssS', '.oSssssSo.',
  '..oBBBBo..', '..ob..bo..', '.obb..bbo.', '.oo....oo.',
];
const SPITTER_PALETTE = { o: '#150f1c', b: '#4b3a63', B: '#6a5288', s: '#a8ff5c', S: '#5fce2f', e: '#ff7ad9' };

const NPC_MAPS = {
  elder: [
    ['...oooooo...', '..oWWWWWWo..', '.oWWWWWWWWo.', '.oWssssssWo.', '.oWseffesWo.',
      '.oWffffffWo.', '.oWWWWWWWWo.', '.oWRRRRRRWo.', '.oWRRRRRRWo.', '.oWRRRRRRWo.',
      '.oWRRRRRRWo.', '.oWRRRRRRWo.', '..obboobbo..', '..obboobbo..', '..oooo.ooo..'],
    ['...oooooo...', '..oWWWWWWo..', '.oWWWWWWWWo.', '.oWssssssWo.', '.oWseffesWo.',
      '.oWffffffWo.', '.oWRRRRRRWo.', '.oWRRRRRRWo.', '.oWRRRRRRWo.', '.oWRRRRRRWo.',
      '.oWRRRRRRWo.', '.oWRRRRRRWo.', '..obboobbo..', '...obbo.obbo', '...ooo..ooo.'],
  ],
  merchant: [
    ['...oooooo...', '..oAAAAAAo..', '.oAAAAAAAAo.', '.oAaaaaaaAo.', '.oAaeFFeFAo.',
      '.oAAAAAAAAo.', '.oAGGGGGGGo.', '.oAGGGGGGGo.', '.oAGGGGGGGo.', '.oAGGGGGGGo.',
      '.oAGGGGGGGo.', '.oAGGGGGGGo.', '..obboobbo..', '..obboobbo..', '..oooo.ooo..'],
    ['...oooooo...', '..oAAAAAAo..', '.oAAAAAAAAo.', '.oAaaaaaaAo.', '.oAaeFFeFAo.',
      '.oAAAAAAAAo.', '.oAGGGGGGGo.', '.oAGGGGGGGo.', '.oAGGGGGGGo.', '.oAGGGGGGGo.',
      '.oAGGGGGGGo.', '.oAGGGGGGGo.', '..obboobbo..', '...obbo.obbo', '...ooo..ooo.'],
  ],
};

const NPC_PALETTES = {
  elder: { o: '#151019', W: '#c9c2b4', s: '#e0b089', e: '#8ff0ff', f: '#a8805e', R: '#6b4d8f', b: '#2a2119', a: '#8d8272' },
  merchant: { o: '#151019', A: '#8a6a3f', a: '#e0b089', e: '#4a3a20', F: '#c9a06a', G: '#3f6b58', b: '#2a2119' },
};

/* ------------------------------------------------------------------ */
/* Sprite cache                                                        */
/* ------------------------------------------------------------------ */

const spriteCache = new Map();

function cached(key, build) {
  let v = spriteCache.get(key);
  if (!v) { v = build(); spriteCache.set(key, v); }
  return v;
}

export function playerSprite(dir, frame) {
  const d = dir === 'up' || dir === 'side' ? dir : 'down';
  return cached(`player:${d}:${frame}`, () => {
    const c = fromMap(PLAYER_MAPS[d][frame], PLAYER_PALETTE, 2);
    return d === 'side' ? { canvas: c, left: mirror(c) } : { canvas: c };
  });
}

export function enemySprite(id) {
  if (id === 'grubmaw') {
    return cached('enemy:grubmaw', () => ({ canvas: fromMap(GRUBMAW_MAP, GRUBMAW_PALETTE, 2) }));
  }
  if (id === 'spitter') {
    return cached('enemy:spitter', () => ({ canvas: fromMap(SPITTER_MAP, SPITTER_PALETTE, 2) }));
  }
  return cached('enemy:generic', () => ({ canvas: fromMap(GRUBMAW_MAP, GRUBMAW_PALETTE, 2) }));
}

export function npcSprite(kind, frame) {
  return cached(`npc:${kind}:${frame}`, () => ({
    canvas: fromMap(NPC_MAPS[kind][frame], NPC_PALETTES[kind], 2),
  }));
}

export function whiteOf(canvas) { return whiteVersion(canvas); }

/* ------------------------------------------------------------------ */
/* Tile textures                                                       */
/* ------------------------------------------------------------------ */

const texCache = new Map();

function themeTextures(theme) {
  if (texCache.has(theme.id)) return texCache.get(theme.id);
  const rng = new RNG('tex|' + theme.id);
  const floors = [];
  for (let v = 0; v < 6; v++) {
    const { canvas, ctx } = makeCanvas(TILE, TILE);
    ctx.fillStyle = v % 2 === 0 ? theme.floor[0] : theme.floor[1];
    ctx.fillRect(0, 0, TILE, TILE);
    // speckle noise
    for (let i = 0; i < 46; i++) {
      const x = rng.int(0, TILE - 1), y = rng.int(0, TILE - 1);
      const s = rng.int(1, 2);
      ctx.fillStyle = rng.chance(0.5) ? theme.grout : shade(theme.floor[0], rng.chance(0.5) ? -12 : 14);
      ctx.fillRect(x, y, s, s);
    }
    // cracks / seams
    ctx.strokeStyle = theme.grout;
    ctx.globalAlpha = 0.7;
    ctx.lineWidth = 1;
    if (rng.chance(0.55)) {
      ctx.beginPath();
      let x = rng.int(2, TILE - 2), y = 0;
      ctx.moveTo(x, y);
      while (y < TILE) { x += rng.int(-3, 3); y += rng.int(4, 8); ctx.lineTo(x, y); }
      ctx.stroke();
    }
    ctx.globalAlpha = 1;
    if (rng.chance(0.4)) {
      ctx.fillStyle = theme.accent;
      ctx.globalAlpha = 0.28;
      for (let i = 0; i < 10; i++) ctx.fillRect(rng.int(0, TILE - 3), rng.int(0, TILE - 3), rng.int(2, 4), rng.int(1, 3));
      ctx.globalAlpha = 1;
    }
    floors.push(canvas);
  }

  const walls = [];
  for (let v = 0; v < 4; v++) {
    const { canvas, ctx } = makeCanvas(TILE, TILE);
    ctx.fillStyle = theme.wall[v % 2];
    ctx.fillRect(0, 0, TILE, TILE);
    // brick courses
    for (let row = 0; row < 4; row++) {
      const y = row * 8;
      const off = row % 2 === 0 ? 0 : 8;
      for (let bx = -8; bx < TILE; bx += 16) {
        ctx.fillStyle = shade(theme.wall[row % 2], row % 2 === 0 ? 8 : -6);
        ctx.fillRect(bx + off + 1, y + 1, 14, 6);
      }
      ctx.fillStyle = shade(theme.wall[0], -22);
      ctx.fillRect(0, y + 7, TILE, 1);
    }
    // top cap highlight
    ctx.fillStyle = theme.wallTop;
    ctx.globalAlpha = 0.85;
    ctx.fillRect(0, 0, TILE, 4);
    ctx.globalAlpha = 0.35;
    ctx.fillStyle = '#000';
    ctx.fillRect(0, TILE - 5, TILE, 5);
    ctx.globalAlpha = 1;
    for (let i = 0; i < 12; i++) {
      ctx.fillStyle = rng.chance(0.5) ? theme.accent : shade(theme.wall[1], -18);
      ctx.globalAlpha = 0.35;
      ctx.fillRect(rng.int(0, TILE - 2), rng.int(4, TILE - 2), rng.int(1, 3), rng.int(1, 2));
    }
    ctx.globalAlpha = 1;
    walls.push(canvas);
  }
  const set = { floors, walls };
  texCache.set(theme.id, set);
  return set;
}

export function tileTextures(theme) { return themeTextures(theme || TOWN_THEME); }

export function themeFor(id) {
  if (id === 'town') return TOWN_THEME;
  return THEMES.find((t) => t.id === id) || THEMES[0];
}

function shade(hex, amount) {
  let h = hex.replace('#', '');
  if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
  const r = Math.max(0, Math.min(255, parseInt(h.slice(0, 2), 16) + amount));
  const g = Math.max(0, Math.min(255, parseInt(h.slice(2, 4), 16) + amount));
  const b = Math.max(0, Math.min(255, parseInt(h.slice(4, 6), 16) + amount));
  return `rgb(${r},${g},${b})`;
}

/* ------------------------------------------------------------------ */
/* Props                                                               */
/* ------------------------------------------------------------------ */

const propCache = new Map();

export function drawProp(ctx, p, theme, time) {
  const key = p.kind + '|' + (p.variant || 0);
  let sprite = propCache.get(key);
  if (!sprite && PROP_BUILDERS[p.kind]) {
    sprite = PROP_BUILDERS[p.kind](theme, p.variant || 0);
    propCache.set(key, sprite);
  }
  const x = Math.round(p.x), y = Math.round(p.y);
  if (sprite) {
    ctx.drawImage(sprite, x - sprite.width / 2, y - sprite.height);
  } else if (PROP_DYNAMIC[p.kind]) {
    PROP_DYNAMIC[p.kind](ctx, x, y, theme, time, p);
  }
}

const PROP_BUILDERS = {
  pillar: (theme) => {
    const { canvas, ctx } = makeCanvas(20, 46);
    ctx.fillStyle = shade(theme.wallTop, -10); ctx.fillRect(3, 6, 14, 40);
    ctx.fillStyle = theme.wallTop; ctx.fillRect(1, 0, 18, 7);
    ctx.fillStyle = shade(theme.wall[0], -24); ctx.fillRect(1, 40, 18, 6);
    ctx.fillStyle = theme.accent; ctx.globalAlpha = 0.5; ctx.fillRect(5, 12, 2, 26); ctx.globalAlpha = 1;
    return canvas;
  },
  statue: (theme) => {
    const { canvas, ctx } = makeCanvas(18, 40);
    ctx.fillStyle = '#3a3f4b'; ctx.fillRect(2, 32, 14, 8);
    ctx.fillStyle = '#565d6d'; ctx.fillRect(5, 10, 8, 24);
    ctx.fillStyle = '#6b7385'; ctx.fillRect(4, 4, 10, 9);
    ctx.fillStyle = theme.glow; ctx.globalAlpha = 0.65; ctx.fillRect(6, 7, 2, 2); ctx.fillRect(10, 7, 2, 2);
    ctx.globalAlpha = 1;
    return canvas;
  },
  bones: () => {
    const { canvas, ctx } = makeCanvas(16, 10);
    ctx.fillStyle = '#c8c2ae';
    ctx.fillRect(1, 5, 10, 2); ctx.fillRect(3, 2, 2, 7); ctx.fillRect(9, 1, 4, 4);
    ctx.fillStyle = '#8f8a78'; ctx.fillRect(11, 7, 4, 2);
    return canvas;
  },
  rubble: (theme) => {
    const { canvas, ctx } = makeCanvas(16, 9);
    ctx.fillStyle = shade(theme.wall[0], -8);
    ctx.fillRect(1, 4, 5, 5); ctx.fillRect(7, 2, 4, 7); ctx.fillRect(11, 5, 4, 4);
    ctx.fillStyle = shade(theme.wallTop, -20); ctx.fillRect(2, 4, 3, 2); ctx.fillRect(8, 2, 2, 2);
    return canvas;
  },
  crystal: (theme) => {
    const { canvas, ctx } = makeCanvas(14, 24);
    ctx.fillStyle = shade(theme.accent, -30);
    ctx.beginPath(); ctx.moveTo(7, 0); ctx.lineTo(13, 16); ctx.lineTo(7, 24); ctx.lineTo(1, 16); ctx.closePath(); ctx.fill();
    ctx.fillStyle = theme.glow; ctx.globalAlpha = 0.85;
    ctx.beginPath(); ctx.moveTo(7, 3); ctx.lineTo(10, 15); ctx.lineTo(7, 21); ctx.lineTo(5, 15); ctx.closePath(); ctx.fill();
    ctx.globalAlpha = 1;
    return canvas;
  },
  mushroom: (theme) => {
    const { canvas, ctx } = makeCanvas(12, 12);
    ctx.fillStyle = '#d7cfc0'; ctx.fillRect(5, 5, 3, 7);
    ctx.fillStyle = theme.glow; ctx.fillRect(1, 1, 10, 5);
    ctx.fillStyle = shade(theme.glow, -50); ctx.fillRect(3, 3, 2, 2); ctx.fillRect(7, 2, 2, 2);
    return canvas;
  },
  anvil: () => {
    const { canvas, ctx } = makeCanvas(18, 18);
    ctx.fillStyle = '#2b2f38'; ctx.fillRect(3, 12, 12, 6);
    ctx.fillStyle = '#5b6472'; ctx.fillRect(1, 6, 16, 6);
    ctx.fillStyle = '#79839a'; ctx.fillRect(4, 4, 9, 3);
    return canvas;
  },
  chains: () => {
    const { canvas, ctx } = makeCanvas(8, 26);
    ctx.fillStyle = '#5a6272';
    for (let i = 0; i < 8; i++) ctx.fillRect(2, i * 3, 4, 2);
    return canvas;
  },
  emberpit: () => {
    const { canvas, ctx } = makeCanvas(22, 12);
    ctx.fillStyle = '#2a1712'; ctx.fillRect(0, 3, 22, 9);
    ctx.fillStyle = '#ff6a1e'; ctx.globalAlpha = 0.8; ctx.fillRect(3, 5, 16, 5);
    ctx.globalAlpha = 1; ctx.fillStyle = '#ffd36e'; ctx.fillRect(7, 6, 8, 3);
    return canvas;
  },
  crate: () => {
    const { canvas, ctx } = makeCanvas(20, 20);
    ctx.fillStyle = '#5a3f26'; ctx.fillRect(0, 0, 20, 20);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(1, 1, 18, 8);
    ctx.fillStyle = '#3d2a19'; ctx.fillRect(0, 9, 20, 2); ctx.fillRect(9, 0, 2, 20);
    ctx.fillStyle = '#8a6a45'; ctx.fillRect(2, 2, 6, 2);
    return canvas;
  },
  barrel: () => {
    const { canvas, ctx } = makeCanvas(16, 20);
    ctx.fillStyle = '#5a3f26'; ctx.fillRect(2, 2, 12, 17);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(3, 3, 10, 15);
    ctx.fillStyle = '#8d97a8'; ctx.fillRect(1, 6, 14, 2); ctx.fillRect(1, 13, 14, 2);
    ctx.fillStyle = '#3d2a19'; ctx.fillRect(5, 0, 6, 3);
    return canvas;
  },
  bench: () => {
    const { canvas, ctx } = makeCanvas(26, 12);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(0, 2, 26, 4);
    ctx.fillStyle = '#4b3524'; ctx.fillRect(2, 6, 3, 6); ctx.fillRect(21, 6, 3, 6);
    return canvas;
  },
  cart: () => {
    const { canvas, ctx } = makeCanvas(30, 22);
    ctx.fillStyle = '#5a3f26'; ctx.fillRect(2, 4, 26, 10);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(3, 5, 24, 4);
    ctx.fillStyle = '#2a2119'; ctx.beginPath(); ctx.arc(8, 18, 4, 0, Math.PI * 2); ctx.fill();
    ctx.beginPath(); ctx.arc(23, 18, 4, 0, Math.PI * 2); ctx.fill();
    return canvas;
  },
  signpost: () => {
    const { canvas, ctx } = makeCanvas(16, 28);
    ctx.fillStyle = '#4b3524'; ctx.fillRect(6, 6, 4, 22);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(0, 2, 16, 8);
    ctx.fillStyle = '#e8dcc0'; ctx.fillRect(2, 4, 12, 1); ctx.fillRect(2, 7, 8, 1);
    return canvas;
  },
  stall: () => {
    const { canvas, ctx } = makeCanvas(64, 44);
    ctx.fillStyle = '#4b3524'; ctx.fillRect(2, 22, 60, 20);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(2, 20, 60, 5);
    ctx.fillStyle = '#8d3f3f'; ctx.fillRect(0, 0, 64, 10);
    ctx.fillStyle = '#c4574a'; ctx.fillRect(0, 0, 64, 4);
    ctx.fillStyle = '#3d2a19'; ctx.fillRect(4, 0, 4, 22); ctx.fillRect(56, 0, 4, 22);
    ctx.fillStyle = '#e8dcc0'; ctx.fillRect(8, 26, 10, 7); ctx.fillRect(24, 27, 12, 6); ctx.fillRect(42, 26, 12, 7);
    return canvas;
  },
  awning: (theme) => {
    const { canvas, ctx } = makeCanvas(56, 26);
    ctx.fillStyle = '#3f5a4a'; ctx.fillRect(0, 0, 56, 10);
    ctx.fillStyle = '#587a63'; ctx.fillRect(0, 0, 56, 4);
    ctx.fillStyle = '#2c3f34'; for (let i = 0; i < 56; i += 8) ctx.fillRect(i, 10, 4, 4);
    return canvas;
  },
  chest: () => {
    const { canvas, ctx } = makeCanvas(26, 22);
    ctx.fillStyle = '#5a3f26'; ctx.fillRect(1, 6, 24, 16);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(2, 2, 22, 8);
    ctx.fillStyle = '#8d97a8'; ctx.fillRect(0, 8, 26, 3);
    ctx.fillStyle = '#d0a447'; ctx.fillRect(11, 8, 5, 6);
    ctx.fillStyle = '#2a2119'; ctx.fillRect(12, 11, 3, 2);
    return canvas;
  },
  bush: (theme) => {
    const { canvas, ctx } = makeCanvas(20, 14);
    ctx.fillStyle = '#2f4a35'; ctx.fillRect(2, 4, 16, 10);
    ctx.fillStyle = '#3d6b4a'; ctx.fillRect(4, 2, 12, 8);
    ctx.fillStyle = '#57906a'; ctx.fillRect(6, 3, 4, 3); ctx.fillRect(12, 5, 3, 3);
    return canvas;
  },
};

const PROP_DYNAMIC = {
  torch(ctx, x, y, theme, time, p) {
    const f = Math.sin(time * 9 + (p.variant || 0)) * 1.5;
    ctx.fillStyle = '#3a2b1c';
    ctx.fillRect(x - 2, y - 12, 4, 12);
    ctx.fillStyle = '#241a10';
    ctx.fillRect(x - 4, y - 14, 8, 3);
    ctx.fillStyle = '#ff8a2b';
    ctx.fillRect(x - 4 + f * 0.4, y - 24 + f, 8, 11);
    ctx.fillStyle = '#ffd36e';
    ctx.fillRect(x - 2 + f * 0.3, y - 21 + f, 4, 7);
    ctx.fillStyle = '#fff6d0';
    ctx.fillRect(x - 1, y - 18 + f * 0.5, 2, 3);
  },
  lantern(ctx, x, y, theme, time, p) {
    const f = Math.sin(time * 4 + x) * 0.8;
    ctx.fillStyle = '#2a2119'; ctx.fillRect(x - 1, y - 26, 2, 12);
    ctx.fillStyle = '#8d97a8'; ctx.fillRect(x - 4, y - 16, 8, 2);
    ctx.fillStyle = '#ffb457'; ctx.fillRect(x - 3, y - 14 + f, 6, 7);
    ctx.fillStyle = '#fff0c0'; ctx.fillRect(x - 1, y - 12 + f, 2, 3);
  },
  fountain(ctx, x, y, theme, time) {
    ctx.fillStyle = '#3b4250'; ctx.fillRect(x - 22, y - 14, 44, 16);
    ctx.fillStyle = '#4d5567'; ctx.fillRect(x - 20, y - 16, 40, 6);
    ctx.fillStyle = '#20506b'; ctx.fillRect(x - 17, y - 13, 34, 9);
    for (let i = 0; i < 5; i++) {
      const t = time * 2 + i;
      const px = x - 12 + i * 6 + Math.sin(t) * 2;
      ctx.fillStyle = '#7fd6ff';
      ctx.globalAlpha = 0.7;
      ctx.fillRect(px, y - 18 - Math.abs(Math.sin(t * 1.4)) * 6, 2, 4);
      ctx.globalAlpha = 1;
    }
    ctx.fillStyle = '#5b6472'; ctx.fillRect(x - 4, y - 24, 8, 12);
  },
  well(ctx, x, y) {
    ctx.fillStyle = '#3b4250'; ctx.fillRect(x - 14, y - 12, 28, 14);
    ctx.fillStyle = '#16202c'; ctx.fillRect(x - 10, y - 10, 20, 8);
    ctx.fillStyle = '#6d4c31'; ctx.fillRect(x - 14, y - 26, 3, 16); ctx.fillRect(x + 11, y - 26, 3, 16);
    ctx.fillStyle = '#8d3f3f'; ctx.fillRect(x - 16, y - 32, 32, 7);
  },
  banner(ctx, x, y, theme, time) {
    ctx.fillStyle = '#4b3524'; ctx.fillRect(x - 1, y - 40, 2, 40);
    const sway = Math.sin(time * 2 + x) * 1.5;
    ctx.fillStyle = '#7a2f3a'; ctx.fillRect(x - 8 + sway, y - 38, 16, 22);
    ctx.fillStyle = '#d0a447'; ctx.fillRect(x - 6 + sway, y - 32, 12, 3);
    ctx.fillStyle = '#ffd36e'; ctx.fillRect(x - 2 + sway, y - 26, 4, 6);
  },
  campfire(ctx, x, y, theme, time) {
    ctx.fillStyle = '#4b3524';
    ctx.fillRect(x - 10, y - 4, 20, 4);
    ctx.fillStyle = '#2a1712'; ctx.fillRect(x - 7, y - 6, 14, 4);
    for (let i = 0; i < 3; i++) {
      const f = Math.sin(time * 8 + i * 2) * 2;
      ctx.fillStyle = i === 1 ? '#ffd36e' : '#ff7a2a';
      ctx.fillRect(x - 5 + i * 4 + f * 0.5, y - 16 - i, 4, 11);
    }
  },
};

/* Portals */
export function drawPortal(ctx, x, y, kind, time) {
  const colors = {
    down: ['#71c8ff', '#b98bff'],
    return: ['#ffb457', '#ff7a2a'],
    exit: ['#7ee08a', '#3fa86a'],
    town: ['#ffb457', '#ffd36e'],
  };
  const c = colors[kind] || colors.down;
  const pulse = 0.6 + Math.sin(time * 3) * 0.18;
  ctx.save();
  ctx.fillStyle = '#1a1f2b';
  ctx.fillRect(x - 20, y - 34, 40, 34);
  ctx.fillStyle = '#2b3242';
  ctx.fillRect(x - 22, y - 38, 44, 6);
  ctx.globalAlpha = pulse;
  const g = ctx.createLinearGradient(x, y - 32, x, y);
  g.addColorStop(0, c[1]);
  g.addColorStop(1, c[0]);
  ctx.fillStyle = g;
  ctx.fillRect(x - 15, y - 30, 30, 30);
  ctx.globalAlpha = 1;
  ctx.fillStyle = 'rgba(255,255,255,0.35)';
  for (let i = 0; i < 4; i++) {
    const yy = y - 6 - ((time * 26 + i * 9) % 26);
    ctx.fillRect(x - 12 + i * 6, yy, 3, 5);
  }
  ctx.restore();
}

/* ------------------------------------------------------------------ */
/* Item / pickup icons                                                 */
/* ------------------------------------------------------------------ */

const iconCache = new Map();

export function itemIconCanvas(item) {
  const key = `item|${item.icon}|${item.rarity}`;
  let c = iconCache.get(key);
  if (c) return c;
  c = makeCanvas(16, 16);
  const x = c.ctx;
  const col = rarityColor(item.rarity);
  const metal = '#b9c2cf';
  const dark = '#2a3040';
  x.fillStyle = 'rgba(0,0,0,0.35)';
  x.fillRect(1, 12, 14, 3);
  if (item.icon === 'blade' || item.icon === 'axe' || item.icon === 'staff') {
    if (item.icon === 'blade') {
      x.fillStyle = metal;
      for (let i = 0; i < 9; i++) x.fillRect(4 + i, 11 - i, 2, 2);
      x.fillStyle = '#8d97a8'; x.fillRect(3, 10, 3, 3);
      x.fillStyle = '#6d4c31'; x.fillRect(2, 12, 4, 2);
      x.fillStyle = col; x.fillRect(6, 9, 2, 2);
    } else if (item.icon === 'axe') {
      x.fillStyle = '#6d4c31'; x.fillRect(6, 4, 2, 10);
      x.fillStyle = metal; x.fillRect(8, 3, 5, 6); x.fillRect(3, 5, 3, 4);
      x.fillStyle = col; x.fillRect(9, 5, 2, 2);
    } else {
      x.fillStyle = '#6d4c31'; x.fillRect(7, 5, 2, 9);
      x.fillStyle = col; x.fillRect(5, 1, 6, 5);
      x.fillStyle = '#fff'; x.globalAlpha = 0.6; x.fillRect(6, 2, 2, 2); x.globalAlpha = 1;
    }
  } else if (item.icon === 'plate' || item.icon === 'cloak') {
    if (item.icon === 'plate') {
      x.fillStyle = metal; x.fillRect(3, 3, 10, 9);
      x.fillStyle = dark; x.fillRect(6, 5, 4, 3);
      x.fillStyle = col; x.fillRect(4, 11, 8, 2);
      x.fillStyle = '#79839a'; x.fillRect(2, 4, 2, 5); x.fillRect(12, 4, 2, 5);
    } else {
      x.fillStyle = col; x.fillRect(4, 2, 8, 11);
      x.fillStyle = dark; x.fillRect(6, 2, 4, 3);
      x.fillStyle = '#2c3f34'; x.fillRect(3, 12, 10, 2);
    }
  } else {
    x.fillStyle = '#d0a447';
    x.fillRect(5, 5, 6, 6);
    x.fillStyle = dark; x.fillRect(7, 7, 2, 2);
    x.fillStyle = col; x.fillRect(6, 2, 4, 3);
    x.fillStyle = '#fff'; x.globalAlpha = 0.7; x.fillRect(7, 3, 1, 1); x.globalAlpha = 1;
  }
  iconCache.set(key, c.canvas);
  return c.canvas;
}

export function potionIconCanvas() {
  return cached('icon:potion', () => {
    const c = makeCanvas(12, 16);
    const x = c.ctx;
    x.fillStyle = '#3a2b1c'; x.fillRect(4, 1, 4, 3);
    x.fillStyle = '#cfd6e0'; x.globalAlpha = 0.5; x.fillRect(3, 4, 6, 10); x.globalAlpha = 1;
    x.fillStyle = '#e04a5f'; x.fillRect(3, 7, 6, 7);
    x.fillStyle = '#ff8aa0'; x.fillRect(4, 8, 2, 3);
    return c.canvas;
  });
}

export function coinIconCanvas() {
  return cached('icon:coin', () => {
    const c = makeCanvas(10, 10);
    const x = c.ctx;
    x.fillStyle = '#ffcf5c'; x.fillRect(1, 3, 8, 6);
    x.fillStyle = '#ffe9a8'; x.fillRect(2, 4, 4, 2);
    x.fillStyle = '#b8892b'; x.fillRect(2, 8, 6, 1);
    return c.canvas;
  });
}

export function relicIconCanvas() {
  return cached('icon:relic', () => {
    const c = makeCanvas(12, 14);
    const x = c.ctx;
    x.fillStyle = '#b98bff';
    x.beginPath(); x.moveTo(6, 0); x.lineTo(11, 7); x.lineTo(6, 14); x.lineTo(1, 7); x.closePath(); x.fill();
    x.fillStyle = '#e8dcff'; x.fillRect(5, 4, 2, 4);
    return c.canvas;
  });
}

export function chestOpenIconCanvas() {
  return cached('icon:chestopen', () => {
    const c = makeCanvas(26, 22);
    const x = c.ctx;
    x.fillStyle = '#5a3f26'; x.fillRect(1, 8, 24, 14);
    x.fillStyle = '#3d2a19'; x.fillRect(3, 10, 20, 10);
    x.fillStyle = '#6d4c31'; x.fillRect(1, 2, 24, 6);
    x.fillStyle = '#ffd166'; x.fillRect(6, 12, 3, 3); x.fillRect(14, 13, 3, 3);
    return c.canvas;
  });
}