import { text } from './text.js';

const waiting = new Map();
const listeners = new Map();
let next = 1;

chrome.webview.addEventListener('message', ({ data }) => {
  if (data.event) {
    for (const f of listeners.get(data.event) ?? []) f(data.data);
    return;
  }
  const call = waiting.get(data.id);
  waiting.delete(data.id);
  if (!call) return;
  if (data.error) call.reject(Object.assign(new Error(data.detail ?? data.error), { code: data.error }));
  else call.resolve(data.result);
});

export function ask(cmd, args = {}) {
  return new Promise((resolve, reject) => {
    const id = next++;
    waiting.set(id, { resolve, reject });
    chrome.webview.postMessage({ id, cmd, args });
  });
}

export function on(event, f) {
  if (!listeners.has(event)) listeners.set(event, new Set());
  listeners.get(event).add(f);
  return () => listeners.get(event).delete(f);
}

export const app = { language: 'en', theme: 'dark', admin: false, settings: {}, sessions: [], version: '', update: null };

export function t(key, values) {
  const s = text[app.language][key] ?? key;
  return values ? s.replace(/\{(\w+)\}/g, (_, k) => values[k] ?? '') : s;
}

const locale = () => (app.language === 'fa' ? 'fa-IR' : 'en-US');
const formats = new Map();

function format(kind, options, value) {
  const key = locale() + JSON.stringify(options);
  if (!formats.has(key)) formats.set(key, new Intl[kind](locale(), options));
  return formats.get(key).format(value);
}

export const num = (n, digits = 0) => format('NumberFormat', { minimumFractionDigits: 0, maximumFractionDigits: digits }, n);
export const plain = n => format('NumberFormat', { useGrouping: false }, n);
export const percent = (f, digits = 0) => format('NumberFormat', { style: 'percent', maximumFractionDigits: digits }, f);
export const day = d => format('DateTimeFormat', { year: 'numeric', month: 'short', day: 'numeric' }, new Date(d));
export const moment = d => format('DateTimeFormat', { year: 'numeric', month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' }, new Date(d));

export function size(bytes, digits) {
  const units = text[app.language].units;
  let i = 0;
  while (bytes >= 1023.5 && i < units.length - 1) { bytes /= 1024; i++; }
  return `${num(bytes, digits ?? (i < 2 || bytes >= 100 ? 0 : bytes >= 10 ? 1 : 2))}\u00a0${units[i]}`;
}

export function duration(seconds) {
  if (seconds < 55) return t('seconds', { n: num(Math.max(1, Math.round(seconds / 5) * 5)) });
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return t('minutes', { n: num(minutes) });
  const hours = Math.floor(minutes / 60);
  const rest = hours >= 10 ? 0 : Math.round((minutes % 60) / 5) * 5;
  if (rest === 60) return t('hours', { n: num(hours + 1) });
  return rest ? t('and', { a: t('hours', { n: num(hours) }), b: t('minutes', { n: num(rest) }) }) : t('hours', { n: num(hours) });
}

export function clock(seconds) {
  const s = Math.round(seconds);
  const two = n => num(n).padStart(2, app.language === 'fa' ? '۰' : '0');
  return s >= 3600 ? `${num(Math.floor(s / 3600))}:${two(Math.floor(s / 60) % 60)}:${two(s % 60)}` : `${num(Math.floor(s / 60))}:${two(s % 60)}`;
}

export function h(tag, props, ...children) {
  const [name, ...classes] = tag.split('.');
  const el = document.createElement(name || 'div');
  if (classes.length) el.className = classes.join(' ');
  for (const [k, v] of Object.entries(props ?? {})) {
    if (v == null || v === false) continue;
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k === 'style') for (const [p, x] of Object.entries(v)) el.style.setProperty(p, x);
    else if (k === 'text') el.textContent = v;
    else if (k in el && typeof v !== 'string') el[k] = v;
    else el.setAttribute(k, v === true ? '' : v);
  }
  el.append(...children.flat(3).filter(c => c != null && c !== false));
  return el;
}

/** Latin fragments such as paths and drive letters keep their own direction inside Persian text. */
export const latin = s => h('bdi.latin', { dir: 'ltr' }, s);

export const calm = matchMedia('(prefers-reduced-motion: reduce)');

export async function swap(change, kind) {
  if (!document.startViewTransition || calm.matches) return change();
  document.documentElement.dataset.move = kind;
  const move = document.startViewTransition(change);
  await move.finished.finally(() => delete document.documentElement.dataset.move);
}
