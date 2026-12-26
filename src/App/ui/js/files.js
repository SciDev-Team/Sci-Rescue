import { app, ask, clock, day, h, size, t } from './core.js';
import { icon } from './icons.js';

const PAGE = 120, GAP = 10, ROW = 40;
const frames = new Map();
const queue = [];
let filming = false;

/** A still from a lost video, taken by playing it from the drive. One at a time, to stay easy on the disk. */
function still(id, done) {
  if (frames.has(id)) return done(frames.get(id));
  queue.push({ id, done });
  film();
}

async function film() {
  if (filming) return;
  filming = true;
  while (queue.length) {
    const { id, done } = queue.pop();
    if (!done.wanted?.() && done.wanted) continue;
    if (!frames.has(id)) frames.set(id, await shoot(id));
    done(frames.get(id));
  }
  filming = false;
}

function shoot(id) {
  return new Promise(resolve => {
    const v = h('video', { muted: true, preload: 'auto', src: `/file/${id}` });
    const end = url => { clearTimeout(limit); v.removeAttribute('src'); v.load(); resolve(url); };
    const limit = setTimeout(() => end(null), 7000);
    v.onerror = () => end(null);
    v.onloadedmetadata = () => { if (!v.videoWidth) end(null); else v.currentTime = Math.min(8, (v.duration || 0) * .12); };
    v.onseeked = () => {
      const c = h('canvas', { width: 384, height: Math.round(384 * v.videoHeight / v.videoWidth) });
      c.getContext('2d').drawImage(v, 0, 0, c.width, c.height);
      c.toBlob(b => end(b && URL.createObjectURL(b)), 'image/jpeg', .85);
    };
  });
}

export function picture(file, pixels, live, small) {
  const type = file.type.toLowerCase();
  const holder = h('span.pic', { 'data-type': type }, h('span.pic__glyph', null, icon(type), h('span', null, file.ext || '')));
  if (file.condition === 'Damaged' && file.origin !== 'Content') return holder;
  if (type === 'photo') {
    const img = h('img', { alt: '', draggable: false, decoding: 'async', src: `/thumb/${file.id}/${pixels}` });
    img.onload = () => holder.classList.add('pic--ready');
    let tries = 0;
    img.onerror = () => {
      if (live || ++tries > 200) return img.remove();
      setTimeout(() => { if (holder.isConnected) img.src = `/thumb/${file.id}/${pixels}?${tries}`; }, 4000);
    };
    holder.append(img);
  } else if (type === 'video' && live && !small) {
    const put = url => { if (url && holder.isConnected) { holder.append(h('img', { src: url, alt: '', draggable: false })); holder.classList.add('pic--ready'); } };
    put.wanted = () => holder.isConnected;
    setTimeout(() => holder.isConnected && still(file.id, put), 250);
  }
  return holder;
}

export const conditionKey = c => c.toLowerCase();

export class FileView {
  constructor(host, { onfocus, onchange, onopen }) {
    Object.assign(this, { host, onfocus, onchange, onopen, count: 0, pages: new Map(), loading: new Set(), shown: new Map(), focus: -1, anchor: -1, mode: app.settings.view, tile: app.settings.tile, live: true, token: 0 });
    this.space = h('div.files__space');
    host.append(this.space);
    host.addEventListener('scroll', () => this.draw(), { passive: true });
    host.addEventListener('keydown', e => this.key(e));
    host.addEventListener('focus', () => { if (this.focus < 0 && this.count && host.matches(':focus-visible')) this.go(0); });
    this.watch = new ResizeObserver(() => this.layout());
    this.watch.observe(host);
  }

  setMode(mode, tile) {
    this.mode = mode;
    this.tile = tile;
    const keep = this.focus >= 0 ? this.focus : this.firstVisible();
    this.layout();
    this.reveal(keep);
  }

  setCount(count, reset) {
    this.count = count;
    this.pages.clear();
    this.loading.clear();
    this.token++;
    if (reset) { this.focus = this.anchor = -1; this.host.scrollTop = 0; }
    this.layout(true);
  }

  refresh() {
    this.pages.clear();
    this.loading.clear();
    this.token++;
    this.draw(true);
  }

  layout(soft) {
    const width = this.host.clientWidth - 20;
    if (width <= 0) return;
    this.host.dataset.mode = this.mode;
    if (this.mode === 'grid') {
      this.columns = Math.max(1, Math.floor((width + GAP) / (this.tile + GAP)));
      this.wide = (width - GAP * (this.columns - 1)) / this.columns;
      this.tall = Math.round(this.wide * .78) + 46;
    } else {
      this.columns = 1;
      this.wide = width;
      this.tall = ROW - GAP;
    }
    this.space.style.height = `${Math.ceil(this.count / this.columns) * (this.tall + GAP) + 20}px`;
    if (!soft) this.clear();
    this.draw(soft);
  }

  clear() { for (const el of this.shown.values()) el.remove(); this.shown.clear(); }

  firstVisible() { return Math.floor(Math.max(0, this.host.scrollTop - 10) / ((this.tall ?? 1) + GAP)) * (this.columns ?? 1); }

  draw(renew) {
    if (!this.columns) return;
    const step = this.tall + GAP;
    const from = Math.max(0, Math.floor((this.host.scrollTop - 10) / step) - 2) * this.columns;
    const to = Math.min(this.count, (Math.ceil((this.host.scrollTop + this.host.clientHeight) / step) + 2) * this.columns);
    for (const [i, el] of this.shown) if (i < from || i >= to) { el.remove(); this.shown.delete(i); }
    for (let i = from; i < to; i++) {
      const row = this.pages.get(Math.floor(i / PAGE))?.[i % PAGE];
      const old = this.shown.get(i);
      if (old && (!row && !renew || row && old.dataset.id === String(row.id) && old.dataset.look === this.look(row))) { this.mark(old, i, row); continue; }
      if (old && !row) continue;
      const el = this.item(row, i);
      if (old) old.replaceWith(el); else this.space.append(el);
      this.shown.set(i, el);
    }
    for (let p = Math.floor(from / PAGE); p <= Math.floor(Math.max(from, to - 1) / PAGE); p++) if (this.count && !this.pages.has(p)) this.load(p);
  }

  look(row) { return `${row.condition}${row.name}${row.size}`; }

  async load(p) {
    if (this.loading.has(p)) return;
    this.loading.add(p);
    const token = this.token;
    const rows = await ask('files.page', { from: p * PAGE, count: PAGE }).catch(() => []);
    if (token !== this.token) return;
    this.loading.delete(p);
    this.pages.set(p, rows);
    this.draw();
  }

  async row(i) {
    const p = Math.floor(i / PAGE);
    if (!this.pages.has(p)) await this.load(p);
    return this.pages.get(p)?.[i % PAGE] ?? null;
  }

  mark(el, i, row) {
    el.toggleAttribute('data-focus', i === this.focus);
    if (row) { el.toggleAttribute('data-on', row.on); el.querySelector('input').checked = row.on; }
  }

  item(row, i) {
    const grid = this.mode === 'grid';
    const el = h(grid ? 'div.tile' : 'div.line', { id: `f${i}`, role: 'option', 'aria-selected': String(Boolean(row?.on)) });
    const line = Math.floor(i / this.columns), column = i % this.columns;
    Object.assign(el.style, { insetInlineStart: `${10 + column * (this.wide + GAP)}px`, top: `${10 + line * (this.tall + GAP)}px`, width: `${this.wide}px`, height: `${grid ? this.tall : ROW}px` });
    if (!row) { el.classList.add('is-empty'); return el; }
    el.dataset.id = row.id;
    el.dataset.look = this.look(row);
    const box = h('label.tickbox.pickbox', { onclick: e => e.stopPropagation() }, h('input', { type: 'checkbox', tabIndex: -1, 'aria-label': row.name, onclick: e => { e.stopPropagation(); this.toggle(i, e.shiftKey); } }));
    const trouble = row.condition === 'Partial' || row.condition === 'Damaged';
    const condition = trouble ? h('span.cond', { 'data-c': conditionKey(row.condition) }, t(conditionKey(row.condition))) : '';
    if (grid) {
      const long = row.seconds ? h('span.tile__time', { dir: 'ltr' }, clock(row.seconds)) : '';
      el.append(h('span.tile__pic', null, picture(row, this.wide * devicePixelRatio > 300 ? 512 : 300, this.live), long), box,
        h('span.tile__name', { title: row.name, dir: 'auto' }, row.name), h('span.tile__facts', null, h('span', null, size(row.size)), condition));
    } else {
      el.append(box, h('span.line__pic', null, picture(row, 64, this.live, true)), h('span.line__name', { title: row.name, dir: 'auto' }, row.name),
        h('span.line__folder', { dir: 'auto', title: row.folder ?? '' }, row.folder == null ? t('contentFolder') : row.folder || t('rootFolder')),
        h('span', null, size(row.size)), h('span', null, row.date ? day(row.date) : ''), h('span', null, condition));
    }
    el.addEventListener('click', e => (e.ctrlKey ? this.toggle(i) : e.shiftKey ? this.toggle(i, true) : this.go(i)));
    el.addEventListener('dblclick', () => this.onopen(i));
    this.mark(el, i, row);
    return el;
  }

  async toggle(i, range) {
    const row = await this.row(i);
    if (!row) return;
    const on = !row.on;
    const from = range && this.anchor >= 0 ? this.anchor : i;
    if (from === i) await ask('files.select', { ids: [row.id], on });
    else await ask('files.select', { from, to: i, on: true });
    for (let k = Math.min(from, i); k <= Math.max(from, i); k++) {
      const r = this.pages.get(Math.floor(k / PAGE))?.[k % PAGE];
      if (r) r.on = from === i ? on : true;
    }
    this.anchor = i;
    this.draw();
    this.onchange();
  }

  async go(i, quiet) {
    if (i < 0 || i >= this.count) return;
    this.focus = this.anchor = i;
    this.host.setAttribute('aria-activedescendant', `f${i}`);
    this.reveal(i);
    this.draw();
    const row = await this.row(i);
    if (row && this.focus === i && !quiet) this.onfocus(row, i);
  }

  reveal(i) {
    const step = this.tall + GAP, top = Math.floor(i / this.columns) * step;
    if (top < this.host.scrollTop) this.host.scrollTop = top;
    else if (top + step + 14 > this.host.scrollTop + this.host.clientHeight) this.host.scrollTop = top + step + 14 - this.host.clientHeight;
  }

  key(e) {
    const side = document.documentElement.dir === 'rtl' ? -1 : 1;
    const page = Math.max(1, Math.floor(this.host.clientHeight / (this.tall + GAP))) * this.columns;
    const moves = { ArrowDown: this.columns, ArrowUp: -this.columns, ArrowRight: this.columns > 1 ? side : 0, ArrowLeft: this.columns > 1 ? -side : 0, PageDown: page, PageUp: -page };
    if (e.key in moves && moves[e.key]) this.go(Math.min(this.count - 1, Math.max(0, this.focus + moves[e.key])));
    else if (e.key === 'Home') this.go(0);
    else if (e.key === 'End') this.go(this.count - 1);
    else if (e.key === ' ' && this.focus >= 0) this.toggle(this.focus);
    else if (e.key === 'Enter' && this.focus >= 0) this.onopen(this.focus);
    else if (e.key.toLowerCase() === 'a' && e.ctrlKey) this.onchange('all');
    else return;
    e.preventDefault();
  }

  destroy() { this.watch.disconnect(); queue.length = 0; }
}
