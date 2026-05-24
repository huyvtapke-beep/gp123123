// main.js — bootstrap, scene graph, main loop.
import * as THREE from 'three';
import { Input } from './input.js';
import { World } from './world.js';
import { Player } from './player.js';
import { ResourceField } from './resources.js';
import { Inventory, ITEMS } from './inventory.js';
import { WeaponSystem } from './weapons.js';
import { BuildingSystem } from './building.js';
import { EnemySystem } from './enemies.js';
import { HUD } from './ui.js';
import { audio } from './audio.js';
import { bus } from './utils.js';

// ----- THREE.js setup -----
const canvas = document.getElementById('game');
const renderer = new THREE.WebGLRenderer({ canvas, antialias: true });
renderer.setPixelRatio(window.devicePixelRatio);
renderer.setSize(window.innerWidth, window.innerHeight);
renderer.shadowMap.enabled = true;
renderer.shadowMap.type = THREE.PCFSoftShadowMap;
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.toneMappingExposure = 1.05;

const scene = new THREE.Scene();
const camera = new THREE.PerspectiveCamera(75, window.innerWidth / window.innerHeight, 0.1, 1000);

addEventListener('resize', () => {
  renderer.setSize(window.innerWidth, window.innerHeight);
  camera.aspect = window.innerWidth / window.innerHeight;
  camera.updateProjectionMatrix();
});

// ----- World + systems -----
const input = new Input(canvas);
const world = new World(scene);
const player = new Player(scene, camera, input, world);
const resources = new ResourceField(scene, world);
const inventory = new Inventory();
const building = new BuildingSystem(scene, world, player);
const enemies = new EnemySystem(scene, world, player);
const weapons = new WeaponSystem(scene, player, world, resources, enemies, building);
const hud = new HUD();
weapons.attachInventory(inventory);
weapons.attachHud(hud);

// Spawn the player on a high spot.
let sx = 0, sz = 0;
for (let i = 0; i < 20; i++) {
  const tx = (Math.random() - 0.5) * 60, tz = (Math.random() - 0.5) * 60;
  if (world.sampleHeight(tx, tz) > 2) { sx = tx; sz = tz; break; }
}
player.pos.set(sx, world.sampleHeight(sx, sz) + 2, sz);

// Starter kit so the player has something to do immediately.
function giveStarterKit() {
  inventory.add('axe', 1);
  inventory.add('pick', 1);
  inventory.add('berries', 5);
  inventory.add('water', 3);
  inventory.add('bandage', 2);
  inventory.add('wood', 50);
  inventory.add('stone', 20);
  // Bind hotbar.
  // Find slot containing each id, bind to first 4 hotbar slots.
  const ids = ['axe', 'pick', 'bow', 'pistol', 'berries', 'bandage'];
  let h = 0;
  for (const id of ids) {
    for (let i = 0; i < inventory.slots.length; i++) {
      if (inventory.slots[i]?.id === id) { inventory.setHotbar(h++, i); break; }
      if (h >= inventory.hotbar.length) break;
    }
  }
}

// ----- UI / Menu wiring -----
const menu = document.getElementById('menu');
const startBtn = document.getElementById('start-btn');
const respawnBtn = document.getElementById('respawn-btn');

let started = false;
startBtn.addEventListener('click', () => {
  if (started) return;
  audio.init();
  giveStarterKit();
  hud.attach(player, inventory, world, weapons, building);
  menu.classList.add('hidden');
  // Request pointer lock on first click in canvas.
  canvas.focus();
  setTimeout(() => canvas.requestPointerLock?.(), 100);
  started = true;
});

respawnBtn.addEventListener('click', () => {
  // Reset player.
  player.vitals.hp = player.vitals.hpMax;
  player.vitals.food = player.vitals.foodMax * 0.7;
  player.vitals.water = player.vitals.waterMax * 0.7;
  player.vitals.stamina = player.vitals.staminaMax;
  player.vitals.bleed = 0;
  player.vitals.dead = false;
  player.vitals.tempC = 36.6;
  // Reposition.
  player.pos.set(sx, world.sampleHeight(sx, sz) + 2, sz);
  player.vel.set(0, 0, 0);
  hud.hideDeath();
  // Re-lock pointer.
  setTimeout(() => canvas.requestPointerLock?.(), 100);
});

// ----- Loot drops as world objects -----
const lootGroup = new THREE.Group();
scene.add(lootGroup);
const lootDrops = []; // { mesh, id, qty }

bus.on('drop-loot', e => {
  for (const d of e.drops) {
    const mat = new THREE.MeshStandardMaterial({ color: 0xaa6622, emissive: 0x441100, emissiveIntensity: 0.5 });
    const m = new THREE.Mesh(new THREE.IcosahedronGeometry(0.2, 0), mat);
    m.position.copy(e.pos).add(new THREE.Vector3((Math.random() - 0.5) * 0.5, 0.5, (Math.random() - 0.5) * 0.5));
    m.castShadow = true;
    lootGroup.add(m);
    lootDrops.push({ mesh: m, id: d.id, qty: d.qty, t: 0 });
  }
});

function updateLoot(dt) {
  for (let i = lootDrops.length - 1; i >= 0; i--) {
    const d = lootDrops[i];
    d.t += dt;
    d.mesh.position.y += Math.sin(d.t * 4) * 0.005;
    d.mesh.rotation.y += dt * 2;
    // Auto-pickup when close.
    if (player.pos.distanceTo(d.mesh.position) < 1.5) {
      inventory.add(d.id, d.qty);
      lootGroup.remove(d.mesh);
      lootDrops.splice(i, 1);
    }
  }
}

// ----- Per-frame UI sync for hotbar input / inventory toggle -----
function handleUiInput() {
  // Tab → toggle inventory.
  if (input.wasPressed('Tab')) {
    hud.toggleInventory();
    if (!hud.inventoryOpen) input.requestLock();
  }
  // ESC handled by browser for pointer lock.
  // 1-9 → hotbar.
  for (let i = 1; i <= 6; i++) if (input.wasPressed('Digit' + i) && !building.active) {
    inventory.setActiveHotbar(i - 1);
  }
  // Scroll → cycle hotbar.
  const s = input.consumeScroll();
  if (s !== 0 && !building.active) {
    let n = inventory.activeHotbarIndex + s;
    n = ((n % inventory.hotbar.length) + inventory.hotbar.length) % inventory.hotbar.length;
    inventory.setActiveHotbar(n);
  }
  // F → eat / use active item if it's food.
  if (input.wasPressed('KeyF')) {
    inventory.consumeFood(player.vitals);
  }
  // B → build mode for active item if it's a building piece.
  if (input.wasPressed('KeyB')) {
    if (building.active) building.exit();
    else {
      const it = inventory.activeItem();
      if (it && ITEMS[it.id].buildKind) building.enter(it.id);
      else hud.flash('Equip a building piece (foundation/wall/floor)');
    }
  }
  // U → upgrade looked-at piece using current tier digit (we'll use tier from a simple cycle).
  if (input.wasPressed('KeyU')) {
    building.tryUpgrade(2, inventory, hud); // upgrade to stone
  }
  // E → interact (drink water if standing in water, etc.)
  if (input.wasPressed('KeyE')) {
    if (world.isInWater(player.pos.x, player.pos.z)) {
      player.vitals.drink(80);
      hud.flash('Drank water (dirty)');
      // Slight food poisoning chance.
      if (Math.random() < 0.2) player.vitals.damage(5, 'sickness');
    }
  }
}

// ----- Main loop -----
let lastT = performance.now();
function tick() {
  const now = performance.now();
  let dt = (now - lastT) / 1000;
  if (dt > 0.1) dt = 0.1;     // clamp to avoid huge step on tab return
  lastT = now;

  if (started && !hud.inventoryOpen) {
    handleUiInput();

    // Player movement (with building collidables).
    const collidables = building.collidables();
    player.update(dt, collidables);

    // World tick.
    world.update(dt, player.pos);

    // Resources / enemies / weapons / building / loot.
    resources.update(dt);
    enemies.update(dt);
    weapons.update(dt, input, inventory, hud);
    building.update(input, inventory, hud);
    updateLoot(dt);

    // HUD refresh.
    hud.update();
  } else if (started) {
    // While inventory open we still tick the world clock + vitals so time passes.
    world.update(dt * 0.5, player.pos);
    player.vitals.update(dt * 0.5, 'idle', world.ambientTempC());
    hud.update();
  }

  renderer.render(scene, camera);
  input.endFrame();
  requestAnimationFrame(tick);
}
tick();
