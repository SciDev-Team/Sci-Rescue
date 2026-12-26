import { app, ask, h, on, t } from './core.js';
import { icon } from './icons.js';
import { openAbout } from './about.js';

const bar = document.getElementById('bar');
let redraw = () => {};
let place = null;
let maximized = false;

on('window', w => { maximized = w.maximized; drawBar(); });

export function setPlace(p) {
  place = p;
  drawBar();
}

export function drawBar() {
  const light = app.theme === 'light';
  const button = (name, label, action) => h('button', { 'aria-label': label, title: label, onclick: action }, icon(name));
  bar.replaceChildren(
    h('div.brand', null, h('img', { src: '/mark.svg', alt: '' }), h('span', null, 'Sci ', h('b', null, 'Rescue'))),
    place ? h('div.bar__place', null, h('button.plain.plain--bare', { onclick: place.leave }, icon('back'), t('drives')), h('strong', { dir: 'auto' }, place.title)) : '',
    h('div.bar__end', null,
      app.update?.newer ? h('button.bar__update', { onclick: openAbout }, icon('update'), t('updateTo', { v: app.update.version })) : '',
      h('button.bar__language', { onclick: () => change({ language: app.language === 'fa' ? 'en' : 'fa' }), lang: app.language === 'fa' ? 'en' : 'fa' }, t('language')),
      h('button.tool', { 'aria-label': t(light ? 'themeDark' : 'themeLight'), title: t(light ? 'themeDark' : 'themeLight'), onclick: () => change({ theme: light ? 'dark' : 'light' }) }, icon(light ? 'moon' : 'sun')),
      h('button.bar__language', { onclick: openAbout }, t('about')),
      h('div.caption', null,
        button('minimize', t('minimize'), () => ask('window', { action: 'minimize' })),
        button(maximized ? 'restore' : 'maximize', t('maximize'), () => ask('window', { action: 'maximize' })),
        button('close', t('close'), () => ask('window', { action: 'close' })))));
}

export function onRedraw(f) { redraw = f; }

export function applyLook() {
  const root = document.documentElement;
  root.lang = app.language;
  root.dir = app.language === 'fa' ? 'rtl' : 'ltr';
  root.dataset.theme = app.theme;
}

function change(what) {
  Object.assign(app, what);
  ask('settings', what);
  applyLook();
  drawBar();
  redraw();
}

const toasts = document.getElementById('toasts');

export function toast(message, trouble = false) {
  const el = h(trouble ? 'div.toast.toast--trouble' : 'div.toast', null, trouble ? icon('warning') : '', message);
  toasts.append(el);
  setTimeout(() => el.remove(), 6000);
}

export const known = new Set(['failed', 'gone', 'access', 'samedisk', 'recovering']);

export function complain(error) {
  toast(error.code === 'declined' ? t('adminDeclined') : t(known.has(error.code) ? error.code : 'failed'), true);
}

export function dialog(className, build, onclose) {
  const el = h(`dialog.${className}`, null);
  const close = value => { el.close(); el.remove(); onclose?.(value); };
  el.addEventListener('cancel', e => { e.preventDefault(); if (el.dataset.locked == null) close(null); });
  el.addEventListener('pointerdown', e => { if (e.target === el && el.dataset.locked == null) close(null); });
  build(el, close);
  document.body.append(el);
  el.showModal();
  return el;
}

export function confirm({ title, body, yes, no }) {
  return new Promise(resolve => dialog('sheet.sheet--small', (el, close) => el.append(
    h('h2', null, title), h('p.soft', null, body),
    h('div.sheet__end', null, h('button.plain', { onclick: () => close(false) }, no), h('button.go.go--small', { onclick: () => close(true), autofocus: true }, yes))), v => resolve(v === true)));
}
