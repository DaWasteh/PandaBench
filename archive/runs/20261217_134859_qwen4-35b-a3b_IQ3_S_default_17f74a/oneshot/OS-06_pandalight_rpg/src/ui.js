/** DOM-based interfaces: title, inventory, merchant, chest, quest giver, pause, death, toasts. */
import { INVENTORY_SLOTS, STORAGE_SLOTS } from './config.js';
import { describeItem, sellValue, potionPrice, rarityName, itemPower, generateItem } from './items.js';
import { isQuestComplete, questProgressText, questRewardText } from './quests.js';
import { itemIconCanvas, potionIconCanvas } from './textures.js';

export class UI {
  constructor(game) {
    this.game = game;
    this.titleEl = document.getElementById('title-screen');
    this.host = document.getElementById('panel-host');
    this.tooltipEl = document.getElementById('tooltip');
    this.toastEl = document.getElementById('toasts');
    this.current = null;
    this.hoverItem = null;
  }

  /* ------------------------------ helpers ----------------------------- */

  el(tag, cls, text) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  toast(text, rarity) {
    const t = this.el('div', 'toast', text);
    if (rarity) t.style.borderLeftColor = rarityColorFor(rarity);
    this.toastEl.appendChild(t);
    setTimeout(() => { t.style.opacity = '0'; }, 2200);
    setTimeout(() => { if (t.parentNode) t.parentNode.removeChild(t); }, 2600);
    while (this.toastEl.childElementCount > 5) this.toastEl.removeChild(this.toastEl.firstChild);
  }

  closePanel() {
    this.current = null;
    this.host.classList.add('hidden');
    this.host.innerHTML = '';
    this.tooltipEl.classList.add('hidden');
    this.game.setPaused(false);
  }

  openPanel(name, buildFn, opts) {
    this.current = name;
    this.host.classList.remove('hidden');
    this.host.innerHTML = '';
    const panel = this.el('div', 'panel' + (opts && opts.narrow ? ' narrow' : ''));
    buildFn(panel);
    this.host.appendChild(panel);
    this.game.setPaused(true);
    this.game.audio.play('ui');
  }

  /* ------------------------------- title ------------------------------ */

  showTitle(hasSave) {
    this.titleEl.classList.remove('hidden');
    this.titleEl.innerHTML = '';
    const logo = this.el('div', 'title-logo', 'EMBERDEEP');
    const sub = this.el('div', 'title-sub', 'DESCENT OF THE ASHEN WARDEN');
    const buttons = this.el('div', 'title-buttons');

    const seedRow = this.el('div', 'seed-row');
    const label = this.el('span', null, 'World seed:');
    label.style.color = '#8b93a6';
    const input = document.createElement('input');
    input.type = 'text';
    input.maxLength = 16;
    input.placeholder = 'random';
    input.spellcheck = false;
    seedRow.appendChild(label);
    seedRow.appendChild(input);

    const btnNew = this.el('button', 'btn primary', 'New Game');
    btnNew.onclick = () => {
      this.game.audio.resume();
      this.game.newGame(input.value);
      this.titleEl.classList.add('hidden');
    };
    const btnContinue = this.el('button', 'btn', 'Continue');
    btnContinue.disabled = !hasSave;
    btnContinue.onclick = () => {
      this.game.audio.resume();
      if (this.game.continueGame()) this.titleEl.classList.add('hidden');
      else this.toast('No valid save found — starting a new game.');
    };
    const btnReset = this.el('button', 'btn danger', 'Delete Save');
    btnReset.disabled = !hasSave;
    btnReset.onclick = () => {
      if (window.confirm('Delete the saved game permanently?')) {
        this.game.resetSave();
        btnContinue.disabled = true;
        btnReset.disabled = true;
        this.toast('Save deleted.');
      }
    };

    buttons.appendChild(seedRow);
    buttons.appendChild(btnNew);
    buttons.appendChild(btnContinue);
    buttons.appendChild(btnReset);

    const foot = this.el('div', 'title-foot');
    foot.innerHTML =
      'WASD move · Mouse aim · LMB attack · RMB Emberlance · SPACE dash<br/>' +
      'E interact · Q potion · I inventory · M map · ESC pause';

    this.titleEl.appendChild(logo);
    this.titleEl.appendChild(sub);
    this.titleEl.appendChild(buttons);
    this.titleEl.appendChild(foot);
  }

  hideTitle() { this.titleEl.classList.add('hidden'); }

  /* ----------------------------- item rows ---------------------------- */

  itemRow(item, opts) {
    opts = opts || {};
    const row = this.el('div', `item-row r-${item.rarity}`);
    const icon = document.createElement('canvas');
    icon.width = 16; icon.height = 16;
    icon.className = 'icon';
    icon.getContext('2d').drawImage(itemIconCanvas(item), 0, 0);
    row.appendChild(icon);

    const meta = this.el('div', 'meta');
    const name = this.el('div', `t-${item.rarity}`, item.name);
    const sub = this.el('div', 'sub', `${rarityName(item.rarity)} ${item.kind} · ilvl ${item.ilvl} · ${Math.round(itemPower(item))} pw`);
    meta.appendChild(name);
    meta.appendChild(sub);
    row.appendChild(meta);
    row.appendChild(this.el('div', 'spacer'));
    if (opts.price != null) {
      const affordable = opts.price <= this.game.player.gold;
      row.appendChild(this.el('div', 'price', `${opts.price}g`));
      if (!affordable) row.classList.add('unaffordable');
    }
    if (opts.tag) row.appendChild(this.el('div', 'price', opts.tag));

    row.addEventListener('mouseenter', (ev) => this.showTooltip(item, opts.compare, ev));
    row.addEventListener('mousemove', (ev) => this.moveTooltip(ev));
    row.addEventListener('mouseleave', () => this.hideTooltip());
    if (opts.onClick) {
      row.onclick = () => { this.hideTooltip(); opts.onClick(); };
    }
    return row;
  }

  iconCanvas(item, size) {
    const c = document.createElement('canvas');
    c.width = 16; c.height = 16;
    c.style.width = (size || 28) + 'px';
    c.style.height = (size || 28) + 'px';
    c.getContext('2d').drawImage(itemIconCanvas(item), 0, 0);
    return c;
  }

  showTooltip(item, compare, ev) {
    const d = describeItem(item, compare);
    const t = this.tooltipEl;
    t.innerHTML = '';
    const name = this.el('div', `t-name ${d.nameClass}`, d.name);
    const kind = this.el('div', 't-kind', d.kind);
    t.appendChild(name); t.appendChild(kind);
    for (const line of d.lines) t.appendChild(this.el('div', 't-line', line.text));
    if (d.compare && d.compare.length) {
      const cmp = this.el('div', 'cmp', 'vs ' + d.compareName + ':');
      t.appendChild(cmp);
      for (const c of d.compare) t.appendChild(this.el('div', c.cls, c.text));
    }
    if (d.price != null) t.appendChild(this.el('div', 't-foot', `Value ${d.price}g · sell ${sellValue(item)}g`));
    t.classList.remove('hidden');
    this.moveTooltip(ev);
  }

  moveTooltip(ev) {
    const t = this.tooltipEl;
    if (t.classList.contains('hidden')) return;
    const pad = 14;
    let x = ev.clientX + pad;
    let y = ev.clientY + pad;
    const r = t.getBoundingClientRect();
    if (x + r.width > window.innerWidth - 8) x = ev.clientX - r.width - pad;
    if (y + r.height > window.innerHeight - 8) y = ev.clientY - r.height - pad;
    t.style.left = Math.max(4, x) + 'px';
    t.style.top = Math.max(4, y) + 'px';
  }

  hideTooltip() { this.tooltipEl.classList.add('hidden'); }

  /* ----------------------------- inventory ---------------------------- */

  openInventory() {
    const g = this.game, p = g.player;
    this.openPanel('inventory', (panel) => {
      panel.appendChild(this.el('h2', null, 'EQUIPMENT & INVENTORY'));
      const grid = this.el('div', 'three-col');

      // left: equipment + stats
      const left = this.el('div');
      left.appendChild(this.el('h3', null, 'EQUIPPED'));
      const eq = this.el('div', 'eq-slots');
      for (const slot of ['weapon', 'armor', 'accessory']) {
        const item = p.equipment[slot];
        const row = this.el('div', 'eq-slot' + (item ? ' filled' : ''));
        row.appendChild(this.el('div', 'lbl', slot.toUpperCase()));
        if (item) {
          row.appendChild(this.iconCanvas(item, 28));
          row.appendChild(this.el('div', `t-${item.rarity}`, item.name));
          row.onmouseenter = (ev) => this.showTooltip(item, null, ev);
          row.onmousemove = (ev) => this.moveTooltip(ev);
          row.onmouseleave = () => this.hideTooltip();
          row.onclick = () => {
            if (p.unequip(slot)) { g.audio.play('ui'); this.openInventory(); g.saveGame(); }
            else this.toast('Inventory full — cannot unequip.');
          };
        } else {
          row.appendChild(this.el('div', 'sub', 'empty'));
        }
        eq.appendChild(row);
      }
      left.appendChild(eq);

      const stats = p.stats;
      const kv = this.el('div', 'kv');
      kv.style.marginTop = '12px';
      const rows = [
        ['Health', `${Math.ceil(p.hp)} / ${stats.maxHp}`],
        ['Mana', `${Math.ceil(p.mana)} / ${stats.maxMana}`],
        ['Damage', `${stats.dmgMin} - ${stats.dmgMax}`],
        ['Armor', `${stats.armor} (${Math.round(stats.armor / (stats.armor + 70) * 100)}% reduction)`],
        ['Crit', `${stats.crit}%`],
        ['Speed', `+${stats.speed}%`],
        ['Regen', `${stats.regen}/s`],
        ['Gold', String(p.gold)],
        ['Potions', String(p.potions)],
      ];
      for (const [k, v] of rows) { kv.appendChild(this.el('b', null, k)); kv.appendChild(this.el('span', null, v)); }
      left.appendChild(kv);
      grid.appendChild(left);

      // right: inventory grid
      const right = this.el('div');
      right.appendChild(this.el('h3', null, `INVENTORY (${p.inventory.length}/${INVENTORY_SLOTS})`));
      const gridEl = this.el('div', 'inv-grid');
      for (let i = 0; i < INVENTORY_SLOTS; i++) {
        const item = p.inventory[i];
        const slot = this.el('div', 'slot' + (item ? '' : ' empty'));
        if (item) {
          slot.appendChild(this.iconCanvas(item, 30));
          slot.style.borderLeft = `3px solid ${rarityColorFor(item.rarity)}`;
          slot.onmouseenter = (ev) => this.showTooltip(item, p.equipment[item.kind], ev);
          slot.onmousemove = (ev) => this.moveTooltip(ev);
          slot.onmouseleave = () => this.hideTooltip();
          slot.onclick = () => {
            if (item.kind === 'weapon' || item.kind === 'armor' || item.kind === 'accessory') {
              p.equip(item, i);
              g.audio.play('ui');
              g.saveGame();
              this.openInventory();
              this.toast('Equipped ' + item.name, item.rarity);
            } else {
              this.toast('That item cannot be equipped.');
            }
          };
        }
        gridEl.appendChild(slot);
      }
      right.appendChild(gridEl);

      const actions = this.el('div', 'panel-actions');
      if (g.world.mode === 'dungeon') {
        const dropBtn = this.el('button', 'btn small', 'Drop selected');
        dropBtn.onclick = () => this.toast('Click an item then use Drop from the merchant in town, or leave it here.');
        actions.appendChild(dropBtn);
      }
      const closeBtn = this.el('button', 'btn', 'Close [I]');
      closeBtn.onclick = () => this.closePanel();
      actions.appendChild(closeBtn);
      right.appendChild(actions);
      grid.appendChild(right);

      panel.appendChild(grid);
    });
  }

  /* ------------------------------ merchant ---------------------------- */

  openMerchant() {
    const g = this.game, p = g.player;
    g.refreshMerchantStockIfNeeded();
    this.openPanel('merchant', (panel) => {
      panel.appendChild(this.el('h2', null, 'PEDDLER CAGG'));
      panel.appendChild(this.el('p', null, '"Coin for goods, goods for coin. Stock turns when you come back from the deep."'));

      const cols = this.el('div', 'two-col');

      // buy
      const buyCol = this.el('div');
      buyCol.appendChild(this.el('h3', null, 'FOR SALE'));
      const buyList = this.el('div', 'item-list');
      for (let i = 0; i < g.merchantStock.length; i++) {
        const item = g.merchantStock[i];
        buyList.appendChild(this.itemRow(item, {
          price: item.price,
          compare: p.equipment[item.kind],
          onClick: () => g.buyItem(i),
        }));
      }
      if (!g.merchantStock.length) buyList.appendChild(this.el('div', 'sub', 'Stock empty.'));
      buyCol.appendChild(buyList);

      const potionBtn = this.el('button', 'btn small', `Buy health potion — ${potionPrice(p.level)}g`);
      potionBtn.disabled = p.gold < potionPrice(p.level);
      potionBtn.onclick = () => g.buyPotion();
      buyCol.appendChild(potionBtn);
      cols.appendChild(buyCol);

      // sell
      const sellCol = this.el('div');
      sellCol.appendChild(this.el('h3', null, 'YOUR PACK — click to sell'));
      const sellList = this.el('div', 'item-list');
      for (let i = 0; i < p.inventory.length; i++) {
        const item = p.inventory[i];
        sellList.appendChild(this.itemRow(item, {
          price: null,
          tag: `sell ${sellValue(item)}g`,
          compare: p.equipment[item.kind],
          onClick: () => g.sellItem(i),
        }));
      }
      if (!p.inventory.length) sellList.appendChild(this.el('div', 'sub', 'Nothing to sell.'));
      sellCol.appendChild(sellList);
      cols.appendChild(sellCol);

      panel.appendChild(cols);

      const kv = this.el('div', 'kv');
      kv.style.marginTop = '10px';
      kv.appendChild(this.el('b', null, 'Gold'));
      kv.appendChild(this.el('span', null, String(p.gold)));
      kv.appendChild(this.el('b', null, 'Pack'));
      kv.appendChild(this.el('span', null, `${p.inventory.length}/${INVENTORY_SLOTS}`));
      panel.appendChild(kv);

      const actions = this.el('div', 'panel-actions');
      const closeBtn = this.el('button', 'btn', 'Close [Esc]');
      closeBtn.onclick = () => this.closePanel();
      actions.appendChild(closeBtn);
      panel.appendChild(actions);
    });
  }

  /* ------------------------------- chest ------------------------------ */

  openChest() {
    const g = this.game, p = g.player;
    this.openPanel('chest', (panel) => {
      panel.appendChild(this.el('h2', null, 'THE EMBER CHEST'));
      panel.appendChild(this.el('p', null, 'Your personal storage. It survives every descent — and every page reload.'));
      const cols = this.el('div', 'two-col');

      const invCol = this.el('div');
      invCol.appendChild(this.el('h3', null, `PACK (${p.inventory.length}/${INVENTORY_SLOTS})`));
      const invList = this.el('div', 'item-list');
      for (let i = 0; i < p.inventory.length; i++) {
        const item = p.inventory[i];
        invList.appendChild(this.itemRow(item, {
          compare: p.equipment[item.kind],
          onClick: () => g.storeItem(i),
        }));
      }
      if (!p.inventory.length) invList.appendChild(this.el('div', 'sub', 'Empty.'));
      invCol.appendChild(invList);
      cols.appendChild(invCol);

      const stCol = this.el('div');
      stCol.appendChild(this.el('h3', null, `STORAGE (${g.storage.length}/${STORAGE_SLOTS})`));
      const stList = this.el('div', 'item-list');
      for (let i = 0; i < g.storage.length; i++) {
        const item = g.storage[i];
        stList.appendChild(this.itemRow(item, {
          compare: p.equipment[item.kind],
          onClick: () => g.takeFromStorage(i),
        }));
      }
      if (!g.storage.length) stList.appendChild(this.el('div', 'sub', 'Empty.'));
      stCol.appendChild(stList);
      cols.appendChild(stCol);

      panel.appendChild(cols);
      const actions = this.el('div', 'panel-actions');
      const closeBtn = this.el('button', 'btn', 'Close [Esc]');
      closeBtn.onclick = () => this.closePanel();
      actions.appendChild(closeBtn);
      panel.appendChild(actions);
    });
  }

  /* ---------------------------- quest giver --------------------------- */

  openQuestGiver() {
    const g = this.game;
    const q = g.saveData ? g.saveData.quest : null;
    this.openPanel('quest', (panel) => {
      panel.appendChild(this.el('h2', null, 'ELDER MORA'));
      panel.appendChild(this.el('p', null, '"The Emberdeep breathes. Every night it rearranges itself, and every night it takes someone. Will you work for me?"'));

      if (!q) {
        const offer = g.offerQuest;
        if (offer) {
          panel.appendChild(this.el('h3', null, 'AVAILABLE CONTRACT'));
          panel.appendChild(this.el('p', null, offer.title));
          panel.appendChild(this.el('p', null, offer.text));
          panel.appendChild(this.el('p', null, 'Reward: ' + questRewardText(offer)));
          const actions = this.el('div', 'panel-actions');
          const accept = this.el('button', 'btn primary', 'Accept contract');
          accept.onclick = () => { g.acceptQuest(); this.closePanel(); };
          const later = this.el('button', 'btn', 'Later');
          later.onclick = () => this.closePanel();
          actions.appendChild(accept); actions.appendChild(later);
          panel.appendChild(actions);
        }
      } else {
        panel.appendChild(this.el('h3', null, 'ACTIVE CONTRACT'));
        panel.appendChild(this.el('p', null, q.title));
        panel.appendChild(this.el('p', null, q.text));
        panel.appendChild(this.el('p', null, `Progress: ${questProgressText(q)}`));
        panel.appendChild(this.el('p', null, `Reward: ${questRewardText(q)}`));
        const actions = this.el('div', 'panel-actions');
        const turn = this.el('button', 'btn primary', isQuestComplete(q) ? 'Turn in contract' : 'Not yet complete');
        turn.disabled = !isQuestComplete(q);
        turn.onclick = () => { g.turnInQuest(); this.closePanel(); };
        const leave = this.el('button', 'btn', 'Leave');
        leave.onclick = () => this.closePanel();
        actions.appendChild(turn); actions.appendChild(leave);
        panel.appendChild(actions);
      }
    }, { narrow: true });
  }

  openDungeonMenu() {
    const g = this.game;
    this.openPanel('dungeonmenu', (panel) => {
      panel.appendChild(this.el('h2', null, 'THE EMBERDEEP'));
      panel.appendChild(this.el('p', null, 'A stairwell of black glass. Something warm breathes out of it.'));
      const actions = this.el('div', 'panel-actions');
      const fresh = this.el('button', 'btn primary', 'Descend — Floor 1');
      fresh.onclick = () => { this.closePanel(); g.startRun(1); };
      actions.appendChild(fresh);
      if (g.deepest > 1) {
        const deep = this.el('button', 'btn', `Shortcut — Floor ${g.deepest}`);
        deep.onclick = () => { this.closePanel(); g.startRun(g.deepest); };
        actions.appendChild(deep);
      }
      const cancel = this.el('button', 'btn', 'Not yet');
      cancel.onclick = () => this.closePanel();
      actions.appendChild(cancel);
      panel.appendChild(actions);
    }, { narrow: true });
  }

  /* ------------------------------- pause ------------------------------ */

  openPause() {
    const g = this.game;
    this.openPanel('pause', (panel) => {
      panel.appendChild(this.el('h2', null, 'PAUSED'));
      const kv = this.el('div', 'kv');
      const info = [
        ['World seed', g.seed],
        ['Location', g.world.mode === 'town' ? 'Emberhold (town)' : `Emberdeep floor ${g.world.floor}`],
        ['Deepest reached', String(g.deepest)],
        ['Rooms on floor', g.world.map ? String(g.world.map.rooms ? g.world.map.rooms.length : 0) : '—'],
        ['Enemies alive', String(g.world.enemies.length)],
        ['Kills', String(g.stats.kills)],
        ['Deaths', String(g.stats.deaths)],
        ['Run time', formatTime(g.stats.playtime)],
        ['FPS', String(Math.round(g.fps))],
      ];
      for (const [k, v] of info) { kv.appendChild(this.el('b', null, k)); kv.appendChild(this.el('span', null, v)); }
      panel.appendChild(kv);

      panel.appendChild(this.el('hr', 'sep'));
      panel.appendChild(this.el('h3', null, 'CONTROLS'));
      const list = this.el('div', 'controls-list');
      list.innerHTML =
        '<div><b>WASD</b> move</div><div><b>Mouse</b> aim</div>' +
        '<div><b>LMB</b> primary attack</div><div><b>RMB</b> Emberlance</div>' +
        '<div><b>Space</b> dash</div><div><b>E</b> interact / pick up</div>' +
        '<div><b>Q</b> health potion</div><div><b>I</b> inventory</div>' +
        '<div><b>M</b> map toggle</div><div><b>Esc</b> pause / close</div>';
      panel.appendChild(list);

      const actions = this.el('div', 'panel-actions');
      const mute = this.el('button', 'btn small', g.audio.muted ? 'Sound: OFF' : 'Sound: ON');
      mute.onclick = () => { g.toggleMute(); this.openPause(); };
      actions.appendChild(mute);
      const mapBtn = this.el('button', 'btn small', g.saveData.settings.showMap ? 'Minimap: ON' : 'Minimap: OFF');
      mapBtn.onclick = () => { g.saveData.settings.showMap = !g.saveData.settings.showMap; g.saveGame(); this.openPause(); };
      actions.appendChild(mapBtn);
      const saveBtn = this.el('button', 'btn small', 'Save now');
      saveBtn.onclick = () => { g.saveGame(); this.toast('Game saved.'); };
      actions.appendChild(saveBtn);
      const reset = this.el('button', 'btn small danger', 'Delete save');
      reset.onclick = () => {
        if (window.confirm('Delete the saved game permanently?')) { g.resetSave(); this.toast('Save deleted.'); }
      };
      actions.appendChild(reset);
      const resume = this.el('button', 'btn primary', 'Resume [Esc]');
      resume.onclick = () => this.closePanel();
      actions.appendChild(resume);
      panel.appendChild(actions);
    });
  }

  /* ------------------------------- death ------------------------------ */

  openDeath() {
    const g = this.game;
    this.openPanel('death', (panel) => {
      panel.appendChild(this.el('h2', null, 'YOU DIED'));
      panel.appendChild(this.el('p', null, 'The dark takes you — but the Emberdeep is not done with you yet.'));
      const kv = this.el('div', 'kv');
      const info = [
        ['Fell on depth', String(g.world.floor || 1)],
        ['Level', String(g.player.level)],
        ['Gold lost (10%)', String(Math.floor(g.player.gold * 0.1))],
        ['Total kills', String(g.stats.kills)],
      ];
      for (const [k, v] of info) { kv.appendChild(this.el('b', null, k)); kv.appendChild(this.el('span', null, v)); }
      panel.appendChild(kv);
      const actions = this.el('div', 'panel-actions');
      const respawn = this.el('button', 'btn primary', 'Wake in Emberhold');
      respawn.onclick = () => { this.closePanel(); g.respawnInTown(); };
      actions.appendChild(respawn);
      const title = this.el('button', 'btn', 'Title screen');
      title.onclick = () => { this.closePanel(); g.toTitle(); };
      actions.appendChild(title);
      panel.appendChild(actions);
    }, { narrow: true });
  }
}

function formatTime(sec) {
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${m}m ${String(s).padStart(2, '0')}s`;
}

function rarityColorFor(rarity) {
  switch (rarity) {
    case 'fine': return '#7ee08a';
    case 'rare': return '#57a6ff';
    case 'epic': return '#b06bff';
    case 'legendary': return '#ffa22b';
    default: return '#c6ccd6';
  }
}

export { generateItem };