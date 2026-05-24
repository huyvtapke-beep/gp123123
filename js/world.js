// world.js — terrain, sky, day-night, ambient creatures.
import * as THREE from 'three';
import { fbm2d, rng, clamp, lerp, randRange } from './utils.js';

export class World {
  constructor(scene, seed = 1337) {
    this.scene = scene;
    this.seed = seed;
    this.size = 200;          // world half-extent in meters
    this.tileResolution = 200; // height samples per side
    this.heightFn = fbm2d(seed, 5, 2.0, 0.5);

    // 0..1 time of day. 0 = midnight, 0.25 = sunrise, 0.5 = noon, 0.75 = sunset.
    this.timeOfDay = 0.28;
    this.daySpeed = 1 / 360;  // 1 day = 360s of real time

    this._buildSky();
    this._buildSun();
    this._buildTerrain();
    this._buildWater();
    this._buildFog();
  }

  // ------------------------------ SKY -----------------------------
  _buildSky() {
    const geo = new THREE.SphereGeometry(800, 32, 16);
    const mat = new THREE.ShaderMaterial({
      side: THREE.BackSide,
      uniforms: {
        topColor:    { value: new THREE.Color(0x1a3a7a) },
        bottomColor: { value: new THREE.Color(0x88aacc) },
        offset:      { value: 33 },
        exponent:    { value: 0.6 }
      },
      vertexShader: `
        varying vec3 vWorldPos;
        void main() {
          vec4 wp = modelMatrix * vec4(position, 1.0);
          vWorldPos = wp.xyz;
          gl_Position = projectionMatrix * viewMatrix * wp;
        }`,
      fragmentShader: `
        uniform vec3 topColor; uniform vec3 bottomColor;
        uniform float offset; uniform float exponent;
        varying vec3 vWorldPos;
        void main() {
          float h = normalize(vWorldPos + vec3(0.0, offset, 0.0)).y;
          gl_FragColor = vec4(mix(bottomColor, topColor, max(pow(max(h, 0.0), exponent), 0.0)), 1.0);
        }`
    });
    this.sky = new THREE.Mesh(geo, mat);
    this.scene.add(this.sky);
  }

  // ------------------------------ SUN -----------------------------
  _buildSun() {
    this.hemi = new THREE.HemisphereLight(0x99bbff, 0x224422, 0.5);
    this.scene.add(this.hemi);

    this.sun = new THREE.DirectionalLight(0xfff0d8, 1.0);
    this.sun.castShadow = true;
    this.sun.shadow.mapSize.set(1024, 1024);
    this.sun.shadow.camera.near = 0.5;
    this.sun.shadow.camera.far = 200;
    const s = 60;
    this.sun.shadow.camera.left = -s;
    this.sun.shadow.camera.right = s;
    this.sun.shadow.camera.top = s;
    this.sun.shadow.camera.bottom = -s;
    this.sun.shadow.bias = -0.0005;
    this.scene.add(this.sun);
    this.sun.target = new THREE.Object3D();
    this.scene.add(this.sun.target);

    // Moon (less intense)
    this.moon = new THREE.DirectionalLight(0x9eb6e0, 0.0);
    this.scene.add(this.moon);
    this.moon.target = new THREE.Object3D(); this.scene.add(this.moon.target);
  }

  // ------------------------------ TERRAIN -----------------------------
  _buildTerrain() {
    const N = this.tileResolution;
    const geo = new THREE.PlaneGeometry(this.size * 2, this.size * 2, N - 1, N - 1);
    geo.rotateX(-Math.PI / 2);

    const pos = geo.attributes.position;
    const colors = new Float32Array(pos.count * 3);
    for (let i = 0; i < pos.count; i++) {
      const x = pos.getX(i), z = pos.getZ(i);
      const h = this.sampleHeight(x, z);
      pos.setY(i, h);

      // Vertex color by elevation + slope.
      let r, g, b;
      if (h < -1.5)      { r = 0.5; g = 0.45; b = 0.25; }      // beach sand
      else if (h < 2.0)  { r = 0.18; g = 0.35; b = 0.10; }     // grass
      else if (h < 6.0)  { r = 0.22; g = 0.32; b = 0.13; }     // upland grass
      else if (h < 10.0) { r = 0.45; g = 0.4; b = 0.34; }      // rocky
      else               { r = 0.85; g = 0.86; b = 0.9; }      // snow
      const j = i * 3;
      colors[j] = r; colors[j + 1] = g; colors[j + 2] = b;
    }
    geo.setAttribute('color', new THREE.BufferAttribute(colors, 3));
    geo.computeVertexNormals();

    const mat = new THREE.MeshStandardMaterial({
      vertexColors: true,
      roughness: 0.95,
      metalness: 0.0,
      flatShading: false,
    });
    this.terrain = new THREE.Mesh(geo, mat);
    this.terrain.receiveShadow = true;
    this.scene.add(this.terrain);
  }

  _buildWater() {
    const geo = new THREE.PlaneGeometry(this.size * 2, this.size * 2);
    geo.rotateX(-Math.PI / 2);
    const mat = new THREE.MeshStandardMaterial({
      color: 0x1f4a78, transparent: true, opacity: 0.7, roughness: 0.2, metalness: 0.1,
    });
    this.water = new THREE.Mesh(geo, mat);
    this.water.position.y = -1.5;
    this.water.receiveShadow = true;
    this.scene.add(this.water);
  }

  _buildFog() {
    this.scene.fog = new THREE.Fog(0xbfd1e5, 60, 250);
  }

  // ----------------- public: query height at world XZ -----------------
  sampleHeight(x, z) {
    // Multi-octave terrain with a flatter beach near edges.
    const nx = x / 80, nz = z / 80;
    const n = this.heightFn(nx, nz);
    const r = Math.sqrt(x * x + z * z);
    const islandFalloff = clamp(1.0 - (r - 120) / 80, 0.0, 1.0);
    const h = n * 14 * islandFalloff - 2;
    return h;
  }

  isInWater(x, z) {
    return this.sampleHeight(x, z) < -1.5;
  }

  // ---------------- update: day/night, fog, sun position ---------------
  update(dt, playerPos) {
    this.timeOfDay = (this.timeOfDay + this.daySpeed * dt) % 1;

    // Sun angle: rises in the east (+x), sets in the west (-x).
    const sunAngle = this.timeOfDay * Math.PI * 2 - Math.PI / 2;
    const sunDir = new THREE.Vector3(Math.cos(sunAngle), Math.sin(sunAngle), 0.3).normalize();
    const sunHigh = Math.max(0, sunDir.y);

    // Position sun to cast over player.
    if (playerPos) {
      this.sun.position.copy(playerPos).add(sunDir.clone().multiplyScalar(80));
      this.sun.target.position.copy(playerPos);
      this.moon.position.copy(playerPos).sub(sunDir.clone().multiplyScalar(80));
      this.moon.target.position.copy(playerPos);
    }

    // Intensity curves.
    this.sun.intensity = lerp(0.0, 1.2, clamp(sunHigh * 2, 0, 1));
    this.moon.intensity = lerp(0.35, 0.0, clamp(sunHigh * 2, 0, 1));
    this.hemi.intensity = lerp(0.15, 0.55, sunHigh);

    // Sky gradient.
    const day = sunHigh;
    const dawn = clamp(1 - Math.abs(this.timeOfDay - 0.25) * 8, 0, 1);
    const dusk = clamp(1 - Math.abs(this.timeOfDay - 0.75) * 8, 0, 1);
    const topC = new THREE.Color().lerpColors(
      new THREE.Color(0x05060f),
      new THREE.Color(0x6a8fd0),
      day);
    const botC = new THREE.Color().lerpColors(
      new THREE.Color(0x101424),
      new THREE.Color(0xc9deef),
      day);
    // Mix in warm orange at dawn/dusk
    const warm = new THREE.Color(0xff8044);
    botC.lerp(warm, Math.max(dawn, dusk) * 0.55);
    this.sky.material.uniforms.topColor.value.copy(topC);
    this.sky.material.uniforms.bottomColor.value.copy(botC);

    // Fog: tighter at night.
    if (this.scene.fog) {
      this.scene.fog.color.copy(botC).multiplyScalar(0.85);
      this.scene.fog.far = lerp(80, 260, day);
      this.scene.fog.near = lerp(20, 60, day);
    }

    // Sun colour shifts warm at dawn/dusk.
    this.sun.color.setHex(0xfff0d8).lerp(new THREE.Color(0xff8855), Math.max(dawn, dusk));
  }

  formatClock() {
    const hours = (this.timeOfDay * 24) % 24;
    const h = Math.floor(hours);
    const m = Math.floor((hours - h) * 60);
    return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}`;
  }

  isNight() { return this.timeOfDay < 0.22 || this.timeOfDay > 0.78; }

  ambientTempC() {
    // Cooler at night, warmer at noon.
    const hours = this.timeOfDay * 24;
    return lerp(8, 24, clamp((Math.sin((hours - 6) / 24 * Math.PI * 2) + 1) * 0.5, 0, 1));
  }
}
