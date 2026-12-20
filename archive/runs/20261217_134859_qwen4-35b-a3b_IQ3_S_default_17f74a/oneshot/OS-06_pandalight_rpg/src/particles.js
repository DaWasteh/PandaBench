/** Particles, shockwave rings and floating combat text with hard caps. */
import { MAX_PARTICLES, MAX_TEXTS } from './config.js';

export class FX {
  constructor() {
    this.p = [];
    this.texts = [];
    this.max = MAX_PARTICLES;
  }

  clear() { this.p.length = 0; this.texts.length = 0; }

  spawn(o) {
    if (this.p.length >= this.max) this.p.shift();
    this.p.push({
      x: o.x, y: o.y,
      vx: o.vx || 0, vy: o.vy || 0,
      life: o.life, maxLife: o.life,
      size: o.size || 2,
      color: o.color || '#ffffff',
      glow: !!o.glow,
      drag: o.drag == null ? 2.6 : o.drag,
      gravity: o.gravity || 0,
      shape: o.shape || 'rect',     // rect | circle | spark | ring | smoke
      grow: o.grow || 0,
      spin: o.spin || 0,
      rot: 0,
      fade: o.fade == null ? 1 : o.fade,
    });
  }

  burst(x, y, count, opts) {
    for (let i = 0; i < count; i++) {
      const a = opts.angle == null ? Math.random() * Math.PI * 2 : opts.angle + (Math.random() - 0.5) * (opts.spread || Math.PI * 2);
      const sp = opts.speed == null ? 60 : opts.speed * (0.5 + Math.random());
      this.spawn({
        x, y,
        vx: Math.cos(a) * sp, vy: Math.sin(a) * sp,
        life: (opts.life || 0.5) * (0.6 + Math.random() * 0.7),
        size: opts.size || 2,
        color: Array.isArray(opts.color) ? opts.color[(Math.random() * opts.color.length) | 0] : (opts.color || '#fff'),
        glow: opts.glow, gravity: opts.gravity, drag: opts.drag,
        shape: opts.shape || 'rect', grow: opts.grow,
      });
    }
  }

  blood(x, y, angle, amount) {
    this.burst(x, y, amount || 10, {
      angle, spread: 1.4, speed: 110, life: 0.45, size: 2.5,
      color: ['#8e1f2c', '#b32b3a', '#5c121c'], gravity: 220, drag: 3.4,
    });
  }

  sparks(x, y, angle, color) {
    this.burst(x, y, 10, { angle, spread: 1.8, speed: 170, life: 0.32, size: 2, color: color || ['#ffd36e', '#ff8a2b'], glow: true, drag: 4 });
  }

  embers(x, y, count) {
    this.burst(x, y, count || 6, { speed: 26, life: 1.1, size: 2, color: ['#ff9c3a', '#ffd36e', '#ff5f2e'], glow: true, gravity: -18, drag: 1.2 });
  }

  dust(x, y, count) {
    this.burst(x, y, count || 5, { speed: 34, life: 0.6, size: 3, color: ['#6a6a72', '#4a4a52'], shape: 'smoke', drag: 3 });
  }

  magic(x, y, color, count) {
    this.burst(x, y, count || 12, { speed: 90, life: 0.55, size: 3, color: color || ['#71c8ff', '#b98bff'], glow: true, drag: 2.2 });
  }

  debris(x, y, count, color) {
    this.burst(x, y, count || 8, { speed: 130, life: 0.7, size: 3, color: color || ['#6b6f7a', '#43474f'], gravity: 300, drag: 2 });
  }

  ring(x, y, radius, color, life) {
    this.spawn({ x, y, life: life || 0.35, size: radius, color, glow: true, shape: 'ring', grow: radius * 3.2, drag: 0 });
  }

  slash(x, y, angle, radius, color) {
    this.spawn({ x, y, life: 0.18, size: radius, color: color || '#fff2c8', glow: true, shape: 'arc', rot: angle, drag: 0 });
  }

  text(x, y, str, color, scale) {
    if (this.texts.length >= MAX_TEXTS) this.texts.shift();
    this.texts.push({ x, y, str, color: color || '#ffffff', scale: scale || 1, life: 0.95, maxLife: 0.95, vy: -34 });
  }

  update(dt) {
    const p = this.p;
    for (let i = p.length - 1; i >= 0; i--) {
      const q = p[i];
      q.life -= dt;
      if (q.life <= 0) { p.splice(i, 1); continue; }
      const damp = Math.exp(-q.drag * dt);
      q.vx *= damp; q.vy *= damp;
      q.vy += q.gravity * dt;
      q.x += q.vx * dt; q.y += q.vy * dt;
      q.rot += q.spin * dt;
      if (q.grow) q.size += q.grow * dt;
    }
    const t = this.texts;
    for (let i = t.length - 1; i >= 0; i--) {
      const q = t[i];
      q.life -= dt;
      if (q.life <= 0) { t.splice(i, 1); continue; }
      q.y += q.vy * dt;
      q.vy *= Math.exp(-2.2 * dt);
    }
  }

  draw(ctx, glowPass) {
    ctx.save();
    for (let i = 0; i < this.p.length; i++) {
      const q = this.p[i];
      if (!!q.glow !== glowPass) continue;
      const a = Math.max(0, Math.min(1, q.life / q.maxLife));
      ctx.globalAlpha = a * (q.fade == null ? 1 : q.fade);
      if (glowPass) ctx.globalCompositeOperation = 'lighter';
      ctx.fillStyle = q.color;
      if (q.shape === 'ring') {
        ctx.strokeStyle = q.color;
        ctx.lineWidth = Math.max(1, q.size * 0.18);
        ctx.beginPath();
        ctx.arc(q.x, q.y, q.size, 0, Math.PI * 2);
        ctx.stroke();
      } else if (q.shape === 'arc') {
        ctx.strokeStyle = q.color;
        ctx.lineWidth = 3;
        ctx.beginPath();
        ctx.arc(q.x, q.y, q.size, q.rot - 0.9, q.rot + 0.9);
        ctx.stroke();
      } else if (q.shape === 'circle' || q.shape === 'smoke') {
        ctx.beginPath();
        ctx.arc(q.x, q.y, q.size, 0, Math.PI * 2);
        ctx.fill();
      } else {
        const s = q.size;
        ctx.fillRect(Math.round(q.x - s / 2), Math.round(q.y - s / 2), Math.max(1, Math.round(s)), Math.max(1, Math.round(s)));
      }
    }
    ctx.restore();
  }

  drawTexts(ctx) {
    ctx.save();
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    for (const q of this.texts) {
      const a = Math.max(0, Math.min(1, q.life / q.maxLife));
      const size = 11 * q.scale;
      ctx.globalAlpha = a;
      ctx.font = `bold ${size}px "Courier New", monospace`;
      ctx.lineWidth = 3;
      ctx.strokeStyle = 'rgba(0,0,0,0.85)';
      ctx.strokeText(q.str, q.x, q.y);
      ctx.fillStyle = q.color;
      ctx.fillText(q.str, q.x, q.y);
    }
    ctx.restore();
  }
}