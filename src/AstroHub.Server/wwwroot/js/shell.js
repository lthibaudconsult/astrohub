// Licensed under the Mozilla Public License 2.0.
// Coque Pupitre : barre du haut (onglets, FR|EN, nuit rouge, TSL, heure), rail des appareils, barre d'état.
// Les écrans s'enregistrent avec registerScreen(id, { mount(root), show?(), hide?() }).

import { el, svg, clear } from './dom.js';
import { t, getLanguage, setLanguage, onLanguageChange, fmtTime } from './i18n.js';
import { store, api } from './store.js';

export const TABS = ['shoot', 'plan', 'sky', 'gear', 'log'];
const CLASSIC_VIEW = { shoot: 'now', plan: 'plan', sky: 'sky', gear: 'gear', log: 'log' };

const RAIL = [
  { id: 'mount', role: 'Mount', key: 'ui.rail.mount', icon: ['M10 3v8M4 17l6-6 6 6M6 5l8 3'] },
  { id: 'guiding', role: 'Guider', key: 'ui.rail.guiding', icon: [['circle', { cx: 10, cy: 10, r: 5 }], 'M10 2v5M10 13v5M2 10h5M13 10h5'] },
  { id: 'focuser', role: 'Focuser', key: 'ui.rail.focuser', icon: [['circle', { cx: 10, cy: 10, r: 7 }], ['circle', { cx: 10, cy: 10, r: 2.5 }]] },
  { id: 'filters', role: 'FilterWheel', key: 'ui.rail.filters', icon: [['circle', { cx: 10, cy: 10, r: 7 }], ['circle', { cx: 10, cy: 6, r: 1.6 }], ['circle', { cx: 6.5, cy: 12, r: 1.6 }], ['circle', { cx: 13.5, cy: 12, r: 1.6 }]] },
  { id: 'solver', role: null, key: 'ui.rail.solver', icon: ['M3 3h14v14H3zM3 10h14M10 3v14'] },
];

const screens = new Map();
let current = null;
let deviceHandler = () => { location.hash = '#gear'; };
const refs = {};

/** Le tiroir des appareils (étape 9) remplace ce comportement par défaut. */
export function setDeviceHandler(fn) { deviceHandler = fn; }

export function registerScreen(id, def) {
  screens.set(id, { ...def, root: null });
  if (refs.screen && currentTab() === id) route();
}

/** Applique les traductions aux éléments marqués data-i18n / data-i18n-label / data-i18n-title. */
export function relabel(root = document) {
  root.querySelectorAll('[data-i18n]').forEach((n) => { n.textContent = t(n.dataset.i18n); });
  root.querySelectorAll('[data-i18n-label]').forEach((n) => { n.setAttribute('aria-label', t(n.dataset.i18nLabel)); });
  root.querySelectorAll('[data-i18n-title]').forEach((n) => { n.title = t(n.dataset.i18nTitle); });
}

export function notify(text, kind = 'warn') {
  const n = refs.toast;
  if (!n) return;
  n.textContent = text || '';
  n.dataset.kind = kind;
  n.hidden = !text;
  clearTimeout(notify.timer);
  if (text) notify.timer = setTimeout(() => { n.hidden = true; }, 9000);
}

/** Lance une action liée à un bouton : désactive le bouton, affiche l'erreur traduite. */
export async function run(button, fn) {
  if (button) button.disabled = true;
  try { return await fn(); } catch (e) { notify(e.message, 'error'); return undefined; } finally { if (button) button.disabled = false; }
}

const currentTab = () => {
  const h = location.hash.slice(1);
  return TABS.includes(h) ? h : 'shoot';
};

function route() {
  const id = currentTab();
  if (current && current.id !== id) {
    const prev = screens.get(current.id);
    if (prev && prev.hide) prev.hide();
    if (current.node) current.node.hidden = true;
  }
  refs.tabs.forEach((a) => { if (a.dataset.tab === id) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); });

  const def = screens.get(id);
  let node = refs.screen.querySelector(`[data-screen="${id}"]`);
  if (!node) { node = el('section', { class: 'screen-pane', dataset: { screen: id } }); refs.screen.append(node); }
  if (def && !def.root) { clear(node); def.root = node; def.mount(node); }
  if (!def) renderPlaceholder(node, id);
  node.hidden = false;
  current = { id, node };
  if (def && def.show) def.show();
}

function renderPlaceholder(node, id) {
  clear(node);
  node.append(el('div', { class: 'placeholder' },
    el('p', { 'data-i18n': 'ui.screen.soon' }, t('ui.screen.soon')),
    el('a', { class: 'btn', href: `/classic/#${CLASSIC_VIEW[id]}`, 'data-i18n': 'ui.screen.classic' }, t('ui.screen.classic'))));
}

function setNight(on) {
  document.documentElement.dataset.night = on ? 'red' : '';
  refs.night.setAttribute('aria-pressed', on ? 'true' : 'false');
  const meta = document.querySelector('meta[name=theme-color]');
  if (meta) meta.content = on ? '#000000' : '#0b0b0a';
  try { localStorage.setItem('astrohub.night', on ? 'red' : ''); } catch { /* stockage indisponible */ }
  window.dispatchEvent(new CustomEvent('ah:night', { detail: on }));
}

function renderLangButtons() {
  for (const b of refs.lang) b.setAttribute('aria-pressed', b.dataset.lang === getLanguage() ? 'true' : 'false');
}

async function changeLanguage(lang) {
  if (lang === getLanguage()) return;
  await setLanguage(lang);
  // Le serveur rédige ses textes de repli dans la langue du profil : on l'aligne (route dédiée, rien d'autre n'est réécrit).
  try { await api('/profile/language', { language: lang }, 'PUT'); } catch { /* hors ligne : la langue reste appliquée côté écran */ }
}

/** Temps sidéral local (heures) pour une longitude est positive. */
export function localSiderealHours(date, longitudeDeg) {
  const jd = date.getTime() / 86400000 + 2440587.5;
  const gmst = 280.46061837 + 360.98564736629 * (jd - 2451545);
  return ((((gmst + longitudeDeg) % 360) + 360) % 360) / 15;
}

const hms = (hours) => {
  const s = Math.floor(hours * 3600);
  return [Math.floor(s / 3600), Math.floor((s % 3600) / 60), s % 60].map((v) => String(v).padStart(2, '0')).join(':');
};

function tick() {
  const now = new Date();
  refs.clock.textContent = fmtTime(now, false);
  const lon = store.status?.observer?.longitude;
  refs.lst.textContent = `${t('ui.lst')} ${typeof lon === 'number' ? hms(localSiderealHours(now, lon)) : '--:--:--'}`;
}

function roleState(status, role) {
  return (status?.equipment?.roles || []).find((r) => r.role === role);
}

function renderRail(status) {
  for (const b of refs.rail) {
    const item = RAIL.find((r) => r.id === b.dataset.device);
    const ok = item.role ? roleState(status, item.role)?.connected === true : status?.solver?.available === true;
    const label = t(item.role ? `role.${item.role}` : 'ui.device.solver');
    b.classList.toggle('off', !ok);
    // Appareil absent : l'icône est grisée et la raison est dite (lecteur d'écran et infobulle).
    const reason = ok ? '' : t(item.role ? `block.unavailable.${item.role}` : 'block.unavailable.Solver');
    b.setAttribute('aria-label', reason ? `${label} — ${reason}` : label);
    b.title = reason;
  }
}

function renderStatusBar(status) {
  const mount = roleState(status, 'Mount');
  const focuser = roleState(status, 'Focuser');
  const m = mount?.details;
  refs.sbMount.textContent = mount?.connected
    ? `${mount.device || t('role.Mount')} · ${m?.parked ? t('ui.status.parked') : t('ui.status.tracking')}`
    : t('ui.status.noMount');
  refs.sbAltAz.textContent = m && typeof m.altitude === 'number'
    ? t('ui.status.altaz', { alt: Math.round(m.altitude), az: Math.round(m.azimuth) }) : '';
  refs.sbAltAz.hidden = !refs.sbAltAz.textContent;
  refs.sbFocus.textContent = focuser?.connected && typeof focuser.details?.position === 'number'
    ? t('ui.status.focus', { pos: focuser.details.position }) : '';
  refs.sbFocus.hidden = !refs.sbFocus.textContent;
  refs.sbActivity.textContent = status?.equipment?.activeExposure || '';
  const connected = (status?.equipment?.roles || []).filter((r) => r.connected).length;
  refs.sbDevices.textContent = t('ui.status.devices', { n: connected });
}

function renderConnection() {
  refs.sbConn.textContent = store.connected
    ? t('ui.conn.online', { n: store.status?.server?.clients ?? 1 })
    : t('ui.conn.offline');
  refs.sbConn.dataset.state = store.connected ? 'on' : 'off';
}

function tabLink(id) {
  return el('a', { class: 'tab', href: `#${id}`, dataset: { tab: id }, 'data-i18n': `ui.tab.${id}` }, t(`ui.tab.${id}`));
}

function railButton(item) {
  return el('button', { class: 'rail-btn', type: 'button', dataset: { device: item.id }, 'data-i18n-label': item.role ? `role.${item.role}` : 'ui.device.solver', 'aria-label': t(item.role ? `role.${item.role}` : 'ui.device.solver'), onclick: () => deviceHandler(item.id) },
    svg('0 0 20 20', item.icon), el('span', { 'data-i18n': item.key }, t(item.key)));
}

export function buildShell(host) {
  refs.tabs = TABS.map(tabLink);
  refs.lang = ['fr', 'en'].map((l) => el('button', { class: 'seg', type: 'button', dataset: { lang: l }, onclick: () => changeLanguage(l) }, l.toUpperCase()));
  refs.night = el('button', { class: 'night', type: 'button', 'aria-pressed': 'false', 'data-i18n-label': 'ui.night.label', 'aria-label': t('ui.night.label'),
    onclick: () => setNight(document.documentElement.dataset.night !== 'red') },
    svg('0 0 20 20', ['M16 12.5A6.5 6.5 0 1 1 7.5 4a5.2 5.2 0 0 0 8.5 8.5z']), el('span', { 'data-i18n': 'ui.night.short' }, t('ui.night.short')));
  refs.lst = el('span', { class: 'lst' });
  refs.clock = el('span', { class: 'clock' });
  refs.rail = RAIL.map(railButton);
  refs.screen = el('main', { class: 'screen', id: 'screen', tabindex: '-1' });
  refs.toast = el('div', { class: 'toast', role: 'status', 'aria-live': 'polite', hidden: true });
  refs.sbMount = el('span', { class: 'sb strong' });
  refs.sbAltAz = el('span', { class: 'sb' });
  refs.sbFocus = el('span', { class: 'sb' });
  refs.sbActivity = el('span', { class: 'sb activity' });
  refs.sbConn = el('span', { class: 'sb end conn' });
  refs.sbDevices = el('span', { class: 'sb end strong' });

  host.append(
    el('a', { class: 'skip', href: '#screen', 'data-i18n': 'ui.skip' }, t('ui.skip')),
    el('div', { class: 'shell' },
      el('header', { class: 'top' },
        el('div', { class: 'brand', 'aria-hidden': 'true' }, 'AH'),
        el('nav', { class: 'tabs', 'data-i18n-label': 'ui.tabs.label', 'aria-label': t('ui.tabs.label') }, refs.tabs),
        el('div', { class: 'top-end' },
          el('div', { class: 'segmented', role: 'group', 'data-i18n-label': 'ui.lang.label', 'aria-label': t('ui.lang.label') }, refs.lang),
          refs.night, refs.lst, refs.clock)),
      el('div', { class: 'body' },
        el('aside', { class: 'rail', 'data-i18n-label': 'ui.rail.label', 'aria-label': t('ui.rail.label') },
          refs.rail,
          el('div', { class: 'grow' }),
          el('a', { class: 'rail-btn', href: '#gear', 'data-i18n-label': 'ui.tab.gear', 'aria-label': t('ui.tab.gear') },
            svg('0 0 20 20', ['M4 6h12M4 10h12M4 14h12', ['circle', { cx: 7, cy: 6, r: 1.5 }], ['circle', { cx: 13, cy: 10, r: 1.5 }], ['circle', { cx: 9, cy: 14, r: 1.5 }]]),
            el('span', { 'data-i18n': 'ui.rail.gear' }, t('ui.rail.gear')))),
        refs.screen),
      el('footer', { class: 'statusbar' },
        refs.sbMount, refs.sbAltAz, refs.sbFocus, refs.sbActivity, el('span', { class: 'grow' }), refs.sbConn, refs.sbDevices),
      refs.toast));

  let night = '';
  try { night = localStorage.getItem('astrohub.night') || ''; } catch { /* stockage indisponible */ }
  setNight(night === 'red');
  renderLangButtons();
  renderConnection();
  renderStatusBar(null);
  renderRail(null);

  window.addEventListener('hashchange', route);
  store.subscribe((s) => { renderStatusBar(s); renderRail(s); renderConnection(); });
  store.on('connection', renderConnection);
  onLanguageChange(() => {
    relabel(document);
    renderLangButtons();
    renderConnection();
    renderStatusBar(store.status);
    renderRail(store.status);
    tick();
    if (current && !screens.get(current.id)) renderPlaceholder(current.node, current.id);
  });
  tick();
  setInterval(tick, 1000);
  route();
}
