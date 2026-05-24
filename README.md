# NORTHFALL

A browser-playable 3D survival sandbox inspired by *Rust* — built with vanilla JS + Three.js, no build step. Plus the original Unity (C#) architecture blueprint in `Assets/Scripts/`.

---

## How to play (web version)

### Option 1 — VS Code Live Server (easiest)
1. Open this folder in VS Code.
2. Install the **Live Server** extension.
3. Right-click `index.html` → **Open with Live Server**.
4. Click **START GAME**, then click the canvas to lock the mouse.

### Option 2 — Python local server
```bash
cd /path/to/this/repo
python3 -m http.server 8080
# then open http://localhost:8080
```

### Option 3 — Node local server
```bash
npx serve .
# open the URL it prints
```

> **Note:** opening `index.html` directly with `file://` will not work — browsers block ES-module imports over `file://`. You **must** serve over HTTP. Any static server works.

---

## Controls

| Key | Action |
| --- | --- |
| **WASD** | Move |
| **Shift** | Sprint |
| **Space** | Jump |
| **Ctrl** | Crouch (toggle) |
| **LMB** | Attack / fire / chop / mine |
| **RMB** | Aim down sights |
| **R** | Reload / rotate building ghost |
| **E** | Interact (drink from water, etc.) |
| **F** | Eat / drink the active hotbar item |
| **B** | Toggle build mode (equip a foundation/wall/floor first) |
| **U** | Upgrade looked-at building piece (uses stone) |
| **1-6** | Hotbar slots |
| **Scroll** | Cycle hotbar |
| **Tab** | Inventory + crafting |
| **Esc** | Release mouse |

---

## Feature highlights

- **Procedural island terrain** with island falloff, beaches, grass, rocky, snow biomes
- **Day/night cycle** with shader sky gradient (sunrise/sunset warmth)
- **Vitals**: HP, food, water, stamina, body temperature with hypo/hyperthermia, bleeding
- **Gathering**: trees, rocks, sulfur, metal, berry bushes — with sweet-spot bonus zones
- **Inventory + crafting** with 12+ recipes (tools, weapons, ammo, building pieces)
- **Hotbar** with scroll/number cycling
- **Building**: grid-snapped foundations, walls, floors, doors, tool cupboard; tier upgrades (twig → wood → stone → metal → armored)
- **Combat**: melee (axe / pick), bow, pistol, rifle with ballistic projectiles (drag + gravity)
- **Enemies**: night-spawning zombies that path toward and attack you, drop meat/cloth
- **Camera juice**: head bob, recoil, screen shake, FOV punch, damage vignette
- **Procedural audio** via WebAudio — no asset files needed

---

## Project layout

```
index.html              entry page, loads ES modules via importmap
css/styles.css          HUD, menus, crosshair, vitals bars
js/
  main.js               bootstrap + main loop
  input.js              keyboard + pointer-lock mouse
  world.js              terrain heightmap, sky shader, day/night
  player.js             kinematic motor + camera + vitals
  resources.js          trees, rocks, bushes, gathering
  inventory.js          item DB, slots, recipes, hotbar
  weapons.js            melee + ballistic projectiles
  building.js           snap-grid placement, tier upgrade, HP
  enemies.js            zombie AI
  ui.js                 HUD, inventory panel, death screen
  audio.js              procedural WebAudio SFX
  utils.js              math + event bus + noise
Assets/Scripts/         Unity blueprint (C#) — separate from the web game
docs/                   architecture documents for the Unity blueprint
```

The browser game is fully self-contained. The `Assets/Scripts/` Unity blueprint and `docs/` describe the architecture for porting this to a full AAA-indie Unity project — see `docs/ARCHITECTURE.md`.

---

## Tips for survival

- You start with a stone axe, pick, food, water, bandages, and some wood/stone.
- Press **B** with a foundation equipped to start building a base before nightfall.
- Stand in water and press **E** to drink — but you have a chance of getting sick.
- At night, zombies spawn. Wall yourself in or fight them off for meat.
- Upgrade your wood walls to stone (press **U** while looking at one) before they break.
- Use the **Tab** menu to craft a bow, pistol, or rifle once you have metal + sulfur.

Have fun!
