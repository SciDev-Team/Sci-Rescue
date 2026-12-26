import { app, ask, duration, h, num, on, percent, size, t } from './core.js';
import { icon } from './icons.js';
import { complain, dialog } from './shell.js';

let open = null;

on('recover', s => open?.progress?.(s));
on('recovered', r => open?.finished?.(r));

export function openRecover(selection) {
  const state = { targets: null, path: null, check: null, layout: app.settings.layout, verify: true };
  dialog('sheet.recover', (el, close) => {
    open = {};
    const draw = () => el.replaceChildren(h('h2', null, t('saveTitle')), h('p.soft', null, t('saveLead')), places(), pathRow(), layouts(),
      h('label.tickbox', null, h('input', { type: 'checkbox', checked: state.verify, onchange: e => { state.verify = e.target.checked; } }), t('verify')),
      h('div.sheet__end', null, h('button.plain', { onclick: () => close(null) }, t('cancel')), h('button.go.go--small', { disabled: !state.check?.ok, onclick: run }, t('saveStart', { n: num(selection.count) }))));

    const choose = async path => {
      state.path = path;
      const check = await ask('recover.check', { path }).catch(() => ({ ok: false, reason: 'missing' }));
      if (state.path !== path) return;
      state.check = check;
      draw();
    };

    const places = () => h('div.places', { role: 'radiogroup', 'aria-label': t('saveTitle') }, (state.targets ?? []).map(d => {
      const here = state.path?.toLowerCase().startsWith(d.letter.toLowerCase());
      return h('button.place', { role: 'radio', 'aria-checked': String(Boolean(here)), disabled: d.same, onclick: () => choose(d.path) },
        h('span.place__name', null, h('strong', { dir: 'ltr' }, d.letter), h('span', { dir: 'auto' }, d.label)),
        h('span.place__cells', { style: { '--used': percentOf((d.length - d.free) / d.length), '--new': percentOf(Math.min(1, (d.length - d.free + selection.bytes) / d.length)) } }),
        h('span.place__facts', null, d.same ? t('sameDrive') : t('freeSpace', { size: size(d.free) })));
    }));

    const problem = () => {
      const c = state.check;
      if (!c || !c.reason) return '';
      const text = { full: () => t('errFull', { need: size(c.need), free: size(c.free) }), samedisk: () => t('errSame'), missing: () => t('errMissing'), path: () => t('errPath'), fat32: () => t('warnFat') }[c.reason];
      return h('p.note', null, icon('warning'), text());
    };

    const pathRow = () => h('div.pathrow', null, h('label', null, h('span.dim.small', null, t('path')), h('input', { type: 'text', dir: 'ltr', value: state.path ?? '', spellcheck: false, onchange: e => choose(e.target.value.trim()) })),
      h('button.plain', { onclick: async () => { try { const c = await ask('recover.pick'); if (c) { state.path = c.path ?? state.path; state.check = c; draw(); } } catch (e) { complain(e); } } }, icon('folder'), t('browse')), problem());

    const layouts = () => h('div', null, h('h3', null, t('arrange')), h('div.layouts', { role: 'radiogroup', 'aria-label': t('arrange') }, ['Original', 'ByType', 'ByMonth'].map(k => h('button.layout', { role: 'radio', 'aria-checked': String(state.layout === k), onclick: () => { state.layout = k; draw(); } }, h('strong', null, t(`layout${k}`)), h('span', null, t(`layout${k}Body`))))));

    const run = async () => {
      el.dataset.locked = '';
      const share = h('strong.saving__share', null, percent(0)), meter = h('span.saving__cells'), line = h('p.soft'), file = h('p.dim.small.saving__file', { dir: 'auto' });
      el.replaceChildren(h('h2', null, t('saving')), h('div.saving', null, share, meter, line, file), h('div.sheet__end', null, h('button.plain', { onclick: e => { e.currentTarget.disabled = true; ask('recover.cancel'); } }, t('stopSaving'))));
      open.progress = s => {
        const f = s.totalBytes ? s.bytes / s.totalBytes : 1;
        share.textContent = percent(f);
        meter.style.setProperty('--used', percentOf(f));
        const left = s.bytes > 0 && s.seconds > 2 ? s.seconds * (1 - f) / f : 0;
        line.textContent = [t('savingFile', { i: num(Math.min(s.total, s.done + 1)), n: num(s.total) }), t('read', { done: size(s.bytes), total: size(s.totalBytes) }), left > 3 ? t('left', { time: duration(left) }) : ''].filter(Boolean).join(app.language === 'fa' ? '، ' : ', ');
        file.textContent = s.current;
      };
      open.finished = r => { delete el.dataset.locked; result(r); };
      try { await ask('recover.start', { path: state.path, layout: state.layout, verify: state.verify }); app.settings.layout = state.layout; }
      catch (e) { delete el.dataset.locked; complain(e); draw(); }
    };

    const result = r => {
      const s = r.status, saved = s.done - s.failed, clean = !s.gaps && !s.failed && !s.stop && !s.cancelled;
      el.replaceChildren(
        h('h2', null, t(s.cancelled || s.stop ? 'savedStopped' : 'savedTitle', { n: num(saved) })),
        s.stop ? h('p.note', null, icon('warning'), t(s.stop === 'full' ? 'stopFull' : 'stopGone')) : '',
        clean ? h('p.soft', null, t('savedAll')) : '',
        s.gaps ? h('p.note', null, icon('warning'), t('savedGaps', { n: num(s.gaps) })) : '', s.failed ? h('p.note', null, icon('warning'), t('savedFailed', { n: num(s.failed) })) : '',
        r.problems.length ? h('ul.problems', { tabIndex: 0 }, r.problems.map(p => h('li', null, h('span', { dir: 'auto' }, p.name), h('span.dim', { dir: 'auto' }, p.outcome === 'Failed' ? p.error : t('missingPart', { size: size(p.missing) }))))) : '',
        h('p.dim.small', { dir: 'ltr' }, r.path),
        h('div.sheet__end', null, r.report ? h('button.plain', { onclick: () => ask('recover.open', { report: true }).catch(complain) }, t('openReport')) : '', h('button.plain', { onclick: () => close(null) }, t('done')), h('button.go.go--small', { onclick: () => ask('recover.open', {}).catch(complain), autofocus: true }, icon('folder'), t('openFolder'))));
    };

    draw();
    ask('recover.targets').then(list => {
      state.targets = list;
      const first = list.find(d => !d.same && d.free > selection.bytes) ?? list.find(d => !d.same);
      if (first) choose(first.path); else draw();
    }, complain);
  }, () => { open = null; });
}

const percentOf = f => `${Math.max(0, Math.min(100, f * 100)).toFixed(1)}%`;
