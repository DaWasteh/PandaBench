```js
/** Canvas renderer: tiles, y-sorted scene, lighting, glow pass, crosshair. */
import { TILE, VIEW_W, VIEW_H, PLAYER } from './config.js';
import { tileTextures, drawProp, drawPortal, playerSprite, enemySprite, npcSprite, whiteOf, itemIconCanvas, potionIconCanvas, coinIconCanvas, relicIconCanvas } from './textures.js';
import { Lighting, drawGlow } from './lighting.js';
import { dirFromAngle } from './player.js';

export class Renderer {
  constructor(canvas) {
    this.canvas = canvas;
    this.ctx = canvas.getContext('2d', { alpha: false });
    this.lighting = new Lighting();
    this.zoom = 2;
    this.cssW = 1280;
    this.cssH = 720;
    this.uiScale = 1;
  }

  resize() {
    const availW = window.innerWidth;
    const availH = window.innerHeight;
    let w = availW;
    let h = (w * 9) / 16;
    if (h > availH) { h = availH; w = (h * 16) / 9; }
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    this.cssW = Math.max(320, Math.floor(w));
    this.cssH = Math.max(180, Math.floor(h));
    this.canvas.style.width = this.cssW + 'px';
    this.canvas.style.height = this.cssH + 'px';
    this.canvas.width = Math.floor(this.cssW * dpr);
    this.canvas.height = Math.floor(this.cssH * dpr);
    this.dpr = dpr;
    this.zoom = this.canvas.height / VIEW_H;
    this.uiScale = Math.max(1, this.canvas.height / 720);
    const stage = document.getElementById('stage');
    if (stage) { stage.style.width = this.cssW + 'px'; stage.style.height = this.cssH + 'px'; }
  }

  worldToScreen(x, y) {
    const cam = this._cam;
    return { x: (x - cam.x) * this.zoom + this._ox, y: (y - cam.y) * this.zoom + this._oy };
  }

  render(game, dt) {
    const ctx = this.ctx;
    const W = this.canvas.width, H = this.canvas.height;
    const zoom = this.zoom;
    const cam = game.camera;
    this._cam = cam;
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.imageSmoothingEnabled = false;
    ctx.fillStyle = '#04050a';
    ctx.fillRect(0, 0, W, H);

    const ox = -cam.x * zoom + cam.ox * zoom;
    const oy = -cam.y * zoom + cam.oy * zoom;
    this._ox = ox; this._oy = oy;

    ctx.setTransform(zoom, 0, 0, zoom, ox, oy);

    const world = game.world;
    if (!world.map) return;
    const view = { x: cam.x, y: cam.y, w: VIEW_W, h: VIEW_H };

    this.drawFloorLayer(ctx, world, view);
    this.drawHazards(ctx, world);
    this.drawSorted(ctx, world, game);
    world.fx.draw(ctx, false);

    // lighting
    this.lighting.setAmbient((world.theme && world.theme.ambient) || 'rgba(6,9,16,0.9)');
    this.collectLights(game);
    this.lighting.composite(ctx, W, H);

    // glow pass (screen-space transform again for additive effects)
    ctx.setTransform(zoom, 0, 0, zoom, ox, oy);
    ctx.globalCompositeOperation = 'lighter';
    this.drawGlows(ctx, world, game);
    world.fx.draw(ctx, true);
    ctx.globalCompositeOperation = 'source-over';
    world.fx.drawTexts(ctx);
    this.drawPrompts(ctx, world);
    this.drawCrosshair(ctx, game);

    // screen-space UI
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    game.hud.draw(ctx, game, W, H, this.uiScale);
  }

  drawFloorLayer(ctx, world, view) {
    const map = world.map;
    const tex = tileTextures(world.theme && world.theme.id === 'town' ? { id: 'town' } : world.theme);
    const town = world.mode === 'town';
    const floors = town ? townFloorTextures() : tex.floors;
    const t0x = Math.max(0, Math.floor(view.x / TILE) - 1);
    const t1x = Math.min(map.w - 1, Math.ceil((view.x + view.w) / TILE) + 1);
    const t0y = Math.max(0, Math.floor(view.y / TILE) - 1);
    const t1y = Math.min(map.h - 1, Math.ceil((view.y + view.h) / TILE) + 1);
    for (let ty = t0y; ty <= t1y; ty++) {
      for (let tx = t0x; tx <= t1x; tx++) {
        const t = map.tiles[ty * map.w + tx];
        if (t === 1) {
          const v = ((tx * 73856093) ^ (ty * 19349663)) >>> 0;
          const img = floors[v % floors.length];
          ctx.drawImage(img, tx * TILE, ty * TILE);
        }
      }
    }
    // subtle floor shadow beneath walls
    ctx.fillStyle = 'rgba(0,0,0,0.35)';
    for (let ty = t0y; ty <= t1y; ty++) {
      for (let tx = t0x; tx <= t1x; tx++) {
        const t = map.tiles[ty * map.w + tx];
        if (t === 1 && ty > 0 && map.tiles[(ty - 1) * map.w + tx] === 2) {
          ctx.fillRect(tx * TILE, ty * TILE, TILE, 6);
        }
      }
    }
  }

  drawHazards(ctx, world) {
    for (const h of world.hazards) {
      if (h.x < world.map && false) continue;
      if (h.kind === 'vent') {
        ctx.fillStyle = '#2a1712';
        ctx.fillRect(h.x - 13, h.y - 8, 26, 16);
        ctx.fillStyle = '#503024';
        for (let i = 0; i < 4; i++) ctx.fillRect(h.x - 11 + i * 6, h.y - 6, 3, 12);
        const cycle = h.period;
        const t = h.timer % cycle;
        if (t > cycle - 0.75) {
          const k = (t - (cycle - 0.75)) / 0.75;
          ctx.fillStyle = `rgba(255,120,40,${0.15 + k * 0.5})`;
          ctx.beginPath();
          ctx.arc(h.x, h.y, h.r * (0.4 + k * 0.6), 0, Math.PI * 2);
          ctx.fill();
        }
      } else {
        const up = h.timer > 0 ? 0 : 1;
        ctx.fillStyle = '#3a3f4b';
        ctx.fillRect(h.x - 14, h.y - 10, 28, 20);
        ctx.fillStyle = '#1b1f28';
        ctx.fillRect(h.x - 12, h.y - 8, 24, 16);
        ctx.fillStyle = '#9aa4b5';
        for (let i = 0; i < 4; i++) {
          const sx = h.x - 9 + i * 6;
          const hgt = 5 + up * 5;
          ctx.fillRect(sx, h.y + 6 - hgt, 3, hgt);
        }
      }
    }
    // shockwaves
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    for (const s of world.shockwaves) {
      ctx.strokeStyle = 'rgba(255,140,50,0.85)';
      ctx.lineWidth = 6;
      ctx.beginPath();
      ctx.arc(s.x, s.y, s.r, 0, Math.PI * 2);
      ctx.stroke();
    }
    ctx.restore();
  }

  drawSorted(ctx, world, game) {
    const map = world.map;
    const tex = tileTextures(world.theme);
    const walls = world.mode === 'town' ? townWallTextures() : tex.walls;
    const list = [];

    const t0x = Math.max(0, Math.floor((game.camera.x) / TILE) - 2);
    const t1x = Math.min(map.w - 1, Math.ceil((game.camera.x + VIEW_W) / TILE) + 2);
    const t0y = Math.max(0, Math.floor(game.camera.y / TILE) - 3);
    const t1y = Math.min(map.h - 1, Math.ceil((game.camera.y + VIEW_H) / TILE) + 3);

    for (let ty = t0y; ty <= t1y; ty++) {
      for (let tx = t0x; tx <= t1x; tx++) {
        if (map.tiles[ty * map.w + tx] === 2) list.push({ kind: 'wall', tx, ty, y: (ty + 1) * TILE });
      }
    }
    for (const p of world.props) {
      if (p.x < game.camera.x - 60 || p.x > game.camera.x + VIEW_W + 60) continue;
      if (p.y < game.camera.y - 90 || p.y > game.camera.y + VIEW_H + 90) continue;
      list.push({ kind: 'prop', ref: p, y: p.y });
    }
    for (const it of world.interactables) {
      if (it.kind === 'crate' || it.kind === 'chest') continue;
      list.push({ kind: 'portal', ref: it, y: it.y });
    }
    for (const l of world.loot) list.push({ kind: 'loot', ref: l, y: l.y });
    for (const e of world.enemies) list.push({ kind: 'enemy', ref: e, y: e.y + e.r });
    if (world.mode === 'town') {
      for (const it of world.interactables) {
        if (it.npc) list.push({ kind: 'npc', ref: it, y: it.y });
      }
    }
    list.push({ kind: 'player', ref: game.player, y: game.player.y + game.player.r });

    list.sort((a, b) => a.y - b.y);

    for (const item of list) {
      switch (item.kind) {
        case 'wall': this.drawWall(ctx, walls, item.tx, item.ty, map); break;
        case 'prop': {
          const p = item.ref;
          if (p.kind === 'chest') { ctx.drawImage(p.opened ? chestOpenImage() : chestImage(), Math.round(p.x - 13), Math.round(p.y - 22)); }
          else drawProp(ctx, p, world.theme, world.time);
          break;
        }
        case 'portal': this.drawPortalKind(ctx, item.ref, world); break;
        case 'loot': this.drawLoot(ctx, item.ref, world.time); break;
        case 'enemy': this.drawEnemy(ctx, item.ref, world.time); break;
        case 'npc': this.drawNpc(ctx, item.ref, world.time); break;
        case 'player': this.drawPlayer(ctx, game, world.time); break;
        default: break;
      }
    }
  }

  drawWall(ctx, walls, tx, ty, map) {
    const v = ((tx * 2654435761) ^ (ty * 40503)) >>> 0;
    const img = walls[v % walls.length];
    const x = tx * TILE, y = ty * TILE;
    ctx.drawImage(img, x, y);
    // cap for tiles with nothing above
    if (ty > 0 && map.tiles[(ty - 1) * map.w + tx] !== 2) {
      ctx.fillStyle = 'rgba(255,255,255,0.08)';
      ctx.fillRect(x, y, TILE, 2);
    }
    // contact shadow below
    ctx.fillStyle = 'rgba(0,0,0,0.30)';
    ctx.fillRect(x, y + TILE, TILE, 4);
  }

  drawPortalKind(ctx, it, world) {
    const kind = it.kind === 'exit' ? 'exit' : it.kind === 'returnPortal' ? 'return' : 'town';
    drawPortal(ctx, it.x, it.y + 6, kind, world.time);
  }

  drawLoot(ctx, l, time) {
    const bob = Math.sin(l.bob) * 2;
    const y = l.y - 6 + bob;
    // contact shadow
    ctx.fillStyle = 'rgba(0,0,0,0.35)';
    ctx.beginPath();
    ctx.ellipse(l.x, l.y + 2, 7, 3, 0, 0, Math.PI * 2);
    ctx.fill();
    if (l.item) {
      const icon = itemIconCanvas(l.item);
      ctx.drawImage(icon, Math.round(l.x - 8), Math.round(y - 14));
    } else if (l.relic) {
      ctx.drawImage(relicIconCanvas(), Math.round(l.x - 6), Math.round(y - 12));
    } else if (l.potion > 0) {
      ctx.drawImage(potionIconCanvas(), Math.round(l.x - 6), Math.round(y - 12));
    } else {
      ctx.drawImage(coinIconCanvas(), Math.round(l.x - 5), Math.round(y - 8));
    }
  }

  drawEnemy(ctx, e, time) {
    // contact shadow
    ctx.fillStyle = 'rgba(0,0,0,0.4)';
    ctx.beginPath();
    ctx.ellipse(e.x, e.y + e.r * 0.65, e.r * 0.95, e.r * 0.42, 0, 0, Math.PI * 2);
    ctx.fill();

    if (e.type === 'cinderling') {
      this.drawCinderling(ctx, e, time);
    } else if (e.type === 'warden') {
      this.drawWarden(ctx, e, time);
    } else {
      const spr = enemySprite(e.type);
      const img = spr.canvas;
      const bob = Math.sin(e.anim * 6) * 1.2;
      const dw = img.width * (e.elite ? 1.25 : 1);
      const dh = img.height * (e.elite ? 1.25 : 1);
      ctx.drawImage(img, Math.round(e.x - dw / 2), Math.round(e.y - dh + bob + e.r * 0.5));
      if (e.elite) {
        ctx.save();
        ctx.globalCompositeOperation = 'lighter';
        ctx.globalAlpha = 0.35;
        drawGlow(ctx, e.x, e.y - 6, e.r * 2.4, '#b06bff', 0.4);
        ctx.restore();
      }
      if (e.flash > 0) {
        ctx.save();
        ctx.globalAlpha = Math.min(1, e.flash);
        ctx.globalCompositeOperation = 'lighter';
        ctx.drawImage(whiteOf(img), Math.round(e.x - dw / 2), Math.round(e.y - dh + bob + e.r * 0.5), dw, dh);
        ctx.restore();
      }
    }

    // telegraph
    if (e.state === 'windup') {
      ctx.save();
      ctx.globalCompositeOperation = 'lighter';
      const k = Math.min(1, e.stateT / Math.max(0.01, e.def.windup));
      if (e.def.role === 'melee' || e.def.role === 'boss') {
        ctx.strokeStyle = `rgba(255,90,60,${0.3 + k * 0.5})`;
        ctx.lineWidth = 3;
        ctx.beginPath();
        ctx.arc(e.x, e.y, (e.def.reach || 40) * (0.5 + k * 0.5), e.aim - 0.9, e.aim + 0.9);
        ctx.stroke();
      } else {
        drawGlow(ctx, e.x, e.y - 8, 8 + k * 18, e.def.proj ? e.def.proj.color : '#ff5f2e', 0.5 * k);
      }
      ctx.restore();
    }

    // hp bar for damaged / elite / boss
    if (e.hp < e.maxHp || e.elite || e.boss) {
      const w = e.boss ? 60 : 26;
      const frac = Math.max(0, e.hp / e.maxHp);
      const bx = e.x - w / 2, by = e.y - e.r - (e.boss ? 26 : 14);
      ctx.fillStyle = 'rgba(0,0,0,0.6)';
      ctx.fillRect(bx - 1, by - 1, w + 2, 5);
      ctx.fillStyle = e.boss ? '#ff7a2a' : (e.elite ? '#b06bff' : '#c0392b');
      ctx.fillRect(bx, by, w * frac, 3);
    }
  }

  drawCinderling(ctx, e, time) {
    const flick = Math.sin(time * 18 + e.anim) * 1.6;
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    drawGlow(ctx, e.x, e.y - 6, e.r * 2.2, '#ff6a1e', 0.35);
    ctx.restore();
    const body = e.elite ? '#ff9c3a' : '#ff7a2a';
    ctx.fillStyle = '#8a2f12';
    ctx.fillRect(Math.round(e.x - 6), Math.round(e.y - 12), 12, 12);
    ctx.fillStyle = body;
    ctx.fillRect(Math.round(e.x - 5), Math.round(e.y - 14 + flick * 0.4), 10, 12);
    ctx.fillStyle = '#ffd36e';
    ctx.fillRect(Math.round(e.x - 3), Math.round(e.y - 12 + flick * 0.6), 6, 7);
    ctx.fillStyle = '#fff6d0';
    ctx.fillRect(Math.round(e.x - 2), Math.round(e.y - 17 + flick), 4, 6);
    ctx.fillStyle = '#2a0d05';
    ctx.fillRect(Math.round(e.x - 3), Math.round(e.y - 9), 2, 2);
    ctx.fillRect(Math.round(e.x + 1), Math.round(e.y - 9), 2, 2);
    if (e.flash > 0) {
      ctx.save(); ctx.globalAlpha = e.flash; ctx.globalCompositeOperation = 'lighter';
      ctx.fillStyle = '#ffffff'; ctx.fillRect(Math.round(e.x - 6), Math.round(e.y - 16), 12, 16);
      ctx.restore();
    }
  }

  drawWarden(ctx, e, time) {
    const sway = Math.sin(time * 3) * 2;
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    drawGlow(ctx, e.x, e.y - 20, 70, '#ff6a1e', 0.28);
    ctx.restore();
    const x = Math.round(e.x), y = Math.round(e.y);
    // legs
    ctx.fillStyle = '#2b2f38';
    ctx.fillRect(x - 18, y - 16, 12, 16);
    ctx.fillRect(x + 6, y - 16, 12, 16);
    // torso
    ctx.fillStyle = '#3a4050';
    ctx.fillRect(x - 24, y - 52 + sway, 48, 38);
    ctx.fillStyle = '#4b5364';
    ctx.fillRect(x - 20, y - 48 + sway, 40, 30);
    // cracks
    ctx.fillStyle = '#ff7a2a';
    ctx.fillRect(x - 14, y - 44 + sway, 4, 18);
    ctx.fillRect(x - 2, y - 40 + sway, 5, 22);
    ctx.fillRect(x + 9, y - 46 + sway, 4, 16);
    ctx.fillStyle = '#ffd36e';
    ctx.fillRect(x - 1, y - 36 + sway, 3, 12);
    // head
    ctx.fillStyle = '#4b5364';
    ctx.fillRect(x - 12, y - 68 + sway, 24, 18);
    ctx.fillStyle = '#ff9c3a';
    ctx.fillRect(x - 8, y - 62 + sway, 5, 4);
    ctx.fillRect(x + 3, y - 62 + sway, 5, 4);
    // horns
    ctx.fillStyle = '#2b2f38';
    ctx.fillRect(x - 18, y - 76 + sway, 5, 12);
    ctx.fillRect(x + 13, y - 76 + sway, 5, 12);
    // arms
    const swing = e.state === 'windup' ? -8 : Math.sin(time * 4) * 3;
    ctx.fillStyle = '#3a4050';
    ctx.fillRect(x - 34, y - 48 + sway + swing, 10, 30);
    ctx.fillRect(x + 24, y - 48 + sway - swing, 10, 30);
    if (e.flash > 0) {
      ctx.save(); ctx.globalAlpha = e.flash * 0.8; ctx.globalCompositeOperation = 'lighter';
      ctx.fillStyle = '#ffffff'; ctx.fillRect(x - 34, y - 78 + sway, 68, 64);
      ctx.restore();
    }
  }

  drawNpc(ctx, it, time) {
    const spr = npcSprite(it.npc, Math.floor(time * 2) % 2);
    const img = spr.canvas;
    ctx.fillStyle = 'rgba(0,0,0,0.4)';
    ctx.beginPath();
    ctx.ellipse(it.x, it.y + 4, 12, 5, 0, 0, Math.PI * 2);
    ctx.fill();
    ctx.drawImage(img, Math.round(it.x - img.width / 2), Math.round(it.y - img.height));
    // interaction marker
    const pulse = 0.6 + Math.sin(time * 3) * 0.4;
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    ctx.globalAlpha = pulse;
    ctx.fillStyle = '#ffd166';
    ctx.fillRect(Math.round(it.x - 2), Math.round(it.y - img.height - 12), 4, 6);
    ctx.fillRect(Math.round(it.x - 2), Math.round(it.y - img.height - 4), 4, 3);
    ctx.restore();
  }

  drawPlayer(ctx, game, time) {
    const p = game.player;
    ctx.fillStyle = 'rgba(0,0,0,0.45)';
    ctx.beginPath();
    ctx.ellipse(p.x, p.y + p.r * 0.6, 11, 5, 0, 0, Math.PI * 2);
    ctx.fill();

    const walking = p.moving || p.dashTimer > 0;
    const frame = walking ? (Math.floor(p.anim * 9) % 2) : 0;
    const dir = dirFromAngle(p.aim);
    const spr = playerSprite(dir, frame);
    const img = dir === 'side' ? (Math.cos(p.aim) < 0 ? spr.left : spr.canvas) : spr.canvas;
    const bob = walking ? Math.abs(Math.sin(p.anim * 9)) * 1.5 : Math.sin(time * 2) * 0.6;
    const dx = Math.round(p.x - img.width / 2);
    const dy = Math.round(p.y - img.height + bob);
    ctx.drawImage(img, dx, dy);

    if (p.flash > 0 || p.invuln > 0) {
      ctx.save();
      ctx.globalCompositeOperation = 'lighter';
      ctx.globalAlpha = Math.min(1, p.flash) * 0.9;
      ctx.drawImage(whiteOf(img), dx, dy);
      ctx.restore();
    }

    // melee slash
    if (p.attackAnim > 0) {
      const k = 1 - p.attackAnim / 0.2;
      ctx.save();
      ctx.globalCompositeOperation = 'lighter';
      ctx.strokeStyle = `rgba(255,240,200,${0.9 - k * 0.7})`;
      ctx.lineWidth = 4;
      const a0 = p.aim - PLAYER.attackArc / 2 + PLAYER.attackArc * k * 0.7;
      const a1 = a0 + 0.7;
      ctx.beginPath();
      ctx.arc(p.x, p.y - 4, 38, a0, a1);
      ctx.stroke();
      ctx.restore();
    }
    if (p.castAnim > 0) {
      ctx.save();
      ctx.globalCompositeOperation = 'lighter';
      drawGlow(ctx, p.x + Math.cos(p.aim) * 14, p.y - 4 + Math.sin(p.aim) * 14, 18, '#71c8ff', 0.6);
      ctx.restore();
    }
  }

  drawGlows(ctx, world, game) {
    const t = world.time;
    for (const p of world.props) {
      if (p.kind === 'torch') {
        const flick = 0.85 + Math.sin(t * 9 + p.x) * 0.15;
        drawGlow(ctx, p.x, p.y - 20, 78 * flick, '#ff9c3a', 0.42);
      } else if (p.kind === 'lantern') {
        drawGlow(ctx, p.x, p.y - 12, 60, '#ffb457', 0.35);
      } else if (p.kind === 'campfire') {
        drawGlow(ctx, p.x, p.y - 12, 96, '#ff7a2a', 0.5);
      } else if (p.kind === 'crystal') {
        drawGlow(ctx, p.x, p.y - 12, 46, (world.theme && world.theme.glow) || '#7f6bff', 0.35);
      }
    }
    for (const h of world.hazards) {
      if (h.kind === 'vent') drawGlow(ctx, h.x, h.y, 44, '#ff6a1e', 0.3);
    }
    for (const pr of world.projectiles) {
      drawGlow(ctx, pr.x, pr.y, pr.r * 5, pr.glow, 0.55);
    }
    for (const l of world.loot) {
      const color = l.item ? rarityGlow(l.item.rarity) : (l.relic ? '#b98bff' : '#ffcf5c');
      drawGlow(ctx, l.x, l.y - 8, 26, color, 0.4);
    }
    for (const it of world.interactables) {
      if (it.kind === 'exit' || it.kind === 'returnPortal' || it.kind === 'dungeon') {
        drawGlow(ctx, it.x, it.y - 14, 66, it.kind === 'exit' ? '#7ee08a' : '#ffb457', 0.4);
      }
    }
    if (world.mode === 'town') {
      drawGlow(ctx, world.player.x, world.player.y - 6, 40, '#ffd08a', 0.18);
    } else {
      drawGlow(ctx, world.player.x, world.player.y - 6, 52, '#8ff0ff', 0.22);
    }
    if (world.boss && !world.boss.dead) drawGlow(ctx, world.boss.x, world.boss.y - 20, 80, '#ff6a1e', 0.2);
  }

  drawPrompts(ctx, world) {
    const n = world.nearest;
    if (!n) return;
    const x = n.ref.x;
    const y = (n.type === 'loot' ? n.ref.y : n.ref.y) - 34;
    ctx.save();
    ctx.font = 'bold 11px "Courier New", monospace';
    ctx.textAlign = 'center';
    const label = n.type === 'loot' ? lootLabel(n.ref) : n.ref.label;
    const w = ctx.measureText(label).width + 22;
    ctx.fillStyle = 'rgba(6,9,16,0.82)';
    ctx.fillRect(x - w / 2, y - 12, w, 18);
    ctx.strokeStyle = 'rgba(255,180,87,0.6)';
    ctx.lineWidth = 1;
    ctx.strokeRect(x - w / 2 + 0.5, y - 11.5, w - 1, 17);
    ctx.fillStyle = '#ffd166';
    ctx.fillText('[E]', x - w / 2 + 10, y + 1);
    ctx.fillStyle = '#e7ecf5';
    ctx.fillText(label, x + 6, y + 1);
    ctx.restore();
  }

  drawCrosshair(ctx, game) {
    const m = game.input.aimWorld;
    if (!m) return;
    ctx.save();
    ctx.strokeStyle = 'rgba(255,220,160,0.75)';
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.arc(m.x, m.y, 6, 0, Math.PI * 2);
    ctx.moveTo(m.x - 10, m.y); ctx.lineTo(m.x - 3, m.y);
    ctx.moveTo(m.x + 3, m.y); ctx.lineTo(m.x + 10, m.y);
    ctx.moveTo(m.x, m.y - 10); ctx.lineTo(m.x, m.y - 3);
    ctx.moveTo(m.x, m.y + 3); ctx.lineTo(m.x, m.y + 10);
    ctx.stroke();
    ctx.restore();
  }

  collectLights(game) {
    const world = game.world;
    const t = world.time;
    const add = (wx, wy, radius, intensity) => {
      const s = this.worldToScreen(wx, wy);
      this.lighting.addLight(s.x, s.y, radius * this.zoom, intensity);
    };
    add(game.player.x, game.player.y - 6, world.mode === 'town' ? 150 : 130, 0.85);
    for (const p of world.props) {
      if (p.kind === 'torch') add(p.x, p.y - 20, 120 + Math.sin(t * 8 + p.x) * 8, 0.92);
      else if (p.kind === 'lantern') add(p.x, p.y - 12, 96, 0.85);
      else if (p.kind === 'campfire') add(p.x, p.y - 12, 150, 0.95);
      else if (p.kind === 'crystal') add(p.x, p.y - 12, 70, 0.6);
      else if (p.kind === 'fountain') add(p.x, p.y - 10, 80, 0.5);
    }
    for (const h of world.hazards) if (h.kind === 'vent') add(h.x, h.y, 70, 0.7);
    for (const pr of world.projectiles) add(pr.x, pr.y, 70, 0.8);
    for (const l of world.loot) add(l.x, l.y - 6, 46, 0.7);
    for (const it of world.interactables) {
      if (it.kind === 'exit' || it.kind === 'returnPortal' || it.kind === 'dungeon') add(it.x, it.y - 12, 120, 0.9);
    }
    for (const s of world.shockwaves) add(s.x, s.y, 90, 0.5);
  }
}

function lootLabel(l) {
  if (l.item) return 'Take ' + l.item.name;
  if (l.relic) return 'Take ' + l.relic;
  if (l.potion) return 'Take potion';
  return 'Take gold';
}

function rarityGlow(rarity) {
  switch (rarity) {
    case 'rare': return '#57a6ff';
    case 'epic': return '#b06bff';
    case 'legendary': return '#ffa22b';
    case 'fine': return '#7ee08a';
    default: return '#c6ccd6';
  }
}

/* town-specific texture variants */
let townFloorCache = null;
let townWallCache = null;

function townFloorTextures() {
  if (townFloorCache) return townFloorCache;
  townFloorCache = tileTextures({ id: 'town' }).floors;
  return townFloorCache;
}
function townWallTextures() {
  if (townWallCache) return townWallCache;
  townWallCache = tileTextures({ id: 'town' }).walls;
  return townWallCache;
}

let chestSprite = null;
function chestImage() {
  if (chestSprite) return chestSprite;
  const mod = { canvas: null };
  // reuse prop builder through drawProp is not cacheable here; build directly
  const c = document.createElement('canvas');
  c.width = 26; c.height = 22;
  const x = c.getContext('2d');
  x.fillStyle = '#5a3f26'; x.fillRect(1, 6, 24, 16);
  x.fillStyle = '#6d4c31'; x.fillRect(2, 2, 22, 8);
  x.fillStyle = '#8d97a8'; x.fillRect(0, 8, 26, 3);
  x.fillStyle = '#d0a447'; x.fillRect(11, 8, 5, 6);
  chestSprite = c;
  return c;
}
function chestOpenImage() {
  if (townFloorCache === null) { /* noop */ }
  const c = document.createElement('canvas');
  c.width = 26; c.height = 22;
  const x = c.getContext('2d');
  x.fillStyle = '#5a3f26'; x.fillRect(1, 8, 24, 14);
  x.fillStyle = '#3d2a19'; x.fillRect(3, 10, 20, 10);
  x.fillStyle = '#6d4c31'; x.fillRect(1, 2, 24, 6);
  x.fillStyle = '#ffd166'; x.fillRect(6, 12, 3, 3); x.fillRect(14, 13, 3, 3);
  return c;
}
```

Note: `render.js` above uses a couple of helper names (`chestOpenImage`, etc.) that are defined locally — all references resolve within this file.