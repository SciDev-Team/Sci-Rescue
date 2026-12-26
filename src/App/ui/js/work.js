import { app, ask, duration, h, num, on, percent, size, t } from './core.js';
import { icon } from './icons.js';
import { complain, confirm, setPlace, toast } from './shell.js';
import { bits, SurfaceMap } from './surface.js';
import { FileView } from './files.js';
import { Inspector, preview } from './inspector.js';
import { openRecover } from './recover.js';

const stage = document.getElementById('stage');
const kinds = ['photo', 'video', 'audio', 'document', 'archive', 'other'];
const conditions = ['Good', 'Partial', 'Damaged', 'Unknown'];
const plainFilter = () => ({ type: 'all', conditions: new Set(), text: '', folder: null, region: null, existing: false });
let w = null;

on('scan', update);

export function openWork(scan, { running, problem, home }) {
  w = { scan, running, home, problem, filter: plainFilter(), sort: 'found', descending: false, count: 0, status: null, counts: null, map: null, revision: -1, queried: -1, folders: null, open: new Set(['']), selection: { count: 0, bytes: 0 } };
  build();
}

export function redrawWork() { if (w) build(); }

function build() {
  w.surface?.destroy();
  w.view?.destroy();
  setPlace({ title: w.scan.title, leave });
  const canvas = h('canvas.band__map', { role: 'img', 'aria-label': t('mapLabel') });
  const el = w.el = {
    band: h('section.band'), alert: h('div'), tip: h('div.tip', { hidden: true }), status: h('div.status'), rail: h('nav.rail'), tools: h('div.tools'),
    files: h('div.files', { role: 'listbox', tabIndex: 0, 'aria-multiselectable': 'true', 'aria-label': t('all') }), empty: h('div.files__empty', { hidden: true }), look: h('aside.look', { hidden: true }), foot: h('footer.foot')
  };
  el.band.append(canvas, el.tip, el.alert);
  stage.replaceChildren(h('div.work', null, el.band, el.status, h('div.work__body', null, el.rail, h('section.pane', null, el.tools, h('div.pane__files', null, el.files, el.empty)), el.look), el.foot));
  w.surface = new SurfaceMap(canvas, w.scan.cells, { onhover: hover, onregion: r => { setFilter({ region: r }); }, onfit: spare => { el.band.style.marginBottom = `${-Math.max(0, Math.floor(spare))}px`; } });
  if (w.map) w.surface.update(w.map, -1, false);
  w.view = new FileView(el.files, { onfocus: focusFile, onchange: selectionChanged, onopen: enlarge });
  w.look = new Inspector(el.look, { length: w.scan.length, onpick: pickFile, onopen: () => enlarge(w.view.focus), onclose: () => { w.look.hide(); w.view.focus = -1; w.view.draw(); } });
  drawTools();
  drawRail();
  drawFoot();
  if (w.status) drawStatus();
  query(true);
  if (w.problem === 'gone' || w.problem === 'access') toast(t(w.problem === 'gone' ? 'sourceGone' : 'sourceAccess'), true);
}

function decode(text) {
  const raw = atob(text), out = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) out[i] = raw.charCodeAt(i);
  return out;
}

const going = s => !['Done', 'Stopped', 'Failed'].includes(s.phase);

function update({ status, map, counts, revision }) {
  if (!w) return;
  const was = w.running;
  w.status = status;
  w.running = going(status);
  if (map) w.map = decode(map);
  const head = status.phase === 'Surface' || status.phase === 'Retry' ? Math.min(w.scan.cells - 1, Math.floor(status.position / w.scan.length * w.scan.cells)) : -1;
  w.surface.update(map ? w.map : null, head, w.running && status.connected && !status.paused);
  w.view.live = !(w.scan.mode === 'Rescue' && w.running);
  if (counts) { w.counts = counts; drawRail(); drawEmpty(); }
  w.revision = revision;
  drawStatus();
  if (w.queried !== revision || was !== w.running) query(false);
}

let asking = false, last = 0;

async function query(reset) {
  if (!w) return;
  if (!reset && (asking || performance.now() - last < (w.running && w.count ? 1100 : 250))) return;
  asking = true;
  last = performance.now();
  const mine = w, f = w.filter;
  const cell = w.scan.length / w.scan.cells;
  try {
    const r = await ask('files.query', {
      categories: f.type === 'all' ? undefined : [f.type], conditions: f.conditions.size ? [...f.conditions] : undefined, text: f.text || undefined, folder: f.folder ?? undefined,
      from: f.region ? Math.floor(f.region[0] * cell) : undefined, to: f.region ? Math.ceil((f.region[1] + 1) * cell) : undefined,
      existing: f.existing, hideTiny: app.settings.hideTiny, sort: w.sort, descending: w.descending
    });
    if (mine !== w) return;
    w.queried = r.revision;
    w.count = r.count;
    w.view.setCount(r.count, reset);
    drawEmpty();
    drawTools(true);
    if (w.folders || w.wantFolders) loadFolders();
  } catch (e) { if (e.code !== 'idle') complain(e); }
  finally { asking = false; }
}

function setFilter(change) {
  Object.assign(w.filter, change);
  w.surface.focus = w.filter.type === 'all' ? 0 : bits[w.filter.type];
  w.surface.region = w.filter.region;
  w.surface.draw();
  drawRail();
  drawTools();
  query(true);
}

function hover(i, e) {
  const tip = w.el.tip;
  if (i == null || !w.map) { tip.hidden = true; return; }
  const cell = w.scan.length / w.scan.cells, state = w.map[i * 2], content = w.map[i * 2 + 1];
  const names = kinds.filter(k => content & bits[k]).map(k => t(k));
  if (content & 64 && !names.length) names.push(t('mapInUse'));
  const what = state === 4 ? 'mapBad' : state === 3 ? 'mapSkipped' : ['mapUnread', 'mapPart', 'mapRead'][state];
  tip.replaceChildren(h('strong', null, t('region', { from: size(i * cell, 2), to: size((i + 1) * cell, 2) })), h('span', null, w.scan.mode === 'Quick' && state < 3 ? '' : t(what), names.length ? ` ${w.scan.mode === 'Quick' && state < 3 ? '' : '– '}${names.join(app.language === 'fa' ? '، ' : ', ')}` : ''));
  tip.hidden = false;
  const band = w.el.band.getBoundingClientRect(), box = tip.getBoundingClientRect();
  tip.style.left = `${Math.min(band.width - box.width - 12, Math.max(12, e.clientX - band.left - box.width / 2))}px`;
  const above = e.clientY - band.top - box.height - 16;
  tip.style.top = `${above > 4 ? above : e.clientY - band.top + 20}px`;
}

function drawStatus() {
  const s = w.status, el = w.el, running = w.running;
  el.band.toggleAttribute('data-live', running && w.scan.mode !== 'Quick');
  el.band.toggleAttribute('data-lost', running && !s.connected);
  el.alert.replaceChildren(running && !s.connected ? h('div.lost', { role: 'alert' }, icon('unplug'), h('div', null, h('h2', null, t('lostDrive')), h('p', null, t('lostDriveBody')), h('p.dim.small', null, t('lostDriveNote'), s.drops > 1 ? ` ${t('dropCount', { n: num(s.drops) })}.` : ''))) : '');

  const surface = s.phase === 'Surface' || s.phase === 'Retry';
  const share = surface ? s.done / s.total : s.phase === 'Tables' ? s.tableProgress : null;
  const facts = [];
  if (surface) {
    facts.push(t('read', { done: size(s.done), total: size(s.total) }));
    if (s.speed > 0 && !s.paused && s.connected) facts.push(t('speed', { speed: size(s.speed) }));
    if (s.secondsLeft && !s.paused && s.connected) facts.push(t('left', { time: duration(s.secondsLeft) }));
  } else if (!running && s.phase !== 'Failed') facts.push(w.counts ? (w.counts.total ? t('foundTotal', { n: num(w.counts.total) }) : t('noneFound')) : '');
  if (s.phase === 'Failed') facts.push(t(s.error === 'access' ? 'accessError' : 'openError'));
  if (s.bad > 0) facts.push(h('span.fact--bad', null, t('badBytes', { size: size(s.bad) })));
  if (s.skipped > 0 && s.phase === 'Surface') facts.push(h('span.fact--later', null, t('skippedBytes', { size: size(s.skipped) })));

  const control = action => () => ask('scan.control', { action }).catch(complain);
  const buttons = running
    ? [s.phase === 'Finishing' ? '' : h('button.plain', { onclick: control(s.paused ? 'resume' : 'pause'), 'data-key': 'pause' }, icon(s.paused ? 'play' : 'pause'), t(s.paused ? 'resume' : 'pause')), s.phase === 'Finishing' ? '' : h('button.plain', { onclick: control('stop'), 'data-key': 'stop' }, icon('stop'), t('stop'))]
    : s.phase === 'Failed' && s.error === 'access' && !app.admin ? [h('button.go.go--small', { onclick: () => ask('elevate').catch(complain) }, t('adminButton'))]
    : w.scan.mode === 'Quick' && s.phase === 'Done' && !w.problem ? [h('button.go.go--small', { onclick: deeper, title: t('deeperBody'), 'data-key': 'deeper' }, t('deeper'))]
    : (s.phase === 'Stopped' || w.problem === 'unfinished') && w.scan.mode !== 'Quick' ? [h('button.go.go--small', { onclick: keepReading, 'data-key': 'continue' }, t('continueReading'))] : [];

  const key = JSON.stringify([s.phase, s.paused, s.connected, w.problem, app.language, running]);
  const text = h('div.status__text', null, share != null ? h('strong.status__share', null, percent(share, share < .1 ? 1 : 0)) : '', h('strong', null, s.paused && running ? t('paused') : t(`phase${s.phase}`)), facts.filter(Boolean).map(f => h('span', null, f)));
  if (el.status.dataset.key !== key) {
    el.status.dataset.key = key;
    el.status.replaceChildren(text, h('div.status__end', null, buttons));
  } else el.status.firstChild.replaceWith(text);
  el.status.style.setProperty('--share', share ?? (running ? 0 : 1));
  el.status.toggleAttribute('data-running', running);
}

function drawRail() {
  const c = w.counts?.categories, total = w.counts?.total;
  const item = (type, count) => h('button.rail__type', {
    'aria-pressed': String(w.filter.type === type), 'data-type': type, disabled: type !== 'all' && !w.scan.types.map(x => x.toLowerCase()).includes(type),
    onclick: () => setFilter({ type }), onpointerenter: () => peek(type), onpointerleave: () => peek(null)
  }, icon(type), h('span', null, t(type)), h('span.rail__count', null, count == null ? '' : num(count)));
  const focus = w.el.rail.contains(document.activeElement) ? document.activeElement.dataset : null;
  const scroll = w.el.rail.scrollTop;
  w.el.rail.replaceChildren(
    item('all', total), ...kinds.map(k => item(k, c?.[k[0].toUpperCase() + k.slice(1)]?.count)),
    h('h3', null, t('condition')),
    ...conditions.map(k => h('label.tickbox.rail__tick', { 'data-c': k.toLowerCase() }, h('input', { type: 'checkbox', checked: w.filter.conditions.has(k), onchange: e => { const s = new Set(w.filter.conditions); if (e.target.checked) s.add(k); else s.delete(k); setFilter({ conditions: s }); } }), t(k.toLowerCase()))),
    h('h3', null, t('showing')),
    h('label.tickbox.rail__tick', null, h('input', { type: 'checkbox', checked: app.settings.hideTiny, onchange: e => { app.settings.hideTiny = e.target.checked; ask('settings', { hideTiny: e.target.checked }); query(true); } }), t('hideTiny')),
    h('label.tickbox.rail__tick', null, h('input', { type: 'checkbox', checked: w.filter.existing, onchange: e => setFilter({ existing: e.target.checked }) }), t('showExisting')),
    h('button.rail__fold', { 'aria-expanded': String(Boolean(w.wantFolders)), onclick: () => { w.wantFolders = !w.wantFolders; if (w.wantFolders) loadFolders(); drawRail(); } }, h('h3', null, t('folders')), icon('down')),
    w.wantFolders ? folderTree() : '');
  w.el.rail.scrollTop = scroll;
  if (focus?.type) w.el.rail.querySelector(`[data-type="${focus.type}"]`)?.focus({ preventScroll: true });
}

function peek(type) {
  const show = type && type !== 'all' ? type : w.filter.type;
  w.surface.focus = show === 'all' ? 0 : bits[show];
  w.surface.draw();
}

async function loadFolders() {
  if (w.folderTime && performance.now() - w.folderTime < 2500) return;
  w.folderTime = performance.now();
  const mine = w;
  const list = await ask('files.folders', { existing: w.filter.existing }).catch(() => []);
  if (mine !== w) return;
  const root = { path: '', name: '', count: 0, children: [] }, index = new Map([['', root]]);
  let content = 0;
  for (const f of list) {
    if (f.path === ':content') { content = f.count; continue; }
    if (f.path === '') continue;
    const cut = f.path.lastIndexOf('\\'), parent = index.get(cut < 0 ? '' : f.path.slice(0, cut)) ?? root;
    const node = { path: f.path, name: f.path.slice(cut + 1), count: f.count, children: [] };
    index.set(f.path, node);
    parent.children.push(node);
  }
  w.folders = { root, content };
  drawRail();
}

function folderTree() {
  if (!w.folders) return '';
  const line = (path, name, count, depth, children) => h('div.branch', { style: { '--depth': depth } },
    children?.length ? h('button.branch__fold', { 'aria-expanded': String(w.open.has(path)), 'aria-label': name, onclick: () => { if (w.open.has(path)) w.open.delete(path); else w.open.add(path); drawRail(); } }, icon('down')) : h('span.branch__fold'),
    h('button.branch__name', { 'aria-pressed': String(w.filter.folder === path), title: name, dir: 'auto', onclick: () => setFilter({ folder: w.filter.folder === path ? null : path }) }, h('span', null, name), h('span.rail__count', null, num(count))));
  const walk = (node, depth) => node.children.flatMap(n => [line(n.path, n.name, n.count, depth, n.children), ...(w.open.has(n.path) ? walk(n, depth + 1) : [])]);
  return h('div.tree', null, w.folders.content ? line(':content', t('contentFolder'), w.folders.content, 0) : '', walk(w.folders.root, 0).slice(0, 1500));
}

function drawTools(soft) {
  if (soft && w.el.tools.childElementCount) { w.el.tools.querySelector('.tools__all').disabled = !w.count; return; }
  const f = w.filter, s = app.settings, cell = w.scan.length / w.scan.cells;
  const setting = change => { Object.assign(s, change); ask('settings', change); };
  let wait;
  const keepSearch = document.activeElement?.type === 'search' ? document.activeElement.selectionStart : null;
  const search = h('input', { type: 'search', value: f.text, placeholder: t('search'), 'aria-label': t('search'), dir: 'auto', oninput: e => { clearTimeout(wait); const text = e.target.value; wait = setTimeout(() => { w.filter.text = text; query(true); }, 220); } });
  const chips = [
    f.region ? h('button.chip', { onclick: () => setFilter({ region: null }) }, t('region', { from: size(f.region[0] * cell, 2), to: size((f.region[1] + 1) * cell, 2) }), icon('close')) : '',
    f.folder != null ? h('button.chip', { onclick: () => setFilter({ folder: null }) }, h('bdi', null, f.folder === ':content' ? t('contentFolder') : f.folder.slice(f.folder.lastIndexOf('\\') + 1)), icon('close')) : ''
  ].filter(Boolean);
  w.el.tools.replaceChildren(h('div.tools__row', null, h('label.search', null, icon('search'), search),
    h('div.tools__end', null,
      h('button.plain.plain--bare.tools__all', { onclick: () => selectionChanged('all'), disabled: !w.count }, t('selectAll')),
      h('label.pickone', null, h('span.hidden', null, t('sortBy')), h('select', { onchange: e => { w.sort = e.target.value; w.descending = w.sort === 'size' || w.sort === 'date'; drawTools(); query(true); } },
        ['found', 'name', 'size', 'date', 'type', 'folder', 'condition'].map(k => h('option', { value: k, selected: w.sort === k }, t(`sort${k[0].toUpperCase()}${k.slice(1)}`)))), icon('down')),
      h('button.tool', { 'aria-pressed': String(w.descending), 'aria-label': t('descending'), title: t('descending'), onclick: () => { w.descending = !w.descending; drawTools(); query(true); } }, icon('reverse')),
      s.view === 'grid' ? h('input.slider', { type: 'range', min: 112, max: 272, step: 8, value: s.tile, 'aria-label': t('tileSize'), title: t('tileSize'), oninput: e => { s.tile = Number(e.target.value); w.view.setMode('grid', s.tile); }, onchange: () => setting({ tile: s.tile }) }) : '',
      h('div.pair', null, [['grid', 'all'], ['list', 'list']].map(([v, i]) => h('button.tool', { 'aria-pressed': String(s.view === v), 'aria-label': t(v), title: t(v), onclick: () => { setting({ view: v }); w.view.setMode(v, s.tile); drawTools(); } }, icon(i)))))), chips.length ? h('div.tools__row', null, chips) : '');
  if (keepSearch != null) { search.focus(); search.setSelectionRange(keepSearch, keepSearch); }
}

function drawEmpty() {
  const el = w.el.empty, f = w.filter;
  el.hidden = w.count > 0;
  if (w.count) return;
  const filtered = f.type !== 'all' || f.conditions.size || f.text || f.folder != null || f.region;
  el.replaceChildren(h('p', null, t(filtered ? 'emptyFilter' : w.running || !w.status ? 'emptyScanning' : w.scan.mode === 'Quick' ? 'emptyQuick' : 'emptyDeep')),
    filtered ? h('button.plain', { onclick: () => { w.filter = { ...plainFilter(), existing: f.existing }; setFilter({}); } }, t('clearFilters')) : '');
}

function focusFile(row) { w.look.show(row); }

async function pickFile(file) { await w.view.toggle(w.view.focus); w.look.picked(file.on); }

async function selectionChanged(all) {
  if (all) w.selection = await ask('files.select', { scope: all === 'all' ? 'query' : 'none', on: true });
  else w.selection = await ask('files.select', { ids: [], on: true });
  if (all) { w.view.refresh(); if (w.look.file) w.look.picked(all === 'all'); }
  else if (w.look.file && w.view.focus >= 0) { const r = await w.view.row(w.view.focus); if (r) w.look.picked(r.on); }
  drawFoot();
}

function drawFoot() {
  const s = w.selection;
  w.el.foot.toggleAttribute('data-any', s.count > 0);
  w.el.foot.replaceChildren(
    h('p', null, s.count ? t('selected', { n: num(s.count), size: size(s.bytes) }) : h('span.dim', null, t('nothingSelected'))),
    s.count ? h('button.plain.plain--bare', { onclick: () => selectionChanged('none') }, t('clearSelection')) : '',
    h('button.go.go--small', { disabled: !s.count, onclick: () => openRecover(s) }, icon('save'), t('save')));
}

async function enlarge(i) {
  const row = await w.view.row(i);
  if (!row) return;
  const box = h('dialog.large'), body = h('div.large__stage'), name = h('p', { dir: 'auto' }), tick = h('input', { type: 'checkbox' });
  let at = i;
  const show = async n => {
    if (n < 0 || n >= w.count) return;
    const file = await w.view.row(n);
    if (!file) return;
    at = n;
    const detail = await ask('files.detail', { id: file.id }).catch(() => null);
    if (!detail || at !== n) return;
    body.replaceChildren(preview(file, detail, true));
    name.textContent = file.name;
    tick.checked = file.on;
    w.view.go(n);
  };
  tick.onchange = async () => { await w.view.toggle(at); };
  const close = () => { box.close(); box.remove(); w.el.files.focus(); };
  const step = side => () => show(at + side);
  box.append(h('header', null, h('label.tickbox', null, tick, name), h('button.tool', { 'aria-label': t('close'), onclick: close }, icon('close'))), body,
    h('button.large__side.large__side--back', { 'aria-label': t('previous'), onclick: step(-1) }, icon('back', 'icon--turn')), h('button.large__side.large__side--next', { 'aria-label': t('next'), onclick: step(1) }, icon('back', 'icon--turn')));
  box.addEventListener('cancel', e => { e.preventDefault(); close(); });
  box.addEventListener('keydown', e => {
    if (e.target.closest('video, audio')) return;
    const side = document.documentElement.dir === 'rtl' ? -1 : 1;
    if (e.key === 'ArrowRight') show(at + side);
    else if (e.key === 'ArrowLeft') show(at - side);
    else if (e.key === ' ') { e.preventDefault(); tick.click(); }
  });
  document.body.append(box);
  box.showModal();
  show(i);
}

async function deeper() {
  try {
    const next = await ask('scan.deepen');
    openWork(next, { running: true, problem: null, home: w.home });
  } catch (e) { complain(e); }
}

async function keepReading() {
  try {
    const next = await ask('session.continue');
    openWork(next, { running: true, problem: null, home: w.home });
  } catch (e) { complain(e); }
}

async function leave() {
  if (w.running && !await confirm({ title: t('leaveTitle'), body: t('closeBody'), yes: t('leaveYes'), no: t('stay') })) return;
  try {
    const sessions = await ask('scan.leave');
    const { home, surface, view } = w;
    w = null;
    surface.destroy();
    view.destroy();
    home(sessions);
  } catch (e) { complain(e); }
}
