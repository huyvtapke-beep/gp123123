// inventory.js — slot-based inventory + crafting recipes + hotbar.
import { bus } from './utils.js';
import { audio } from './audio.js';

// ---- ITEM DATABASE ----
// glyph is an emoji-ish single char used for the icon (no binary assets).
export const ITEMS = {
  // resources
  wood:    { id: 'wood',    name: 'Wood',    glyph: '🪵', stack: 100, category: 'resource' },
  stone:   { id: 'stone',   name: 'Stone',   glyph: '🪨', stack: 100, category: 'resource' },
  metal:   { id: 'metal',   name: 'Metal',   glyph: '⛓️', stack: 100, category: 'resource' },
  sulfur:  { id: 'sulfur',  name: 'Sulfur',  glyph: '🟡', stack: 100, category: 'resource' },
  cloth:   { id: 'cloth',   name: 'Cloth',   glyph: '🧶', stack: 100, category: 'resource' },
  // food
  berries: { id: 'berries', name: 'Berries', glyph: '🫐', stack: 30,  category: 'food', heal: 0, food: 60,  water: 20 },
  meat:    { id: 'meat',    name: 'Meat',    glyph: '🥩', stack: 30,  category: 'food', heal: 5, food: 200, water: 0 },
  water:   { id: 'water',   name: 'Water',   glyph: '💧', stack: 10,  category: 'food', heal: 0, food: 0,   water: 120 },
  bandage: { id: 'bandage', name: 'Bandage', glyph: '🩹', stack: 10,  category: 'food', heal: 30 },
  // tools / weapons
  axe:     { id: 'axe',     name: 'Stone Axe',  glyph: '🪓', stack: 1, category: 'tool', toolKind: 'axe',   damage: 25, range: 3 },
  pick:    { id: 'pick',    name: 'Pickaxe',    glyph: '⛏️', stack: 1, category: 'tool', toolKind: 'pick',  damage: 18, range: 3 },
  bow:     { id: 'bow',     name: 'Wood Bow',   glyph: '🏹', stack: 1, category: 'weapon', weaponKind: 'ranged', damage: 30, range: 80, fireRate: 1.0, ammo: null },
  pistol:  { id: 'pistol',  name: 'Pistol',     glyph: '🔫', stack: 1, category: 'weapon', weaponKind: 'ranged', damage: 24, range: 120, fireRate: 4.0, ammo: 'bullet', mag: 8 },
  rifle:   { id: 'rifle',   name: 'Rifle',      glyph: '🎯', stack: 1, category: 'weapon', weaponKind: 'ranged', damage: 42, range: 200, fireRate: 6.0, ammo: 'bullet', mag: 20 },
  bullet:  { id: 'bullet',  name: 'Bullets',    glyph: '✨', stack: 200, category: 'ammo' },
  // building
  foundation: { id: 'foundation', name: 'Foundation', glyph: '⬛', stack: 50, category: 'building', buildKind: 'foundation' },
  wall:    { id: 'wall',    name: 'Wall',    glyph: '🧱', stack: 50, category: 'building', buildKind: 'wall' },
  floor:   { id: 'floor',   name: 'Floor',   glyph: '🟫', stack: 50, category: 'building', buildKind: 'floor' },
  door:    { id: 'door',    name: 'Doorway', glyph: '🚪', stack: 20, category: 'building', buildKind: 'door' },
  tc:      { id: 'tc',      name: 'Tool Cupboard', glyph: '📦', stack: 5, category: 'building', buildKind: 'tc' },
};

// ---- RECIPES ----
export const RECIPES = [
  { out: 'axe',   qty: 1, cost: { wood: 20, stone: 10 } },
  { out: 'pick',  qty: 1, cost: { wood: 20, stone: 15 } },
  { out: 'bow',   qty: 1, cost: { wood: 40, cloth: 10 } },
  { out: 'pistol',qty: 1, cost: { wood: 30, metal: 60, sulfur: 10 } },
  { out: 'rifle', qty: 1, cost: { wood: 50, metal: 120, sulfur: 30 } },
  { out: 'bullet',qty: 10, cost: { metal: 5, sulfur: 10 } },
  { out: 'bandage', qty: 1, cost: { cloth: 5 } },
  { out: 'foundation', qty: 1, cost: { wood: 25 } },
  { out: 'wall',  qty: 1, cost: { wood: 15 } },
  { out: 'floor', qty: 1, cost: { wood: 15 } },
  { out: 'door',  qty: 1, cost: { wood: 30 } },
  { out: 'tc',    qty: 1, cost: { wood: 100 } },
];

const SLOTS = 24;
const HOTBAR_SLOTS = 6;

export class Inventory {
  constructor() {
    this.slots = new Array(SLOTS).fill(null);    // { id, qty } | null
    this.hotbar = new Array(HOTBAR_SLOTS).fill(null);   // index into slots
    this.activeHotbarIndex = 0;
  }

  add(id, qty = 1) {
    const def = ITEMS[id]; if (!def) return 0;
    let remain = qty;
    // Stack into existing slots first.
    for (let i = 0; i < SLOTS && remain > 0; i++) {
      const s = this.slots[i];
      if (s && s.id === id && s.qty < def.stack) {
        const give = Math.min(def.stack - s.qty, remain);
        s.qty += give; remain -= give;
      }
    }
    // Then empty slots.
    for (let i = 0; i < SLOTS && remain > 0; i++) {
      if (!this.slots[i]) {
        const give = Math.min(def.stack, remain);
        this.slots[i] = { id, qty: give };
        remain -= give;
      }
    }
    if (remain < qty) audio.pickup();
    bus.emit('inv-changed');
    return qty - remain;
  }

  count(id) {
    let n = 0;
    for (const s of this.slots) if (s && s.id === id) n += s.qty;
    return n;
  }

  remove(id, qty = 1) {
    let remain = qty;
    for (let i = 0; i < SLOTS && remain > 0; i++) {
      const s = this.slots[i];
      if (s && s.id === id) {
        const take = Math.min(s.qty, remain);
        s.qty -= take; remain -= take;
        if (s.qty === 0) this.slots[i] = null;
      }
    }
    bus.emit('inv-changed');
    return qty - remain;
  }

  canCraft(recipe) {
    for (const k in recipe.cost) if (this.count(k) < recipe.cost[k]) return false;
    return true;
  }
  craft(recipe) {
    if (!this.canCraft(recipe)) return false;
    for (const k in recipe.cost) this.remove(k, recipe.cost[k]);
    this.add(recipe.out, recipe.qty);
    bus.emit('craft-success', recipe);
    return true;
  }

  // Hotbar
  setHotbar(slot, invIdx) { this.hotbar[slot] = invIdx; bus.emit('inv-changed'); }
  activeItem() {
    const idx = this.hotbar[this.activeHotbarIndex];
    if (idx == null) return null;
    return this.slots[idx];
  }
  setActiveHotbar(i) { this.activeHotbarIndex = Math.max(0, Math.min(HOTBAR_SLOTS - 1, i)); bus.emit('inv-changed'); }

  // Helpers
  consumeFood(playerVitals) {
    const it = this.activeItem(); if (!it) return false;
    const def = ITEMS[it.id]; if (!def || def.category !== 'food') return false;
    if (def.heal) playerVitals.heal(def.heal);
    if (def.food) playerVitals.eat(def.food);
    if (def.water) playerVitals.drink(def.water);
    this.remove(it.id, 1);
    audio.pickup();
    return true;
  }
}
