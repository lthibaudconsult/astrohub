// Licensed under the Mozilla Public License 2.0.
// Traduction côté client : dictionnaires plats /i18n/<langue>.json, gabarits {nom}, nombres dans la langue.
// Aucun accès au DOM au chargement : le module est testé sous Node (tests/web).

export const LANGUAGES = ['fr', 'en'];
const STORAGE_KEY = 'astrohub.lang';

let language = 'en';
let dictionary = {};
const listeners = new Set();

/** Remplace le dictionnaire courant (tests, ou après chargement). */
export function setDictionary(lang, dict) {
  language = LANGUAGES.includes(lang) ? lang : 'en';
  dictionary = dict || {};
}

export const getLanguage = () => language;

/** Langue initiale : choix mémorisé, sinon langue du navigateur (fr / en), sinon anglais. */
export function pickInitialLanguage(navigatorLanguage, stored) {
  if (LANGUAGES.includes(stored)) return stored;
  const nav = String(navigatorLanguage || '').toLowerCase();
  if (nav.startsWith('fr')) return 'fr';
  return 'en';
}

export async function loadLanguage(lang) {
  const target = LANGUAGES.includes(lang) ? lang : 'en';
  let dict = {};
  try {
    const res = await fetch(`/i18n/${target}.json`, { cache: 'no-cache' });
    if (res.ok) dict = await res.json();
  } catch { /* hors ligne : les clés s'affichent telles quelles */ }
  setDictionary(target, dict);
  if (typeof document !== 'undefined') document.documentElement.lang = target;
  return target;
}

/** Change la langue, la mémorise et redéclenche le rendu des abonnés. */
export async function setLanguage(lang) {
  const target = await loadLanguage(lang);
  try { localStorage.setItem(STORAGE_KEY, target); } catch { /* stockage indisponible */ }
  for (const fn of listeners) { try { fn(target); } catch (e) { console.error(e); } }
  return target;
}

export function storedLanguage() {
  try { return localStorage.getItem(STORAGE_KEY); } catch { return null; }
}

export function onLanguageChange(fn) { listeners.add(fn); return () => listeners.delete(fn); }

function formatValue(v) {
  if (typeof v === 'number') return fmtNumber(v);
  return v == null ? '' : String(v);
}

function fill(template, args) {
  if (!args) return template;
  return template.replace(/\{(\w+)\}/g, (whole, name) => (Object.prototype.hasOwnProperty.call(args, name) ? formatValue(args[name]) : whole));
}

/** Texte d'une clé ; clé absente → la clé elle-même (jamais une case vide). */
export function t(key, args) {
  const template = dictionary[key];
  return template === undefined ? key : fill(template, args);
}

export const has = (key) => dictionary[key] !== undefined;

/**
 * Message du serveur {code, args, message} : traduit par le code s'il est connu,
 * sinon le texte de repli du serveur, sinon le code.
 */
export function tMessage(m) {
  if (!m) return '';
  if (m.code && dictionary[m.code] !== undefined) return fill(dictionary[m.code], m.args);
  return m.message || m.code || '';
}

export function fmtNumber(v, digits) {
  if (typeof v !== 'number' || !Number.isFinite(v)) return '—';
  const opts = digits === undefined ? { maximumFractionDigits: 3 } : { minimumFractionDigits: digits, maximumFractionDigits: digits };
  return new Intl.NumberFormat(language, opts).format(v);
}

export function fmtTime(iso, withSeconds = true) {
  const d = iso instanceof Date ? iso : new Date(iso);
  if (Number.isNaN(d.getTime())) return '—';
  return d.toLocaleTimeString(language, withSeconds ? { hour: '2-digit', minute: '2-digit', second: '2-digit' } : { hour: '2-digit', minute: '2-digit' });
}

export function fmtDuration(seconds) {
  const s = Math.max(0, Math.round(seconds || 0));
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60;
  if (h) return `${h} h ${String(m).padStart(2, '0')}`;
  if (m) return `${m} min ${String(r).padStart(2, '0')} s`;
  return `${r} s`;
}
