// AstroHub web client core: no build step, no framework. The server owns all state;
// the page renders what /ws pushes and sends commands to /api.
'use strict';

const $ = (id) => document.getElementById(id);
const AH = { status: null, journal: [], exposure: null, ws: null, retry: 0, views: {}, listeners: [] };

function el(tag, props, ...children) {
  const n = document.createElement(tag);
  if (props) for (const [k, v] of Object.entries(props)) {
    if (v === undefined || v === null || v === false) continue;
    if (k === 'class') n.className = v;
    else if (k === 'text') n.textContent = v;
    else if (k === 'style' && typeof v === 'object') Object.assign(n.style, v);
    else if (k.startsWith('on') && typeof v === 'function') n.addEventListener(k.slice(2), v);
    else if (k === 'value') n.value = v;
    else if (k === 'checked' || k === 'selected' || k === 'disabled') n[k] = !!v;
    else n.setAttribute(k, v === true ? '' : v);
  }
  for (const c of children.flat(Infinity)) if (c != null && c !== false) n.append(c instanceof Node ? c : document.createTextNode(String(c)));
  return n;
}
const option = (value, label, selected) => el('option', { value, selected }, label);

const STATUS_FR = { Created: 'en attente', Running: 'en cours', Finished: 'terminé', Failed: 'échec', Skipped: 'sauté', Disabled: 'désactivé' };
const fmtTime = (iso) => new Date(iso).toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
const fmtDur = (s) => { s = Math.round(s || 0); const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60; return h ? `${h} h ${String(m).padStart(2, '0')}` : m ? `${m} min ${String(r).padStart(2, '0')} s` : `${r} s`; };

function pref(key, value) {
  try { if (value === undefined) return localStorage.getItem('astrohub.' + key); localStorage.setItem('astrohub.' + key, value); } catch { return null; }
}

// ---------------------------------------------------------------- navigation
function show(view) {
  document.querySelectorAll('.view').forEach((v) => (v.hidden = v.dataset.view !== view));
  document.querySelectorAll('.nav a').forEach((a) => { if (a.dataset.view === view) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); });
  AH.current = view;
  const v = AH.views[view];
  if (v && v.onShow) v.onShow();
}
window.addEventListener('hashchange', () => show(location.hash.slice(1) || 'now'));

// ---------------------------------------------------------------- red night mode
function setRed(on) {
  document.documentElement.dataset.red = on ? 'true' : 'false';
  $('redmode').setAttribute('aria-pressed', on ? 'true' : 'false');
  document.querySelector('meta[name=theme-color]').content = on ? '#000000' : '#0A0D13';
  pref('red', on ? '1' : '0');
  if (AH.views.sky && AH.views.sky.redraw) AH.views.sky.redraw();
}
$('redmode').addEventListener('click', () => setRed(document.documentElement.dataset.red !== 'true'));

// ---------------------------------------------------------------- API
async function api(path, body, method) {
  const res = await fetch('/api' + path, {
    method: method || (body === undefined ? 'GET' : 'POST'),
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : typeof body === 'string' ? body : JSON.stringify(body),
  });
  if (!res.ok) {
    let msg = `Erreur ${res.status}`;
    try { const p = await res.json(); msg = p.detail || p.title || msg; } catch { }
    throw new Error(msg);
  }
  return res;
}
const apiJson = async (path, body, method) => (await api(path, body, method)).json();

function banner(text, kind) {
  const b = $('banner'); b.textContent = text || ''; b.hidden = !text; b.dataset.kind = kind || 'warn';
  clearTimeout(banner.t); if (text) banner.t = setTimeout(() => { b.hidden = true; }, 9000);
}
async function run(button, fn) {
  if (button) button.disabled = true;
  try { return await fn(); } catch (e) { banner(e.message); } finally { if (button) button.disabled = false; }
}
function onStatus(fn) { AH.listeners.push(fn); }

// ---------------------------------------------------------------- realtime
function connect() {
  const ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws');
  AH.ws = ws;
  ws.onopen = () => { AH.retry = 0; };
  ws.onmessage = (m) => {
    const msg = JSON.parse(m.data);
    if (msg.type === 'status') { AH.status = msg; for (const fn of AH.listeners) { try { fn(msg); } catch (e) { console.error(e); } } }
    else if (msg.type === 'event') onEvent(msg.event);
    else if (msg.type === 'journal') { AH.journal = msg.entries; renderLog(); }
    else if (msg.type === 'image') { if (AH.status) AH.status.image = msg.image; renderImage(); }
  };
  ws.onclose = () => { setConn(false); setTimeout(connect, Math.min(10000, 500 * 2 ** AH.retry++)); };
}

function onEvent(e) {
  AH.journal.push(e);
  if (AH.journal.length > 500) AH.journal.splice(0, 100);
  // Messages à code (serveur traduit) : la progression de pose se lit dans les arguments, pas dans le texte.
  if (e.code === 'msg.item.exposing' && e.args)
    AH.exposure = { name: e.entityName, i: +e.args.i, n: +e.args.count, seconds: +e.args.seconds, start: Date.now() };
  if (e.entityType === 'TakeExposure' && (e.status === 'Finished' || e.status === 'Failed')) AH.exposure = null;
  renderLog();
}

function setConn(on, clients) {
  $('conn').classList.toggle('on', on);
  $('connText').textContent = on ? `Connecté · ${clients} écran${clients > 1 ? 's' : ''}` : 'Serveur injoignable…';
}

// ---------------------------------------------------------------- "Maintenant" view
function flatten(node, depth, out) { out.push({ node, depth }); for (const c of node.items || []) flatten(c, depth + 1, out); return out; }
function deepestRunning(node) {
  if (node.status !== 'Running') return null;
  for (const c of node.items || []) { const r = deepestRunning(c); if (r) return r; }
  return node;
}
const roleByName = (s, r) => (s.equipment.roles || []).find((x) => x.role === r);

onStatus((s) => {
  setConn(true, s.server.clients);
  const seq = s.sequence, tree = seq.tree;
  $('seqName').textContent = tree.name;
  $('seqSub').textContent = s.server.mode === 'sim' ? 'Simulation intégrée' : `INDI ${s.server.indi}${s.server.managedIndi ? ' · pilotes gérés' : ''}`;
  $('eta').textContent = fmtDur(seq.estimatedSeconds);
  $('startBtn').hidden = seq.running; $('stopBtn').hidden = !seq.running;
  $('pvBtn').disabled = seq.running || !!s.equipment.activeExposure;
  $('busy').hidden = !s.equipment.activeExposure && !AH.exposure;
  $('busy').textContent = s.equipment.activeExposure || 'Pose en cours…';

  const cur = deepestRunning(tree);
  if (seq.running && cur) {
    $('curName').textContent = cur.name;
    const tgt = flatten(tree, 0, []).find((x) => x.node.typeName === 'Core.Target' && x.node.status === 'Running');
    $('curDetail').textContent = [tgt ? tgt.node.name : null, cur.summary].filter(Boolean).join(' · ');
  } else {
    $('curName').textContent = seq.running ? 'En cours…' : seq.outcome === 'Completed' ? 'Séquence terminée' : seq.outcome === 'Cancelled' ? 'Séquence arrêtée' : 'Prêt';
    $('curDetail').textContent = (seq.outcome === 'Cancelled' ? 'Arrêtée à votre demande' : seq.error) || (seq.problems && seq.problems.length ? seq.problems.join(' ; ') : seq.running ? '' : 'Préparez un plan puis « Démarrer »');
  }
  if (!seq.running) AH.exposure = null;

  const list = $('planList'); list.replaceChildren();
  for (const { node, depth } of flatten(tree, 0, []).slice(1)) {
    const conds = (node.conditions || []).map((c) => c.summary ? `${c.type} ${c.summary}` : c.type).join(', ');
    list.append(el('li', { class: node.status === 'Running' ? 'running' : '', style: { paddingLeft: `${6 + (depth - 1) * 14}px` } },
      el('span', { class: 'sdot ' + node.status, 'aria-hidden': 'true' }),
      el('span', { class: 'txt' }, el('span', { class: 'name', text: node.name }), el('span', { class: 'sum', text: [node.summary, conds, STATUS_FR[node.status]].filter(Boolean).join(' · ') }))));
  }

  const ul = $('devList'); ul.replaceChildren();
  const roles = (s.equipment.roles || []).filter((r) => r.configured);
  if (!roles.length) ul.append(el('li', null, el('span', { class: 'muted small', text: 'Aucun appareil : voir Équipement' })));
  for (const r of roles) {
    const d = r.details || {};
    const value = d.temperature != null ? `${d.temperature.toFixed(1)} °C` : d.filters ? (d.filters[d.slot] || '') : d.position != null ? d.position : d.raHours != null ? `alt ${d.altitude.toFixed(0)}°` : d.light != null ? (d.light ? 'allumé' : 'éteint') : '';
    ul.append(el('li', null,
      el('span', { class: 'badge' + (r.connected ? '' : ' off'), text: r.connected ? 'OK' : (r.error ? '!' : 'OFF'), title: r.error || '' }),
      el('span', { class: 'txt' }, el('span', { class: 'n', text: r.device || r.wanted || '—' }), el('span', { class: 'r', text: r.label })),
      el('span', { class: 'mono small', text: value })));
  }
  if (s.equipment.error) banner(s.equipment.error);

  const pv = $('pvRole'); const camRoles = roles.filter((r) => ['Main', 'Guide', 'Finder', 'SlitViewer'].includes(r.role) && r.connected);
  const keep = pv.value;
  pv.replaceChildren(...camRoles.map((r) => option(r.role, r.label, r.role === keep)));
  renderImage(); renderExposure();
});

let shownImage = 0;
function renderImage() {
  const img = AH.status && AH.status.image;
  if (!img) return;
  if (img.id !== shownImage) { shownImage = img.id; $('image').src = img.url; }
  $('image').hidden = false; $('imageEmpty').hidden = true;
  const info = $('imgInfo'); info.hidden = false;
  info.textContent = `${img.role} · ${img.exposureSeconds} s · ${img.width}×${img.height} · médiane ${img.median} · ${fmtTime(img.time)}`;
}

function renderExposure() {
  const e = AH.exposure;
  if (!e) { $('expBar').style.width = '0%'; $('expText').textContent = AH.status && AH.status.sequence.running ? 'entre deux poses' : '—'; $('expPct').textContent = ''; return; }
  const elapsed = Math.min(e.seconds, (Date.now() - e.start) / 1000), pct = e.seconds > 0 ? Math.round(100 * elapsed / e.seconds) : 100;
  $('expBar').style.width = pct + '%';
  $('expText').textContent = `pose ${e.i} / ${e.n} · ${elapsed.toFixed(0)} s / ${e.seconds} s`;
  $('expPct').textContent = pct + ' %';
}

function renderLog() {
  const line = (e) => el('li', { class: e.status }, el('time', { class: 'mono', text: fmtTime(e.time) }), el('span', { text: `${e.entityName}${e.message ? ' — ' + e.message : ' : ' + (STATUS_FR[e.status] || e.status)}` }));
  const recent = AH.journal.slice(-200).reverse();
  $('miniLog').replaceChildren(...recent.slice(0, 30).map(line));
  $('fullLog').replaceChildren(...recent.map(line));
}

// ---------------------------------------------------------------- pointing (solve + auto-goto)
AH.target = null; // { raHours, decDegrees, name }
function setTarget(t) {
  AH.target = t;
  $('tgtName').textContent = t ? t.name : '—';
  $('tgtCoord').textContent = t ? `${Astro.fmtRa(t.raHours * 15)} ${Astro.fmtDec(t.decDegrees)}` : '';
  updatePointButtons();
}
function updatePointButtons() {
  const s = AH.status, busy = s && (s.sequence.running || s.equipment.activeExposure);
  const solverOk = s && s.solver && s.solver.available;
  $('solveBtn').disabled = !!busy || !solverOk;
  $('centerBtn').disabled = !!busy || !solverOk || !AH.target;
}
$('tgtPick').addEventListener('click', () => Catalog.openPicker((o) => setTarget({ raHours: o.ra / 15, decDegrees: o.dec, name: (o.n && o.n[0]) || 'Cible' })));
$('solveBtn').addEventListener('click', (e) => run(e.currentTarget, async () => {
  const r = await apiJson('/solve', { seconds: Number($('pvSec').value), role: $('pvRole').value || 'Main' });
  banner(r.success ? `Résolu : ${Astro.fmtRa(r.raHours * 15)} ${Astro.fmtDec(r.decDegrees)}` : 'Résolution échouée : ' + (r.error || ''), r.success ? 'ok' : 'warn');
}));
$('centerBtn').addEventListener('click', (e) => run(e.currentTarget, async () => {
  if (!AH.target) return;
  const r = await apiJson('/mount/center', { raHours: AH.target.raHours, decDegrees: AH.target.decDegrees, seconds: Number($('pvSec').value), role: $('pvRole').value || 'Main' });
  banner(r.success ? `Centré sur ${AH.target.name}.` : 'Centrage incomplet : ' + (r.error || ''), r.success ? 'ok' : 'warn');
}));
onStatus((s) => {
  updatePointButtons();
  const sv = s.solver || {};
  const last = sv.last;
  $('solveInfo').textContent = !sv.available
    ? 'Aucun solveur (ASTAP/astrometry.net) — mode simulation uniquement.'
    : last
      ? (last.success ? `${last.engine} · ${Astro.fmtRa(last.raHours * 15)} ${Astro.fmtDec(last.decDegrees)} · ${last.pixelScaleArcsec.toFixed(2)}″/px · rot ${last.rotationDeg.toFixed(0)}° · ${last.elapsedSeconds.toFixed(1)} s` : `${last.engine} : échec`)
      : `Solveur : ${sv.engine}`;
});

$('startBtn').addEventListener('click', (e) => run(e.currentTarget, () => api('/sequence/start', {})));
$('stopBtn').addEventListener('click', (e) => run(e.currentTarget, () => api('/sequence/stop', {})));
$('pvBtn').addEventListener('click', (e) => run(e.currentTarget, () => api('/camera/preview', { seconds: Number($('pvSec').value), role: $('pvRole').value || 'Main' })));

function boot() {
  setInterval(() => { $('clock').textContent = new Date().toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' }); renderExposure(); }, 1000);
  setRed(pref('red') === '1');
  show(location.hash.slice(1) || 'now');
  connect();
}
