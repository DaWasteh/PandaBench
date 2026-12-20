/** Player entity: movement, collision, melee, magic, dash, damage, progression. */
import { PLAYER, TILE } from './config.js';
import { computeStats, xpForLevel } from './character.js';
import { INVENTORY_SLOTS } from './config.js';

export class Player {
  constructor() {
    this.x = 0; this.y = 0;
    this.vx = 0; this.vy = 0;
    this.r = PLAYER.radius;
    this.level = 1;
    this.xp = 0;
    this.gold = 0;
    this.potions = PLAYER.startPotions;
    this.inventory = [];
    this.equipment = { weapon: null, armor: null, accessory: null };
    this.stats = computeStats(1, this.equipment);
    this.hp = this.stats.maxHp;
    this.mana = this.stats.maxMana;
    this.aim = 0;
    this.dir = 'down';
    this.attackTimer = 0;
    this.magicTimer = 0;
    this.attackAnim = 0;
    this.castAnim = 0;
    this.dashTimer = 0;
    this.dashCooldown = 0;
    this.dashDir = { x: 0, y: 1 };
    this.invuln = 0;
    this.flash = 0;
    this.anim = 0;
    this.moving = false;
    this.alive = true;
    this.hurtTilt = 0;
  }

  get moveSpeed() { return PLAYER.baseSpeed * (1 + this.stats.speed / 100); }

  recompute(keepFraction) {
    const oldMaxHp = this.stats.maxHp;
    const oldMaxMana = this.stats.maxMana;
    this.stats = computeStats(this.level, this.equipment);
    if (keepFraction) {
      this.hp = Math.round(this.hp * (this.stats.maxHp / Math.max(1, oldMaxHp)));
      this.mana = Math.round(this.mana * (this.stats.maxMana / Math.max(1, oldMaxMana)));
    }
    this.hp = Math.max(0, Math.min(this.stats.maxHp, this.hp));
    this.mana = Math.max(0, Math.min(this.stats.maxMana, this.mana));
  }

  update(dt, world, input) {
    this.anim += dt;
    this.attackTimer = Math.max(0, this.attackTimer - dt);
    this.magicTimer = Math.max(0, this.magicTimer - dt);
    this.dashCooldown = Math.max(0, this.dashCooldown - dt);
    this.invuln = Math.max(0, this.invuln - dt);
    this.flash = Math.max(0, this.flash - dt * 4);
    this.attackAnim = Math.max(0, this.attackAnim - dt);
    this.castAnim = Math.max(0, this.castAnim - dt);
    this.hurtTilt = Math.max(0, this.hurtTilt - dt * 3);

    this.mana = Math.min(this.stats.maxMana, this.mana + PLAYER.manaRegen * dt);

    // aim (world coords supplied by game via input world mouse)
    if (input && input.aimWorld) {
      this.aim = Math.atan2(input.aimWorld.y - this.y, input.aimWorld.x - this.x);
    }

    const axis = input ? input.axis : { x: 0, y: 0 };
    this.moving = axis.x !== 0 || axis.y !== 0;

    if (input && input.wasPressed('Space') && this.dashCooldown <= 0) {
      const dx = axis.x, dy = axis.y;
      if (dx === 0 && dy === 0) { this.dashDir = { x: Math.cos(this.aim), y: Math.sin(this.aim) }; }
      else { this.dashDir = { x: dx, y: dy }; }
      this.dashTimer = PLAYER.dashTime;
      this.dashCooldown = PLAYER.dashCooldown;
      this.invuln = Math.max(this.invuln, PLAYER.dashInvuln);
      world.fx.dust(this.x, this.y + 6, 10);
      world.fx.burst(this.x, this.y, 12, { speed: 90, life: 0.35, size: 2, color: ['#8ff0ff', '#544a7d'], glow: true });
      world.game.audio.play('dash');
    }

    let speed = this.moveSpeed;
    let mvx, mvy;
    if (this.dashTimer > 0) {
      this.dashTimer -= dt;
      mvx = this.dashDir.x * PLAYER.dashSpeed;
      mvy = this.dashDir.y * PLAYER.dashSpeed;
      if (Math.random() < 0.6) world.fx.spawn({ x: this.x, y: this.y + 4, life: 0.3, size: 4, color: '#8ff0ff', glow: true, shape: 'smoke' });
    } else {
      mvx = axis.x * speed;
      mvy = axis.y * speed;
    }
    world.moveEntity(this, mvx * dt, mvy * dt);

    // facing
    if (this.attackAnim > 0 || this.castAnim > 0) {
      this.dir = dirFromAngle(this.aim);
    } else if (this.moving) {
      this.dir = dirFromAngle(Math.atan2(axis.y, axis.x));
    }

    if (input && input.buttonDown(0) && this.attackTimer <= 0) this.melee(world);
    if (input && input.buttonDown(2) && this.magicTimer <= 0) this.cast(world);
  }

  melee(world) {
    this.attackTimer = PLAYER.attackCooldown / (1 + this.stats.speed / 250);
    this.attackAnim = 0.2;
    world.playerMelee(this.aim, this.stats, this);
    world.game.audio.play('swing');
  }

  cast(world) {
    const m = PLAYER.magic;
    if (this.mana < m.cost) {
      this.magicTimer = 0.25;
      world.fx.text(this.x, this.y - 26, 'No mana', '#71c8ff', 0.9);
      return;
    }
    this.mana -= m.cost;
    this.magicTimer = m.cooldown;
    this.castAnim = 0.22;
    const bolts = this.level >= 8 ? 3 : this.level >= 4 ? 2 : 1;
    const spread = bolts === 1 ? 0 : 0.22;
    const dmg = m.damage + this.stats.dmgMin * 0.35 + this.level * m.perLevel;
    for (let i = 0; i < bolts; i++) {
      const a = this.aim + (i - (bolts - 1) / 2) * spread;
      world.spawnProjectile({
        x: this.x + Math.cos(a) * 12, y: this.y + Math.sin(a) * 12 - 4,
        vx: Math.cos(a) * m.speed, vy: Math.sin(a) * m.speed,
        r: m.radius, dmg, life: m.life, owner: 'player',
        color: '#71c8ff', glow: '#b98bff', kind: 'bolt', pierce: this.level >= 12 ? 1 : 0,
      });
    }
    world.fx.magic(this.x + Math.cos(this.aim) * 14, this.y + Math.sin(this.aim) * 14 - 4, ['#71c8ff', '#b98bff'], 10);
    world.game.audio.play('cast');
  }

  usePotion(world) {
    if (this.potions <= 0) { world.fx.text(this.x, this.y - 26, 'No potions', '#ff8a8a', 0.9); return false; }
    if (this.hp >= this.stats.maxHp) { world.fx.text(this.x, this.y - 26, 'Already healthy', '#8fd6a0', 0.9); return false; }
    this.potions--;
    const heal = Math.round(this.stats.maxHp * PLAYER.potionHealFrac);
    this.heal(heal);
    world.fx.burst(this.x, this.y, 18, { speed: 70, life: 0.7, size: 3, color: ['#7ee08a', '#c9f7d3'], glow: true, gravity: -30 });
    world.game.audio.play('heal');
    return true;
  }

  heal(amount) {
    const before = this.hp;
    this.hp = Math.min(this.stats.maxHp, this.hp + amount);
    const gained = Math.round(this.hp - before);
    if (gained > 0) this.world_ref().fx.text(this.x, this.y - 30, '+' + gained, '#7ee08a', 1);
  }

  world_ref() { return this._world || { fx: { text() {} } }; }

  takeDamage(amount, world, srcX, srcY) {
    if (!this.alive || this.invuln > 0) return 0;
    const reduced = Math.max(1, Math.round(amount));
    this.hp -= reduced;
    this.invuln = 0.35;
    this.flash = 1;
    this.hurtTilt = 1;
    if (srcX != null) {
      const a = Math.atan2(this.y - srcY, this.x - srcX);
      world.moveEntity(this, Math.cos(a) * 7, Math.sin(a) * 7);
      world.fx.blood(this.x, this.y, a, 12);
    }
    world.fx.text(this.x, this.y - 30, '-' + reduced, '#ff6b6b', 1.1);
    world.camera.shake(5);
    world.game.audio.play('hurt');
    if (this.hp <= 0) {
      this.hp = 0;
      this.alive = false;
      world.game.onPlayerDeath();
    }
    return reduced;
  }

  addXp(amount, game) {
    this.xp += Math.max(0, Math.round(amount));
    let leveled = false;
    let guard = 0;
    while (this.xp >= xpForLevel(this.level) && guard < 100) {
      this.xp -= xpForLevel(this.level);
      this.level++;
      leveled = true;
      guard++;
    }
    if (leveled) {
      this.recompute(false);
      this.hp = this.stats.maxHp;
      this.mana = this.stats.maxMana;
      game.onLevelUp(this.level);
    }
    return leveled;
  }

  canPickUp() { return this.inventory.length < INVENTORY_SLOTS; }

  addItem(item) {
    if (!item) return false;
    if (this.inventory.length >= INVENTORY_SLOTS) return false;
    this.inventory.push(item);
    return true;
  }

  equip(item, index) {
    if (!item) return false;
    const slot = item.kind;
    const prev = this.equipment[slot];
    this.equipment[slot] = item;
    this.inventory.splice(index, 1);
    if (prev) this.inventory.push(prev);
    this.recompute(true);
    return true;
  }

  unequip(slot) {
    const item = this.equipment[slot];
    if (!item) return false;
    if (this.inventory.length >= INVENTORY_SLOTS) return false;
    this.inventory.push(item);
    this.equipment[slot] = null;
    this.recompute(true);
    return true;
  }

  serialize() {
    return {
      level: this.level, xp: this.xp, gold: this.gold, potions: this.potions,
      hp: this.hp, mana: this.mana,
      inventory: this.inventory.slice(),
      equipment: {
        weapon: this.equipment.weapon, armor: this.equipment.armor, accessory: this.equipment.accessory,
      },
    };
  }

  applySave(data) {
    this.level = data.level; this.xp = data.xp; this.gold = data.gold; this.potions = data.potions;
    this.inventory = data.inventory.slice();
    this.equipment = {
      weapon: data.equipment.weapon || null,
      armor: data.equipment.armor || null,
      accessory: data.equipment.accessory || null,
    };
    this.recompute(false);
    if (data.hp != null) this.hp = Math.min(this.stats.maxHp, data.hp); else this.hp = this.stats.maxHp;
    if (data.mana != null) this.mana = Math.min(this.stats.maxMana, data.mana); else this.mana = this.stats.maxMana;
  }
}

export function dirFromAngle(a) {
  const deg = ((a * 180 / Math.PI) + 360) % 360;
  if (deg < 45 || deg >= 315) return 'side';
  if (deg < 135) return 'down';
  if (deg < 225) return 'side';
  return 'up';
}

export { TILE };