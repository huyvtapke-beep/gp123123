// input.js — keyboard + mouse + pointer lock.

export class Input {
  constructor(canvas) {
    this.canvas = canvas;
    this.keys = new Set();
    this.pressed = new Set();   // edge-trigger this frame
    this.mouseDX = 0; this.mouseDY = 0;
    this.mouseDown = [false, false, false];
    this.mousePressed = [false, false, false];
    this.locked = false;
    this.scroll = 0;

    addEventListener('keydown', e => {
      const k = e.code;
      if (!this.keys.has(k)) this.pressed.add(k);
      this.keys.add(k);
      if (k === 'Tab') e.preventDefault();
    });
    addEventListener('keyup', e => this.keys.delete(e.code));

    canvas.addEventListener('mousedown', e => {
      this.mouseDown[e.button] = true;
      this.mousePressed[e.button] = true;
      if (!this.locked) canvas.requestPointerLock();
    });
    addEventListener('mouseup', e => this.mouseDown[e.button] = false);
    addEventListener('mousemove', e => {
      if (this.locked) { this.mouseDX += e.movementX; this.mouseDY += e.movementY; }
    });
    addEventListener('wheel', e => { this.scroll += Math.sign(e.deltaY); });
    document.addEventListener('pointerlockchange', () => {
      this.locked = document.pointerLockElement === canvas;
    });
    document.addEventListener('contextmenu', e => e.preventDefault());
  }
  requestLock() { this.canvas.requestPointerLock(); }
  isDown(code) { return this.keys.has(code); }
  wasPressed(code) { return this.pressed.has(code); }
  consumeMouse() { const dx = this.mouseDX, dy = this.mouseDY; this.mouseDX = 0; this.mouseDY = 0; return [dx, dy]; }
  consumeScroll() { const s = this.scroll; this.scroll = 0; return s; }
  endFrame() {
    this.pressed.clear();
    this.mousePressed = [false, false, false];
  }
}
