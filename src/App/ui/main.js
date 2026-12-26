import { app, ask, on, t } from './js/core.js';
import { applyLook, confirm, drawBar, onRedraw } from './js/shell.js';
import { redrawHome, showHome } from './js/home.js';
import { redrawWork } from './js/work.js';
import { lookForUpdate } from './js/about.js';

const start = await ask('init');
Object.assign(app, { settings: start.settings, sessions: start.sessions, version: start.version, admin: start.admin, language: start.settings.language, theme: start.settings.theme });
applyLook();
drawBar();
onRedraw(() => { redrawHome(); redrawWork(); });
await document.fonts.ready;
showHome();
if (start.settings.checkUpdates) lookForUpdate();

let asking = false;
on('closing', async ({ recovering }) => {
  if (asking) return;
  asking = true;
  if (await confirm({ title: t('closeTitle'), body: t(recovering ? 'closeSaving' : 'closeBody'), yes: t(recovering ? 'closeYesSaving' : 'closeYes'), no: t('stay') })) ask('close');
  asking = false;
});
