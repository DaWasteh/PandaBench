/** Tiny helpers for authoring crisp pixel sprites from character maps. */

const whiteCache = new WeakMap();

export function makeCanvas(w, h) {
  const c = document.createElement('canvas');
  c.width = Math.max(1, w | 0);
  c.height = Math.max(1, h | 0);
  const x = c.getContext('2d');
  x.imageSmoothingEnabled = false;
  return { canvas: c, ctx: x };
}

export function fromMap(rows, palette, scale) {
  const s = scale || 1;
  const h = rows.length;
  const w = rows.reduce((m, r) => Math.max(m, r.length), 0);
  const { canvas, ctx } = makeCanvas(w * s, h * s);
  for (let y = 0; y < h; y++) {
    const row = rows[y];
    for (let x = 0; x < row.length; x++) {
      const ch = row[x];
      if (ch === '.' || ch === ' ') continue;
      const color = palette[ch];
      if (!color) continue;
      ctx.fillStyle = color;
      ctx.fillRect(x * s, y * s, s, s);
    }
  }
  return canvas;
}

export function mirror(canvas) {
  const { canvas: out, ctx } = makeCanvas(canvas.width, canvas.height);
  ctx.translate(canvas.width, 0);
  ctx.scale(-1, 1);
  ctx.imageSmoothingEnabled = false;
  ctx.drawImage(canvas, 0, 0);
  return out;
}

/** Cached pure-white silhouette used for hit flashes. */
export function whiteVersion(canvas) {
  let cached = whiteCache.get(canvas);
  if (cached) return cached;
  const { canvas: out, ctx } = makeCanvas(canvas.width, canvas.height);
  ctx.drawImage(canvas, 0, 0);
  ctx.globalCompositeOperation = 'source-atop';
  ctx.fillStyle = '#ffffff';
  ctx.fillRect(0, 0, out.width, out.height);
  whiteCache.set(canvas, out);
  return out;
}

export function scaled(canvas, factor) {
  const { canvas: out, ctx } = makeCanvas(canvas.width * factor, canvas.height * factor);
  ctx.imageSmoothingEnabled = false;
  ctx.drawImage(canvas, 0, 0, out.width, out.height);
  return out;
}