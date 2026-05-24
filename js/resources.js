// resources.js — trees, rocks, bushes; gathering mechanics; loot.
import * as THREE from 'three';
import { rng, randRange, choice } from './utils.js';
import { audio } from './audio.js';
import { bus } from './utils.js';

// A "node" is anything the player can hit to gather from. Trees and rocks.
export class ResourceNode {
  constructor(mesh, opts) {
    this.mesh = mesh;
    this.kind = opts.kind;          // 'tree' | 'rock' | 'bush'
    this.hp = opts.hp;
    this.hpMax = opts.hp;
    this.yields = opts.yields;      // [{ id, min, max }]
    this.requireTool = opts.requireTool || null;  // 'axe' | 'pick'
    this.alive = true;
    // sweet spot: a small radius near top-front of the node that gives bonus.
    this.sweetSpot = opts.sweetSpot || null;
  }

  hit(toolKind, damage, inventory, hitPoint, hud) {
    if (!this.alive) return null;
    if (this.requireTool && this.requireTool !== toolKind) {
      hud?.flash('Wrong tool');
      audio.deny();
      return null;
    }
    // Sweet-spot bonus.
    let mult = 1;
    if (this.sweetSpot && hitPoint) {
      const ss = this.sweetSpot.clone().applyMatrix4(this.mesh.matrixWorld);
      const d = ss.distanceTo(hitPoint);
      if (d < 0.5) mult = 2.0;
      else if (d < 1.0) mult = 1.4;
    }

    this.hp -= damage;
    if (this.kind === 'tree') audio.chop(); else if (this.kind === 'rock') audio.mine(); else audio.pickup();

    // Wobble effect.
    this.mesh.userData._wobble = (this.mesh.userData._wobble || 0) + 0.35;

    // Drop progressive loot per hit.
    const drops = [];
    for (const y of this.yields) {
      const give = Math.max(1, Math.round(randRange(y.min, y.max) * mult));
      drops.push({ id: y.id, qty: give });
      inventory?.add(y.id, give);
    }

    if (this.hp <= 0) {
      this.alive = false;
      this.fall();
    }
    return { drops, mult };
  }

  fall() {
    // Simple "falling" tween — tilt over, then sink.
    const start = performance.now();
    const dur = 1200;
    const targetTilt = (Math.random() < 0.5 ? -1 : 1) * Math.PI / 2.3;
    const startRot = this.mesh.rotation.z;
    const startY = this.mesh.position.y;
    const tick = () => {
      const t = Math.min(1, (performance.now() - start) / dur);
      const e = t < 0.5 ? 2 * t * t : 1 - Math.pow(-2 * t + 2, 2) / 2;
      this.mesh.rotation.z = startRot + targetTilt * e;
      if (t > 0.7) this.mesh.position.y = startY - (t - 0.7) / 0.3 * 1.2;
      if (t < 1) requestAnimationFrame(tick);
      else { this.mesh.visible = false; this.mesh.userData.dead = true; }
    };
    tick();
    bus.emit('node-destroyed', { node: this });
  }

  updateWobble(dt) {
    if (!this.alive) return;
    const w = this.mesh.userData._wobble || 0;
    if (w > 0.01) {
      this.mesh.rotation.z = Math.sin(performance.now() * 0.04) * w * 0.05;
      this.mesh.userData._wobble = Math.max(0, w - dt * 2);
    } else this.mesh.rotation.z = 0;
  }
}

export class ResourceField {
  constructor(scene, world) {
    this.scene = scene;
    this.world = world;
    this.nodes = [];
    this.nodeGroup = new THREE.Group();
    scene.add(this.nodeGroup);
    this._materials = {
      trunk: new THREE.MeshStandardMaterial({ color: 0x4a2d18, roughness: 0.95 }),
      leaves: new THREE.MeshStandardMaterial({ color: 0x2c5d2a, roughness: 0.8 }),
      rock: new THREE.MeshStandardMaterial({ color: 0x707277, roughness: 0.85 }),
      sulfur: new THREE.MeshStandardMaterial({ color: 0xc6b042, roughness: 0.7, emissive: 0x332200, emissiveIntensity: 0.3 }),
      metal: new THREE.MeshStandardMaterial({ color: 0x53483d, roughness: 0.75, metalness: 0.5 }),
      bush: new THREE.MeshStandardMaterial({ color: 0x3a6d35, roughness: 0.9 }),
    };
    this.populate();
  }

  populate() {
    const r = rng(7);
    // Trees
    for (let i = 0; i < 220; i++) {
      const x = randRange(-180, 180), z = randRange(-180, 180);
      const y = this.world.sampleHeight(x, z);
      if (y < -0.5 || y > 9) continue;
      this.addTree(x, y, z);
    }
    // Rocks
    for (let i = 0; i < 80; i++) {
      const x = randRange(-180, 180), z = randRange(-180, 180);
      const y = this.world.sampleHeight(x, z);
      if (y < 0 || y > 11) continue;
      this.addRock(x, y, z, r() < 0.15 ? 'sulfur' : (r() < 0.25 ? 'metal' : 'stone'));
    }
    // Bushes (food + cloth)
    for (let i = 0; i < 90; i++) {
      const x = randRange(-180, 180), z = randRange(-180, 180);
      const y = this.world.sampleHeight(x, z);
      if (y < 0 || y > 6) continue;
      this.addBush(x, y, z);
    }
  }

  addTree(x, y, z) {
    const trunkH = randRange(4, 7);
    const trunkR = randRange(0.25, 0.4);
    const trunk = new THREE.Mesh(new THREE.CylinderGeometry(trunkR * 0.7, trunkR, trunkH, 8), this._materials.trunk);
    trunk.position.set(0, trunkH / 2, 0); trunk.castShadow = true;
    const leaves = new THREE.Mesh(new THREE.IcosahedronGeometry(randRange(1.5, 2.4), 0), this._materials.leaves);
    leaves.position.set(0, trunkH + 0.6, 0); leaves.castShadow = true;
    const grp = new THREE.Group();
    grp.add(trunk); grp.add(leaves);
    grp.position.set(x, y, z);
    grp.rotation.y = Math.random() * Math.PI * 2;
    this.nodeGroup.add(grp);
    const node = new ResourceNode(grp, {
      kind: 'tree',
      hp: 60,
      yields: [{ id: 'wood', min: 5, max: 10 }],
      requireTool: null,
      sweetSpot: new THREE.Vector3(0, trunkH * 0.7, trunkR + 0.05),
    });
    grp.userData.node = node;
    this.nodes.push(node);
  }

  addRock(x, y, z, kind) {
    const r = randRange(0.7, 1.6);
    const mat = kind === 'sulfur' ? this._materials.sulfur : kind === 'metal' ? this._materials.metal : this._materials.rock;
    const geo = new THREE.DodecahedronGeometry(r, 0);
    const mesh = new THREE.Mesh(geo, mat);
    mesh.position.set(x, y + r * 0.4, z); mesh.castShadow = true; mesh.receiveShadow = true;
    mesh.rotation.set(Math.random(), Math.random(), Math.random());
    this.nodeGroup.add(mesh);
    const yields = kind === 'sulfur'
      ? [{ id: 'sulfur', min: 2, max: 4 }, { id: 'stone', min: 1, max: 2 }]
      : kind === 'metal'
      ? [{ id: 'metal', min: 1, max: 3 }, { id: 'stone', min: 1, max: 2 }]
      : [{ id: 'stone', min: 3, max: 6 }];
    const node = new ResourceNode(mesh, {
      kind: 'rock',
      hp: kind === 'metal' ? 90 : kind === 'sulfur' ? 80 : 70,
      yields,
      requireTool: 'pick',
      sweetSpot: new THREE.Vector3(0, r * 0.6, 0),
    });
    mesh.userData.node = node;
    this.nodes.push(node);
  }

  addBush(x, y, z) {
    const r = randRange(0.4, 0.7);
    const mesh = new THREE.Mesh(new THREE.IcosahedronGeometry(r, 0), this._materials.bush);
    mesh.position.set(x, y + r * 0.5, z); mesh.castShadow = true;
    mesh.scale.y = 0.7;
    this.nodeGroup.add(mesh);
    const node = new ResourceNode(mesh, {
      kind: 'bush',
      hp: 8,
      yields: [{ id: 'berries', min: 1, max: 3 }, { id: 'cloth', min: 0, max: 1 }],
      requireTool: null,
    });
    mesh.userData.node = node;
    this.nodes.push(node);
  }

  update(dt) {
    for (const n of this.nodes) n.updateWobble(dt);
  }

  // Returns all alive meshes for raycasting.
  raycastTargets() {
    const out = [];
    for (const n of this.nodes) if (n.alive) {
      n.mesh.traverse(c => { if (c.isMesh) out.push(c); });
    }
    return out;
  }

  nodeFromMesh(mesh) {
    let o = mesh; while (o) { if (o.userData && o.userData.node) return o.userData.node; o = o.parent; }
    return null;
  }
}
