// Licensed under the Mozilla Public License 2.0.
// Écran « Prise de vue » : tableau de bord en blocs.
// Large (≥ 700 px) : GridStack 12 colonnes, cellules de 56 px, filets partagés. Étroit : une colonne ordonnée.
// Mode « Disposition » : déplacer, redimensionner, masquer, ajouter, puis Enregistrer / Annuler / Réinitialiser.

import { el, clear } from './dom.js';
import { t, onLanguageChange } from './i18n.js';
import { store, apiJson } from './store.js';
import { registerScreen, run, notify } from './shell.js';
import { resolve, moveUp, moveDown, setHidden, FACTORY, COLUMNS } from './layout-model.js';
import * as registry from './blocks/registry.js';
import { hostBlock } from './blocks/host.js';

const WIDE = window.matchMedia('(min-width: 700px)');

const state = {
  root: null,
  saved: null,        // LayoutBook du serveur ({ wide, narrow } ; null = usine)
  draft: null,        // disposition en cours d'édition (mode courant)
  editing: false,
  grid: null,         // instance GridStack (écran large)
  mounted: new Map(), // id -> bloc hébergé { refresh, destroy }
  visible: false,
};

const mode = () => (WIDE.matches ? 'wide' : 'narrow');
const blockIds = () => registry.all().map((b) => b.id);
const nameOf = (id) => t(registry.get(id)?.titleKey || id);

// ------------------------------------------------------------------ blocs

function mountBlock(id, body) {
  state.mounted.set(id, hostBlock(id, body));
}

function destroyAll() {
  for (const hosted of state.mounted.values()) hosted.destroy();
  state.mounted.clear();
  if (state.grid) { state.grid.destroy(false); state.grid = null; }
}

function blockFrame(id, list) {
  const name = nameOf(id);
  const head = el('header', { class: 'block-head' }, el('h2', { class: 'block-title' }, name));
  if (state.editing) {
    const tools = el('div', { class: 'block-tools' });
    if (mode() === 'narrow') {
      const i = list.findIndex((p) => p.id === id);
      tools.append(
        el('button', { class: 'icon-btn', type: 'button', 'aria-label': t('ui.layout.up', { name }), disabled: i <= 0, onclick: () => { state.draft = moveUp(state.draft, id); render(); } }, '↑'),
        el('button', { class: 'icon-btn', type: 'button', 'aria-label': t('ui.layout.down', { name }), disabled: i >= list.length - 1, onclick: () => { state.draft = moveDown(state.draft, id); render(); } }, '↓'));
    }
    tools.append(el('button', { class: 'icon-btn', type: 'button', 'aria-label': t('ui.layout.hide', { name }), onclick: () => hide(id) }, '×'));
    head.append(tools);
  }
  const body = el('div', { class: 'block-body' });
  const frame = el('section', { class: 'block', dataset: { block: id }, 'aria-label': name }, head, body);
  return { frame, body };
}

// ------------------------------------------------------------------ disposition

function current() {
  return state.editing ? state.draft : resolve(state.saved, blockIds(), mode());
}

/** Lit la grille GridStack dans la disposition en cours d'édition (positions et tailles). */
function captureGrid() {
  if (!state.grid || !state.editing) return;
  const items = state.grid.save(false);
  state.draft = state.draft.map((p) => {
    const it = items.find((q) => q.id === p.id);
    return it ? { ...p, x: it.x ?? p.x, y: it.y ?? p.y, w: it.w ?? p.w, h: it.h ?? p.h } : p;
  });
}

function hide(id) {
  captureGrid();
  state.draft = setHidden(state.draft, id, true);
  render();
}

function show(id) {
  captureGrid();
  const bottom = state.draft.filter((p) => !p.hidden).reduce((m, p) => Math.max(m, p.y + p.h), 0);
  state.draft = state.draft.map((p) => (p.id === id ? { ...p, hidden: false, y: mode() === 'wide' ? bottom : p.y } : p));
  render();
}

function startEditing() {
  state.draft = resolve(state.saved, blockIds(), mode());
  state.editing = true;
  render();
}

function cancelEditing() {
  state.editing = false;
  state.draft = null;
  render();
}

async function save(button) {
  captureGrid();
  const book = { wide: state.saved?.wide ?? null, narrow: state.saved?.narrow ?? null };
  book[mode()] = state.draft.map(({ id, x, y, w, h, hidden }) => ({ id, x, y, w, h, hidden }));
  await run(button, async () => {
    state.saved = await apiJson('/layout', book, 'PUT');
    state.editing = false;
    state.draft = null;
    render();
    notify(t('ui.layout.saved'), 'ok');
  });
}

function resetDraft() {
  state.draft = FACTORY[mode()].filter((p) => blockIds().includes(p.id)).map((p) => ({ ...p }));
  // Les blocs enregistrés mais absents de la disposition d'usine restent proposés.
  state.draft = resolve({ [mode()]: state.draft }, blockIds(), mode());
  render();
}

// ------------------------------------------------------------------ rendu

function toolbar() {
  if (!state.editing) {
    return el('div', { class: 'dash-bar' },
      el('button', { class: 'btn', type: 'button', onclick: startEditing }, t('ui.layout.edit')));
  }
  const hidden = state.draft.filter((p) => p.hidden);
  const add = el('select', { class: 'select', 'aria-label': t('ui.layout.add'), disabled: hidden.length === 0,
    onchange: (e) => { if (e.target.value) show(e.target.value); } },
    el('option', { value: '' }, hidden.length ? t('ui.layout.add') : t('ui.layout.addNone')),
    hidden.map((p) => el('option', { value: p.id }, nameOf(p.id))));
  return el('div', { class: 'dash-bar editing' },
    el('span', { class: 'dash-hint' }, t(mode() === 'wide' ? 'ui.layout.hintWide' : 'ui.layout.hintNarrow')),
    add,
    el('button', { class: 'btn', type: 'button', onclick: resetDraft }, t('ui.layout.reset')),
    el('button', { class: 'btn', type: 'button', onclick: cancelEditing }, t('ui.layout.cancel')),
    el('button', { class: 'btn primary', type: 'button', onclick: (e) => save(e.currentTarget) }, t('ui.layout.save')));
}

function render() {
  if (!state.root) return;
  destroyAll();
  clear(state.root);
  const list = current();
  const visible = list.filter((p) => !p.hidden && registry.get(p.id));
  state.root.append(toolbar());

  if (visible.length === 0) {
    state.root.append(el('p', { class: 'dash-empty' }, registry.all().length ? t('ui.layout.empty') : t('ui.layout.noBlocks')));
    return;
  }

  if (mode() === 'wide' && window.GridStack) {
    const host = el('div', { class: 'grid-stack dash-grid' });
    state.root.append(host);
    state.grid = window.GridStack.init({
      column: COLUMNS, cellHeight: 56, margin: 0, float: false, animate: false,
      staticGrid: !state.editing, handle: '.block-head', alwaysShowResizeHandle: 'mobile',
    }, host);
    state.grid.batchUpdate();
    for (const p of visible) {
      const b = registry.get(p.id);
      const { frame, body } = blockFrame(p.id, visible);
      const item = el('div', { class: 'grid-stack-item' }, el('div', { class: 'grid-stack-item-content' }, frame));
      state.grid.makeWidget(item, { id: p.id, x: p.x, y: p.y, w: p.w, h: p.h, minW: b.min?.w || 2, minH: b.min?.h || 2 });
      mountBlock(p.id, body);
    }
    state.grid.batchUpdate(false);
  } else {
    const col = el('div', { class: 'dash-col' });
    state.root.append(col);
    for (const p of visible) {
      const { frame, body } = blockFrame(p.id, visible);
      frame.style.minHeight = `${p.h * 56}px`;
      col.append(frame);
      mountBlock(p.id, body);
    }
  }
}

function onStatus(status) {
  if (!state.visible) return;
  for (const hosted of state.mounted.values()) hosted.refresh(status);
}

async function loadLayout() {
  try { state.saved = await apiJson('/layout'); } catch { state.saved = null; }
  if (!state.editing) render();
}

registerScreen('shoot', {
  mount(root) {
    state.root = el('div', { class: 'dash' });
    root.append(state.root);
    render();
    loadLayout();
    store.subscribe(onStatus);
    // Disposition changée depuis un autre écran : on l'applique, sauf pendant une édition locale.
    store.on('layout', (layout) => { state.saved = layout; if (!state.editing) render(); });
    store.on('connection', (on) => { if (on) loadLayout(); });
    registry.onChange(() => { if (state.editing) state.draft = resolve({ [mode()]: state.draft }, blockIds(), mode()); render(); });
    onLanguageChange(() => { if (state.editing) captureGrid(); render(); });
    WIDE.addEventListener('change', () => { if (state.editing) cancelEditing(); else render(); });
  },
  show() { state.visible = true; onStatus(store.status); },
  hide() { state.visible = false; },
});
