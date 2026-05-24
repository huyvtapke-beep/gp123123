// enemies.js — simple zombies that spawn at night and chase the player.
import * as THREE from 'three';
import { audio } from './audio.js';
import { bus, randRange, clamp } from './utils.js';

class Zombie {
  constructor(scene, world, pos) {
    this.scene = scene;
    this.world = world;
    this.alive = true;
    this.hp = 60;
    this.speed = randRange(2.2, 3.4);
    this.attackCooldown = 0;
    this.attackRange = 1.6;

    // Visual: stacked box body.
    const grp = new THREE.Group();
    const matBody = new THREE.MeshStandardMaterial({ color: 0x4d6b3a, roughness: 0.9 });
    const matHead = new THREE.MeshStandardMaterial({ color: 0x7a8a5a, roughness: 0.85 });
    const body = new THREE.Mesh(new THREE.BoxGeometry(0.7, 1.2, 0.4), matBody);
    body.position.y = 0.6; body.castShadow = true;
    grp.add(body);
    const head = new THREE.Mesh(new THREE.BoxGeometry(0.45, 0.45, 0.45), matHead);
    head.position.y = 1.45; head.castShadow = true; head.userData.head = true;
    grp.add(head);
    // Arms
    const armMat = new THREE.MeshStandardMaterial({ color: 0x556a35 });
    const armL = new THREE.Mesh(new THREE.BoxGeometry(0.18, 0.8, 0.18), armMat);
    armL.position.set(-0.5, 0.95, 0.15); armL.rotation.x = -0.7;
    grp.add(armL);
    const armR = armL.clone(); armR.position.x = 0.5;
    grp.add(armR);

    grp.position.copy(pos);
    scene.add(grp);
    this.mesh = grp;
    this.bodyMesh = body;
    this.headMesh = head;
    this.armL = armL;
    this.armR = armR;
    this.walkPhase = Math.random() * Math.PI * 2;
  }

  damage(amount, attacker) {
    if (!this.alive) return;
    this.hp -= amount;
    // flash
    this.bodyMesh.material.emissive?.setHex(0x551111);
    setTimeout(() => this.bodyMesh.material.emissive?.setHex(0x000000), 80);
    if (this.hp <= 0) {
      this.alive = false;
      // Death tween: tilt over.
      const start = performance.now();
      const dur = 800;
      const startRot = this.mesh.rotation.x;
      const tick = () => {
        const t = Math.min(1, (performance.now() - start) / dur);
        this.mesh.rotation.x = startRot + Math.PI / 2 * t;
        this.mesh.position.y = lerp(this.mesh.position.y, this.mesh.position.y - 0.2, t * 0.04);
        if (t < 1) requestAnimationFrame(tick);
      };
      tick();
      bus.emit('enemy-killed', { enemy: this });
      // Spawn loot.
      bus.emit('drop-loot', { pos: this.mesh.position.clone(), drops: [{ id: 'meat', qty: Math.floor(randRange(1, 3)) }, { id: 'cloth', qty: Math.floor(randRange(0, 2)) }] });
    }
  }

  update(dt, player) {
    if (!this.alive) return;
    const to = player.pos.clone().sub(this.mesh.position);
    to.y = 0;
    const d = to.length();
    to.normalize();
    // Face player.
    this.mesh.rotation.y = Math.atan2(to.x, to.z);

    if (d > this.attackRange) {
      // Walk toward.
      this.mesh.position.addScaledVector(to, this.speed * dt);
      this.walkPhase += dt * 8;
      this.armL.rotation.x = -0.6 + Math.sin(this.walkPhase) * 0.6;
      this.armR.rotation.x = -0.6 - Math.sin(this.walkPhase) * 0.6;
      this.bodyMesh.position.y = 0.6 + Math.abs(Math.sin(this.walkPhase * 0.5)) * 0.05;
    } else {
      // Attack.
      this.attackCooldown -= dt;
      if (this.attackCooldown <= 0) {
        this.attackCooldown = 1.0;
        player.vitals.damage(8, 'mauled');
        player.vitals.bleed = Math.min(5, player.vitals.bleed + 1);
        bus.emit('shake', { amp: 0.12, dur: 0.2 });
        bus.emit('hud-damage');
        audio.hurt();
      }
    }

    // Snap to terrain.
    const gy = this.world.sampleHeight(this.mesh.position.x, this.mesh.position.z);
    this.mesh.position.y = gy;

    // Occasional growl.
    if (Math.random() < dt * 0.1) audio.zombie();
  }
}

function lerp(a, b, t) { return a + (b - a) * t; }

export class EnemySystem {
  constructor(scene, world, player) {
    this.scene = scene;
    this.world = world;
    this.player = player;
    this.enemies = [];
    this.spawnTimer = 5;
    this.lastWasNight = false;
    this.maxAlive = 8;
  }

  update(dt) {
    // Spawn pattern: at night, drip-spawn zombies up to maxAlive.
    const night = this.world.isNight();
    if (night && !this.lastWasNight) {
      bus.emit('hud-flash', 'Night falls — be ready');
    }
    this.lastWasNight = night;

    const alive = this.enemies.filter(e => e.alive).length;
    this.spawnTimer -= dt;
    if (night && alive < this.maxAlive && this.spawnTimer <= 0) {
      this._spawnOne();
      this.spawnTimer = randRange(4, 9);
    } else if (!night && this.spawnTimer <= 0) {
      this.spawnTimer = 3;
    }

    for (const e of this.enemies) e.update(dt, this.player);
  }

  _spawnOne() {
    // Spawn just outside player's view (radius 25-40, random angle).
    const a = Math.random() * Math.PI * 2;
    const r = randRange(25, 40);
    const x = clamp(this.player.pos.x + Math.cos(a) * r, -190, 190);
    const z = clamp(this.player.pos.z + Math.sin(a) * r, -190, 190);
    const y = this.world.sampleHeight(x, z);
    if (y < -1) return;
    this.enemies.push(new Zombie(this.scene, this.world, new THREE.Vector3(x, y, z)));
  }

  raycast(origin, dir, maxDist) {
    let best = null, bestDist = maxDist;
    for (const en of this.enemies) {
      if (!en.alive) continue;
      const aabb = new THREE.Box3().setFromObject(en.mesh);
      const t = this._rayBox(origin, dir, aabb);
      if (t > 0 && t < bestDist) {
        bestDist = t;
        best = { enemy: en, t, point: origin.clone().addScaledVector(dir, t) };
      }
    }
    return best;
  }

  _rayBox(origin, dir, box) {
    // Slab method.
    let tmin = 0, tmax = Infinity;
    for (const ax of ['x', 'y', 'z']) {
      const o = origin[ax], d = dir[ax];
      if (Math.abs(d) < 1e-6) {
        if (o < box.min[ax] || o > box.max[ax]) return -1;
      } else {
        let t1 = (box.min[ax] - o) / d, t2 = (box.max[ax] - o) / d;
        if (t1 > t2) [t1, t2] = [t2, t1];
        tmin = Math.max(tmin, t1); tmax = Math.min(tmax, t2);
        if (tmin > tmax) return -1;
      }
    }
    return tmin;
  }
}
