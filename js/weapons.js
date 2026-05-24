// weapons.js — melee swings + projectiles with ballistic drag.
import * as THREE from 'three';
import { audio } from './audio.js';
import { bus, randRange } from './utils.js';
import { ITEMS } from './inventory.js';

export class WeaponSystem {
  constructor(scene, player, world, resourceField, enemies, building) {
    this.scene = scene;
    this.player = player;
    this.world = world;
    this.resourceField = resourceField;
    this.enemies = enemies;
    this.building = building;
    this.projectiles = [];     // { mesh, pos, vel, dragK, life, dmg, owner }
    this.swingCooldown = 0;
    this.fireCooldown = 0;
    this.weaponMag = new Map(); // weapon id -> current loaded count
    this.raycaster = new THREE.Raycaster();
  }

  update(dt, input, inventory, hud) {
    this.swingCooldown = Math.max(0, this.swingCooldown - dt);
    this.fireCooldown = Math.max(0, this.fireCooldown - dt);

    const active = inventory.activeItem();
    const def = active ? ITEMS[active.id] : null;

    // Primary action: LMB.
    if (input.mouseDown[0] && this.player.input.locked) {
      if (def?.category === 'tool') this._melee(def, inventory, hud);
      else if (def?.category === 'weapon') this._ranged(def, inventory, hud);
      else if (!def) this._fist(hud);
    }

    // Reload (R) for ranged weapons.
    if (input.wasPressed('KeyR') && def?.category === 'weapon' && def.ammo) {
      this._reload(def, inventory, hud);
    }

    this._updateProjectiles(dt);
  }

  _fist(hud) {
    if (this.swingCooldown > 0) return;
    this.swingCooldown = 0.4;
    // Generic punch — 6 damage, 2.0m range.
    this._meleeHit({ damage: 6, range: 2.0, toolKind: null }, hud);
  }

  _melee(def, inventory, hud) {
    if (this.swingCooldown > 0) return;
    this.swingCooldown = 0.5;
    this._meleeHit(def, hud);
  }

  _meleeHit(def, hud) {
    this.player.bobPhase += 0.6;
    bus.emit('shake', { amp: 0.04, dur: 0.1 });

    // Cast forward.
    const origin = this.player.camera.position.clone();
    const dir = this.player.forward();
    this.raycaster.set(origin, dir);
    this.raycaster.far = def.range || 2.5;

    // 1. Resource nodes.
    const nodeMeshes = this.resourceField.raycastTargets();
    const nh = this.raycaster.intersectObjects(nodeMeshes, true);
    if (nh.length > 0) {
      const node = this.resourceField.nodeFromMesh(nh[0].object);
      if (node) {
        node.hit(def.toolKind || null, def.damage, /* inventory injected via main */ this._inventory, nh[0].point, hud);
        return;
      }
    }
    // 2. Enemies.
    const eh = this.enemies.raycast(origin, dir, def.range);
    if (eh) {
      eh.enemy.damage(def.damage, this.player);
      audio.hit();
      hud?.hitmarker(false);
      return;
    }
    // 3. Building pieces.
    const bh = this.building.raycast(origin, dir, def.range);
    if (bh) {
      bh.piece.damage(def.damage * 0.5);
      audio.hit();
    }
  }

  _ranged(def, inventory, hud) {
    if (this.fireCooldown > 0) return;
    // Ammo check.
    if (def.ammo) {
      let mag = this.weaponMag.get(def.id) ?? 0;
      if (mag <= 0) {
        // Try auto-reload.
        if (inventory.count(def.ammo) > 0) this._reload(def, inventory, hud);
        else { audio.deny(); hud?.flash('Out of ammo'); this.fireCooldown = 0.3; return; }
        mag = this.weaponMag.get(def.id) ?? 0;
        if (mag <= 0) return;
      }
      this.weaponMag.set(def.id, mag - 1);
    } else if (def.id === 'bow') {
      // Bow uses no ammo (renewable arrows in this simplified version).
    }

    this.fireCooldown = 1 / def.fireRate;

    // Spawn projectile.
    const origin = this.player.camera.position.clone().add(this.player.forward().multiplyScalar(0.5));
    const dir = this._jitterDir(this.player.forward(), this.player.ads ? 0.5 : 2.0);
    const muzzleV = def.id === 'bow' ? 60 : def.id === 'pistol' ? 320 : 480;
    const proj = this._spawnProjectile(origin, dir.multiplyScalar(muzzleV), def.damage, def.range);

    // FX
    audio.shot();
    bus.emit('recoil', { pitch: def.id === 'rifle' ? 0.06 : def.id === 'pistol' ? 0.035 : 0.02 });
    bus.emit('shake', { amp: 0.08, dur: 0.08 });
  }

  _jitterDir(dir, spreadDeg) {
    const d = dir.clone();
    const spread = spreadDeg * Math.PI / 180;
    const yaw = (Math.random() - 0.5) * spread * 2;
    const pitch = (Math.random() - 0.5) * spread * 2;
    const e = new THREE.Euler(pitch, yaw, 0, 'YXZ');
    return d.applyEuler(e).normalize();
  }

  _reload(def, inventory, hud) {
    if (!def.ammo) return;
    const mag = this.weaponMag.get(def.id) ?? 0;
    const need = def.mag - mag;
    if (need <= 0) return;
    const have = inventory.count(def.ammo);
    const taken = Math.min(need, have);
    if (taken <= 0) { hud?.flash('No ammo'); return; }
    inventory.remove(def.ammo, taken);
    this.weaponMag.set(def.id, mag + taken);
    hud?.flash(`Reloaded (${mag + taken}/${def.mag})`);
  }

  _spawnProjectile(pos, vel, dmg, maxRange) {
    const geo = new THREE.SphereGeometry(0.05, 6, 6);
    const mat = new THREE.MeshBasicMaterial({ color: 0xffd84f });
    const mesh = new THREE.Mesh(geo, mat);
    mesh.position.copy(pos);
    this.scene.add(mesh);
    // Trail (a line that we extend)
    const trailGeo = new THREE.BufferGeometry();
    const trailPos = new Float32Array(6); trailPos.set([pos.x, pos.y, pos.z, pos.x, pos.y, pos.z]);
    trailGeo.setAttribute('position', new THREE.BufferAttribute(trailPos, 3));
    const trail = new THREE.Line(trailGeo, new THREE.LineBasicMaterial({ color: 0xffaa44, transparent: true, opacity: 0.7 }));
    this.scene.add(trail);

    const p = {
      mesh, trail, pos: pos.clone(), prev: pos.clone(), vel: vel.clone(),
      dragK: 0.0008, life: 4, dmg, maxRange,
      startPos: pos.clone(),
    };
    this.projectiles.push(p);
    return p;
  }

  _updateProjectiles(dt) {
    const remove = [];
    for (let i = 0; i < this.projectiles.length; i++) {
      const p = this.projectiles[i];
      p.life -= dt;
      if (p.life <= 0) { remove.push(i); continue; }

      // Drag + gravity.
      const v = p.vel; const vMag = v.length();
      const drag = vMag * vMag * p.dragK;
      v.addScaledVector(v.clone().normalize(), -drag * dt);
      v.y -= 9.8 * dt;

      p.prev.copy(p.pos);
      p.pos.addScaledVector(v, dt);
      p.mesh.position.copy(p.pos);

      // Trail
      const arr = p.trail.geometry.attributes.position.array;
      arr[0] = p.prev.x; arr[1] = p.prev.y; arr[2] = p.prev.z;
      arr[3] = p.pos.x;  arr[4] = p.pos.y;  arr[5] = p.pos.z;
      p.trail.geometry.attributes.position.needsUpdate = true;

      // Out of range.
      if (p.pos.distanceTo(p.startPos) > p.maxRange) { remove.push(i); continue; }

      // Ground hit.
      const gy = this.world.sampleHeight(p.pos.x, p.pos.z);
      if (p.pos.y <= gy) { remove.push(i); continue; }

      // Check enemy hit (sphere vs enemy position).
      for (const en of this.enemies.enemies) {
        if (!en.alive) continue;
        if (p.pos.distanceTo(en.mesh.position) < 0.7) {
          const headshot = p.pos.y > en.mesh.position.y + 1.4;
          en.damage(p.dmg * (headshot ? 2.2 : 1), this.player);
          audio.hit();
          bus.emit('hud-hitmarker', { head: headshot });
          remove.push(i);
          break;
        }
      }
      if (remove.includes(i)) continue;

      // Building piece hit.
      this.raycaster.set(p.prev, p.pos.clone().sub(p.prev).normalize());
      this.raycaster.far = p.prev.distanceTo(p.pos) + 0.01;
      const bh = this.building.raycast(p.prev, p.pos.clone().sub(p.prev).normalize(), this.raycaster.far);
      if (bh) {
        bh.piece.damage(p.dmg * 0.4);
        remove.push(i);
        continue;
      }
    }
    // Remove in reverse order.
    for (let i = remove.length - 1; i >= 0; i--) {
      const idx = remove[i];
      const p = this.projectiles[idx];
      this.scene.remove(p.mesh); this.scene.remove(p.trail);
      this.projectiles.splice(idx, 1);
    }
  }

  // Allow the main module to inject the player inventory (used in melee hit).
  attachInventory(inv) { this._inventory = inv; }
  attachHud(hud) { this._hud = hud; }
}
