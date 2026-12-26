import { calm } from './core.js';

const PHOTO = 1, VIDEO = 2, FILE = 60, USED = 64;
export const bits = { photo: 1, video: 2, audio: 4, document: 8, archive: 16, other: 32 };

const colors = el => {
  const css = getComputedStyle(el);
  return Object.fromEntries(['photo', 'video', 'file', 'use', 'read', 'part', 'unread', 'skipped', 'bad', 'head'].map(k => [k, css.getPropertyValue(`--map-${k}`).trim()]));
};

/** Fits n equal square cells into a box, in whole device pixels. */
function fit(n, width, height) {
  let pitch = Math.max(2, Math.ceil(Math.sqrt((width * height) / n)));
  while (pitch > 2 && Math.ceil(n / Math.floor(width / pitch)) * pitch > height) pitch--;
  const columns = Math.max(1, Math.floor(width / pitch));
  return { pitch, columns, gap: pitch >= 7 ? Math.round(pitch * .2) : pitch >= 4 ? 1 : 0, x: Math.floor((width - columns * pitch) / 2) };
}

export class SurfaceMap {
  constructor(canvas, cells, { onhover, onregion, onfit }) {
    Object.assign(this, { canvas, cells, onhover, onregion, onfit, data: new Uint8Array(cells * 2), heat: new Float32Array(cells), focus: 0, region: null, head: -1, running: false, first: true });
    this.pen = canvas.getContext('2d');
    this.watch = new ResizeObserver(() => { this.measure(); this.draw(); });
    this.watch.observe(canvas);
    canvas.addEventListener('pointerdown', e => { if (e.button) return; canvas.setPointerCapture(e.pointerId); this.drag = this.at(e); });
    canvas.addEventListener('pointermove', e => {
      const i = this.at(e);
      if (this.drag != null && i != null && i !== this.drag) { this.moved = true; this.region = [Math.min(i, this.drag), Math.max(i, this.drag)]; this.draw(); }
      this.onhover(i, e);
    });
    canvas.addEventListener('pointerup', e => {
      const i = this.at(e);
      if (this.drag != null && i != null) {
        if (!this.moved) this.region = this.region ? null : [i, i];
        this.onregion(this.region);
        this.draw();
      }
      this.drag = null;
      this.moved = false;
    });
    canvas.addEventListener('pointerleave', () => this.onhover(null));
    this.restyle();
  }

  restyle() { this.color = colors(this.canvas); this.draw(); }

  measure() {
    const ratio = devicePixelRatio;
    const w = Math.round(this.canvas.clientWidth * ratio), hgt = Math.round(this.canvas.clientHeight * ratio);
    if (!w || !hgt) return;
    if (this.canvas.width !== w || this.canvas.height !== hgt) { this.canvas.width = w; this.canvas.height = hgt; }
    this.grid = fit(this.cells, w, hgt);
    this.onfit((hgt - Math.ceil(this.cells / this.grid.columns) * this.grid.pitch) / ratio);
  }

  at(e) {
    if (!this.grid) return null;
    const box = this.canvas.getBoundingClientRect();
    const x = (e.clientX - box.left) * devicePixelRatio - this.grid.x, y = (e.clientY - box.top) * devicePixelRatio;
    const column = Math.floor(x / this.grid.pitch), row = Math.floor(y / this.grid.pitch);
    const i = row * this.grid.columns + column;
    return column < 0 || column >= this.grid.columns || row < 0 || i >= this.cells ? null : i;
  }

  update(data, head, running) {
    if (data) {
      if (!this.first && !calm.matches) for (let i = 0; i < this.cells; i++) if (data[i * 2] >= 2 && this.data[i * 2] < 2) this.heat[i] = 1;
      this.first = false;
      this.data = data;
    }
    this.head = running ? head : -1;
    this.running = running;
    this.draw();
  }

  colorOf(i) {
    const state = this.data[i * 2], content = this.data[i * 2 + 1], c = this.color;
    if (state === 4) return c.bad;
    if (state === 3) return c.skipped;
    const shown = this.focus ? content & this.focus : content;
    if (shown & PHOTO) return c.photo;
    if (shown & VIDEO) return c.video;
    if (shown & FILE) return c.file;
    if (content & USED && !this.focus) return c.use;
    return state === 2 ? c.read : state === 1 ? c.part : c.unread;
  }

  draw() {
    cancelAnimationFrame(this.frame);
    this.frame = requestAnimationFrame(now => this.paint(now));
  }

  paint(now) {
    if (!this.grid) this.measure();
    if (!this.grid) return;
    const { pen, grid: { pitch, columns, gap, x: left } } = this;
    const side = pitch - gap;
    pen.clearRect(0, 0, this.canvas.width, this.canvas.height);
    const groups = new Map();
    for (let i = 0; i < this.cells; i++) {
      const color = this.colorOf(i);
      const list = groups.get(color);
      if (list) list.push(i); else groups.set(color, [i]);
    }
    const box = i => pen.fillRect(left + (i % columns) * pitch, Math.floor(i / columns) * pitch, side, side);
    for (const [color, list] of groups) { pen.fillStyle = color; list.forEach(box); }

    let warm = false;
    const fade = Math.min(.1, (now - (this.last ?? now)) / 700);
    this.last = now;
    pen.fillStyle = this.color.head;
    for (let i = 0; i < this.cells; i++) {
      if (this.heat[i] <= 0) continue;
      pen.globalAlpha = this.heat[i] * .75;
      box(i);
      this.heat[i] -= fade;
      warm = true;
    }
    pen.globalAlpha = 1;
    if (this.head >= 0) {
      pen.fillStyle = this.color.head;
      const x = left + (this.head % columns) * pitch, y = Math.floor(this.head / columns) * pitch, grow = Math.max(1, gap);
      pen.fillRect(x - grow, y - grow, side + grow * 2, side + grow * 2);
    }
    if (this.region) {
      pen.globalAlpha = .72;
      pen.fillStyle = getComputedStyle(this.canvas).getPropertyValue('--night');
      const [from, to] = this.region;
      for (let i = 0; i < this.cells; i++) if (i < from || i > to) pen.fillRect(left + (i % columns) * pitch, Math.floor(i / columns) * pitch, pitch, pitch);
      pen.globalAlpha = 1;
    }
    if (warm) this.draw();
    else this.last = null;
  }

  destroy() { this.watch.disconnect(); cancelAnimationFrame(this.frame); }
}

export function drawPlace(canvas, extents, length) {
  const ratio = devicePixelRatio, cells = 330;
  canvas.width = Math.round(canvas.clientWidth * ratio);
  canvas.height = Math.round(canvas.clientHeight * ratio);
  const { pitch, columns, gap, x } = fit(cells, canvas.width, canvas.height);
  const color = colors(canvas), pen = canvas.getContext('2d'), lit = new Set();
  for (const [at, size] of extents) for (let c = Math.floor(at / length * cells); c <= Math.min(cells - 1, Math.floor((at + size - 1) / length * cells)); c++) lit.add(c);
  for (let i = 0; i < cells; i++) {
    pen.fillStyle = lit.has(i) ? color.photo : color.read;
    pen.fillRect(x + (i % columns) * pitch, Math.floor(i / columns) * pitch, pitch - gap, pitch - gap);
  }
}
