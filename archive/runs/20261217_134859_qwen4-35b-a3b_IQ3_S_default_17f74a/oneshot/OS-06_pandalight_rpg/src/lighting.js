/** Cheap radial-light darkness mask rendered at half resolution. */

export class Lighting {
  constructor() {
    this.canvas = document.createElement('canvas');
    this.ctx = this.canvas.getContext('2d');
    this.scale = 0.5;
    this.lights = [];
    this.ambient = 'rgba(6,9,16,0.9)';
  }

  setAmbient(color) { this.ambient = color; }

  addLight(sx, sy, radius, intensity, color) {
    this.lights.push({ sx, sy, radius, intensity, color });
  }

  begin(width, height) {
    const w = Math.max(2, Math.ceil(width * this.scale));
    const h = Math.max(2, Math.ceil(height * this.scale));
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
    }
    this.lights.length = 0;
    return { w, h };
  }

  composite(ctx, width, height) {
    const { w, h } = this.begin(width, height);
    const x = this.ctx;
    x.setTransform(1, 0, 0, 1, 0, 0);
    x.globalCompositeOperation = 'source-over';
    x.clearRect(0, 0, w, h);
    x.fillStyle = this.ambient;
    x.fillRect(0, 0, w, h);
    x.globalCompositeOperation = 'destination-out';
    for (const l of this.lights) {
      const r = Math.max(2, l.radius * this.scale);
      const sx = l.sx * this.scale;
      const sy = l.sy * this.scale;
      if (sx + r < 0 || sy + r < 0 || sx - r > w || sy - r > h) continue;
      const g = x.createRadialGradient(sx, sy, 0, sx, sy, r);
      g.addColorStop(0, `rgba(0,0,0,${Math.min(1, l.intensity)})`);
      g.addColorStop(0.55, `rgba(0,0,0,${Math.min(1, l.intensity) * 0.55})`);
      g.addColorStop(1, 'rgba(0,0,0,0)');
      x.fillStyle = g;
      x.beginPath();
      x.arc(sx, sy, r, 0, Math.PI * 2);
      x.fill();
    }
    x.globalCompositeOperation = 'source-over';
    ctx.imageSmoothingEnabled = true;
    ctx.drawImage(this.canvas, 0, 0, width, height);
    ctx.imageSmoothingEnabled = false;
  }
}

/** Additive coloured glow (used after the darkness mask so magic stays bright). */
export function drawGlow(ctx, x, y, radius, color, alpha) {
  const g = ctx.createRadialGradient(x, y, 0, x, y, radius);
  const c = color || '#ffb457';
  g.addColorStop(0, hexToRgba(c, alpha == null ? 0.55 : alpha));
  g.addColorStop(0.45, hexToRgba(c, (alpha == null ? 0.55 : alpha) * 0.35));
  g.addColorStop(1, hexToRgba(c, 0));
  ctx.fillStyle = g;
  ctx.beginPath();
  ctx.arc(x, y, radius, 0, Math.PI * 2);
  ctx.fill();
}

export function hexToRgba(hex, alpha) {
  let h = hex.replace('#', '');
  if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
  const r = parseInt(h.slice(0, 2), 16);
  const g = parseInt(h.slice(2, 4), 16);
  const b = parseInt(h.slice(4, 6), 16);
  return `rgba(${r},${g},${b},${alpha})`;
}