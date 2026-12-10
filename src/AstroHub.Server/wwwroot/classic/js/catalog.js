// Deep-sky catalogue (from N.I.N.A.'s DSO database), search and the "Ajouter une cible" picker.
'use strict';
const Catalog = (() => {
  let data = null, loading = null;
  const CATS = [
    ['M', 'Messier', /^M \d/], ['NGC', 'NGC', /^NGC /], ['IC', 'IC', /^IC /], ['C', 'Caldwell', /^C \d/],
    ['Sh2', 'Sharpless', /^Sh2-/], ['LBN', 'LBN', /^LBN /], ['LDN', 'LDN', /^LDN /], ['B', 'Barnard', /^B \d/], ['Abell', 'Abell', /^Abell /],
  ];
  const TYPE_GROUPS = { galaxy: ['GALXY', 'GALCL', 'GX+DN'], nebula: ['BRTNB', 'CL+NB', 'SNREM', 'LMCDN', 'SMCDN', 'LMCCN', 'SMCCN'], planetary: ['PLNNB'], dark: ['DRKNB'], cluster: ['OPNCL', 'GLOCL', 'ASTER', 'LMCOC', 'SMCOC', 'LMCGC', 'SMCGC'] };

  async function load() {
    if (data) return data;
    if (!loading) loading = (async () => {
      const [dso, stars, cons] = await Promise.all(['/data/dso.json', '/data/stars.json', '/data/constellations.json'].map((u) => fetch(u).then((r) => r.json())));
      for (const o of dso.objects) o.key = (o.n.join(' ') + ' ' + (o.c || '')).toLowerCase().replace(/[\s-]+/g, '');
      data = { dso: dso.objects, types: dso.types, stars: stars.stars, named: stars.named, constellations: cons };
      return data;
    })();
    return loading;
  }

  const label = (o) => o.n[0] + (o.c ? ` · ${o.c}` : '');
  const typeName = (o) => (data && data.types[o.t]) || o.t;

  function search({ text = '', cat = 'M', type = '', limit = 300 }) {
    if (!data) return [];
    const q = text.toLowerCase().replace(/[\s-]+/g, '');
    const re = cat && cat !== 'all' ? (CATS.find((c) => c[0] === cat) || [])[2] : null;
    const types = type ? TYPE_GROUPS[type] : null;
    const out = [];
    for (const o of data.dso) {
      if (q && !o.key.includes(q)) continue;
      if (!q && re && !o.n.some((n) => re.test(n))) continue;
      if (types && !types.includes(o.t)) continue;
      out.push(o);
      if (out.length >= limit * 4) break;
    }
    return out;
  }

  // ------------------------------------------------------------ picker
  let picker = null;
  function openPicker(onPick, preset) {
    if (!picker) picker = buildPicker();
    picker.onPick = onPick;
    picker.dlg.showModal();
    if (preset) { picker.text.value = preset; }
    load().then(() => picker.refresh());
    setTimeout(() => picker.text.focus(), 50);
  }

  function buildPicker() {
    const st = { cat: 'M', type: '', tonight: true, sort: 'max' };
    const text = el('input', { type: 'search', placeholder: 'Rechercher : M31, NGC 7000, Orion, Cœur…', 'aria-label': 'Rechercher un objet' });
    const chips = el('div', { class: 'chips-row', role: 'tablist', 'aria-label': 'Catalogue' });
    const typeSel = el('select', { 'aria-label': 'Type d\'objet' }, option('', 'Tous les types'), option('galaxy', 'Galaxies'), option('nebula', 'Nébuleuses'), option('planetary', 'Planétaires'), option('cluster', 'Amas'), option('dark', 'Nébuleuses obscures'));
    const tonight = el('label', { class: 'toggle' }, el('input', { type: 'checkbox', checked: true }), ' Visible ce soir (> 30°)');
    const sortSel = el('select', { 'aria-label': 'Trier' }, option('max', 'Altitude max ce soir'), option('name', 'Désignation'), option('mag', 'Magnitude'), option('size', 'Taille'));
    const list = el('ul', { class: 'results' });
    const info = el('div', { class: 'muted small' });
    const manualRa = el('input', { type: 'text', placeholder: 'AD (h:m:s ou degrés)' }), manualDec = el('input', { type: 'text', placeholder: 'Déc (±d:m:s)' }), manualName = el('input', { type: 'text', placeholder: 'Nom' });
    const dlg = el('dialog', { class: 'picker', 'aria-label': 'Ajouter une cible' },
      el('div', { class: 'picker-head' }, el('strong', { text: 'Ajouter une cible' }), el('button', { class: 'btn ghost', 'aria-label': 'Fermer', onclick: () => dlg.close() }, '✕')),
      text, chips,
      el('div', { class: 'row gap wrap' }, typeSel, sortSel, tonight),
      info, list,
      el('details', null, el('summary', { text: 'Coordonnées manuelles' }),
        el('div', { class: 'row gap wrap' }, manualName, manualRa, manualDec,
          el('button', { class: 'btn', onclick: () => { const ra = parseAngle(manualRa.value, true), dec = parseAngle(manualDec.value, false); if (ra == null || dec == null) { banner('Coordonnées invalides'); return; } pick({ n: [manualName.value || 'Cible'], ra, dec, t: '' }); } }, 'Ajouter'))));
    document.body.append(dlg);
    for (const [k, lbl] of [['M', 'Messier'], ['NGC', 'NGC'], ['IC', 'IC'], ['C', 'Caldwell'], ['Sh2', 'Sh2'], ['LBN', 'LBN'], ['LDN', 'LDN'], ['B', 'Barnard'], ['all', 'Tous']]) {
      chips.append(el('button', { class: 'chip-btn', role: 'tab', 'aria-selected': k === st.cat ? 'true' : 'false', onclick: (e) => { st.cat = k; chips.querySelectorAll('button').forEach((b) => b.setAttribute('aria-selected', 'false')); e.currentTarget.setAttribute('aria-selected', 'true'); refresh(); } }, lbl));
    }
    let timer;
    text.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(refresh, 150); });
    typeSel.addEventListener('change', () => { st.type = typeSel.value; refresh(); });
    sortSel.addEventListener('change', () => { st.sort = sortSel.value; refresh(); });
    tonight.querySelector('input').addEventListener('change', (e) => { st.tonight = e.target.checked; refresh(); });

    function pick(o) { dlg.close(); if (self.onPick) self.onPick(o); }
    function refresh() {
      const obs = AH.status ? AH.status.observer : { latitude: 45, longitude: 5 };
      const n = Astro.night(obs), from = n.dusk || n.sunset || n.start, to = n.dawn || n.sunrise || n.end;
      let res = search({ text: text.value, cat: st.cat, type: st.type, limit: 400 });
      const rows = res.map((o) => ({ o, v: Astro.summary(o.ra, o.dec, obs, n) }));
      let shown = st.tonight ? rows.filter((r) => r.v.darkMax >= 30) : rows;
      const sorters = { max: (a, b) => b.v.darkMax - a.v.darkMax, name: () => 0, mag: (a, b) => (a.o.m ?? 99) - (b.o.m ?? 99), size: (a, b) => (b.o.s ?? 0) - (a.o.s ?? 0) };
      shown.sort(sorters[st.sort]);
      info.textContent = `${shown.length} objet(s)${shown.length > 200 ? ' (200 premiers affichés)' : ''} · nuit noire ${Astro.hhmm(from)} → ${Astro.hhmm(to)}`;
      list.replaceChildren(...shown.slice(0, 200).map(({ o, v }) => el('li', null,
        el('button', { class: 'result', onclick: () => pick(o) },
          el('span', { class: 'r-name' }, el('b', { text: o.n[0] }), o.c ? ' ' + o.c : '', el('span', { class: 'muted small', text: o.n.length > 1 ? ' · ' + o.n.slice(1, 3).join(' · ') : '' })),
          el('span', { class: 'r-meta small muted', text: [typeName(o), o.m != null ? `mag ${o.m}` : null, o.s ? `${o.s}′` : null, o.k].filter(Boolean).join(' · ') }),
          el('span', { class: 'r-vis small', text: v.text })),
        el('button', { class: 'btn ghost small-btn', title: 'Voir dans le ciel', onclick: () => { dlg.close(); location.hash = 'sky'; setTimeout(() => AH.views.sky.focus(o), 100); } }, 'Ciel'))));
    }
    const self = { dlg, text, refresh, onPick: null };
    return self;
  }

  function parseAngle(s, isRa) {
    s = (s || '').trim(); if (!s) return null;
    const p = s.replace(/[hmsd°'′"″:]/g, ' ').trim().split(/\s+/).map(Number);
    if (p.some(isNaN)) return null;
    const neg = /^-|^−/.test(s);
    let v = Math.abs(p[0]) + (p[1] || 0) / 60 + (p[2] || 0) / 3600;
    if (neg) v = -v;
    if (isRa) return p.length > 1 || /h/.test(s) ? v * 15 : (v <= 24 && !/\./.test(s) ? v * 15 : v);
    return v;
  }

  return { load, search, label, typeName, openPicker, get data() { return data; } };
})();
