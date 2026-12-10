// Licensed under the Mozilla Public License 2.0.
// Tiroir du rail : ouvre un bloc par-dessus l'écran courant, collé au rail gauche.
// <dialog> modal : Échap ferme, le focus reste dans le tiroir puis revient au bouton du rail.

import { el, clear } from './dom.js';
import { t, onLanguageChange } from './i18n.js';
import { store } from './store.js';
import * as registry from './blocks/registry.js';
import { hostBlock } from './blocks/host.js';

let dialog = null, titleNode = null, body = null, hosted = null, currentId = null, offStatus = null;

function build() {
  titleNode = el('h2', { class: 'block-title', id: 'drawer-title' });
  body = el('div', { class: 'block-body drawer-body' });
  const close = el('button', { class: 'icon-btn', type: 'button', 'aria-label': t('ui.drawer.close'), 'data-i18n-label': 'ui.drawer.close', onclick: () => dialog.close() }, '×');
  dialog = el('dialog', { class: 'drawer', 'aria-labelledby': 'drawer-title' },
    el('header', { class: 'block-head' }, titleNode, close),
    body);
  dialog.addEventListener('close', teardown);
  // Un appui hors du panneau (sur le voile) le ferme aussi.
  dialog.addEventListener('click', (e) => { if (e.target === dialog) dialog.close(); });
  document.body.append(dialog);
  onLanguageChange(() => { if (dialog.open && currentId) mount(currentId); });
}

function teardown() {
  if (hosted) hosted.destroy();
  hosted = null;
  currentId = null;
  if (offStatus) { offStatus(); offStatus = null; }
}

function mount(id) {
  if (hosted) hosted.destroy();
  clear(body);
  currentId = id;
  titleNode.textContent = t(registry.get(id).titleKey);
  dialog.querySelector('.icon-btn').setAttribute('aria-label', t('ui.drawer.close'));
  hosted = hostBlock(id, body);
}

/** Ouvre le bloc `blockId` dans le tiroir (le ferme s'il est déjà ouvert sur ce bloc). */
export function openDrawer(blockId) {
  if (!registry.get(blockId)) return;
  if (!dialog) build();
  if (dialog.open && currentId === blockId) { dialog.close(); return; }
  mount(blockId);
  if (!offStatus) offStatus = store.subscribe((s) => { if (hosted) hosted.refresh(s); });
  if (!dialog.open) dialog.showModal();
}
