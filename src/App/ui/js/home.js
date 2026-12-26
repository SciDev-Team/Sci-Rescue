import { app, ask, duration, h, latin, moment, num, on, percent, size, swap, t } from './core.js';
import { icon } from './icons.js';
import { complain, setPlace } from './shell.js';
import { openWork } from './work.js';

const stage = document.getElementById('stage');
const kinds = ['photo', 'video', 'audio', 'document', 'archive', 'other'];
const state = { drives: null, picked: null, mode: 'quick', types: new Set(kinds), gentle: true, fromEnd: false, copy: null, image: null, busy: false };
let shown = false;

on('drives', drives => {
  state.drives = drives;
  if (state.picked && !state.picked.image && !find()) state.picked = null;
  if (shown) draw();
});

export function showHome() {
  shown = true;
  setPlace(null);
  draw();
  ask('drives').then(d => { state.drives = d; if (shown) draw(); }, complain);
}

export function redrawHome() { if (shown) draw(); }

function find() {
  const p = state.picked;
  const drive = state.drives?.find(d => d.id === p?.disk);
  if (!drive) return null;
  return p.offset == null ? { drive, volume: null } : drive.volumes.some(v => v.offset === p.offset) ? { drive, volume: drive.volumes.find(v => v.offset === p.offset) } : null;
}

function pick(next) {
  const same = JSON.stringify(state.picked) === JSON.stringify(next);
  state.picked = same ? null : next;
  state.copy = null;
  if (!same) {
    const { volume } = find() ?? {};
    state.mode = volume && !volume.mounted || next.image ? 'deep' : 'quick';
  }
  draw();
}

const pace = drive => (drive?.bus === 'NVMe' ? 1.4e9 : drive?.solid && drive.bus !== 'USB' ? 4.2e8 : drive?.bus === 'USB' && drive.removable ? 2.4e7 : drive?.bus === 'USB' ? 1e8 : drive ? 1.4e8 : 6e8);

function draw() {
  const focus = document.activeElement?.dataset?.key;
  const scroll = stage.querySelector('.home')?.scrollTop ?? 0;
  const drives = state.drives;
  stage.replaceChildren(h('div.home', null, h('div.home__in', null,
    h('div.home__top', null,
      h('div', null, h('h1', null, t('homeTitle')), h('p', null, t('homeLead'))),
      h('button.plain', { onclick: openImage, 'data-key': 'image' }, icon('image'), t('openImage'))),
    state.image ? imageRow() : '',
    drives == null ? h('p.home__empty', null, t('looking')) : drives.length === 0 ? h('p.home__empty', null, t('noDrives')) : drives.map(driveRow),
    earlier())));
  stage.querySelector('.home').scrollTop = scroll;
  if (focus) stage.querySelector(`[data-key="${CSS.escape(focus)}"]`)?.focus({ preventScroll: true });
}

async function openImage() {
  try {
    const file = await ask('image.pick');
    if (!file) return;
    state.image = file;
    state.picked = null;
    pick({ image: file.path });
  } catch (e) { complain(e); }
}

function imageRow() {
  const open = state.picked?.image != null;
  return h('section.drive', { 'data-open': open },
    h('div.drive__head', null, icon('image'), h('span.drive__name', null, latin(state.image.name)), h('span.drive__facts', null, h('span', null, size(state.image.length)), h('span', null, t('imageFile')))),
    h('div.parts', null, h('button.part', { 'aria-pressed': String(open), 'data-key': 'image-part', onclick: () => pick({ image: state.image.path }), 'aria-label': state.image.name }, h('span.part__cells', { style: { '--used': '100%' } }))),
    unfold(open, () => askPanel(null, null, state.image.length)));
}

function driveRow(drive) {
  const mine = state.picked?.disk === drive.id;
  const { volume } = mine ? find() ?? {} : {};
  const longest = Math.max(...drive.volumes.map(v => v.length), 1);
  const note = drive.system ? ['lock', t('systemDrive')] : !drive.volumes.some(v => v.readable) && !drive.readable ? ['lock', t('needAdmin')] : null;
  return h('section.drive', { 'data-open': mine },
    h('div.drive__head', null,
      icon(drive.bus === 'USB' && drive.removable ? 'usb' : drive.solid ? 'chip' : 'disk'),
      h('span.drive__name', null, latin(drive.model || t('hiddenPart'))),
      h('span.drive__facts', null, h('span', null, size(drive.length)), drive.bus ? latin(drive.bus) : ''),
      note && !drive.system ? h('span.drive__note', null, icon(note[0]), note[1]) : drive.system ? h('span.drive__note', null, note[1]) : '',
      drive.volumes.length !== 1 || drive.readable ? h('button.plain.plain--bare', {
        'data-key': `whole-${drive.id}`, 'aria-pressed': String(mine && state.picked.offset == null), onclick: () => pick({ disk: drive.id }),
        style: note ? {} : { 'margin-inline-start': 'auto' }
      }, t('wholeDrive')) : ''),
    h('div.parts', null, (drive.volumes.length ? drive.volumes : [{ offset: null, length: drive.length, fs: '', free: 0 }]).map(v => part(drive, v, longest))),
    unfold(mine, () => (canRead(drive, volume) ? askPanel(drive, volume, volume?.length ?? drive.length) : gate())));
}

const canRead = (drive, volume) => (volume?.letter ? volume.readable : drive.readable);

function part(drive, v, longest) {
  const picked = state.picked?.disk === drive.id && (state.picked.offset === v.offset || state.picked.offset == null);
  const known = v.mounted;
  const used = known ? (v.length - v.free) / v.length : 0;
  const odd = v.letter && !known;
  const label = v.letter ? [h('strong', null, v.letter), h('span', null, v.label || '')] : [h('strong', null, v.fs || '')];
  const facts = known ? t('usedOf', { used: size(v.length - v.free), total: size(v.length) }) : odd ? t('cantOpen') : size(v.length);
  return h(odd ? 'button.part.part--odd' : 'button.part', {
    'aria-pressed': String(picked), 'data-key': `part-${drive.id}-${v.offset}`, title: `${v.letter ?? v.fs ?? ''} ${v.label ?? ''} ${facts}`.trim(),
    style: { 'flex-grow': Math.max(.02, Math.sqrt(v.length / longest)) }, onclick: () => pick(v.offset == null ? { disk: drive.id } : { disk: drive.id, offset: v.offset })
  },
    h('span.part__cells', { style: { '--used': `${Math.max(known ? 1 : 0, Math.round(used * 100))}%` } }),
    h('span.part__label', null, v.length / longest > .02 ? [label, h('span', null, facts)] : ''));
}

function unfold(on, build) {
  const el = h('div.unfold', { 'data-on': on && state.wasOpen === JSON.stringify(state.picked) }, h('div', null, on ? build() : ''));
  if (on && state.wasOpen !== JSON.stringify(state.picked)) {
    state.wasOpen = JSON.stringify(state.picked);
    requestAnimationFrame(() => requestAnimationFrame(() => { el.dataset.on = ''; setTimeout(() => el.scrollIntoView({ block: 'nearest', behavior: 'smooth' }), 330); }));
  }
  if (!state.picked) state.wasOpen = null;
  return el;
}

function gate() {
  return h('div.gate', null, icon('lock'), h('div', null, h('h3', null, t('adminTitle')), h('p', null, t('adminBody'))),
    h('button.go.go--small', { onclick: () => ask('elevate').catch(complain) }, t('adminButton')));
}

function sketch(mode) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 62 44');
  svg.setAttribute('class', 'choice__sketch');
  svg.setAttribute('aria-hidden', 'true');
  const cell = (x, y, c) => {
    const r = document.createElementNS(ns, 'rect');
    for (const [k, v] of Object.entries({ x, y, width: 6, height: 6 })) r.setAttribute(k, v);
    if (c) r.setAttribute('class', c);
    svg.append(r);
  };
  if (mode === 'rescue') {
    for (let r = 0; r < 5; r++) for (let c = 0; c < 3; c++) {
      const bad = r === 2 && c === 1 || r === 3 && c === 2;
      cell(c * 8, 2 + r * 8, bad ? 'bad' : '');
      cell(38 + c * 8, 2 + r * 8, bad || r > 3 ? '' : 'on');
    }
    const arrow = document.createElementNS(ns, 'path');
    arrow.setAttribute('d', 'M26 21h8M31 18l3 3-3 3');
    arrow.setAttribute('fill', 'none');
    arrow.setAttribute('stroke', 'var(--dim)');
    arrow.setAttribute('stroke-width', '1.4');
    svg.append(arrow);
    return svg;
  }
  const found = new Set(['1-4', '3-1', '3-2', '4-6', '2-6']);
  for (let r = 0; r < 5; r++) for (let c = 0; c < 8; c++) cell(c * 8, 2 + r * 8, mode === 'deep' ? (r < 4 || c < 3 ? 'on' : '') : r === 0 && c < 2 || found.has(`${r}-${c}`) ? 'on' : '');
  return svg;
}

function askPanel(drive, volume, length) {
  const time = duration(length / pace(drive));
  const choices = [['quick', t('quickTime')], ['deep', t('deepTime', { time })], ['rescue', t('rescueTime', { time: duration(length / Math.min(pace(drive), 1.1e7)) })]];
  if (state.mode === 'rescue' && !state.copy) suggestCopy(drive, length);
  const set = mode => { state.mode = mode; draw(); };
  const usable = volume?.mounted || !volume;
  return h('div.ask', null,
    h('div', { role: 'radiogroup', 'aria-label': t('what') }, h('h3', null, t('what')),
      choices.filter(c => c[0] !== 'rescue' || drive).map(([mode, when]) => h('button.choice', {
        role: 'radio', 'aria-checked': String(state.mode === mode), 'data-key': `mode-${mode}`, onclick: () => set(mode),
        onkeydown: e => {
          const step = { ArrowDown: 1, ArrowUp: -1 }[e.key];
          if (!step) return;
          e.preventDefault();
          const all = [...e.currentTarget.parentElement.querySelectorAll('.choice')];
          all[(all.indexOf(e.currentTarget) + step + all.length) % all.length].click();
        }
      }, sketch(mode), h('span', null, h('strong', null, t(mode)), h('p', null, t(`${mode}Body`)), h('small', null, when))))),
    h('div.ask__side', null,
      h('div', null, h('h3', null, t('lookFor')), h('div.kinds', null, kinds.map(k => h('button.kind', {
        'aria-pressed': String(state.types.has(k)), 'data-key': `kind-${k}`,
        onclick: () => { if (state.types.has(k)) { if (state.types.size > 1) state.types.delete(k); } else state.types.add(k); draw(); }
      }, icon(k), t(k))))),
      state.mode === 'rescue' ? copyPanel(drive, length) : '',
      drive?.trim && drive.solid && state.mode !== 'rescue' && usable ? h('p.note', null, icon('warning'), t('trimWarn')) : drive?.system ? h('p.note', null, icon('warning'), t('systemWarn')) : '',
      h('div.ask__start', null, h('button.go', { onclick: start, 'data-key': 'start', disabled: state.busy || state.mode === 'rescue' && !state.copy?.path }, t(state.busy ? 'starting' : 'start')))));
}

async function suggestCopy(drive, length) {
  state.copy = { waiting: true };
  try { state.copy = await ask('mirror.suggest', { disk: drive.id, length }) ?? { none: true }; }
  catch { state.copy = { none: true }; }
  draw();
}

function copyPanel(drive, length) {
  const c = state.copy;
  const choose = async () => {
    try {
      const picked = await ask('mirror.pick', { disk: drive.id, length });
      if (picked) { state.copy = picked; draw(); }
    } catch (e) { complain(e); }
  };
  return h('div', null,
    h('div.copy', null, h('h3', { style: { 'margin-bottom': 0 } }, t('copyTo')),
      h('div.copy__path', null, c?.path ? h('bdi', { dir: 'ltr', title: c.path }, c.path) : h('span.soft', null, c?.none ? t('noCopyPlace') : ''), h('button.link', { onclick: choose, 'data-key': 'copy' }, t('change'))),
      c?.path ? (c.enough ? h('p.dim.small', null, t('copyRoom', { free: size(c.free) })) : h('p.note', null, icon('warning'), t('copySmall', { free: size(c.free) }))) : ''),
    ['gentle', 'fromEnd'].map(k => h('label.tickbox', { style: { 'margin-top': '12px', 'align-items': 'flex-start', width: '100%' } },
      h('input', { type: 'checkbox', checked: state[k], 'data-key': k, onchange: e => { state[k] = e.target.checked; }, style: { 'margin-top': '3px' } }),
      h('span', null, t(k), h('span.dim.small', { style: { display: 'block' } }, t(`${k}Body`))))));
}

async function start() {
  if (state.busy) return;
  state.busy = true;
  draw();
  try {
    const scan = await ask('scan.start', {
      ...(state.picked.image ? { image: state.picked.image } : state.picked), mode: state.mode, types: [...state.types],
      gentle: state.mode === 'rescue' && state.gentle, fromEnd: state.mode === 'rescue' && state.fromEnd, mirror: state.mode === 'rescue' ? state.copy.path : undefined
    });
    leave(scan, true, null);
  } catch (e) { complain(e); state.busy = false; draw(); }
}

export function leave(scan, running, problem) {
  state.busy = false;
  swap(() => { shown = false; openWork(scan, { running, problem, home: back }); }, 'in');
}

function back(sessions) {
  if (sessions) app.sessions = sessions;
  swap(() => showHome(), 'out');
}

function earlier() {
  if (!app.sessions.length) return '';
  const open = async (id, go) => {
    try {
      const { scan, complete, problem } = await ask('session.open', { id });
      if (go && !problem) { leave(await ask('session.continue'), true, null); return; }
      leave(scan, false, complete || problem ? problem : 'unfinished');
    } catch (e) { complain(e); }
  };
  return h('section.before', null, h('h2', null, t('before')), h('ul', null, app.sessions.slice(0, 8).map(s => h('li', null,
    h('strong', null, h('bdi', null, s.title)), h('span', null, moment(s.saved)), h('span', null, t('filesFound', { n: num(s.files) })),
    h('span', null, s.complete || s.mode === 'Quick' ? t('finished') : t('unfinished', { p: percent(s.read / s.total) })),
    h('div', null,
      s.complete || s.mode === 'Quick' ? '' : h('button.plain', { onclick: () => open(s.id, true) }, t('continueScan')),
      h('button.plain', { onclick: () => open(s.id, false) }, t('openScan')),
      h('button.tool', { 'aria-label': t('removeScan'), title: t('removeScan'), onclick: async () => { app.sessions = await ask('session.delete', { id: s.id }); draw(); } }, icon('trash')))))));
}
