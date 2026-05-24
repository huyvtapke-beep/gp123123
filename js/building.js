// building.js — grid-snapped building placement and HP-tracked pieces.
import * as THREE from 'three';
import { audio } from './audio.js';
import { bus } from './utils.js';
import { ITEMS } from './inventory.js';

const GRID = 3.0; // foundation size (m)

class BuildPiece {
  constructor(mesh, kind, tier = 0) {
    this.mesh = mesh;
    this.kind = kind;     // 'foundation' | 'wall' | 'floor' | 'door' | 'tc'
    this.tier = tier;     // 0..4
    this.hpMax = this._hpFor(tier);
    this.hp = this.hpMax;
    this.aabb = new THREE.Box3().setFromObject(mesh);
  }
  _hpFor(t) {
    return [200, 500, 1200, 2500, 5000][t] || 200;
  }
  damage(amount) {
    this.hp -= amount;
    if (this.hp <= 0) {
      this.mesh.userData.dead = true;
      this.mesh.visible = false;
      bus.emit('piece-collapsed', { piece: this });
    } else {
      // Flash material briefly.
      this._flash();
    }
  }
  upgrade(toTier) {
    if (toTier <= this.tier) return false;
    this.tier = toTier;
    this.hpMax = this._hpFor(toTier);
    this.hp = this.hpMax;
    const colors = [0x8a6936, 0xb98a4a, 0x868892, 0xa4a8b0, 0x5a2c1c];
    this.mesh.material.color.setHex(colors[toTier] || 0x8a6936);
    return true;
  }
  _flash() {
    const m = this.mesh.material; const orig = m.color.getHex();
    m.emissive?.setHex(0xff4444);
    setTimeout(() => m.emissive?.setHex(0x000000), 80);
  }
}

export class BuildingSystem {
  constructor(scene, world, player) {
    this.scene = scene;
    this.world = world;
    this.player = player;
    this.pieces = [];
    this.group = new THREE.Group();
    scene.add(this.group);

    // Build mode state.
    this.active = false;
    this.ghost = null;
    this.ghostKind = 'foundation';
    this.ghostYaw = 0;
    this.ghostTier = 0;
    this.ghostValid = false;

    this._tierColors = [0x8a6936, 0xb98a4a, 0x868892, 0xa4a8b0, 0x5a2c1c];
  }

  enter(kind) {
    this.exit();
    if (!ITEMS[kind] || !ITEMS[kind].buildKind) return;
    this.ghostKind = ITEMS[kind].buildKind;
    this.active = true;
    this.ghost = this._buildMesh(this.ghostKind, this.ghostTier, true);
    this.scene.add(this.ghost);
    bus.emit('build-mode', { active: true });
  }
  exit() {
    if (this.ghost) { this.scene.remove(this.ghost); this.ghost = null; }
    this.active = false;
    bus.emit('build-mode', { active: false });
  }

  update(input, inventory, hud) {
    if (!this.active || !this.ghost) return;
    // Rotate.
    if (input.wasPressed('KeyR')) this.ghostYaw += Math.PI / 2;
    // Tier select.
    for (let i = 1; i <= 5; i++) if (input.wasPressed('Digit' + i)) {
      this.ghostTier = i - 1;
      this.ghost.material.color.setHex(this._tierColors[this.ghostTier]);
    }

    // Determine target position by raycasting forward to ground or piece.
    const origin = this.player.camera.position.clone();
    const dir = this.player.forward();
    // Where the ray hits ground (analytic, since terrain is heightmap).
    const target = this._rayToTerrain(origin, dir);
    if (!target) { this.ghost.visible = false; return; }
    this.ghost.visible = true;

    // Snap to grid.
    const snapped = this._snapToGrid(target);
    this.ghost.position.copy(snapped);
    this.ghost.rotation.y = this.ghostYaw;

    // Validate.
    this.ghostValid = this._validate(snapped, inventory);
    const c = this.ghostValid ? 0x44ff44 : 0xff4444;
    this.ghost.material.color.setHex(c);
    this.ghost.material.opacity = 0.55;

    // Place.
    if (input.mousePressed[0]) {
      if (this.ghostValid) {
        // Consume item.
        const itemId = this._ghostItemId();
        if (inventory.count(itemId) <= 0) { audio.deny(); hud?.flash('Out of pieces'); return; }
        inventory.remove(itemId, 1);
        this._place(snapped, this.ghostKind, this.ghostTier);
      } else { audio.deny(); hud?.flash('Cannot place here'); }
    }
    if (input.mousePressed[2]) this.exit();
  }

  _ghostItemId() {
    return { foundation: 'foundation', wall: 'wall', floor: 'floor', door: 'door', tc: 'tc' }[this.ghostKind];
  }

  _validate(pos, inventory) {
    // Need item in inventory.
    if (inventory.count(this._ghostItemId()) <= 0) return false;
    // Not below sea level.
    if (this.world.sampleHeight(pos.x, pos.z) < -1.0 && this.ghostKind === 'foundation') return false;
    // Not too far from camera.
    if (pos.distanceTo(this.player.pos) > 6) return false;
    return true;
  }

  _rayToTerrain(origin, dir, maxDist = 8) {
    // Step along ray, sample terrain.
    const steps = 60;
    const stepLen = maxDist / steps;
    for (let i = 1; i <= steps; i++) {
      const p = origin.clone().addScaledVector(dir, i * stepLen);
      const gy = this.world.sampleHeight(p.x, p.z);
      if (p.y <= gy + 0.05) {
        p.y = gy;
        return p;
      }
    }
    return null;
  }

  _snapToGrid(p) {
    const sx = Math.round(p.x / GRID) * GRID;
    const sz = Math.round(p.z / GRID) * GRID;
    const sy = this.world.sampleHeight(sx, sz);
    if (this.ghostKind === 'wall' || this.ghostKind === 'door') {
      // Walls go on top of foundations.
      const found = this._foundationAt(sx, sz);
      if (found) return new THREE.Vector3(sx, found.mesh.position.y + 0.5, sz);
      return new THREE.Vector3(sx, sy + 1.5, sz);
    } else if (this.ghostKind === 'floor') {
      return new THREE.Vector3(sx, sy + 3.0, sz);
    } else if (this.ghostKind === 'tc') {
      return new THREE.Vector3(sx, sy + 0.6, sz);
    }
    return new THREE.Vector3(sx, sy, sz);
  }

  _foundationAt(x, z) {
    for (const p of this.pieces) {
      if (!p.mesh.visible) continue;
      if (p.kind !== 'foundation') continue;
      if (Math.abs(p.mesh.position.x - x) < 0.1 && Math.abs(p.mesh.position.z - z) < 0.1) return p;
    }
    return null;
  }

  _buildMesh(kind, tier, ghost) {
    const c = this._tierColors[tier] || 0x8a6936;
    const mat = new THREE.MeshStandardMaterial({
      color: c, roughness: 0.8, metalness: tier >= 2 ? 0.4 : 0.0,
      transparent: ghost, opacity: ghost ? 0.55 : 1.0,
    });
    let geo;
    if (kind === 'foundation') geo = new THREE.BoxGeometry(GRID, 0.5, GRID);
    else if (kind === 'wall')  geo = new THREE.BoxGeometry(GRID, 3.0, 0.2);
    else if (kind === 'floor') geo = new THREE.BoxGeometry(GRID, 0.3, GRID);
    else if (kind === 'door')  geo = new THREE.BoxGeometry(GRID, 3.0, 0.2);
    else if (kind === 'tc')    geo = new THREE.BoxGeometry(1.0, 1.2, 1.0);
    else geo = new THREE.BoxGeometry(1, 1, 1);
    const m = new THREE.Mesh(geo, mat);
    m.castShadow = true; m.receiveShadow = true;
    if (kind === 'door') {
      // Cut a hole — fake it by making the mesh narrower and adding a frame.
      m.scale.x = 0.7;
    }
    return m;
  }

  _place(pos, kind, tier) {
    const mesh = this._buildMesh(kind, tier, false);
    mesh.position.copy(pos);
    mesh.rotation.y = this.ghostYaw;
    this.group.add(mesh);
    const piece = new BuildPiece(mesh, kind, tier);
    mesh.userData.piece = piece;
    this.pieces.push(piece);
    audio.place();
    bus.emit('piece-placed', { piece });
  }

  // Collidables for player movement.
  collidables() {
    const out = [];
    for (const p of this.pieces) {
      if (!p.mesh.visible) continue;
      // Doors are not solid here for simplicity.
      if (p.kind === 'door') continue;
      p.aabb.setFromObject(p.mesh);
      out.push({ aabb: p.aabb });
    }
    return out;
  }

  // For weapons / interactions.
  raycast(origin, dir, maxDist) {
    const raycaster = new THREE.Raycaster(origin, dir);
    raycaster.far = maxDist;
    const meshes = this.pieces.filter(p => p.mesh.visible).map(p => p.mesh);
    const hits = raycaster.intersectObjects(meshes, false);
    if (hits.length === 0) return null;
    const piece = hits[0].object.userData.piece;
    return { piece, point: hits[0].point };
  }

  // Upgrade nearest piece (looked at).
  tryUpgrade(toTier, inventory, hud) {
    const origin = this.player.camera.position.clone();
    const dir = this.player.forward();
    const hit = this.raycast(origin, dir, 3);
    if (!hit) { hud?.flash('No piece in range'); return false; }
    const cost = [0, 30, 60, 100, 200][toTier] || 0;
    const res = toTier <= 2 ? 'stone' : toTier === 3 ? 'metal' : 'metal';
    if (inventory.count(res) < cost) { hud?.flash(`Need ${cost} ${res}`); audio.deny(); return false; }
    inventory.remove(res, cost);
    hit.piece.upgrade(toTier);
    audio.place();
    return true;
  }
}
