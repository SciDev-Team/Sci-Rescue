import { ask, clock, h, latin, moment, num, percent, plain, size, t } from './core.js';
import { icon } from './icons.js';
import { conditionKey, picture } from './files.js';
import { drawPlace } from './surface.js';

const shows = { image: ['jpg', 'jpeg', 'jpe', 'jfif', 'png', 'gif', 'webp', 'bmp', 'avif'], video: ['mp4', 'm4v', 'mov', 'webm', 'mkv', '3gp'], audio: ['mp3', 'm4a', 'wav', 'flac', 'ogg', 'opus', 'aac'], text: ['txt', 'md', 'csv', 'tsv', 'json', 'xml', 'html', 'htm', 'log', 'srt', 'vcf', 'ics', 'rtf', 'svg', 'ini', 'cfg', 'js', 'css', 'py', 'cs', 'sql', 'eml', 'tex'] };
const kindOf = f => Object.keys(shows).find(k => shows[k].includes(f.ext));

export function preview(file, detail, large) {
  const empty = (key, glyph = file.type.toLowerCase()) => h('div.show__empty', null, icon(glyph), h('p', null, t(key)));
  if (detail.read < .02) return empty('noPreviewYet');
  const swap = (el, key) => { el.replaceWith(empty(key)); };
  const kind = kindOf(file);
  if (kind === 'image' && file.size < 96 * 2 ** 20 && (large || file.ext === 'gif')) {
    const img = h('img', { src: `/file/${file.id}`, alt: file.name, draggable: false });
    img.onerror = () => { img.onerror = () => swap(img, 'previewFailed'); img.src = `/thumb/${file.id}/1600`; };
    return img;
  }
  if (file.type === 'Photo') {
    const img = h('img', { src: `/thumb/${file.id}/${large ? 1600 : 900}`, alt: file.name, draggable: false });
    img.onerror = () => swap(img, 'previewFailed');
    return img;
  }
  if (kind === 'video') {
    const v = h('video', { src: `/file/${file.id}`, controls: true, preload: 'metadata', disablePictureInPicture: true });
    v.setAttribute('controlslist', 'nodownload noremoteplayback');
    v.onerror = () => swap(v, 'previewFailed');
    return v;
  }
  if (kind === 'audio') {
    const a = h('audio', { src: `/file/${file.id}`, controls: true, preload: 'metadata' });
    const box = h('div.show__audio', null, icon('audio'), a);
    a.onerror = () => swap(box, 'previewFailed');
    return box;
  }
  if (kind === 'text') {
    const box = h('pre.show__text', { dir: 'auto', tabIndex: 0 });
    ask('files.text', { id: file.id }).then(r => { if (r.text == null) box.replaceWith(empty('noPreview')); else box.textContent = r.text + (r.more ? '\n…' : ''); }, () => swap(box, 'previewFailed'));
    return box;
  }
  return empty('noPreview');
}

function hexTable(file) {
  const box = h('div.hex', { dir: 'ltr', tabIndex: 0 });
  let next = 0, busy = false;
  const more = async () => {
    if (busy || next >= Math.min(file.size, 65536)) return;
    busy = true;
    const r = await ask('files.hex', { id: file.id, at: next }).catch(() => null);
    busy = false;
    if (!r) return;
    let out = '';
    for (let i = 0; i < r.data.length; i += 32) {
      const bytes = r.data.slice(i, i + 32).match(/../g);
      out += `${(r.at + i / 2).toString(16).padStart(6, '0')}  ${bytes.slice(0, 8).join(' ').padEnd(23)}\n        ${bytes.slice(8).join(' ')}\n`.toLowerCase();
    }
    box.append(document.createTextNode(out));
    next = r.at + 512;
  };
  box.addEventListener('scroll', () => { if (box.scrollTop + box.clientHeight > box.scrollHeight - 80) more(); });
  more();
  return box;
}

export class Inspector {
  constructor(host, { length, onpick, onopen, onclose }) {
    Object.assign(this, { host, length, onpick, onopen, onclose, file: null });
  }

  async show(file) {
    this.file = file;
    let detail;
    try { detail = await ask('files.detail', { id: file.id }); } catch { return; }
    if (this.file !== file) return;
    this.detail = detail;
    this.host.hidden = false;
    this.draw();
  }

  hide() { this.file = null; this.host.hidden = true; this.host.replaceChildren(); }

  picked(on) { if (this.file) { this.file.on = on; this.draw(true); } }

  draw(keep) {
    const f = this.file, d = this.detail;
    if (keep) { this.host.querySelector('.look__pick')?.replaceWith(this.pickButton()); return; }
    const facts = [
      ['size', size(f.size)], ['date', f.date && moment(f.date)], ['dimensions', f.w && f.h ? latin(`${plain(f.w)} × ${plain(f.h)}`) : null],
      ['duration', f.seconds ? h('bdi', { dir: 'ltr' }, clock(f.seconds)) : null], ['camera', d.camera && latin(d.camera)],
      ['source', t(f.origin.toLowerCase())], ['folder', f.folder ? h('bdi', { dir: 'auto' }, f.folder) : f.folder === '' ? t('rootFolder') : null]
    ].filter(x => x[1]);
    const stage = h('div.show', null, preview(f, d, false));
    const canvas = h('canvas.look__map', { 'aria-hidden': 'true' });
    this.host.replaceChildren(
      h('div.look__top', null, stage,
        h('div.look__tools', null, f.type === 'Photo' || f.type === 'Video' ? h('button.tool', { 'aria-label': t('enlarge'), title: t('enlarge'), onclick: () => this.onopen() }, icon('expand')) : '',
          h('button.tool', { 'aria-label': t('close'), title: t('close'), onclick: () => this.onclose() }, icon('close')))),
      h('div.look__body', null,
        h('h3.look__name', { dir: 'auto' }, f.name),
        h('p.look__state', { 'data-c': conditionKey(f.condition) }, h('strong', null, t(conditionKey(f.condition))), d.reason !== 'None' ? h('span', null, t(`reason${d.reason}`, { p: percent(d.damage) })) : ''),
        d.checkable ? this.checkRow(f) : '',
        this.pickButton(),
        h('dl.facts', null, facts.map(([k, v]) => h('div', null, h('dt', null, t(k)), h('dd', null, v)))),
        h('div.look__place', null, h('p', null, h('span.dim', null, t('place')), h('span', null, d.inline ? t('insideTable') : d.pieces === 1 ? t('onePiece') : t('pieces', { n: num(d.pieces) }))), d.inline ? '' : canvas),
        h('details.look__hex', { ontoggle: e => { if (e.target.open && !e.target.querySelector('.hex')) e.target.append(hexTable(f)); } }, h('summary', null, icon('down'), t('hex')))));
    if (!d.inline) requestAnimationFrame(() => canvas.isConnected && drawPlace(canvas, d.extents, this.length));
  }

  pickButton() {
    const on = this.file.on;
    return h(on ? 'button.plain.look__pick' : 'button.plain.look__pick', { 'aria-pressed': String(on), onclick: () => this.onpick(this.file) }, icon(on ? 'check' : 'save'), t(on ? 'unpick' : 'pick'));
  }

  checkRow(f) {
    const row = h('p.look__check', null, h('button.link', {
      onclick: async e => {
        e.target.replaceWith(h('span.soft', null, t('checking')));
        const r = await ask('files.check', { id: f.id }).catch(() => null);
        row.replaceChildren(r ? h('span', { 'data-c': r.intact < r.checked ? 'damaged' : 'good' }, t(r.kind === 'frames' ? 'checkFrames' : 'checkEntries', { good: num(r.intact), all: num(r.checked) })) : h('span.soft', null, t('checkNothing')));
      }
    }, t('check')));
    return row;
  }
}

export { picture };
