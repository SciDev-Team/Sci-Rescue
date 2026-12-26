import { app, ask, h, on, percent, size, t } from './core.js';
import { githubMark, icon } from './icons.js';
import { dialog, drawBar } from './shell.js';

const go = link => () => ask('open', { link });
const codes = new Set(['offline', 'norelease', 'ratelimit', 'download', 'corrupt', 'readonly', 'busy', 'nofile', 'failed']);
let panel = null;

on('update', ({ share }) => panel?.loading(share));

export async function lookForUpdate() {
  try { app.update = await ask('update.check'); } catch { return; }
  if (app.update.newer) drawBar();
}

const plainNotes = text => text.split(/^###? /m)[0].replace(/\*\*|`/g, '').replace(/^[-*] /gm, '• ').trim();

function updates() {
  const box = h('section.updates', { 'aria-live': 'polite' });
  const show = (message, ...rest) => box.replaceChildren(h('h3', null, t('updates')), h('p', null, message), ...rest, h('label.tickbox', null,
    h('input', { type: 'checkbox', checked: app.settings.checkUpdates, onchange: e => { app.settings.checkUpdates = e.target.checked; ask('settings', { checkUpdates: e.target.checked }); } }), t('updateAuto')));
  const checkButton = () => h('button.plain', { onclick: check }, icon('update'), t('updateCheck'));
  const trouble = (e, button) => show(h('span.updates__trouble', null, t(codes.has(e.code) ? e.code : 'failed')), button);

  const check = async () => {
    show(t('updateChecking'));
    try { app.update = await ask('update.check'); drawBar(); result(); }
    catch (e) { trouble(e, checkButton()); }
  };
  const result = () => {
    const u = app.update;
    if (!u) return show(t('updateIdle'), checkButton());
    if (!u.newer) return show(t('updateLatest'), checkButton());
    show(t('updateFound', { v: u.version, size: size(u.size) }), u.notes ? h('div.updates__notes', { dir: 'auto', tabIndex: 0 }, plainNotes(u.notes)) : '', h('p.dim.small', null, t('updateWarn', { d: u.drive })),
      u.ready ? h('button.go.go--small', { onclick: install }, t('updateInstall')) : h('button.plain', { onclick: go('releases') }, t('updateGet')));
  };
  const install = async () => {
    panel.loading(0);
    try { await ask('update.install'); show(t('updateRestart')); }
    catch (e) { trouble(e, h('button.plain', { onclick: e.code === 'readonly' ? go('releases') : install }, t(e.code === 'readonly' ? 'updateGet' : 'updateInstall'))); }
  };
  panel = { loading: share => show(t('updateLoading', { p: percent(share) }), h('span.saving__cells', { style: { '--used': `${share * 100}%` } })) };
  result();
  return box;
}

const card = (link, face, name, role, address) => h('button.card', { onclick: go(link) }, h('span.card__face', null, face), h('span.card__who', null, h('strong', null, name), h('span', null, role), h('bdi.dim', { dir: 'ltr' }, address)), icon('link'));

export function openAbout() {
  if (document.querySelector('dialog[open]')) return;
  dialog('sheet.about', (el, close) => el.append(
    h('header.about__top', null, h('img', { src: '/mark.svg', alt: '' }),
      h('div', null, h('div.brand', { dir: 'ltr' }, h('span', null, 'Sci ', h('b', null, 'Rescue'))), h('p.dim', null, t('version', { v: app.version })), h('p.soft', null, t('aboutProduct'))),
      h('button.tool', { 'aria-label': t('close'), title: t('close'), onclick: () => close(null) }, icon('close'))),
    updates(),
    h('section', null, h('h2', null, t('aboutUs')), h('p.soft', null, t('aboutTeam')),
      h('div.cards', null, card('ebrahim', githubMark(), t('ebrahim'), t('ebrahimRole'), 'github.com/ebrahimhaghighat77'), card('team', h('img', { src: '/scidev.svg', alt: '' }), t('teamName'), t('teamPeople'), 'github.com/SciDev-Team')),
      h('p.about__links', null, h('button.link', { onclick: go('dev') }, h('bdi', null, 'SciDev.dev')), h('button.link', { onclick: go('ir') }, h('bdi', null, 'SciDev.ir')), h('button.link', { onclick: go('telegram') }, t('telegram')))),
    h('section', null, h('h3', null, t('moreApps')), h('ul.apps', null, ['FConnect', 'LinkSwitch', 'RoutePick', 'NetBraid', 'MeowTunes'].map(name => h('li', null, h('button', { onclick: go(name.toLowerCase()) }, h('strong', { dir: 'ltr' }, name), h('span', null, t(`app${name[0]}${name.slice(1).toLowerCase()}`)), icon('link')))))),
    h('footer.about__foot', null, ['source', 'releases', 'license'].map(k => h('button.link', { onclick: go(k) }, t(k === 'source' ? 'sourceCode' : k))), h('p.dim.small', null, t('aboutFonts')))), () => { panel = null; });
}
