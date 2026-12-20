/** Game orchestration: state machine, loop, progression, economy, quests, saving. */
import { VIEW_W, VIEW_H, INVENTORY_SLOTS, STORAGE_SLOTS, BOSS_INTERVAL } from './config.js';
import { RNG, cleanSeedText, randomSeedText } from './rng.js';
import { World } from './world.js';
import { Player } from './player.js';
import { Camera } from './camera.js';
import { Input } from './input.js';
import { Renderer } from './render.js';
import { Hud } from './hud.js';
import { UI } from './ui.js';
import { AudioKit } from './audio.js';
import { SaveStore, newSaveData } from './save.js';
import { generateItem, sellValue, potionPrice } from './items.js';
import { generateQuest, isQuestComplete, questProgressText, onDepth } from './quests.js';

export class Game {
  constructor(canvas) {
    this.canvas = canvas;
    this.state = 'title';        // title | play | paused | dead
    this.paused = false;
    this.camera = new Camera();
    this.input = new Input(canvas);
    this.renderer = new Renderer(canvas);
    this.hud = new Hud();
    this.audio = new AudioKit();
    this.world = new World(this);
    this.player = new Player();
    this.world.setPlayer(this.player);
    this.ui = new UI(this);
    this.saveStore = new SaveStore();
    this.saveData = newSaveData(randomSeedText());
    this.seed = this.saveData.seed;
    this.rng = new RNG('runtime|' + this.seed);
    this.depth = 0;
    this.deepest = this.saveData.deepest;
    this.stats = this.saveData.stats;
    this.merchantStock = [];
    this.storage = this.saveData.storage;
    this.offerQuest = null;
    this.hitstop = 0;
    this.time = 0;
    this.fps = 60;
    this.saveTimer = 0;
    this._loop = this._loop.bind(this);
    this._lastTs = 0;
  }

  /* ------------------------------ lifecycle --------------------------- */

  boot() {
    this.input.attach();
    this.renderer.resize();
    window.addEventListener('resize', () => this.renderer.resize());
    document.addEventListener('visibilitychange', () => {
      if (document.hidden && this.state === 'play') { this.saveGame(); this.ui.openPause(); }
    });
    window.addEventListener('beforeunload', () => { if (this.saveData) this.saveGame(); });
    this.ui.showTitle(this.hasSave());
    requestAnimationFrame(this._loop);
  }

  hasSave() { return !!this.saveStore.load(); }

  _loop(ts) {
    const dtRaw = this._lastTs ? (ts - this._lastTs) / 1000 : 0.016;
    this._lastTs = ts;
    const dt = Math.max(0, Math.min(0.05, dtRaw));
    this.fps = this.fps * 0.92 + (1 / Math.max(0.0001, dtRaw)) * 0.08;
    this.update(dt);
    this.renderer.render(this, dt);
    this.input.endFrame();
    requestAnimationFrame(this._loop);
  }

  setPaused(v) { this.paused = v; }

  update(dt) {
    this.time += dt;
    // global keys
    if (this.state === 'play' || this.state === 'paused') {
      if (this.input.wasPressed('Escape')) {
        if (this.ui.current && this.ui.current !== 'death') this.ui.closePanel();
        else if (!this.ui.current) this.ui.openPause();
      }
      if (this.input.wasPressed('KeyI') && this.state === 'play') {
        if (this.ui.current === 'inventory') this.ui.closePanel();
        else if (!this.ui.current) this.ui.openInventory();
      }
      if (this.input.wasPressed('KeyM') && this.state === 'play' && this.saveData) {
        this.saveData.settings.showMap = !this.saveData.settings.showMap;
        this.saveGame();
      }
    }

    if (this.state === 'play' && !this.paused) {
      this.stats.playtime += dt;
      if (this.hitstop > 0) {
        this.hitstop -= dt;
      } else {
        // world-space mouse aim
        const rect = this.canvas.getBoundingClientRect();
        const mx = this.input.mouse.x;
        const my = this.input.mouse.y;
        const viewX = (mx / Math.max(1, rect.width)) * VIEW_W;
        const viewY = (my / Math.max(1, rect.height)) * VIEW_H;
        this.input.aimWorld = { x: this.camera.x + viewX, y: this.camera.y + viewY };

        if (this.input.wasPressed('KeyE')) this.world.interact();

        this.world.update(dt);
      }
      this.camera.follow(this.player.x, this.player.y - 8, dt, false);
      this.camera.update(dt);

      this.saveTimer += dt;
      if (this.saveTimer > 20) { this.saveTimer = 0; this.saveGame(); }
    } else {
      this.camera.update(dt);
    }
  }

  /* --------------------------- new / continue ------------------------- */

  newGame(seedInput) {
    this.seed = cleanSeedText(seedInput || randomSeedText());
    this.saveData = newSaveData(this.seed);
    this.saveData.settings.muted = this.audio.muted;
    this.storage = this.saveData.storage;
    this.stats = this.saveData.stats;
    this.deepest = 0;
    this.depth = 0;
    this.rng = new RNG('runtime|' + this.seed);

    this.player = new Player();
    this.world.setPlayer(this.player);
    const loadout = starterLoadoutFor(this.seed);
    this.player.equipment.weapon = loadout.weapon;
    this.player.equipment.armor = loadout.armor;
    this.player.recompute(false);
    this.player.hp = this.player.stats.maxHp;
    this.player.mana = this.player.stats.maxMana;

    this.offerQuest = generateQuest(new RNG(this.seed + '|offer'), { playerLevel: 1, depth: 1 });
    this.refreshMerchantStock(true);

    this.world.buildTown();
    this.state = 'play';
    this.paused = false;
    this.ui.closePanel();
    this.ui.toast('Welcome to Emberhold. Speak with Elder Mora.', 'legendary');
    this.saveGame();
  }

  continueGame() {
    const data = this.saveStore.load();
    if (!data) return false;
    this.saveData = data;
    this.seed = data.seed;
    this.storage = data.storage;
    this.stats = data.stats;
    this.deepest = data.deepest;
    this.depth = 0;
    this.rng = new RNG('runtime|' + this.seed);
    this.audio.muted = !!data.settings.muted;

    this.player = new Player();
    this.world.setPlayer(this.player);
    this.player.applySave(data.player);
    this.offerQuest = data.quest ? null : generateQuest(new RNG(this.seed + '|offer|' + Date.now()), { playerLevel: this.player.level, depth: Math.max(1, this.deepest) });
    this.merchantStock = data.merchant.stock.slice();
    this.refreshMerchantStock(data.merchant.stale);

    this.world.buildTown();
    this.state = 'play';
    this.paused = false;
    this.ui.closePanel();
    this.ui.toast('Welcome back to Emberhold.', 'legendary');
    return true;
  }

  resetSave() {
    this.saveStore.clear();
    this.saveData = newSaveData(randomSeedText());
    this.storage = this.saveData.storage;
    this.stats = this.saveData.stats;
  }

  toTitle() {
    this.saveGame();
    this.state = 'title';
    this.paused = false;
    this.ui.showTitle(this.hasSave());
  }

  saveGame() {
    if (!this.saveData || this.state === 'title') return;
    const d = this.saveData;
    d.seed = this.seed;
    d.player = this.player.serialize();
    d.storage = this.storage.slice(0, STORAGE_SLOTS);
    d.deepest = this.deepest;
    d.merchant = { stock: this.merchantStock.slice(), stale: this.merchantStale !== false };
    d.stats = this.stats;
    d.settings.muted = this.audio.muted;
    this.saveStore.write(d);
  }

  /* ------------------------------- flow ------------------------------- */

  startRun(floorNum) {
    this.stats.runs++;
    this.depth = floorNum;
    this.world.buildFloor(floorNum);
    this.audio.play('portal');
    this.ui.toast(`Entering the Emberdeep — floor ${floorNum}`, 'rare');
    this.saveGame();
  }

  descend() {
    const next = this.world.floor + 1;
    this.depth = next;
    this.deepest = Math.max(this.deepest, next);
    const q = this.saveData.quest;
    if (onDepth(q, next)) this.onQuestProgress('Reached depth ' + next);
    this.world.buildFloor(next);
    this.audio.play('portal');
    this.ui.toast(`Floor ${next} — ${this.world.theme.name}`, next % BOSS_INTERVAL === 0 ? 'legendary' : 'rare');
    this.saveGame();
  }

  returnToTown(message) {
    this.world.buildTown();
    this.depth = 0;
    this.merchantStale = true;
    this.refreshMerchantStock(true);
    this.audio.play('portal');
    if (message) this.ui.toast(message, 'fine');
    this.saveGame();
  }

  onFloorEntered(floorNum) {
    this.deepest = Math.max(this.deepest, floorNum);
    const q = this.saveData.quest;
    if (onDepth(q, floorNum)) this.onQuestProgress('Reached depth ' + floorNum);
    if (floorNum % BOSS_INTERVAL === 0) this.ui.toast('Something enormous stirs on this floor.', 'legendary');
  }

  onBossAggro(boss) { this.ui.toast('The Ashen Warden sees you!', 'legendary'); }

  onLevelUp(level) {
    this.audio.play('levelup');
    this.ui.toast(`Level ${level}! Attributes increased.`, 'epic');
    this.world.fx.ring(this.player.x, this.player.y, 30, '#ffd166', 0.6);
    this.world.fx.burst(this.player.x, this.player.y, 40, { speed: 140, life: 0.9, size: 3, color: ['#ffd166', '#ff8a2b'], glow: true });
    this.merchantStale = true;
    this.saveGame();
  }

  onPlayerDeath() {
    this.state = 'dead';
    this.stats.deaths++;
    this.audio.play('death');
    this.world.fx.blood(this.player.x, this.player.y, 0, 40);
    this.ui.openDeath();
    this.saveGame();
  }

  respawnInTown() {
    const loss = Math.floor(this.player.gold * 0.1);
    this.player.gold -= loss;
    this.player.hp = this.player.stats.maxHp;
    this.player.mana = this.player.stats.maxMana;
    this.player.alive = true;
    this.returnToTown(`You wake in Emberhold, ${loss} gold lighter.`);
    this.state = 'play';
  }

  /* ------------------------------ economy ----------------------------- */

  refreshMerchantStock(force) {
    if (!force && this.merchantStale === false) return;
    if (!force && this.merchantStock.length) return;
    const rng = new RNG(`shop|${this.seed}|${this.player.level}|${this.world.floor}|${Date.now() >>> 8}`);
    const ilvl = Math.max(1, this.player.level);
    this.merchantStock = [];
    for (let i = 0; i < 6; i++) {
      const kind = ['weapon', 'armor', 'accessory'][i % 3];
      this.merchantStock.push(generateItem(rng, { ilvl: ilvl + (rng.chance(0.25) ? 1 : 0), kind, luck: 0.4 }));
    }
    this.merchantStale = false;
  }

  refreshMerchantStockIfNeeded() {
    if (this.merchantStale) {
      const rng = new RNG(`shop|${this.seed}|${this.player.level}|${Date.now() >>> 10}`);
      this.merchantStock = [];
      for (let i = 0; i < 6; i++) {
        const kind = ['weapon', 'armor', 'accessory'][i % 3];
        this.merchantStock.push(generateItem(rng, { ilvl: Math.max(1, this.player.level), kind, luck: 0.4 }));
      }
      this.merchantStale = false;
      this.saveData.merchant = { stock: this.merchantStock.slice(), stale: false };
    }
  }

  buyItem(index) {
    const item = this.merchantStock[index];
    if (!item) return;
    if (this.player.gold < item.price) { this.ui.toast('Not enough gold.', 'rare'); this.audio.play('error'); return; }
    if (this.player.inventory.length >= INVENTORY_SLOTS) { this.ui.toast('Your pack is full.', 'rare'); this.audio.play('error'); return; }
    this.player.gold -= item.price;
    this.player.addItem(item);
    this.merchantStock.splice(index, 1);
    this.audio.play('buy');
    this.ui.toast(`Bought ${item.name}`, item.rarity);
    this.saveGame();
    this.ui.openMerchant();
  }

  buyPotion() {
    const price = potionPrice(this.player.level);
    if (this.player.gold < price) { this.ui.toast('Not enough gold.', 'rare'); this.audio.play('error'); return; }
    this.player.gold -= price;
    this.player.potions++;
    this.audio.play('buy');
    this.ui.toast('Bought a health potion.');
    this.saveGame();
    this.ui.openMerchant();
  }

  sellItem(index) {
    const item = this.player.inventory[index];
    if (!item) return;
    const value = sellValue(item);
    this.player.inventory.splice(index, 1);
    this.player.gold += value;
    this.audio.play('sell');
    this.ui.toast(`Sold ${item.name} for ${value}g.`);
    this.saveGame();
    this.ui.openMerchant();
  }

  storeItem(index) {
    const item = this.player.inventory[index];
    if (!item) return;
    if (this.storage.length >= STORAGE_SLOTS) { this.ui.toast('Storage is full.', 'rare'); this.audio.play('error'); return; }
    this.player.inventory.splice(index, 1);
    this.storage.push(item);
    this.audio.play('ui');
    this.saveGame();
    this.ui.openChest();
  }

  takeFromStorage(index) {
    const item = this.storage[index];
    if (!item) return;
    if (this.player.inventory.length >= INVENTORY_SLOTS) { this.ui.toast('Your pack is full.', 'rare'); this.audio.play('error'); return; }
    this.storage.splice(index, 1);
    this.player.inventory.push(item);
    this.audio.play('ui');
    this.saveGame();
    this.ui.openChest();
  }

  /* ------------------------------- quests ----------------------------- */

  acceptQuest() {
    if (!this.offerQuest) return;
    this.saveData.quest = this.offerQuest;
    this.ui.toast('Contract accepted: ' + this.offerQuest.title, 'epic');
    this.offerQuest = null;
    this.audio.play('ui');
    this.saveGame();
  }

  turnInQuest() {
    const q = this.saveData.quest;
    if (!q || !isQuestComplete(q)) return;
    this.player.gold += q.reward.gold;
    this.player.addXp(q.reward.xp, this);
    this.stats.questTurnIns++;
    let rewardText = `+${q.reward.gold} gold, +${q.reward.xp} XP`;
    if (this.rng.chance(q.reward.itemChance)) {
      const item = generateItem(this.rng, { ilvl: q.reward.ilvl, luck: 1 });
      if (this.player.addItem(item)) rewardText += `, ${item.name}`;
      else {
        this.storage.push(item);
        rewardText += `, ${item.name} (to storage)`;
      }
    }
    this.ui.toast('Contract complete: ' + rewardText, 'legendary');
    this.audio.play('levelup');
    this.saveData.quest = null;
    this.offerQuest = generateQuest(new RNG(`${this.seed}|offer|${Date.now() >>> 8}`), {
      playerLevel: this.player.level, depth: Math.max(1, this.deepest),
    });
    this.saveGame();
  }

  onQuestProgress(detail) {
    const q = this.saveData.quest;
    if (!q) return;
    if (isQuestComplete(q)) this.ui.toast(`Contract complete — ${q.title}`, 'epic');
    else this.ui.toast(`${q.title}: ${questProgressText(q)} (${detail})`, 'fine');
    this.saveGame();
  }

  toggleMute() {
    this.audio.muted = !this.audio.muted;
    if (this.saveData) this.saveData.settings.muted = this.audio.muted;
    this.saveGame();
  }
}

function starterLoadoutFor(seed) {
  const rng = new RNG('loadout|' + seed);
  return {
    weapon: generateItem(rng, { ilvl: 1, kind: 'weapon', rarity: 'common' }),
    armor: generateItem(rng, { ilvl: 1, kind: 'armor', rarity: 'common' }),
  };
}