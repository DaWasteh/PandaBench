/** Smooth follow camera, clamped to world bounds, with shake. */

export class Camera {
  constructor() {
    this.x = 0; this.y = 0;
    this.bounds = { w: 0, h: 0 };
    this.view = { w: 640, h: 360 };
    this.shakeMag = 0;
    this.shakeT = 0;
    this.ox = 0; this.oy = 0;
  }

  setBounds(w, h) { this.bounds.w = w; this.bounds.h = h; }

  clampPoint(x, y) {
    const maxX = Math.max(0, this.bounds.w - this.view.w);
    const maxY = Math.max(0, this.bounds.h - this.view.h);
    return { x: Math.max(0, Math.min(maxX, x)), y: Math.max(0, Math.min(maxY, y)) };
  }

  follow(tx, ty, dt, snap) {
    const desired = this.clampPoint(tx - this.view.w / 2, ty - this.view.h / 2);
    if (snap) { this.x = desired.x; this.y = desired.y; }
    else {
      const k = 1 - Math.pow(0.0015, dt);
      this.x += (desired.x - this.x) * k;
      this.y += (desired.y - this.y) * k;
    }
  }

  snapTo(tx, ty) { this.follow(tx, ty, 0, true); }

  shake(mag) { this.shakeMag = Math.min(14, this.shakeMag + mag); }

  update(dt) {
    if (this.shakeMag > 0.05) {
      this.shakeT += dt;
      const m = this.shakeMag;
      this.ox = (Math.random() * 2 - 1) * m;
      this.oy = (Math.random() * 2 - 1) * m;
      this.shakeMag *= Math.pow(0.0025, dt);
    } else {
      this.shakeMag = 0; this.ox = 0; this.oy = 0;
    }
  }
}