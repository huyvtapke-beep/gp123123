// player.js — first-person controller with kinematic motor + camera + vitals.
import * as THREE from 'three';
import { clamp, lerp, expDecay } from './utils.js';
import { audio } from './audio.js';
import { bus } from './utils.js';

export class Vitals {
  constructor() {
    this.hp = 100;
    this.hpMax = 100;
    this.food = 1000;
    this.foodMax = 1000;
    this.water = 250;
    this.waterMax = 250;
    this.stamina = 100;
    this.staminaMax = 100;
    this.tempC = 36.6;
    this.bleed = 0;
    this.dead = false;
    this.deathReason = '';
    this._regenLockUntil = 0;
    this._lastDamageTime = -10;
  }
  damage(amount, reason = 'damaged') {
    if (this.dead) return;
    this.hp -= amount;
    this._regenLockUntil = performance.now() / 1000 + 4;
    this._lastDamageTime = performance.now() / 1000;
    bus.emit('player-damaged', { amount, reason });
    if (this.hp <= 0) { this.hp = 0; this.dead = true; this.deathReason = reason; bus.emit('player-died', { reason }); }
  }
  heal(a)  { if (this.dead) return; this.hp = Math.min(this.hpMax, this.hp + a); }
  eat(a)   { this.food = Math.min(this.foodMax, this.food + a); }
  drink(a) { this.water = Math.min(this.waterMax, this.water + a); }

  update(dt, activity, ambientC) {
    if (this.dead) return;
    // Metabolism per second.
    const foodRate  = activity === 'sprint' ? 3.5 : activity === 'active' ? 1.6 : 0.6;
    const waterRate = activity === 'sprint' ? 1.5 : activity === 'active' ? 0.7 : 0.35;
    this.food  = Math.max(0, this.food  - foodRate  * dt);
    this.water = Math.max(0, this.water - waterRate * dt);

    // Body temperature drifts toward ambient with insulation.
    const ext = ambientC; // simple — clothing extension can be added.
    this.tempC = expDecay(this.tempC, ext, 0.04, dt);
    // Clamp body to plausible range with self-regulation toward 36.6
    this.tempC = expDecay(this.tempC, 36.6, 0.4, dt);

    // Damage from extremes / starvation.
    if (this.food <= 0)  this.damage(2 * dt, 'starved');
    if (this.water <= 0) this.damage(3 * dt, 'dehydrated');
    if (this.tempC < 33) this.damage((33 - this.tempC) * 0.4 * dt, 'hypothermia');
    if (this.tempC > 40) this.damage((this.tempC - 40) * 0.4 * dt, 'hyperthermia');

    // Bleeding.
    if (this.bleed > 0) {
      this.damage(this.bleed * 0.5 * dt, 'bleed');
      this.bleed = Math.max(0, this.bleed - 0.5 * dt);
    }

    // Stamina regen.
    if (activity === 'sprint') this.stamina = Math.max(0, this.stamina - 20 * dt);
    else if (performance.now() / 1000 > this._regenLockUntil + 0.5) {
      this.stamina = Math.min(this.staminaMax, this.stamina + (activity === 'active' ? 8 : 18) * dt);
    }

    // Passive HP regen.
    if (performance.now() / 1000 > this._regenLockUntil && this.food > 300 && this.water > 50 && this.bleed < 0.5) {
      this.hp = Math.min(this.hpMax, this.hp + 1.2 * dt);
    }
  }
}

export class Player {
  constructor(scene, camera, input, world) {
    this.scene = scene;
    this.camera = camera;
    this.input = input;
    this.world = world;
    this.vitals = new Vitals();

    // Kinematic state.
    this.pos = new THREE.Vector3(0, 5, 0);
    this.vel = new THREE.Vector3();
    this.yaw = 0; this.pitch = 0;
    this.grounded = false;
    this.crouching = false;
    this.eyeH = 1.65;
    this.eyeHTarget = 1.65;
    this.radius = 0.35;

    // Camera juice.
    this.bobPhase = 0; this.bobOffset = new THREE.Vector3();
    this.recoilOffset = new THREE.Euler();
    this.shakeAmp = 0; this.shakeT = 0;
    this.landDip = 0;
    this.fovBase = 75; this.fovTarget = 75; this.fovCurrent = 75;
    this.ads = false;
    this._lastFallStartY = this.pos.y;

    camera.fov = this.fovBase;
    camera.updateProjectionMatrix();

    bus.on('shake', (e) => { this.shakeAmp = Math.max(this.shakeAmp, e.amp); this.shakeT = Math.max(this.shakeT, e.dur); });
    bus.on('recoil', (e) => { this.recoilOffset.x -= e.pitch; this.recoilOffset.y += e.yaw || 0; });
  }

  activity() {
    const s = Math.hypot(this.vel.x, this.vel.z);
    if (this.input.isDown('ShiftLeft') && s > 1) return 'sprint';
    if (s > 0.5) return 'active';
    return 'idle';
  }

  update(dt, collidables) {
    if (this.vitals.dead) return;

    // Mouse look.
    const [dx, dy] = this.input.consumeMouse();
    const sens = this.ads ? 0.0018 : 0.0028;
    this.yaw -= dx * sens;
    this.pitch -= dy * sens;
    this.pitch = clamp(this.pitch, -Math.PI / 2 + 0.05, Math.PI / 2 - 0.05);

    // Crouch toggle.
    if (this.input.wasPressed('ControlLeft')) this.crouching = !this.crouching;
    this.eyeHTarget = this.crouching ? 1.0 : 1.65;
    this.eyeH = expDecay(this.eyeH, this.eyeHTarget, 12, dt);

    // Movement.
    const wishDir = new THREE.Vector3();
    if (this.input.isDown('KeyW')) wishDir.z -= 1;
    if (this.input.isDown('KeyS')) wishDir.z += 1;
    if (this.input.isDown('KeyA')) wishDir.x -= 1;
    if (this.input.isDown('KeyD')) wishDir.x += 1;
    if (wishDir.lengthSq() > 0) wishDir.normalize();

    // Rotate desired direction by yaw (R_Y rotation around the +Y axis).
    // forward() uses Euler 'YXZ' so the same matrix must apply here.
    const cosY = Math.cos(this.yaw), sinY = Math.sin(this.yaw);
    const wx = wishDir.x * cosY + wishDir.z * sinY;
    const wz = -wishDir.x * sinY + wishDir.z * cosY;

    const sprint = this.input.isDown('ShiftLeft') && this.vitals.stamina > 1 && !this.crouching && wishDir.lengthSq() > 0;
    const targetSpeed = this.crouching ? 1.8 : (sprint ? 6.2 : 4.0);

    // Apply horizontal accel toward target.
    const accel = this.grounded ? 35 : 8;
    const tvx = wx * targetSpeed, tvz = wz * targetSpeed;
    this.vel.x = expDecay(this.vel.x, tvx, accel * 0.2, dt);
    this.vel.z = expDecay(this.vel.z, tvz, accel * 0.2, dt);
    // Closer step
    const ka = 1 - Math.exp(-accel * dt);
    this.vel.x = lerp(this.vel.x, tvx, ka);
    this.vel.z = lerp(this.vel.z, tvz, ka);

    // Jump.
    if (this.grounded && this.input.wasPressed('Space') && this.vitals.stamina > 8 && !this.crouching) {
      this.vel.y = 5.4;
      this.vitals.stamina -= 8;
      this._lastFallStartY = this.pos.y;
      this.grounded = false;
      audio.jump();
    }

    // Gravity.
    this.vel.y -= 19 * dt;
    if (this.vel.y < -45) this.vel.y = -45;

    // ADS toggle (held).
    this.ads = this.input.mouseDown[2];
    this.fovTarget = this.ads ? 50 : this.fovBase + (sprint ? 4 : 0);
    this.fovCurrent = expDecay(this.fovCurrent, this.fovTarget, 12, dt);
    this.camera.fov = this.fovCurrent;
    this.camera.updateProjectionMatrix();

    // Integrate position with collision.
    this._integrate(dt, collidables);

    // Ground snap.
    const groundY = this.world.sampleHeight(this.pos.x, this.pos.z);
    if (this.pos.y < groundY + 0.001) {
      if (!this.grounded) this._onLand();
      this.pos.y = groundY;
      if (this.vel.y < 0) this.vel.y = 0;
      this.grounded = true;
      this._lastFallStartY = this.pos.y;
    } else {
      this.grounded = false;
    }

    // Vitals.
    this.vitals.update(dt, this.activity(), this.world.ambientTempC());

    // Camera transform: pos + eye + bob + shake + recoil.
    this._updateCamera(dt);
  }

  _integrate(dt, collidables) {
    // Move horizontally, resolve collisions against AABB list.
    const stepX = this.vel.x * dt, stepZ = this.vel.z * dt, stepY = this.vel.y * dt;
    this.pos.x += stepX; this._resolveAxis('x', collidables);
    this.pos.z += stepZ; this._resolveAxis('z', collidables);
    this.pos.y += stepY;
    if (this.vel.y > 0) {
      // hitting ceiling -> stop upward.
      this._resolveAxis('y', collidables, true);
    }
    // Clamp to world bounds.
    const lim = 195;
    this.pos.x = clamp(this.pos.x, -lim, lim);
    this.pos.z = clamp(this.pos.z, -lim, lim);
  }

  _resolveAxis(axis, collidables, ceilingOnly = false) {
    const r = this.radius, h = this.crouching ? 1.0 : 1.8;
    // Player AABB from pos (feet).
    const min = new THREE.Vector3(this.pos.x - r, this.pos.y, this.pos.z - r);
    const max = new THREE.Vector3(this.pos.x + r, this.pos.y + h, this.pos.z + r);
    for (const obj of collidables) {
      const aabb = obj.aabb;
      if (!aabb) continue;
      if (max.x <= aabb.min.x || min.x >= aabb.max.x) continue;
      if (max.y <= aabb.min.y || min.y >= aabb.max.y) continue;
      if (max.z <= aabb.min.z || min.z >= aabb.max.z) continue;
      // Overlap on each axis.
      if (axis === 'x') {
        if (this.vel.x > 0) this.pos.x = aabb.min.x - r - 0.001;
        else                this.pos.x = aabb.max.x + r + 0.001;
        this.vel.x = 0;
      } else if (axis === 'z') {
        if (this.vel.z > 0) this.pos.z = aabb.min.z - r - 0.001;
        else                this.pos.z = aabb.max.z + r + 0.001;
        this.vel.z = 0;
      } else if (axis === 'y') {
        if (this.vel.y > 0) { this.pos.y = aabb.min.y - h - 0.001; this.vel.y = 0; }
      }
      // Recompute for next iteration.
      min.set(this.pos.x - r, this.pos.y, this.pos.z - r);
      max.set(this.pos.x + r, this.pos.y + h, this.pos.z + r);
    }
  }

  _onLand() {
    const fall = Math.max(0, this._lastFallStartY - this.pos.y);
    this.landDip = clamp(fall / 8, 0, 0.3);
    if (fall > 4) {
      const dmg = (fall - 4) * 6;
      this.vitals.damage(dmg, 'fell');
      bus.emit('shake', { amp: 0.1, dur: 0.3 });
    }
  }

  _updateCamera(dt) {
    // Head bob.
    const speed = Math.hypot(this.vel.x, this.vel.z);
    const moving = this.grounded && speed > 0.2;
    const targetAmp = moving ? (this.crouching ? 0.02 : (speed > 5 ? 0.08 : 0.04)) : 0;
    const freq = speed > 5 ? 11 : 7;
    this.bobPhase += freq * dt;
    const desired = new THREE.Vector3(Math.cos(this.bobPhase * 0.5) * targetAmp * 0.5, Math.sin(this.bobPhase) * targetAmp, 0);
    this.bobOffset.lerp(desired, 1 - Math.exp(-12 * dt));

    // Land dip recover.
    this.landDip = lerp(this.landDip, 0, 1 - Math.exp(-8 * dt));

    // Shake.
    let shakeX = 0, shakeY = 0;
    if (this.shakeT > 0) {
      this.shakeT -= dt;
      const k = Math.max(0, this.shakeT);
      shakeX = (Math.random() - 0.5) * this.shakeAmp * k;
      shakeY = (Math.random() - 0.5) * this.shakeAmp * k;
      if (this.shakeT <= 0) this.shakeAmp = 0;
    }

    // Recoil recover.
    this.recoilOffset.x *= Math.exp(-14 * dt);
    this.recoilOffset.y *= Math.exp(-14 * dt);

    // Compose final camera transform.
    this.camera.position.set(
      this.pos.x + this.bobOffset.x + shakeX,
      this.pos.y + this.eyeH + this.bobOffset.y - this.landDip + shakeY,
      this.pos.z + this.bobOffset.z
    );
    this.camera.rotation.set(this.pitch + this.recoilOffset.x, this.yaw + this.recoilOffset.y, 0, 'YXZ');
  }

  forward() {
    const f = new THREE.Vector3(0, 0, -1);
    f.applyEuler(new THREE.Euler(this.pitch, this.yaw, 0, 'YXZ'));
    return f;
  }
}
