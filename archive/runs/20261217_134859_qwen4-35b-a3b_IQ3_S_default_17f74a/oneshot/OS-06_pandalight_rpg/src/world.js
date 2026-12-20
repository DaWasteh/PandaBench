/** Simulation container: town + dungeon floors, entities, hazards, loot, interaction. */
import { TILE, BOSS_INTERVAL, ENEMY_TYPES } from './config.js';
import { RNG, randomSeedText } from './rng.js';
import { generateFloor, solidAt as tileSolidAt, bfsFrom, isBossFloor } from './dungeon.js';
import { Enemy } from './enemies.js';
import { FX } from './particles.js';
import { generateItem, sellValue } from './items.js';
import { onKill, onCollect, onDepth, isQuestComplete } from './quests.js';
import { potionPrice } from './items.js';

export class World {
  constructor(game) {
    this.game = game;
    this.player = null;
    this.fx = new FX();
    this.mode = 'town';
    this.floor = 0;
    this.map = null;
    this.theme = null;
    this.props = [];
    this.blockers = [];
    this.enemies = [];
    this.projectiles = [];
    this.shockwaves = [];
    this.loot = [];
    this.interactables = [];
    this.hazards = [];
    this.discovered = null;
    this.bounds = { w: 0, h: 0 };
    this.time = 0;
    this.rng = new RNG('gameplay');
    this.nearest = null;
    this.boss = null;
    this.runToken = 0;
  }

  setPlayer(p) { this.player = p; p._world = this; }

  /* ------------------------------- town ------------------------------- */

  buildTown() {
    const w = 46, h = 34;
    const tiles = new Uint8Array(w * h); // 0 = wall/void
    const carve = (x, y, rw, rh) => {
      for (let j = y; j < y + rh; j++) for (let i = x; i < x + rw; i++) {
        if (i > 0 && j > 0 && i < w - 1 && j < h - 1) tiles[j * w + i] = 1;
      }
    };
    carve(3, 3, w - 6, h - 6);
    // interior structures (solid blocks)
    const block = (x, y, rw, rh) => {
      for (let j = y; j < y + rh; j++) for (let i = x; i < x + rw; i++) tiles[j * w + i] = 0;
    };
    block(4, 4, 11, 6);      // merchant hall
    block(31, 4, 11, 6);     // elder hall
    block(38, 18, 5, 8);     // chest alcove wall
    block(6, 20, 6, 8);      // storehouse
    block(20, 2, 6, 2);      // north gate wall

    this.mode = 'town';
    this.floor = 0;
    this.map = { w, h, tiles };
    this.theme = { id: 'town' };
    this.props = [];
    this.blockers = [];
    this.enemies = [];
    this.projectiles = [];
    this.shockwaves = [];
    this.loot = [];
    this.hazards = [];
    this.interactables = [];
    this.fx.clear();
    this.discovered = new Uint8Array(w * h).fill(1);
    this.bounds = { w: w * TILE, h: h * TILE };

    const P = (tx, ty) => ({ x: (tx + 0.5) * TILE, y: (ty + 0.9) * TILE });

    // decor
    const decor = [
      ['torch', 4, 9], ['torch', 14, 9], ['torch', 32, 9], ['torch', 41, 9],
      ['torch', 4, 27], ['torch', 20, 30], ['torch', 34, 30], ['torch', 42, 20],
      ['lantern', 16, 12], ['lantern', 28, 12], ['lantern', 22, 22],
      ['barrel', 8, 14], ['barrel', 10, 15], ['crate', 12, 13], ['crate', 40, 14],
      ['bench', 18, 20], ['cart', 34, 22], ['signpost', 23, 16],
      ['bush', 6, 11], ['bush', 44, 12], ['bush', 15, 28], ['bush', 30, 28],
      ['banner', 17, 10], ['banner', 27, 10],
    ];
    for (const [kind, tx, ty] of decor) {
      const p = P(tx, ty);
      p.kind = kind; p.variant = 0;
      this.props.push(p);
    }
    this.props.push({ kind: 'stall', x: 9.5 * TILE, y: 11.6 * TILE, variant: 0 });
    this.blockers.push({ x: 9.5 * TILE, y: 11.2 * TILE, r: 26 });
    this.props.push({ kind: 'fountain', x: 23 * TILE, y: 18.4 * TILE, variant: 0 });
    this.blockers.push({ x: 23 * TILE, y: 18.0 * TILE, r: 24 });
    this.props.push({ kind: 'well', x: 34 * TILE, y: 15.5 * TILE, variant: 0 });
    this.blockers.push({ x: 34 * TILE, y: 15.2 * TILE, r: 16 });
    this.props.push({ kind: 'campfire', x: 27 * TILE, y: 23 * TILE, variant: 0 });
    this.blockers.push({ x: 27 * TILE, y: 22.7 * TILE, r: 12 });
    this.props.push({ kind: 'chest', x: 40.5 * TILE, y: 17.6 * TILE, variant: 0 });
    this.props.push({ kind: 'awning', x: 40.5 * TILE, y: 15.4 * TILE, variant: 0 });
    this.props.push({ kind: 'awning', x: 9.5 * TILE, y: 9.6 * TILE, variant: 0 });
    this.props.sort((a, b) => a.y - b.y);

    // NPCs + interactables
    const elder = P(31, 12);
    this.interactables.push({ kind: 'quest', x: elder.x, y: elder.y, r: 40, npc: 'elder', label: 'Speak with Elder Mora' });
    const merchant = P(9, 10);
    this.interactables.push({ kind: 'merchant', x: merchant.x, y: merchant.y, r: 44, npc: 'merchant', label: 'Trade with Peddler Cagg' });
    this.interactables.push({ kind: 'storage', x: 40.5 * TILE, y: 17.6 * TILE, r: 40, label: 'Use the Ember Chest' });
    this.interactables.push({ kind: 'dungeon', x: 23 * TILE, y: 28.4 * TILE, r: 46, label: 'Enter the Emberdeep' });

    this.spawnPoint = { x: 23 * TILE, y: 22 * TILE };
    this.player.x = this.spawnPoint.x;
    this.player.y = this.spawnPoint.y;
    this.player.vx = 0; this.player.vy = 0;
    this.game.camera.setBounds(this.bounds.w, this.bounds.h);
    this.game.camera.snapTo(this.player.x, this.player.y);
  }

  /* ------------------------------ dungeon ----------------------------- */

  buildFloor(floorNum) {
    const data = generateFloor({ seed: this.game.seed, floor: floorNum });
    this.mode = 'dungeon';
    this.floor = floorNum;
    this.map = data;
    this.theme = data.theme;
    this.props = data.props;
    this.blockers = data.blockers.slice();
    this.enemies = [];
    this.projectiles = [];
    this.shockwaves = [];
    this.loot = [];
    this.hazards = data.hazards.map((h) => Object.assign({}, h, { timer: h.phase || 0, fired: false }));
    this.interactables = [];
    this.boss = null;
    this.fx.clear();
    this.discovered = new Uint8Array(data.w * data.h);
    this.bounds = { w: data.w * TILE, h: data.h * TILE };
    this.runToken++;
    this.rng = new RNG(`${this.game.seed}|run${this.runToken}|f${floorNum}`);

    this.player.x = data.spawn.x;
    this.player.y = data.spawn.y;
    this.player.vx = 0; this.player.vy = 0;
    this.game.camera.setBounds(this.bounds.w, this.bounds.h);
    this.game.camera.snapTo(this.player.x, this.player.y);

    this.interactables.push({ kind: 'returnPortal', x: data.spawn.x, y: data.spawn.y - 6, r: 40, label: 'Return to Emberhold' });
    this.interactables.push({ kind: 'exit', x: data.exit.x, y: data.exit.y, r: 42, label: `Descend to floor ${floorNum + 1}` });
    for (const c of data.crates) {
      this.interactables.push({ kind: 'crate', x: c.x, y: c.y, r: 28, prop: c, opened: false, label: 'Open crate' });
    }
    for (const s of data.spawns) {
      const e = new Enemy(s.type, s.x, s.y, floorNum, s.elite, this);
      this.enemies.push(e);
      if (s.type === 'warden') this.boss = e;
    }
    this.game.onFloorEntered(floorNum);
  }

  /* ------------------------------ queries ----------------------------- */

  solidAt(px, py) { return tileSolidAt(this.map, Math.floor(px / TILE), Math.floor(py / TILE)); }

  hasLOS(x0, y0, x1, y1) {
    const dx = x1 - x0, dy = y1 - y0;
    const d = Math.hypot(dx, dy);
    const steps = Math.min(60, Math.ceil(d / 12));
    for (let i = 1; i < steps; i++) {
      const t = i / steps;
      if (this.solidAt(x0 + dx * t, y0 + dy * t)) return false;
    }
    return true;
  }

  moveEntity(e, dx, dy) {
    // X axis
    if (dx !== 0) {
      e.x += dx;
      const ty0 = Math.floor((e.y - e.r) / TILE), ty1 = Math.floor((e.y + e.r) / TILE);
      if (dx > 0) {
        const tx = Math.floor((e.x + e.r) / TILE);
        for (let ty = ty0; ty <= ty1; ty++) {
          if (this.solidAt(tx * TILE + 1, ty * TILE + 1)) { e.x = tx * TILE - e.r - 0.01; break; }
        }
      } else {
        const tx = Math.floor((e.x - e.r) / TILE);
        for (let ty = ty0; ty <= ty1; ty++) {
          if (this.solidAt(tx * TILE + 1, ty * TILE + 1)) { e.x = (tx + 1) * TILE + e.r + 0.01; break; }
        }
      }
    }
    // Y axis
    if (dy !== 0) {
      e.y += dy;
      const tx0 = Math.floor((e.x - e.r) / TILE), tx1 = Math.floor((e.x + e.r) / TILE);
      if (dy > 0) {
        const ty = Math.floor((e.y + e.r) / TILE);
        for (let tx = tx0; tx <= tx1; tx++) {
          if (this.solidAt(tx * TILE + 1, ty * TILE + 1)) { e.y = ty * TILE - e.r - 0.01; break; }
        }
      } else {
        const ty = Math.floor((e.y - e.r) / TILE);
        for (let tx = tx0; tx <= tx1; tx++) {
          if (this.solidAt(tx * TILE + 1, ty * TILE + 1)) { e.y = (ty + 1) * TILE + e.r + 0.01; break; }
        }
      }
    }
    this.resolveBlockers(e);
  }

  resolveBlockers(e) {
    for (const b of this.blockers) {
      const dx = e.x - b.x, dy = e.y - b.y;
      const rr = b.r + e.r * 0.8;
      const d2 = dx * dx + dy * dy;
      if (d2 < rr * rr && d2 > 0.0001) {
        const d = Math.sqrt(d2);
        e.x = b.x + (dx / d) * rr;
        e.y = b.y + (dy / d) * rr;
      }
    }
  }

  separateEnemies() {
    const list = this.enemies;
    for (let i = 0; i < list.length; i++) {
      const a = list[i];
      for (let j = i + 1; j < list.length; j++) {
        const b = list[j];
        const dx = b.x - a.x, dy = b.y - a.y;
        const rr = a.r + b.r;
        const d2 = dx * dx + dy * dy;
        if (d2 < rr * rr && d2 > 0.001) {
          const d = Math.sqrt(d2);
          const push = (rr - d) * 0.5;
          const nx = dx / d, ny = dy / d;
          a.x -= nx * push; a.y -= ny * push;
          b.x += nx * push; b.y += ny * push;
        }
      }
    }
  }

  /* ------------------------------ combat ------------------------------ */

  playerMelee(aim, stats, player) {
    const range = 44, arc = 1.5;
    let hitAny = false;
    this.fx.slash(player.x, player.y, aim, range * 0.8, '#fff0c8');
    for (const e of this.enemies) {
      if (e.dead) continue;
      const dx = e.x - player.x, dy = e.y - player.y;
      const d = Math.hypot(dx, dy);
      if (d > range + e.r) continue;
      const a = Math.atan2(dy, dx);
      let delta = a - aim;
      while (delta > Math.PI) delta -= Math.PI * 2;
      while (delta < -Math.PI) delta += Math.PI * 2;
      if (Math.abs(delta) > arc / 2) continue;
      const crit = this.game.rng.chance(stats.crit / 100);
      let dmg = this.game.rng.range(stats.dmgMin, stats.dmgMax);
      if (crit) dmg *= 1.85;
      e.takeDamage(Math.round(dmg), this, a, crit);
      hitAny = true;
    }
    if (hitAny) {
      this.game.hitstop = 0.045;
      this.camera.shake(3);
    } else {
      this.fx.dust(player.x + Math.cos(aim) * range * 0.8, player.y + Math.sin(aim) * range * 0.8, 3);
    }
  }

  damageEnemy(e, amount, fromAngle) { e.takeDamage(amount, this, fromAngle, false); }

  killEnemy(e) {
    this.game.stats.kills++;
    const p = this.player;
    p.addXp(e.xp, this.game);
    this.fx.text(e.x, e.y - e.r - 20, `+${e.xp} xp`, '#8fd6ff', 0.95);
    this.fx.blood(e.x, e.y, this.game.rng.range(0, Math.PI * 2), 22);
    this.fx.debris(e.x, e.y, 10, ['#4a4a52', '#2c2c33']);
    this.fx.ring(e.x, e.y, e.r + 4, '#ff8a2b', 0.3);
    this.camera.shake(e.boss ? 12 : 3);
    this.game.audio.play(e.boss ? 'bossDown' : 'kill');

    // quest progress
    const q = this.game.saveData ? this.game.saveData.quest : null;
    if (onKill(q, e.type)) this.game.onQuestProgress('Slay ' + (ENEMY_TYPES[e.type] ? ENEMY_TYPES[e.type].name : e.type));

    // drops
    if (e.boss) {
      this.spawnLoot(e.x, e.y, { gold: e.gold * 2 });
      for (let i = 0; i < 3; i++) {
        this.spawnLoot(e.x + this.game.rng.range(-24, 24), e.y + this.game.rng.range(-24, 24), {
          item: generateItem(this.game.rng, { ilvl: this.floor + 2, luck: 2 }),
        });
      }
      this.spawnLoot(e.x, e.y, { potion: 2 });
    } else {
      this.spawnLoot(e.x, e.y, { gold: e.gold });
      if (this.game.rng.chance(e.elite ? 0.55 : 0.14)) {
        this.spawnLoot(e.x + 6, e.y, { item: generateItem(this.game.rng, { ilvl: this.floor, luck: e.elite ? 1.5 : 0 }) });
      }
      if (this.game.rng.chance(0.07)) this.spawnLoot(e.x - 6, e.y, { potion: 1 });
      if (q && q.type === 'collect' && this.game.rng.chance(0.26)) {
        this.spawnLoot(e.x, e.y + 6, { relic: q.target.name });
      }
    }
    if (e.boss) this.boss = null;
  }

  damagePlayer(amount, srcX, srcY) {
    return this.player.takeDamage(amount, this, srcX, srcY);
  }

  spawnProjectile(opts) {
    if (this.projectiles.length > 220) this.projectiles.shift();
    this.projectiles.push({
      x: opts.x, y: opts.y, vx: opts.vx, vy: opts.vy,
      r: opts.radius || 5, dmg: opts.dmg, life: opts.life,
      owner: opts.owner, color: opts.color || '#fff', glow: opts.glow || opts.color || '#fff',
      kind: opts.kind || 'bolt', pierce: opts.pierce || 0, hitSet: null,
    });
  }

  spawnShockwave(x, y, r0, rMax, speed, dmg) {
    this.shockwaves.push({ x, y, r: r0, rMax, speed, dmg, hit: false });
  }

  /* -------------------------------- loot ------------------------------ */

  spawnLoot(x, y, opts) {
    if (this.loot.length > 120) this.loot.shift();
    const entry = {
      x, y, bob: this.game.rng.range(0, Math.PI * 2),
      item: opts.item || null,
      gold: opts.gold ? Math.round(opts.gold) : 0,
      potion: opts.potion ? Math.round(opts.potion) : 0,
      relic: opts.relic || null,
      taken: false,
    };
    this.loot.push(entry);
    return entry;
  }

  /* ---------------------------- interaction --------------------------- */

  findNearest() {
    const p = this.player;
    let best = null, bestD = Infinity;
    for (const it of this.interactables) {
      if (it.opened) continue;
      const d = Math.hypot(it.x - p.x, it.y - p.y);
      if (d < it.r + 26 && d < bestD) { bestD = d; best = { type: 'interact', ref: it }; }
    }
    for (const l of this.loot) {
      if (l.taken) continue;
      const d = Math.hypot(l.x - p.x, l.y - p.y);
      if (d < 42 && d < bestD) { bestD = d; best = { type: 'loot', ref: l }; }
    }
    return best;
  }

  interact() {
    const target = this.nearest;
    if (!target) return false;
    if (target.type === 'loot') return this.pickUpLoot(target.ref);
    const it = target.ref;
    switch (it.kind) {
      case 'crate':
        it.opened = true;
        this.fx.debris(it.x, it.y - 8, 14, ['#6d4c31', '#3d2a19']);
        this.game.audio.play('crate');
        const n = 1 + (this.game.rng.chance(0.4) ? 1 : 0);
        for (let i = 0; i < n; i++) {
          this.spawnLoot(it.x + this.game.rng.range(-14, 14), it.y + 6, { item: generateItem(this.game.rng, { ilvl: this.floor }) });
        }
        this.spawnLoot(it.x, it.y + 10, { gold: this.game.rng.int(6, 20 + this.floor * 4) });
        if (this.game.rng.chance(0.3)) this.spawnLoot(it.x + 8, it.y + 8, { potion: 1 });
        const q = this.game.saveData ? this.game.saveData.quest : null;
        if (q && q.type === 'collect' && this.game.rng.chance(0.45)) this.spawnLoot(it.x - 8, it.y + 8, { relic: q.target.name });
        return true;
      case 'exit':
        this.game.descend();
        return true;
      case 'returnPortal':
        this.game.returnToTown('You climb back to Emberhold.');
        return true;
      case 'dungeon':
        this.game.ui.openDungeonMenu();
        return true;
      case 'merchant':
        this.game.ui.openMerchant();
        return true;
      case 'storage':
        this.game.ui.openChest();
        return true;
      case 'quest':
        this.game.ui.openQuestGiver();
        return true;
      default:
        return false;
    }
  }

  pickUpLoot(l) {
    if (l.taken) return false;
    const p = this.player;
    let took = false;
    if (l.item) {
      if (!p.canPickUp()) { this.fx.text(p.x, p.y - 30, 'Inventory full', '#ff8a8a', 0.95); return false; }
      p.addItem(l.item);
      this.game.ui.toast(`Picked up ${l.item.name}`, l.item.rarity);
      this.game.audio.play('pickup');
      took = true;
    }
    if (l.gold > 0) {
      p.gold += l.gold;
      this.fx.text(l.x, l.y - 10, `+${l.gold} gold`, '#ffcf5c', 0.95);
      this.game.audio.play('coin');
      took = true;
    }
    if (l.potion > 0) {
      p.potions += l.potion;
      this.fx.text(l.x, l.y - 10, `+${l.potion} potion`, '#ff8aa0', 0.95);
      this.game.audio.play('pickup');
      took = true;
    }
    if (l.relic) {
      const q = this.game.saveData ? this.game.saveData.quest : null;
      if (onCollect(q)) {
        this.game.onQuestProgress(`Recovered ${l.relic}`);
        this.fx.text(l.x, l.y - 12, l.relic, '#b98bff', 1.1);
      } else {
        this.fx.text(l.x, l.y - 12, 'Relic (no quest)', '#b98bff', 0.9);
      }
      this.game.audio.play('pickup');
      took = true;
    }
    if (took) {
      l.taken = true;
      this.fx.burst(l.x, l.y, 10, { speed: 60, life: 0.4, size: 2, color: ['#ffd166', '#ffffff'], glow: true });
    }
    return took;
  }

  /* ------------------------------- update ----------------------------- */

  update(dt) {
    this.time += dt;
    const p = this.player;

    p.update(dt, this, this.game.input);

    // potion
    if (this.game.input.wasPressed('KeyQ')) p.usePotion(this);

    for (const e of this.enemies) if (!e.dead) e.update(dt, this);
    this.separateEnemies();
    if (this.enemies.some((e) => e.dead)) this.enemies = this.enemies.filter((e) => !e.dead);

    this.updateProjectiles(dt);
    this.updateShockwaves(dt);
    this.updateHazards(dt);
    this.updateLoot(dt);

    this.fx.update(dt);
    this.discover();

    this.nearest = this.findNearest();
  }

  updateProjectiles(dt) {
    const p = this.player;
    for (let i = this.projectiles.length - 1; i >= 0; i--) {
      const pr = this.projectiles[i];
      pr.life -= dt;
      const steps = 2;
      let dead = pr.life <= 0;
      for (let s = 0; s < steps && !dead; s++) {
        pr.x += pr.vx * dt / steps;
        pr.y += pr.vy * dt / steps;
        if (this.solidAt(pr.x, pr.y)) {
          this.fx.sparks(pr.x, pr.y, Math.atan2(-pr.vy, -pr.vx), [pr.color, '#ffffff']);
          dead = true;
          break;
        }
        if (pr.owner === 'player') {
          for (const e of this.enemies) {
            if (e.dead) continue;
            if (Math.hypot(e.x - pr.x, e.y - pr.y) < e.r + pr.r) {
              e.takeDamage(Math.round(pr.dmg), this, Math.atan2(pr.vy, pr.vx), false);
              this.fx.magic(pr.x, pr.y, [pr.color, pr.glow], 12);
              if (pr.pierce > 0) { pr.pierce--; } else { dead = true; }
              break;
            }
          }
        } else {
          if (Math.hypot(p.x - pr.x, p.y - pr.y) < p.r + pr.r) {
            this.damagePlayer(pr.dmg, pr.x, pr.y);
            this.fx.magic(pr.x, pr.y, [pr.color, '#ffffff'], 10);
            dead = true;
          }
        }
      }
      if (Math.random() < 0.5) {
        this.fx.spawn({ x: pr.x, y: pr.y, life: 0.28, size: pr.r * 0.9, color: pr.glow, glow: true, shape: 'smoke' });
      }
      if (dead) this.projectiles.splice(i, 1);
    }
  }

  updateShockwaves(dt) {
    const p = this.player;
    for (let i = this.shockwaves.length - 1; i >= 0; i--) {
      const s = this.shockwaves[i];
      s.r += s.speed * dt;
      if (!s.hit) {
        const d = Math.hypot(p.x - s.x, p.y - s.y);
        if (Math.abs(d - s.r) < 16 + p.r) {
          s.hit = true;
          this.damagePlayer(s.dmg, s.x, s.y);
        }
      }
      if (s.r > s.rMax) this.shockwaves.splice(i, 1);
    }
  }

  updateHazards(dt) {
    const p = this.player;
    for (const h of this.hazards) {
      if (h.kind === 'vent') {
        h.timer += dt;
        const cycle = h.period;
        const t = h.timer % cycle;
        const warnStart = cycle - 0.75;
        if (t > warnStart) {
          if (Math.random() < 0.4) this.fx.embers(h.x + this.game.rng.range(-14, 14), h.y + this.game.rng.range(-14, 14), 2);
          if (t > cycle - 0.18 && !h.fired) {
            h.fired = true;
            this.fx.ring(h.x, h.y, h.r * 0.6, '#ff8a2b', 0.35);
            this.fx.embers(h.x, h.y, 18);
            if (Math.hypot(p.x - h.x, p.y - h.y) < h.r) this.damagePlayer(h.damage, h.x, h.y);
          }
        } else {
          h.fired = false;
        }
      } else if (h.kind === 'spikes') {
        h.timer = Math.max(0, h.timer - dt);
        const d = Math.hypot(p.x - h.x, p.y - h.y);
        if (d < h.r && h.timer <= 0) {
          h.timer = 1.3;
          this.fx.debris(h.x, h.y, 8, ['#8d97a8', '#4a5364']);
          this.damagePlayer(h.damage, h.x, h.y);
          this.game.audio.play('trap');
        }
      }
    }
  }

  updateLoot(dt) {
    const p = this.player;
    for (let i = this.loot.length - 1; i >= 0; i--) {
      const l = this.loot[i];
      if (l.taken) { this.loot.splice(i, 1); continue; }
      l.bob += dt * 3;
      const d = Math.hypot(p.x - l.x, p.y - l.y);
      if (l.gold > 0 && d < 24) {
        p.gold += l.gold;
        this.fx.text(l.x, l.y - 8, `+${l.gold}`, '#ffcf5c', 0.9);
        this.game.audio.play('coin');
        this.loot.splice(i, 1);
      }
    }
  }

  discover() {
    if (!this.discovered || this.mode !== 'dungeon') return;
    const p = this.player;
    const map = this.map;
    const cx = Math.floor(p.x / TILE), cy = Math.floor(p.y / TILE);
    const R = 8;
    for (let y = cy - R; y <= cy + R; y++) {
      for (let x = cx - R; x <= cx + R; x++) {
        if (x < 0 || y < 0 || x >= map.w || y >= map.h) continue;
        const d = Math.hypot(x - cx, y - cy);
        if (d > R) continue;
        const i = y * map.w + x;
        if (!this.discovered[i] && map.tiles[i] !== 0) this.discovered[i] = 1;
      }
    }
  }
}