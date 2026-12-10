// Licensed under the Mozilla Public License 2.0.
// État partagé du client. Le serveur possède tout l'état : on affiche ce que /ws pousse et on envoie des commandes à /api.

import { t, tMessage } from './i18n.js';

export const store = {
  status: null,
  journal: [],
  connected: false,
  /** Cible choisie dans le bloc Pointage : { name, raHours, decDegrees } ou null. */
  target: null,
  /** Événements locaux entre blocs : 'review' (entrée d'historique ou null = direct), 'target'. */
  emit(type, payload) { emit(type, payload); },
  subscribe(fn) { statusListeners.add(fn); if (this.status) safe(fn, this.status); return () => statusListeners.delete(fn); },
  /** Messages temps réel : 'image', 'event', 'journal', 'layout', 'connection' ; locaux : 'review', 'target'. */
  on(type, fn) {
    if (!typeListeners.has(type)) typeListeners.set(type, new Set());
    typeListeners.get(type).add(fn);
    return () => typeListeners.get(type).delete(fn);
  },
};

const statusListeners = new Set();
const typeListeners = new Map();
let retry = 0;
let socket = null;

function safe(fn, arg) { try { fn(arg); } catch (e) { console.error(e); } }
function emit(type, payload) { for (const fn of typeListeners.get(type) || []) safe(fn, payload); }

function setConnected(on) {
  if (store.connected === on) return;
  store.connected = on;
  emit('connection', on);
}

export function connect() {
  const ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws');
  socket = ws;
  ws.onopen = () => { retry = 0; setConnected(true); };
  ws.onmessage = (m) => {
    let msg;
    try { msg = JSON.parse(m.data); } catch { return; }
    switch (msg.type) {
      case 'status':
        store.status = msg;
        for (const fn of statusListeners) safe(fn, msg);
        break;
      case 'event':
        store.journal.push(msg.event);
        if (store.journal.length > 500) store.journal.splice(0, 100);
        emit('event', msg.event);
        break;
      case 'journal':
        store.journal = msg.entries || [];
        emit('journal', store.journal);
        break;
      case 'image':
        if (store.status) store.status.image = msg.image;
        emit('image', msg);
        break;
      case 'layout':
        emit('layout', msg.layout);
        break;
    }
  };
  ws.onclose = () => {
    if (socket !== ws) return;
    setConnected(false);
    setTimeout(connect, Math.min(10000, 500 * 2 ** retry++));
  };
}

/** Erreur de l'API : message déjà traduit + code et arguments du serveur. */
export class ApiError extends Error {
  constructor(message, status, code, args) { super(message); this.status = status; this.code = code; this.args = args; }
}

export async function api(path, body, method) {
  let res;
  try {
    res = await fetch('/api' + path, {
      method: method || (body === undefined ? 'GET' : 'POST'),
      headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : typeof body === 'string' ? body : JSON.stringify(body),
    });
  } catch {
    throw new ApiError(t('ui.error.offline'), 0);
  }
  if (!res.ok) {
    let problem = {};
    try { problem = await res.json(); } catch { /* corps vide */ }
    const text = tMessage({ code: problem.code, args: problem.args, message: problem.detail || problem.title }) || t('ui.error.http', { status: res.status });
    throw new ApiError(text, res.status, problem.code, problem.args);
  }
  return res;
}

export const apiJson = async (path, body, method) => (await api(path, body, method)).json();
