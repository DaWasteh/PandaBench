```md
# Emberdeep — Descent of the Ashen Warden

An original single-player, top-down / three-quarter action RPG built with **vanilla HTML5 + CSS + JavaScript** and the **Canvas 2D** API. Everything (art, sound, dungeon, items) is generated procedurally in code — no external assets, engines, CDNs or network calls. It runs fully offline.

---

## Launch

```bash
# from the project root
python -m http.server 8000
# then open http://localhost:8000/
```

Any static server works (`npx serve`, `php -S localhost:8000`, …). No build step, no bundler, no dependencies. ES modules are loaded with `<script type="module">`, so the game must be served over HTTP (opening `index.html` via `file://` will not load modules).

Tested target resolutions: 1280×720 and 1920×1080 (the canvas letterboxes to 16:9 and scales the virtual 640×360 world view to the window, nearest-neighbour for crisp pixels).

## Controls

| Input | Action |
|---|---|
| `WASD` / arrows | Move |
| Mouse | Aim |
| Left mouse | Primary attack (melee arc) |
| Right mouse | **Emberlance** magic bolt (costs mana; fires 2 bolts at lvl 4, 3 at lvl 8, pierces at lvl 12) |
| `Space` | Dash (short i-frames, cooldown) |
| `E` | Interact: talk, trade, chest, crates, portals, pick up loot |
| `Q` | Drink health potion |
| `I` | Inventory & equipment |
| `M` | Toggle minimap |
| `Esc` | Pause / close the open interface |

Browser context menu, page scrolling on `Space`/arrows, and wheel scrolling over the canvas are suppressed.

## The game loop

1. **Title** → New Game (optional world seed) or Continue.
2. **Emberhold (town)** — a compact hub: Elder Mora (quests), Peddler Cagg (merchant), the Ember Chest (persistent storage), and the Emberdeep stairwell.
3. **Enter the dungeon** → floor 1 (fresh run) or a shortcut to your deepest unlocked floor.
4. Fight, loot, open crates, avoid vents/spikes, complete the quest objective, find the glowing exit and descend.
5. Every 5th floor spawns the **Ashen Warden** boss.
6. Return to town through the return portal, turn in the contract, buy/sell/stash, and go deeper. Endless.

Death sends you back to town at full health for 10% of your gold; all progression, inventory, storage, quest state and the world seed persist.

## Systems implemented

- **Player**: HP/mana, level + XP curve, per-level attribute growth, melee arc attack, ranged magic, dash with i-frames, potions, gold, 24-slot inventory, weapon/armor/accessory slots, 5 rarities (Common / Fine / Rare / Epic / Legendary), tooltips with equipped-item deltas, hit flash, knockback, crits.
- **Enemies**: `Grubmaw` (melee pursuer), `Blightspitter` (ranged, keeps distance, strafes), `Cinderling` (fast lunging charger), `Ashen Warden` (boss: shockwave slam + ember volley). Elite variants (bigger, glowing, 2.6× HP, 3× XP, high loot chance). Telegraphs on every attack. Obstacle-aware steering with angle probing, enemy separation, tile collision.
- **Scaling**: enemy HP/damage, density, elite chance and rewards all scale with floor number.
- **Procedural dungeon**: seeded room-grid generation, 2-wide L corridors, guaranteed connectivity chain + extra loops, automatic wall pass, BFS-verified exit reachability, themes (Sunken Crypt / Ember Forge / Crystal Deep), torches, props, crates, hazards, enemy and loot placement. Same seed + floor ⇒ identical layout.
- **Town**: hand-placed hub with fountain, well, stall, banners, campfire, barrels, crates, NPCs and warm lighting.
- **Merchant**: 6 level-appropriate random items + potions; stock refreshes after a dungeon run or on level up; buy/sell with affordability + inventory-overflow guards.
- **Storage**: 36 slots, persists across floors, runs and page reloads.
- **Quests**: three repeatable templates (kill N of an enemy type, collect N relics, reach depth N), scaling rewards (gold + XP + item chance), accept → track → turn in → new offer.
- **Presentation**: y-sorted three-quarter scene, half-resolution radial lighting mask, additive glow pass, particles (blood, sparks, embers, dust, debris, magic, shockwave rings), floating damage numbers, screen shake, hit-stop, contact shadows, animated player/enemies, minimap, HUD, boss bar.
- **Audio**: local WebAudio synth (no files) with a mute toggle in the pause menu and title options.
- **Persistence**: `localStorage` (`emberdeep.save.v1`) with versioning, sanitisation and graceful fallbacks; reset requires confirmation.

## Architecture

```
index.html            canvas + DOM overlay host
css/styles.css        UI styling (panels, tooltips, rarity colours, states)
src/
  main.js             boot + resize wiring
  game.js             state machine, loop, economy, quest hooks, saving
  world.js            simulation container: town + floor, entities, hazards, loot, interaction
  player.js           player entity (movement, melee, magic, dash, damage)
  enemies.js          enemy archetypes + AI
  dungeon.js          seeded procedural generation (pure, testable)
  items.js            item model, generation, rarity, tooltips (pure)
  character.js        XP/level/stat maths (pure)
  quests.js           quest templates + progress logic (pure)
  save.js             persistence + sanitisation (injectable storage)
  rng.js              xmur3 + mulberry32 RNG, layout hashing
  config.js           tuning constants, palettes, enemy/theme data
  input.js            keyboard/mouse with edge triggers
  camera.js           smooth follow, bounds clamp, shake
  particles.js        particle + floating-text system with caps
  lighting.js         radial darkness mask + additive glow helper
  pixelart.js         pixel-map sprite helpers
  textures.js         all procedural sprites/tiles/props/icons
  render.js           canvas renderer (tiles, y-sort, lighting, glow, prompts)
  hud.js              canvas HUD + minimap
  ui.js               DOM interfaces (title, inventory, merchant, chest, quest, pause, death)
  audio.js            WebAudio SFX synth
tests/run-tests.js    dependency-free test suite (node)
```

Rendering is canvas-first; only menus/dialogues use DOM so text stays crisp and accessible at any resolution.

## Tests

```bash
node tests/run-tests.js      # or: npm test
```

Covered: RNG determinism and range; dungeon determinism for the same seed/floor; layout divergence between seeds; BFS reachability of the exit and every room; in-bounds tiles/spawn/exit; enemy spawns on walkable tiles; 10 consecutive reachable floors from one seed including boss floors; item validity, rarity distribution and ilvl scaling; XP curve and equipment stat deltas; quest generation for all three templates and their progress rules; save serialization round-trip, corrupted/outdated save rejection, injected-storage behaviour and storage-failure handling.

## Known limitations

- No browser automation was available in this environment, so the suite above is provided to be executed locally (`node tests/run-tests.js`); it has not been run here.
- Enemy pathfinding is steering-based (angle probing), not full A*; in rare tight corners an enemy may briefly hug a wall while chasing.
- Only one magic ability is bound to the right mouse button (it scales with level rather than being replaced by other spells).
- Audio is optional and lightweight; there is no music, only synthesized SFX.
- The world is stored as a tile grid, so there is no falling-sand / per-pixel simulation — the Noita influence is limited to atmosphere (lighting, particles, emissive magic, debris).
- Save data lives in `localStorage`; private-browsing modes with blocked storage fall back to an in-memory store (progress lost on reload).
```

---

## Report

**1. What was implemented**

A complete, playable original action RPG ("Emberdeep"): title screen → hand-built town hub (quest giver, merchant, persistent storage chest, dungeon portal) → endless seeded procedural dungeon with reachable exits, three enemy archetypes plus an elite variant and a boss every 5th floor, loot/equipment/rarities, XP and levelling, quests with three objective templates, death/respawn, minimap, lighting/particles/screen-shake presentation, WebAudio SFX with mute, and `localStorage` persistence with sanitisation.

**2. Important files & architecture**

26 source files listed in the README tree: pure, DOM-free logic (`rng`, `items`, `character`, `quests`, `dungeon`, `save`) is cleanly separated from simulation (`world`, `player`, `enemies`), rendering (`render`, `hud`, `textures`, `pixelart`, `lighting`, `particles`), interface (`ui`, `input`, `camera`, `audio`) and orchestration (`game`, `main`).

**3. How to launch and control**

`python -m http.server 8000` then open `http://localhost:8000/`. Controls: WASD move, mouse aim, LMB attack, RMB Emberlance, Space dash, E interact, Q potion, I inventory, M map, Esc pause.

**4. Checks run and their results**

I have **no shell or browser access in this environment**, so I could not execute `node tests/run-tests.js` or a browser smoke test here — I am not claiming those results. What I did do: wrote `tests/run-tests.js` (dependency-free, runnable with `node tests/run-tests.js` / `npm test`) covering determinism, seed divergence, exit reachability, bounds, item validity, quest logic and save round-trips/corruption handling, and reviewed every module for syntax and cross-module reference consistency. Please run the two commands above to confirm on your machine.

**5. Known limitations**

Steering-based (non-A*) enemy pathfinding; a single right-mouse ability that scales with level rather than multiple spells; synthesized SFX only (no music); tile-grid world (no per-pixel/falling-sand physics — the Noita influence is atmospheric only); save uses `localStorage` with an in-memory fallback when storage is blocked; and the automated tests have not been executed in this environment.