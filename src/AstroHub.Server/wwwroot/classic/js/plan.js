// ASIAIR-style plan editor: plans -> targets -> exposure groups, night chart, advanced blocks.
'use strict';
(() => {
  const COLORS = ['#5CC8FF', '#F2A65A', '#8FD694', '#C9A7FF', '#FF8FA3', '#F2C979', '#7FE0E0', '#B0B8FF'];
  const DEFAULT_FILTERS = ['L', 'R', 'G', 'B', 'Ha', 'OIII', 'SII'];
  const st = { book: null, id: null, tab: 'plan', saveTimer: null };
  const root = $('planRoot');

  const uid = () => Math.random().toString(16).slice(2, 10);
  const plan = () => st.book && st.book.plans.find((p) => p.id === st.id);
  const filters = () => {
    const w = AH.status && roleByName(AH.status, 'FilterWheel');
    return w && w.details && w.details.filters && w.details.filters.length ? w.details.filters : DEFAULT_FILTERS;
  };
  const newPlan = (name) => ({ id: uid(), name, startMode: 'now', startTime: '21:30', endMode: 'dawn', endTime: '05:00', cool: false, coolTemperature: -10, warmAtEnd: true, parkAtEnd: true, flats: { enabled: false, brightness: 128, exposure: 1, count: 20 }, targets: [] });
  const newGroup = (f) => ({ filter: f || '', exposure: 120, count: 20, gain: null, binning: 1, type: 'LIGHT' });

  async function loadBook() {
    st.book = await apiJson('/plans');
    if (!st.book.plans.length) { st.book.plans.push(newPlan('Plan de la nuit')); await saveNow(); }
    st.id = st.id && st.book.plans.some((p) => p.id === st.id) ? st.id : (st.book.activeId || st.book.plans[0].id);
  }
  function save() { clearTimeout(st.saveTimer); st.saveTimer = setTimeout(saveNow, 600); const s = $('planSaved'); if (s) s.textContent = 'modifications…'; }
  async function saveNow() {
    clearTimeout(st.saveTimer);
    try { await api('/plans', st.book, 'PUT'); const s = $('planSaved'); if (s) s.textContent = 'enregistré'; estimate(); }
    catch (e) { banner('Enregistrement du plan : ' + e.message); }
  }
  async function estimate() {
    const p = plan(); if (!p) return;
    try { const r = await apiJson('/plans/compile', p); const e = $('planEta'); if (e) e.textContent = 'poses ≈ ' + fmtDur(r.estimatedSeconds); } catch { }
  }

  // ------------------------------------------------------------ rendering
  function render() {
    if (!st.book) return;
    const p = plan();
    root.replaceChildren(
      toolbar(p),
      el('div', { class: 'tabs', role: 'tablist' }, tabBtn('plan', 'Plan'), tabBtn('advanced', 'Avancé (blocs)')),
      st.tab === 'plan' ? planBody(p) : advancedBody());
    if (st.tab === 'plan') requestAnimationFrame(drawChart);
  }
  const tabBtn = (k, label) => el('button', { class: 'tab', role: 'tab', 'aria-selected': st.tab === k ? 'true' : 'false', onclick: () => { st.tab = k; render(); } }, label);

  function toolbar(p) {
    const sel = el('select', { 'aria-label': 'Plan', onchange: (e) => { st.id = e.target.value; render(); estimate(); } },
      st.book.plans.map((x) => option(x.id, x.name + (x.id === st.book.activeId ? '  (chargé)' : ''), x.id === st.id)));
    const running = AH.status && AH.status.sequence.running;
    return el('div', { class: 'plan-toolbar' },
      sel,
      el('button', { class: 'btn', onclick: () => { const n = prompt('Nom du nouveau plan', 'Plan ' + (st.book.plans.length + 1)); if (!n) return; const x = newPlan(n); st.book.plans.push(x); st.id = x.id; saveNow(); render(); } }, 'Nouveau'),
      el('button', { class: 'btn', onclick: () => { const n = prompt('Renommer le plan', p.name); if (!n) return; p.name = n; save(); render(); } }, 'Renommer'),
      el('button', { class: 'btn', onclick: () => { const x = JSON.parse(JSON.stringify(p)); x.id = uid(); x.name = p.name + ' (copie)'; st.book.plans.push(x); st.id = x.id; saveNow(); render(); } }, 'Dupliquer'),
      el('button', { class: 'btn ghost', onclick: () => { if (st.book.plans.length < 2) { banner('Il faut garder au moins un plan.'); return; } if (!confirm(`Supprimer « ${p.name} » ?`)) return; st.book.plans = st.book.plans.filter((x) => x.id !== p.id); st.id = st.book.plans[0].id; saveNow(); render(); } }, 'Supprimer'),
      el('span', { class: 'grow' }),
      el('span', { class: 'muted small', id: 'planEta' }), el('span', { class: 'muted small', id: 'planSaved' }),
      el('button', { class: 'btn', disabled: running, onclick: (e) => run(e.currentTarget, async () => { await saveNow(); await api(`/plans/${p.id}/activate`, {}); st.book.activeId = p.id; render(); banner(`Plan « ${p.name} » chargé dans le séquenceur.`, 'ok'); }) }, 'Charger'),
      el('button', { class: 'btn primary', disabled: running, onclick: (e) => run(e.currentTarget, async () => { await saveNow(); await api(`/plans/${p.id}/activate`, {}); await api('/sequence/start', {}); location.hash = 'now'; }) }, running ? 'Séquence en cours' : 'Démarrer le plan'));
  }

  function planBody(p) {
    return el('div', { class: 'plan-body' },
      el('div', { class: 'card' }, el('div', { class: 'row between wrap' }, el('span', { class: 'label', text: 'Cette nuit' }), el('span', { class: 'muted small', id: 'nightInfo' })),
        el('canvas', { id: 'nightChart', height: 220, 'aria-label': 'Altitude des cibles pendant la nuit', role: 'img' })),
      settings(p),
      el('div', { class: 'row between wrap gap' }, el('span', { class: 'label', text: `Cibles (${p.targets.length})` }),
        el('button', { class: 'btn primary', onclick: () => Catalog.openPicker((o) => addTarget(o)) }, '+ Ajouter une cible')),
      p.targets.length ? p.targets.map((t, i) => targetCard(p, t, i)) : el('div', { class: 'card empty-card' }, 'Aucune cible. Ajoutez-en depuis le catalogue ou depuis le planétarium (onglet Ciel).'));
  }

  function field(label, input) { return el('label', { class: 'field' }, el('span', { text: label }), input); }
  function num(value, on, attrs = {}) { return el('input', Object.assign({ type: 'number', value: value ?? '', oninput: (e) => { on(e.target.value === '' ? null : Number(e.target.value)); save(); } }, attrs)); }
  function time(value, on) { return el('input', { type: 'time', value, onchange: (e) => { on(e.target.value); save(); drawChart(); } }); }
  function check(value, on, label) { return el('label', { class: 'toggle' }, el('input', { type: 'checkbox', checked: value, onchange: (e) => { on(e.target.checked); save(); render(); } }), ' ' + label); }
  function select(value, opts, on) { return el('select', { onchange: (e) => { on(e.target.value); save(); render(); } }, opts.map(([v, l]) => option(v, l, v === value))); }

  function settings(p) {
    return el('div', { class: 'card settings' },
      el('span', { class: 'label', text: 'Réglages du plan' }),
      el('div', { class: 'settings-grid' },
        field('Début', el('div', { class: 'row gap' }, select(p.startMode, [['now', 'Immédiat'], ['time', 'À une heure']], (v) => p.startMode = v), p.startMode === 'time' ? time(p.startTime, (v) => p.startTime = v) : null)),
        field('Fin', el('div', { class: 'row gap' }, select(p.endMode, [['dawn', 'Aube astronomique'], ['time', 'À une heure'], ['none', 'Quand tout est fait']], (v) => p.endMode = v), p.endMode === 'time' ? time(p.endTime, (v) => p.endTime = v) : null)),
        field('Refroidissement', el('div', { class: 'row gap' }, check(p.cool, (v) => p.cool = v, 'activer'), p.cool ? num(p.coolTemperature, (v) => p.coolTemperature = v, { step: 1, style: 'width:80px', 'aria-label': 'Température cible' }) : null, p.cool ? el('span', { class: 'muted', text: '°C' }) : null)),
        field('Fin de nuit', el('div', { class: 'row gap wrap' }, check(p.parkAtEnd, (v) => p.parkAtEnd = v, 'parquer la monture'), p.cool ? check(p.warmAtEnd, (v) => p.warmAtEnd = v, 'réchauffer la caméra') : null)),
        field('Flats automatiques', el('div', { class: 'row gap wrap' }, check(p.flats.enabled, (v) => p.flats.enabled = v, 'avec le panneau'),
          p.flats.enabled ? [el('span', { class: 'muted small', text: 'lum.' }), num(p.flats.brightness, (v) => p.flats.brightness = v, { min: 0, max: 255, style: 'width:70px' }),
            el('span', { class: 'muted small', text: 'pose (s)' }), num(p.flats.exposure, (v) => p.flats.exposure = v, { min: 0, step: 0.1, style: 'width:70px' }),
            el('span', { class: 'muted small', text: 'nombre' }), num(p.flats.count, (v) => p.flats.count = v, { min: 1, style: 'width:70px' })] : null)),
        field('À venir', el('span', { class: 'muted small', text: 'Autofocus, dithering, guidage PHD2 et retournement au méridien arrivent dans une prochaine version.' }))));
  }

  function targetCard(p, t, i) {
    const obs = AH.status ? AH.status.observer : { latitude: 45, longitude: 5, name: '' };
    const n = Astro.night(obs), from = n.dusk || n.sunset || n.start, to = n.dawn || n.sunrise || n.end;
    const minAlt = t.window.mode === 'altitude' ? t.window.minAltitude : 0;
    const v = Astro.visibility(t.raDeg, t.decDeg, obs, from, to, minAlt, 600000);
    const total = t.groups.reduce((a, g) => a + (g.exposure || 0) * (g.count || 0), 0);
    const color = COLORS[i % COLORS.length];
    const move = (d) => { const j = i + d; if (j < 0 || j >= p.targets.length) return; [p.targets[i], p.targets[j]] = [p.targets[j], p.targets[i]]; save(); render(); };
    return el('div', { class: 'card target' + (t.enabled ? '' : ' disabled') },
      el('div', { class: 'target-head' },
        el('span', { class: 'tdot', style: { background: color } }),
        el('input', { class: 'tname', value: t.name, 'aria-label': 'Nom de la cible', oninput: (e) => { t.name = e.target.value; save(); } }),
        el('span', { class: 'muted small hide-sm', text: t.catalog || '' }),
        el('span', { class: 'grow' }),
        check(t.enabled, (x) => t.enabled = x, 'active'),
        el('button', { class: 'btn ghost icon', 'aria-label': 'Monter', onclick: () => move(-1) }, '↑'),
        el('button', { class: 'btn ghost icon', 'aria-label': 'Descendre', onclick: () => move(1) }, '↓'),
        el('button', { class: 'btn ghost icon', 'aria-label': 'Voir dans le ciel', title: 'Voir dans le ciel', onclick: () => { location.hash = 'sky'; setTimeout(() => AH.views.sky.focus({ n: [t.name], ra: t.raDeg, dec: t.decDeg }), 100); } }, '✦'),
        el('button', { class: 'btn ghost icon', 'aria-label': 'Supprimer la cible', onclick: () => { if (!confirm(`Retirer ${t.name} du plan ?`)) return; p.targets.splice(i, 1); save(); render(); } }, '✕')),
      el('div', { class: 'target-info small' },
        el('span', { class: 'mono', text: `${Astro.fmtRa(t.raDeg)}  ${Astro.fmtDec(t.decDeg)}` }),
        el('span', { class: v.neverUp ? 'warn-text' : '', text: v.neverUp ? `n'atteint pas ${minAlt}° pendant la nuit noire` : `max ${v.max.toFixed(0)}° · ${v.alwaysUp ? `au-dessus de ${minAlt}° toute la nuit` : `${v.rise ? 'de ' + Astro.hhmm(v.rise) : 'dès la nuit noire'} ${v.set ? 'à ' + Astro.hhmm(v.set) : 'jusqu\'à l\'aube'}`} · méridien ${Astro.hhmm(v.transit)}` }),
        el('span', { class: 'muted', text: `poses : ${fmtDur(total)}` })),
      el('div', { class: 'row gap wrap' },
        field('Créneau', select(t.window.mode, [['always', 'Toute la nuit'], ['time', 'Plage horaire'], ['altitude', 'Altitude minimale']], (x) => t.window.mode = x)),
        t.window.mode === 'time' ? [field('de', time(t.window.start, (x) => t.window.start = x)), field('à', time(t.window.end, (x) => t.window.end = x))] : null,
        t.window.mode === 'altitude' ? field('au-dessus de (°)', num(t.window.minAltitude, (x) => { t.window.minAltitude = x || 0; drawChart(); }, { min: 0, max: 85, style: 'width:80px' })) : null,
        field('Ordre', select(t.order, [['sequential', 'Groupe par groupe'], ['cycle', 'Rotation des filtres']], (x) => t.order = x)),
        el('div', { class: 'field' }, el('span', { text: ' ' }), check(t.slew, (x) => t.slew = x, 'GoTo au début'))),
      groupsTable(t));
  }

  function groupsTable(t) {
    const fl = filters();
    const rows = t.groups.map((g, k) => el('tr', null,
      el('td', null, el('select', { 'aria-label': 'Type de pose', onchange: (e) => { g.type = e.target.value; save(); } }, ['LIGHT', 'DARK', 'FLAT', 'BIAS'].map((x) => option(x, { LIGHT: 'Light', DARK: 'Dark', FLAT: 'Flat', BIAS: 'Bias' }[x], x === g.type)))),
      el('td', null, el('select', { 'aria-label': 'Filtre', onchange: (e) => { g.filter = e.target.value; save(); } }, option('', '—', !g.filter), [...new Set([...fl, g.filter].filter(Boolean))].map((f) => option(f, f, f === g.filter)))),
      el('td', null, num(g.exposure, (x) => { g.exposure = x || 0; }, { min: 0, step: 1, 'aria-label': 'Pose en secondes' })),
      el('td', null, num(g.count, (x) => { g.count = x || 0; }, { min: 0, step: 1, 'aria-label': 'Nombre de poses' })),
      el('td', null, num(g.gain, (x) => { g.gain = x; }, { min: 0, placeholder: 'auto', 'aria-label': 'Gain' })),
      el('td', null, el('select', { 'aria-label': 'Binning', onchange: (e) => { g.binning = Number(e.target.value); save(); } }, [1, 2, 3, 4].map((b) => option(b, `${b}×${b}`, b === g.binning)))),
      el('td', { class: 'mono small' }, fmtDur((g.exposure || 0) * (g.count || 0))),
      el('td', null, el('button', { class: 'btn ghost icon', 'aria-label': 'Supprimer le groupe', onclick: () => { t.groups.splice(k, 1); save(); render(); } }, '✕'))));
    return el('div', { class: 'groups' },
      el('div', { class: 'table-wrap' }, el('table', null, el('thead', null, el('tr', null, ['Type', 'Filtre', 'Pose (s)', 'Nombre', 'Gain', 'Bin', 'Durée', ''].map((h) => el('th', { text: h })))), el('tbody', null, rows))),
      el('button', { class: 'btn small-btn', onclick: () => { const used = t.groups.map((g) => g.filter); t.groups.push(newGroup(fl.find((f) => !used.includes(f)) || '')); save(); render(); } }, '+ Groupe de poses'));
  }

  function addTarget(o) {
    const p = plan();
    const t = { id: uid(), name: o.c ? `${o.n[0]} · ${o.c}` : o.n[0], catalog: o.n.slice(0, 3).join(' · '), raDeg: o.ra, decDeg: o.dec, enabled: true, slew: true,
      window: { mode: 'altitude', start: '21:00', end: '02:00', minAltitude: 30 }, order: 'sequential', groups: [newGroup(filters().includes('L') ? 'L' : '')] };
    p.targets.push(t); saveNow(); render();
    banner(`${t.name} ajouté au plan « ${p.name} ».`, 'ok');
  }

  // ------------------------------------------------------------ night chart
  function drawChart() {
    const cv = $('nightChart'); if (!cv || !AH.status) return;
    const p = plan(), obs = AH.status.observer, n = Astro.night(obs);
    const t0 = (n.sunset || n.start).getTime() - 3600000, t1 = (n.sunrise || n.end).getTime() + 3600000;
    const dpr = window.devicePixelRatio || 1, W = cv.clientWidth || 600, H = 220;
    cv.width = W * dpr; cv.height = H * dpr;
    const g = cv.getContext('2d'); g.scale(dpr, dpr);
    const css = getComputedStyle(document.documentElement), ink = css.getPropertyValue('--muted').trim(), line = css.getPropertyValue('--line2').trim(), red = document.documentElement.dataset.red === 'true';
    const L = 34, R = 10, T = 10, B = 24, X = (t) => L + (t - t0) / (t1 - t0) * (W - L - R), Y = (a) => T + (90 - Math.max(0, a)) / 90 * (H - T - B);
    g.clearRect(0, 0, W, H);
    for (let t = t0; t < t1; t += 300000) {
      const s = Astro.sunAlt(new Date(t), obs);
      g.fillStyle = s > -0.8 ? (red ? '#1a0503' : '#1d2638') : s > -18 ? (red ? '#100302' : '#121927') : (red ? '#050000' : '#06090e');
      g.fillRect(X(t), T, X(t + 300000) - X(t) + 1, H - T - B);
    }
    g.strokeStyle = line; g.fillStyle = ink; g.font = '11px Inter, system-ui, sans-serif'; g.lineWidth = 1;
    for (const a of [0, 30, 60, 90]) { g.beginPath(); g.moveTo(L, Y(a)); g.lineTo(W - R, Y(a)); g.stroke(); g.fillText(a + '°', 4, Y(a) + 4); }
    const h0 = new Date(t0); h0.setMinutes(0, 0, 0);
    const every = W < 500 ? 2 : 1;
    for (let t = h0.getTime() + 3600000, k = 0; t < t1; t += 3600000, k++) { if (k % every) continue; const x = X(t); g.fillText(String(new Date(t).getHours()).padStart(2, '0') + 'h', x - 8, H - 7); }
    p.targets.forEach((t, i) => {
      if (!t.enabled) return;
      const v = Astro.visibility(t.raDeg, t.decDeg, obs, new Date(t0), new Date(t1), 0, 600000);
      const col = red ? '#FF6A5A' : COLORS[i % COLORS.length];
      g.strokeStyle = col; g.lineWidth = 2; g.beginPath();
      v.samples.forEach(([tt, a], k) => { const x = X(tt), y = Y(a); if (k) g.lineTo(x, y); else g.moveTo(x, y); }); g.stroke();
      if (t.window.mode === 'altitude') { g.setLineDash([4, 4]); g.lineWidth = 1; g.beginPath(); g.moveTo(L, Y(t.window.minAltitude)); g.lineTo(W - R, Y(t.window.minAltitude)); g.stroke(); g.setLineDash([]); }
      const top = v.samples.reduce((m, s) => s[1] > m[1] ? s : m, v.samples[0]);
      g.fillStyle = col; g.fillText(t.name.split(' · ')[0], Math.max(L, Math.min(W - 70, X(top[0]) - 10)), Math.max(T + 12, Y(top[1]) - 6));
    });
    const now = Date.now();
    if (now > t0 && now < t1) { g.strokeStyle = red ? '#FF6A5A' : '#ffffff'; g.globalAlpha = 0.7; g.setLineDash([2, 3]); g.beginPath(); g.moveTo(X(now), T); g.lineTo(X(now), H - B); g.stroke(); g.setLineDash([]); g.globalAlpha = 1; }
    const info = $('nightInfo'); if (info) info.textContent = `coucher ${Astro.hhmm(n.sunset)} · nuit noire ${Astro.hhmm(n.dusk)} → ${Astro.hhmm(n.dawn)} · lever ${Astro.hhmm(n.sunrise)} · ${obs.name}`;
  }
  window.addEventListener('resize', () => { if (AH.current === 'plan' && st.tab === 'plan') drawChart(); });

  // ------------------------------------------------------------ advanced (blocks)
  function advancedBody() {
    const s = AH.status;
    const tree = el('div', { class: 'tree' });
    if (s) tree.append(el('ul', null, buildNode(s.sequence.tree)));
    const ta = el('textarea', { spellcheck: 'false', 'aria-label': 'Séquence au format JSON' });
    const editor = el('div', { hidden: true }, ta, el('div', { class: 'row gap' },
      el('button', { class: 'btn primary', onclick: (e) => run(e.currentTarget, async () => { JSON.parse(ta.value); await api('/sequence', ta.value, 'PUT'); editor.hidden = true; tree.hidden = false; }) }, 'Enregistrer'),
      el('button', { class: 'btn', onclick: () => { editor.hidden = true; tree.hidden = false; } }, 'Annuler')));
    return el('div', { class: 'adv' },
      el('div', { class: 'card grow' },
        el('div', { class: 'row between wrap gap' }, el('span', { class: 'label', text: 'Séquence chargée dans le séquenceur' }),
          el('div', { class: 'row gap' },
            el('button', { class: 'btn', onclick: (e) => run(e.currentTarget, () => api('/sequence/sample', {})) }, 'Exemple'),
            el('button', { class: 'btn', onclick: async () => { ta.value = await (await api('/sequence')).text(); editor.hidden = false; tree.hidden = true; } }, 'Modifier (JSON)'))),
        el('p', { class: 'muted small', text: 'Un plan est compilé en blocs, comme le séquenceur avancé de N.I.N.A. Vous pouvez aussi écrire une séquence à la main.' }),
        tree, editor),
      el('div', { class: 'card side' }, el('span', { class: 'label', text: 'Instructions disponibles' }), catalogList()));
  }
  function buildNode(n) {
    const conds = [...(n.conditions || []), ...(n.triggers || [])].map((c) => el('span', { class: 'cond', text: `${c.type}${c.summary ? ' · ' + c.summary : ''}` }));
    const li = el('li', null, el('div', { class: 'node' }, el('span', { class: 'sdot ' + n.status, 'aria-hidden': 'true' }),
      el('span', { class: 'txt grow' }, el('div', { text: n.name }), el('div', { class: 'type', text: `${n.type}${n.summary ? ' · ' + n.summary : ''} · ${STATUS_FR[n.status]}` })), conds));
    if (n.items && n.items.length) li.append(el('ul', null, n.items.map(buildNode)));
    return li;
  }
  let catalogCache = null;
  function catalogList() {
    const box = el('div');
    (catalogCache ? Promise.resolve(catalogCache) : apiJson('/catalog').then((c) => (catalogCache = c))).then((cat) =>
      box.replaceChildren(...cat.map((d) => el('div', { class: 'cat' }, el('b', { text: d.displayName }), ' ', el('code', { text: d.typeName }),
        el('div', { class: 'params', text: d.parameters.filter((p) => !['name', 'attempts', 'errorBehavior', 'enabled'].includes(p.name)).map((p) => p.name + (p.unit ? ` (${p.unit})` : '')).join(', ') || '—' })))));
    return box;
  }

  onStatus(() => {
    if (AH.current !== 'plan' || st.tab !== 'advanced') return;
    const t = root.querySelector('.tree');
    if (t && !t.hidden) t.replaceChildren(el('ul', null, buildNode(AH.status.sequence.tree)));
  });

  AH.views.plan = {
    async onShow() {
      try { await Promise.all([loadBook(), Catalog.load()]); render(); estimate(); }
      catch (e) { banner('Plans : ' + e.message); }
    },
    async addTarget(o) { if (!st.book) await loadBook(); addTarget(o); },
  };
})();
