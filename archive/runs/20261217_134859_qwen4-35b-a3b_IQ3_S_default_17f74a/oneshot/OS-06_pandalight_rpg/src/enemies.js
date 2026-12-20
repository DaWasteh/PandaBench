/** Enemy archetypes + AI (obstacle-aware steering, telegraphs, distinct roles). */
import { ENEMY_TYPES } from './config.js';
import { playerSprite } from './textures.js';

let nextId = 1;

export class Enemy {
  constructor(type, x, y, floor, elite, world) {
    const def = ENEMY_TYPES[type];
    const rng = world.rng;
    this.id = nextId++;
    this.world = world;
    this.type = type;
    this.def = def;
    this.x = x; this.y = y;
    this.vx = 0; this.vy = 0;
    this.elite = !!elite;
    this.r = def.radius * (elite ? 1.32 : 1);
    const hpMul = 1 + 0.30 * (floor - 1);
    const dmgMul = 1 + 0.22 * (floor - 1);
    this.maxHp = Math.max(1, Math.round(def.hp * hpMul * (elite ? 2.6 : 1) * rng.range(0.9, 1.1)));
    this.hp = this.maxHp;
    this.dmg = def.dmg * dmgMul * (elite ? 1.5 : 1);
    this.speed = def.speed * (elite ? 1.12 : 1) * rng.range(0.92, 1.08);
    this.xp = Math.max(1, Math.round(def.xp * (1 + 0.35 * (floor - 1)) * (elite ? 3 : 1)));
    this.gold = Math.max(1, Math.round(rng.range(def.gold[0], def.gold[1]) * (1 + 0.3 * (floor - 1)) * (elite ? 3 : 1)));
    this.state = 'idle';
    this.stateT = 0;
    this.cool = rng.range(0, 0.8);
    this.flash = 0;
    this.dead = false;
    this.anim = rng.range(0, 10);
    this.aggro = false;
    this.wanderDir = rng.range(0, Math.PI * 2);
    this.wanderT = rng.range(0.5, 2);
    this.aim = 0;
    this.lungeT = 0;
    this.hitOnce = false;
    this.knockX = 0; this.knockY = 0;
    this.boss = def.role === 'boss';
    this.attackIndex = 0;
  }

  get telegraphing() { return this.state === 'windup'; }

  update(dt, world) {
    const p = world.player;
    this.anim += dt;
    this.flash = Math.max(0, this.flash - dt * 5);
    this.cool = Math.max(0, this.cool - dt);
    this.stateT += dt;

    // knockback decay
    if (Math.abs(this.knockX) > 1 || Math.abs(this.knockY) > 1) {
      world.moveEntity(this, this.knockX * dt, this.knockY * dt);
      this.knockX *= Math.pow(0.0009, dt);
      this.knockY *= Math.pow(0.0009, dt);
    }

    const dx = p.x - this.x, dy = p.y - this.y;
    const dist = Math.hypot(dx, dy) || 1;
    const los = world.hasLOS(this.x, this.y, p.x, p.y);
    if (!this.aggro && (dist < this.def.aggro && los)) {
      this.aggro = true;
      if (this.boss) { world.game.onBossAggro(this); }
    }

    if (!this.aggro) {
      this.wanderT -= dt;
      if (this.wanderT <= 0) { this.wanderT = this.world.rng.range(1.2, 3.2); this.wanderDir = this.world.rng.range(0, Math.PI * 2); }
      const nx = Math.cos(this.wanderDir), ny = Math.sin(this.wanderDir);
      const probe = 22 + this.r;
      if (world.solidAt(this.x + nx * probe, this.y + ny * probe)) this.wanderDir += Math.PI * 0.7;
      world.moveEntity(this, nx * this.speed * 0.28 * dt, ny * this.speed * 0.28 * dt);
      this.aim = this.wanderDir;
      return;
    }

    this.aim = Math.atan2(dy, dx);

    switch (this.def.role) {
      case 'melee': this.aiMelee(dt, world, dist, los); break;
      case 'ranged': this.aiRanged(dt, world, dist, los); break;
      case 'charger': this.aiCharger(dt, world, dist, los); break;
      case 'boss': this.aiBoss(dt, world, dist, los); break;
      default: this.aiMelee(dt, world, dist, los); break;
    }
  }

  steer(world, targetX, targetY, speed, awayFrom) {
    let dx = targetX - this.x, dy = targetY - this.y;
    if (awayFrom) { dx = -dx; dy = -dy; }
    const desired = Math.atan2(dy, dx);
    const probe = 26 + this.r;
    const offsets = [0, 0.5, -0.5, 1.0, -1.0, 1.6, -1.6, 2.4, -2.4, Math.PI];
    let ax = Math.cos(desired), ay = Math.sin(desired);
    for (const off of offsets) {
      const a = desired + off;
      const px = this.x + Math.cos(a) * probe;
      const py = this.y + Math.sin(a) * probe;
      if (!world.solidAt(px, py)) { ax = Math.cos(a); ay = Math.sin(a); break; }
    }
    this.vx = ax * speed; this.vy = ay * speed;
    world.moveEntity(this, this.vx * dt_safe(this._lastDt), this.vy * dt_safe(this._lastDt));
  }

  aiMelee(dt, world, dist, los) {
    this._lastDt = dt;
    const def = this.def;
    if (this.state === 'windup') {
      this.vx = this.vy = 0;
      if (this.stateT >= def.windup) {
        this.state = 'attack'; this.stateT = 0; this.hitOnce = false;
        const a = this.aim;
        world.fx.slash(this.x, this.y, a, def.reach, '#ffd9a0');
        world.game.audio.play('enemySwing');
      }
      return;
    }
    if (this.state === 'attack') {
      if (!this.hitOnce && this.stateT >= 0.06) {
        this.hitOnce = true;
        const p = world.player;
        const d = Math.hypot(p.x - this.x, p.y - this.y);
        const ang = Math.atan2(p.y - this.y, p.x - this.x);
        if (d < def.reach + p.r && Math.abs(angleDelta(ang, this.aim)) < 1.0) {
          world.damagePlayer(this.dmg, this.x, this.y);
        }
      }
      if (this.stateT >= 0.22) { this.state = 'chase'; this.stateT = 0; this.cool = def.cooldown; }
      return;
    }
    // chase
    if (los && dist < def.attackRange && this.cool <= 0) {
      this.state = 'windup'; this.stateT = 0;
      return;
    }
    this.steer(world, world.player.x, world.player.y, this.speed);
  }

  aiRanged(dt, world, dist, los) {
    this._lastDt = dt;
    const def = this.def;
    if (this.state === 'windup') {
      this.vx = this.vy = 0;
      if (this.anim % 0.1 < dt) world.fx.spawn({ x: this.x, y: this.y - 4, life: 0.3, size: 3, color: def.proj.color, glow: true });
      if (this.stateT >= def.windup) {
        this.state = 'cooldown'; this.stateT = 0; this.cool = def.cooldown;
        const a = this.aim;
        world.spawnProjectile({
          x: this.x + Math.cos(a) * 12, y: this.y + Math.sin(a) * 12 - 6,
          vx: Math.cos(a) * def.proj.speed, vy: Math.sin(a) * def.proj.speed,
          r: def.proj.radius, dmg: this.dmg, life: def.proj.life, owner: 'enemy',
          color: def.proj.color, glow: def.proj.color, kind: 'spit',
        });
        world.fx.sparks(this.x, this.y - 6, a, [def.proj.color, '#ffffff']);
        world.game.audio.play('enemyShot');
      }
      return;
    }
    if (this.state === 'cooldown') {
      // keep distance while recovering
      this.moveKeepDistance(dt, world, dist);
      if (this.cool <= 0) { this.state = 'chase'; this.stateT = 0; }
      return;
    }
    if (los && dist < def.aggro && this.cool <= 0) { this.state = 'windup'; this.stateT = 0; return; }
    this.moveKeepDistance(dt, world, dist);
  }

  moveKeepDistance(dt, world, dist) {
    this._lastDt = dt;
    const def = this.def;
    const p = world.player;
    if (dist < def.keepMin) {
      this.steer(world, p.x, p.y, this.speed, true);
    } else if (dist > def.keepMax) {
      this.steer(world, p.x, p.y, this.speed, false);
    } else {
      // strafe
      const side = this.id % 2 === 0 ? 1 : -1;
      const a = this.aim + Math.PI / 2 * side;
      const px = this.x + Math.cos(a) * (22 + this.r);
      const py = this.y + Math.sin(a) * (22 + this.r);
      if (!world.solidAt(px, py)) world.moveEntity(this, Math.cos(a) * this.speed * 0.8 * dt, Math.sin(a) * this.speed * 0.8 * dt);
    }
  }

  aiCharger(dt, world, dist, los) {
    this._lastDt = dt;
    const def = this.def;
    if (this.state === 'windup') {
      this.vx = this.vy = 0;
      if (this.stateT >= def.windup) {
        this.state = 'lunge'; this.stateT = 0; this.hitOnce = false;
        this.lungeVX = Math.cos(this.aim) * def.lungeSpeed;
        this.lungeVY = Math.sin(this.aim) * def.lungeSpeed;
        world.fx.embers(this.x, this.y, 8);
        world.game.audio.play('charge');
      }
      return;
    }
    if (this.state === 'lunge') {
      world.moveEntity(this, this.lungeVX * dt, this.lungeVY * dt);
      if (!this.hitOnce) {
        const p = world.player;
        if (Math.hypot(p.x - this.x, p.y - this.y) < this.r + p.r + 3) {
          this.hitOnce = true;
          world.damagePlayer(this.dmg, this.x, this.y);
        }
      }
      if (Math.random() < 0.5) world.fx.spawn({ x: this.x, y: this.y, life: 0.35, size: 3, color: '#ff8a2b', glow: true });
      if (this.stateT >= def.lungeTime) { this.state = 'chase'; this.stateT = 0; this.cool = def.cooldown; }
      return;
    }
    if (los && dist < def.attackRange && this.cool <= 0) { this.state = 'windup'; this.stateT = 0; return; }
    this.steer(world, world.player.x, world.player.y, this.speed);
  }

  aiBoss(dt, world, dist, los) {
    this._lastDt = dt;
    const def = this.def;
    if (this.state === 'windup') {
      this.vx = this.vy = 0;
      const t = this.stateT / def.windup;
      if (Math.random() < 0.4) world.fx.spawn({ x: this.x + (Math.random() - 0.5) * 40, y: this.y - 10, life: 0.5, size: 3, color: '#ff8a2b', glow: true, vy: -20 });
      if (this.stateT >= def.windup) {
        this.attackIndex++;
        if (this.attackIndex % 2 === 1) {
          // slam shockwave
          world.spawnShockwave(this.x, this.y, 24, 150, 420, this.dmg * 1.2);
          world.fx.ring(this.x, this.y, 26, '#ff8a2b', 0.5);
          world.camera.shake(9);
          world.game.audio.play('slam');
        } else {
          // ember volley
          const n = 10;
          for (let i = 0; i < n; i++) {
            const a = (i / n) * Math.PI * 2 + this.anim;
            world.spawnProjectile({
              x: this.x + Math.cos(a) * 20, y: this.y + Math.sin(a) * 20,
              vx: Math.cos(a) * 190, vy: Math.sin(a) * 190,
              r: 6, dmg: this.dmg * 0.65, life: 2.2, owner: 'enemy',
              color: '#ff9c3a', glow: '#ff5f2e', kind: 'ember',
            });
          }
          world.game.audio.play('enemyShot');
        }
        this.state = 'cooldown'; this.stateT = 0; this.cool = def.cooldown;
      }
      return;
    }
    if (this.state === 'cooldown') {
      if (dist > 240) this.steer(world, world.player.x, world.player.y, this.speed * 0.7);
      else { this.vx = this.vy = 0; }
      if (this.cool <= 0) { this.state = 'chase'; this.stateT = 0; }
      return;
    }
    if (dist < def.attackRange && this.cool <= 0) { this.state = 'windup'; this.stateT = 0; return; }
    if (dist > 90) this.steer(world, world.player.x, world.player.y, this.speed);
    else { this.vx = this.vy = 0; }
  }

  takeDamage(amount, world, fromAngle, crit) {
    if (this.dead) return;
    this.hp -= amount;
    this.flash = 1;
    this.aggro = true;
    const kb = this.boss ? 12 : (this.elite ? 60 : 120);
    this.knockX = Math.cos(fromAngle) * kb;
    this.knockY = Math.sin(fromAngle) * kb;
    world.fx.blood(this.x, this.y, fromAngle, crit ? 16 : 9);
    world.fx.sparks(this.x, this.y, fromAngle + Math.PI, ['#ffd36e', '#ffffff']);
    world.fx.text(this.x, this.y - this.r - 10, String(Math.round(amount)), crit ? '#ffd166' : '#ffffff', crit ? 1.35 : 1);
    world.camera.shake(crit ? 4 : 2);
    world.game.audio.play(crit ? 'crit' : 'hit');
    if (this.hp <= 0) { this.dead = true; world.killEnemy(this); }
  }
}

function dt_safe(v) { return typeof v === 'number' ? v : 0; }

function angleDelta(a, b) {
  let d = a - b;
  while (d > Math.PI) d -= Math.PI * 2;
  while (d < -Math.PI) d += Math.PI * 2;
  return d;
}