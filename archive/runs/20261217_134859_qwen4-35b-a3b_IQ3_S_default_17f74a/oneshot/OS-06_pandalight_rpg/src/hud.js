/** Canvas HUD: bars, level, gold, potions, quest tracker, depth, minimap, boss bar. */
import { VIEW_W, VIEW_H, CONTROLS_HINT } from './config.js';
import { xpForLevel } from './character.js';
import { questProgressText, isQuestComplete } from './quests.js';
import { potionIconCanvas, coinIconCanvas } from './textures.js';
import { TILE } from './config.js';

export class Hud {
  constructor() { this.flash = 0; }

  draw(ctx, game, W, H, s) {
    const p = game.player;
    const world = game.world;
    ctx.save();
    ctx.imageSmoothingEnabled = false;

    /* --- bottom-left cluster --- */
    const bx = 26 * s, by = H - 92 * s;
    // level badge
    ctx.fillStyle = 'rgba(8,11,18,0.85)';
    roundRect(ctx, bx - 4 * s, by - 4 * s, 44 * s, 44 * s, 4 * s);
    ctx.fill();
    ctx.strokeStyle = '#3a4459';
    ctx.lineWidth = 1 * s;
    roundRect(ctx, bx - 4 * s, by - 4 * s, 44 * s, 44 * s, 4 * s);
    ctx.stroke();
    ctx.fillStyle = '#ffd166';
    ctx.font = `bold ${18 * s}px "Courier New", monospace`;
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.fillText(String(p.level), bx + 18 * s, by + 16 * s);
    ctx.font = `${8 * s}px "Courier New", monospace`;
    ctx.fillStyle = '#8b93a6';
    ctx.fillText('LEVEL', bx + 18 * s, by + 32 * s);

    // health
    const hbX = bx + 48 * s, hbW = 210 * s, hbH = 17 * s;
    bar(ctx, hbX, by, hbW, hbH, p.hp / p.stats.maxHp, '#8e1f2c', '#e0464f', `${Math.ceil(p.hp)} / ${p.stats.maxHp}`, s);
    // mana
    bar(ctx, hbX, by + 21 * s, hbW * 0.86, 13 * s, p.mana / p.stats.maxMana, '#1d3b6b', '#4f8fe0', `${Math.ceil(p.mana)} / ${p.stats.maxMana}`, s);
    // xp
    const need = xpForLevel(p.level);
    bar(ctx, hbX, by + 37 * s, hbW * 0.86, 7 * s, p.xp / need, '#2a2a34', '#c9a227', '', s);

    // potions + gold
    const px = hbX + hbW + 14 * s;
    ctx.drawImage(potionIconCanvas(), px, by + 2 * s, 18 * s, 24 * s);
    ctx.textAlign = 'left';
    ctx.font = `bold ${13 * s}px "Courier New", monospace`;
    ctx.fillStyle = p.potions > 0 ? '#ffd6de' : '#6b7385';
    ctx.fillText('x' + p.potions, px + 20 * s, by + 12 * s);
    ctx.drawImage(coinIconCanvas(), px, by + 26 * s, 16 * s, 16 * s);
    ctx.fillStyle = '#ffcf5c';
    ctx.fillText(String(p.gold), px + 19 * s, by + 34 * s);

    // dash cooldown pip
    const dashReady = p.dashCooldown <= 0;
    ctx.fillStyle = dashReady ? 'rgba(126,224,138,0.85)' : 'rgba(90,98,114,0.7)';
    ctx.fillRect(hbX, by + 48 * s, 46 * s * (dashReady ? 1 : 1 - p.dashCooldown / 1.05), 4 * s);
    ctx.fillStyle = '#8b93a6';
    ctx.font = `${9 * s}px "Courier New", monospace`;
    ctx.fillText('DASH', hbX + 50 * s, by + 50 * s);

    /* --- top-left: depth + quest --- */
    ctx.textAlign = 'left';
    ctx.font = `bold ${14 * s}px "Courier New", monospace`;
    if (world.mode === 'town') {
      ctx.fillStyle = '#ffd08a';
      ctx.fillText('EMBERHOLD', 18 * s, 26 * s);
      ctx.font = `${11 * s}px "Courier New", monospace`;
      ctx.fillStyle = '#8b93a6';
      ctx.fillText('Safe haven — prepare, then enter the Emberdeep', 18 * s, 42 * s);
    } else {
      const themeName = world.theme ? world.theme.name : 'Unknown';
      ctx.fillStyle = '#ffd08a';
      ctx.fillText(`DEPTH ${world.floor} — ${themeName}`, 18 * s, 26 * s);
      ctx.font = `${11 * s}px "Courier New", monospace`;
      ctx.fillStyle = '#7d8798';
      ctx.fillText(world.boss ? 'A guardian stirs here.' : `Seed ${game.seed}`, 18 * s, 42 * s);
    }

    const q = game.saveData ? game.saveData.quest : null;
    if (q) {
      const qy = world.mode === 'town' ? 62 * s : 58 * s;
      ctx.fillStyle = 'rgba(8,11,18,0.72)';
      roundRect(ctx, 16 * s, qy, 268 * s, 42 * s, 3 * s);
      ctx.fill();
      ctx.fillStyle = isQuestComplete(q) ? '#7ee08a' : '#cfd6e0';
      ctx.font = `bold ${11 * s}px "Courier New", monospace`;
      ctx.fillText(q.title, 24 * s, qy + 16 * s);
      ctx.font = `${11 * s}px "Courier New", monospace`;
      ctx.fillStyle = '#8b93a6';
      ctx.fillText(isQuestComplete(q) ? 'COMPLETE — return to Emberhold' : 'Progress: ' + questProgressText(q), 24 * s, qy + 32 * s);
    }

    /* --- minimap --- */
    if (game.saveData && game.saveData.settings.showMap) this.drawMinimap(ctx, game, W, H, s);

    /* --- boss bar --- */
    if (world.boss && !world.boss.dead && world.boss.aggro) {
      const bw = 360 * s, bh = 14 * s;
      const bx2 = (W - bw) / 2, by2 = 22 * s;
      ctx.fillStyle = 'rgba(6,9,16,0.8)';
      ctx.fillRect(bx2 - 3 * s, by2 - 3 * s, bw + 6 * s, bh + 6 * s);
      ctx.fillStyle = '#2b1a12';
      ctx.fillRect(bx2, by2, bw, bh);
      ctx.fillStyle = '#ff7a2a';
      ctx.fillRect(bx2, by2, bw * Math.max(0, world.boss.hp / world.boss.maxHp), bh);
      ctx.strokeStyle = '#ffb457';
      ctx.lineWidth = 1 * s;
      ctx.strokeRect(bx2 + 0.5, by2 + 0.5, bw - 1, bh - 1);
      ctx.textAlign = 'center';
      ctx.font = `bold ${12 * s}px "Courier New", monospace`;
      ctx.fillStyle = '#ffd08a';
      ctx.fillText('ASHEN WARDEN', W / 2, by2 + bh + 14 * s);
    }

    /* --- controls hint --- */
    ctx.textAlign = 'center';
    ctx.font = `${10 * s}px "Courier New", monospace`;
    ctx.fillStyle = 'rgba(160,170,190,0.55)';
    ctx.fillText(CONTROLS_HINT, W / 2, H - 10 * s);

    ctx.restore();
  }

  drawMinimap(ctx, game, W, H, s) {
    const world = game.world;
    if (!world.map || !world.discovered) return;
    const mapW = 178 * s, mapH = 132 * s;
    const mx = W - mapW - 16 * s, my = 16 * s;
    ctx.fillStyle = 'rgba(6,9,16,0.78)';
    ctx.fillRect(mx, my, mapW, mapH);
    ctx.strokeStyle = '#2b3448';
    ctx.lineWidth = 1 * s;
    ctx.strokeRect(mx + 0.5, my + 0.5, mapW - 1, mapH - 1);

    const map = world.map;
    const scale = Math.min((mapW - 8 * s) / (map.w * TILE), (mapH - 8 * s) / (map.h * TILE));
    const ox = mx + (mapW - map.w * TILE * scale) / 2;
    const oy = my + (mapH - map.h * TILE * scale) / 2;
    const cell = Math.max(1, TILE * scale);

    for (let y = 0; y < map.h; y++) {
      for (let x = 0; x < map.w; x++) {
        const i = y * map.w + x;
        if (!world.discovered[i]) continue;
        const t = map.tiles[i];
        if (t === 0) continue;
        ctx.fillStyle = t === 1 ? 'rgba(150,160,180,0.55)' : 'rgba(80,90,110,0.5)';
        ctx.fillRect(ox + x * cell, oy + y * cell, cell, cell);
      }
    }
    // exit marker
    for (const it of world.interactables) {
      if (it.kind !== 'exit' && it.kind !== 'dungeon' && it.kind !== 'returnPortal') continue;
      const tx = Math.floor(it.x / TILE), ty = Math.floor(it.y / TILE);
      if (world.mode === 'dungeon' && !world.discovered[ty * map.w + tx]) continue;
      ctx.fillStyle = it.kind === 'exit' ? '#7ee08a' : '#ffb457';
      ctx.fillRect(ox + tx * cell - cell * 0.5, oy + ty * cell - cell * 0.5, cell * 2, cell * 2);
    }
    // enemies near player
    if (world.mode === 'dungeon') {
      ctx.fillStyle = '#e0464f';
      for (const e of world.enemies) {
        if (Math.hypot(e.x - world.player.x, e.y - world.player.y) > 420) continue;
        const tx = e.x / TILE, ty = e.y / TILE;
        ctx.fillRect(ox + tx * cell - 1, oy + ty * cell - 1, 3, 3);
      }
    }
    // player
    ctx.fillStyle = '#8ff0ff';
    const px = ox + (world.player.x / TILE) * cell;
    const py = oy + (world.player.y / TILE) * cell;
    ctx.fillRect(px - 2, py - 2, 4, 4);

    ctx.textAlign = 'right';
    ctx.font = `${9 * s}px "Courier New", monospace`;
    ctx.fillStyle = '#6b7385';
    ctx.fillText('[M] map', mx + mapW - 4 * s, my + mapH + 12 * s);
  }
}

function bar(ctx, x, y, w, h, frac, dark, light, label, s) {
  const f = Math.max(0, Math.min(1, frac));
  ctx.fillStyle = 'rgba(6,9,16,0.85)';
  ctx.fillRect(x - 1 * s, y - 1 * s, w + 2 * s, h + 2 * s);
  ctx.fillStyle = dark;
  ctx.fillRect(x, y, w, h);
  const g = ctx.createLinearGradient(x, y, x, y + h);
  g.addColorStop(0, light);
  g.addColorStop(1, shadeLight(light, -30));
  ctx.fillStyle = g;
  ctx.fillRect(x, y, w * f, h);
  ctx.strokeStyle = '#0b0f18';
  ctx.lineWidth = 1 * s;
  ctx.strokeRect(x + 0.5, y + 0.5, w - 1, h - 1);
  if (label) {
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.font = `bold ${Math.round(h * 0.72)}px "Courier New", monospace`;
    ctx.fillStyle = '#0a0d14';
    ctx.fillText(label, x + w / 2, y + h / 2 + 0.5 * s);
    ctx.fillStyle = '#f2f5fa';
    ctx.fillText(label, x + w / 2, y + h / 2);
  }
}

function shadeLight(hex, amount) {
  let h = hex.replace('#', '');
  if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
  const r = Math.max(0, Math.min(255, parseInt(h.slice(0, 2), 16) + amount));
  const g = Math.max(0, Math.min(255, parseInt(h.slice(2, 4), 16) + amount));
  const b = Math.max(0, Math.min(255, parseInt(h.slice(4, 6), 16) + amount));
  return `rgb(${r},${g},${b})`;
}

function roundRect(ctx, x, y, w, h, r) {
  ctx.beginPath();
  ctx.moveTo(x + r, y);
  ctx.lineTo(x + w - r, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + r);
  ctx.lineTo(x + w, y + h - r);
  ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
  ctx.lineTo(x + r, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - r);
  ctx.lineTo(x, y + r);
  ctx.quadraticCurveTo(x, y, x + r, y);
  ctx.closePath();
}

export { VIEW_W, VIEW_H };