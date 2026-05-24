// ui.js — HUD, inventory panel, build mode banner, death screen.
import { bus } from './utils.js';
import { ITEMS, RECIPES } from './inventory.js';

export class HUD {
  constructor() {
    this.elHp = document.getElementById('bar-hp');
    this.elHunger = document.getElementById('bar-hunger');
    this.elThirst = document.getElementById('bar-thirst');
    this.elStam = document.getElementById('bar-stamina');
    this.elTemp = document.getElementById('bar-temp');
    this.elClock = document.getElementById('clock');
    this.elBiome = document.getElementById('biome');
    this.elState = document.getElementById('state');
    this.elHotbar = document.getElementById('hotbar');
    this.elInvGrid = document.getElementById('inv-grid');
    this.elCraftList = document.getElementById('craft-list');
    this.elInteract = document.getElementById('interact-prompt');
    this.elBuildBanner = document.getElementById('build-mode-banner');
    this.elHitmarker = document.getElementById('hitmarker');
    this.elDamageFlash = document.getElementById('damage-flash');
    this.elKillFeed = document.getElementById('kill-feed');
    this.elVignette = document.getElementById('vignette');
    this.elDeath = document.getElementById('death-screen');
    this.elDeathReason = document.getElementById('death-reason');
    this.elHud = document.getElementById('hud');
    this.elCrosshair = document.getElementById('crosshair');
    this.elInventory = document.getElementById('inventory');

    this.inventory = null;
    this.player = null;
    this.inventoryOpen = false;

    bus.on('hud-hitmarker', (e) => this.hitmarker(e.head));
    bus.on('hud-damage', () => this.damageFlash());
    bus.on('hud-flash', (text) => this.flash(text));
    bus.on('player-damaged', () => this.damageFlash());
    bus.on('enemy-killed', () => this.killFeed('Killed a zombie'));
    bus.on('build-mode', (e) => this.elBuildBanner.classList.toggle('hidden', !e.active));
    bus.on('inv-changed', () => this.refreshInventory());
    bus.on('player-died', (e) => this.showDeath(e.reason));
  }

  attach(player, inventory, world, weapons, building) {
    this.player = player;
    this.inventory = inventory;
    this.world = world;
    this.weapons = weapons;
    this.building = building;
    this.elHud.classList.remove('hidden');
    this.elCrosshair.classList.remove('hidden');
    this.refreshInventory();
  }

  update() {
    const v = this.player.vitals;
    this.elHp.style.width = `${(v.hp / v.hpMax) * 100}%`;
    this.elHunger.style.width = `${(v.food / v.foodMax) * 100}%`;
    this.elThirst.style.width = `${(v.water / v.waterMax) * 100}%`;
    this.elStam.style.width = `${(v.stamina / v.staminaMax) * 100}%`;
    // Temp bar: map -10..45°C to 0..100%.
    const tempPct = Math.max(0, Math.min(100, ((v.tempC - (-10)) / (45 - (-10))) * 100));
    this.elTemp.style.width = `${tempPct}%`;

    this.elClock.textContent = this.world.formatClock();
    this.elBiome.textContent = this.world.isNight() ? 'Night · Forest' : 'Day · Forest';
    this.elState.textContent = this.player.activity().toUpperCase();

    // Vignette effects
    this.elVignette.classList.toggle('hurt', v.hp < 30 || performance.now() / 1000 - v._lastDamageTime < 0.5);
    this.elVignette.classList.toggle('cold', v.tempC < 32);
    this.elVignette.classList.toggle('heat', v.tempC > 40);
  }

  refreshInventory() {
    if (!this.inventory) return;
    // Hotbar
    this.elHotbar.innerHTML = '';
    for (let i = 0; i < this.inventory.hotbar.length; i++) {
      const slot = document.createElement('div');
      slot.className = 'slot' + (i === this.inventory.activeHotbarIndex ? ' active' : '');
      const idx = this.inventory.hotbar[i];
      const item = idx != null ? this.inventory.slots[idx] : null;
      const def = item ? ITEMS[item.id] : null;
      slot.innerHTML = `
        <span class="key">${i + 1}</span>
        ${def ? `<div class="icon-glyph">${def.glyph}</div>` : ''}
        ${item ? `<span class="qty">${item.qty}</span>` : ''}
      `;
      slot.addEventListener('click', () => this.inventory.setActiveHotbar(i));
      this.elHotbar.appendChild(slot);
    }

    // Inventory grid
    if (this.inventoryOpen) {
      this.elInvGrid.innerHTML = '';
      for (let i = 0; i < this.inventory.slots.length; i++) {
        const s = this.inventory.slots[i];
        const def = s ? ITEMS[s.id] : null;
        const el = document.createElement('div');
        el.className = 'slot' + (s ? '' : ' empty');
        el.innerHTML = s ? `
          <div class="name">${def.name}</div>
          <div class="icon-glyph">${def.glyph}</div>
          <span class="qty">${s.qty}</span>
        ` : '';
        if (s) {
          el.addEventListener('click', () => {
            // Equip into first hotbar slot.
            this.inventory.setHotbar(this.inventory.activeHotbarIndex, i);
            this.refreshInventory();
          });
        }
        this.elInvGrid.appendChild(el);
      }

      this.elCraftList.innerHTML = '';
      for (const r of RECIPES) {
        const can = this.inventory.canCraft(r);
        const out = ITEMS[r.out];
        const el = document.createElement('div');
        el.className = 'recipe' + (can ? '' : ' locked');
        const costStr = Object.entries(r.cost).map(([k, v]) => `${v} ${ITEMS[k]?.name || k}`).join(', ');
        el.innerHTML = `
          <span class="name">${out.glyph} ${out.name}${r.qty > 1 ? ` ×${r.qty}` : ''}</span>
          <span class="cost">${costStr}</span>
        `;
        if (can) el.addEventListener('click', () => this.inventory.craft(r));
        this.elCraftList.appendChild(el);
      }
    }
  }

  toggleInventory() {
    this.inventoryOpen = !this.inventoryOpen;
    this.elInventory.classList.toggle('hidden', !this.inventoryOpen);
    if (this.inventoryOpen) {
      this.refreshInventory();
      document.exitPointerLock?.();
    }
  }

  setInteractPrompt(text) {
    if (text) { this.elInteract.textContent = `[E] ${text}`; this.elInteract.classList.remove('hidden'); }
    else this.elInteract.classList.add('hidden');
  }

  hitmarker(head = false) {
    this.elHitmarker.classList.remove('show', 'head');
    void this.elHitmarker.offsetWidth; // reflow to restart animation
    this.elHitmarker.classList.add('show');
    if (head) this.elHitmarker.classList.add('head');
  }
  damageFlash() {
    this.elDamageFlash.classList.remove('flash');
    void this.elDamageFlash.offsetWidth;
    this.elDamageFlash.classList.add('flash');
  }
  flash(text) {
    this.killFeed(text);
  }
  killFeed(text) {
    const e = document.createElement('div');
    e.className = 'entry';
    e.textContent = text;
    this.elKillFeed.appendChild(e);
    setTimeout(() => e.remove(), 6000);
  }
  showDeath(reason) {
    this.elDeath.classList.remove('hidden');
    this.elDeathReason.textContent = `Cause: ${reason}`;
  }
  hideDeath() { this.elDeath.classList.add('hidden'); }
}
