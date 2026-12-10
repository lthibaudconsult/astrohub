// Equipment profile: mode, INDI server, one driver/device per role (N.I.N.A.-style), observer site.
'use strict';
(() => {
  const ROLES = [
    ['Main', 'Caméra principale', 'Acquisition des images'],
    ['Guide', 'Caméra de guidage', 'Pour l\'autoguidage (PHD2 à venir)'],
    ['Finder', 'Caméra chercheur', 'Plate solving grand champ'],
    ['Mount', 'Monture', 'GoTo, suivi, parking'],
    ['Focuser', 'Focuser', 'Mise au point motorisée'],
    ['FilterWheel', 'Roue à filtres', 'Peut être intégrée à la caméra'],
    ['FlatPanel', 'Panneau à flats', 'Light box / Flip-Flat'],
    ['SlitViewer', 'Caméra de fente', 'Spectroscopie (à venir)'],
  ];
  const st = { profile: null, drivers: [], devices: [], dirty: false };
  const root = $('gearRoot');

  async function load() {
    const [profile, drivers, devices] = await Promise.all([apiJson('/profile'), apiJson('/indi/drivers'), apiJson('/indi/devices').catch(() => [])]);
    st.profile = profile; st.drivers = drivers; st.devices = devices; st.dirty = false;
    render();
  }

  const roleCfg = (r) => (st.profile.roles[r] = st.profile.roles[r] || { driver: null, device: null });
  const roleState = (r) => (AH.status && roleByName(AH.status, r)) || {};
  const touch = () => { st.dirty = true; const b = $('gearApply'); if (b) b.classList.add('pulse'); };

  function render() {
    const p = st.profile; if (!p) return;
    const sim = p.mode === 'sim';
    root.replaceChildren(
      el('div', { class: 'card' },
        el('div', { class: 'row between wrap gap' },
          el('span', { class: 'label', text: 'Source des appareils' }),
          el('div', { class: 'seg', role: 'radiogroup', 'aria-label': 'Mode' },
            segBtn('indi', 'Pilotes INDI', !sim), segBtn('sim', 'Simulation intégrée', sim))),
        sim ? el('p', { class: 'muted small', text: 'Tous les rôles utilisent des appareils simulés en mémoire (images avec étoiles, roue L-R-G-B-Ha-OIII-SII, panneau à flats). Idéal pour découvrir l\'interface sans matériel.' })
          : el('div', { class: 'row gap wrap' },
            field('Serveur INDI', el('input', { type: 'text', value: p.indiHost, style: 'width:160px', oninput: (e) => { p.indiHost = e.target.value; touch(); } })),
            field('Port', el('input', { type: 'number', value: p.indiPort, style: 'width:90px', oninput: (e) => { p.indiPort = Number(e.target.value); touch(); } })),
            el('label', { class: 'toggle' }, el('input', { type: 'checkbox', checked: p.manageIndiServer, onchange: (e) => { p.manageIndiServer = e.target.checked; touch(); } }), ' AstroHub démarre indiserver et les pilotes (Linux / Raspberry Pi)'),
            el('span', { class: 'muted small', text: AH.status && AH.status.server.managedIndi ? 'Pilotes gérés par AstroHub.' : 'Pilotes à démarrer vous-même (indiserver externe).' })),
        el('div', { class: 'row gap' },
          el('button', { class: 'btn primary', id: 'gearApply', onclick: (e) => run(e.currentTarget, apply) }, 'Appliquer et connecter'),
          el('button', { class: 'btn', onclick: (e) => run(e.currentTarget, async () => { await api('/equipment/connect', {}); await refreshDevices(); }) }, 'Reconnecter'),
          el('button', { class: 'btn ghost', onclick: (e) => run(e.currentTarget, refreshDevices) }, 'Rafraîchir la liste'))),
      el('div', { class: 'roles' }, ROLES.map(([r, label, hint]) => roleCard(r, label, hint, sim))),
      guiderCard(),
      observerCard());
  }

  function guiderCard() {
    const g = st.profile.guider = st.profile.guider || { mode: 'none', host: 'localhost', port: 4400 };
    const s = roleState('Guider');
    const on = g.mode === 'phd2';
    const status = s.connected ? ['OK', 'ok'] : s.error ? ['Erreur', 'err'] : on ? ['Déconnecté', 'off'] : ['Non utilisé', 'none'];
    const d = s.details || {};
    const rms = d.arcsec != null ? `${d.arcsec.toFixed(2)}″` : d.rms != null ? `${d.rms.toFixed(2)} px` : '—';
    return el('div', { class: 'card' },
      el('div', { class: 'row between' }, el('span', { class: 'label', text: 'Guidage' }), el('span', { class: 'pill-s ' + status[1], text: status[0] })),
      el('div', { class: 'row gap wrap' },
        el('div', { class: 'seg', role: 'radiogroup', 'aria-label': 'Guidage' },
          el('button', { class: 'seg-btn', role: 'radio', 'aria-checked': on ? 'false' : 'true', onclick: () => { g.mode = 'none'; touch(); render(); } }, 'Aucun'),
          el('button', { class: 'seg-btn', role: 'radio', 'aria-checked': on ? 'true' : 'false', onclick: () => { g.mode = 'phd2'; touch(); render(); } }, 'PHD2 / compatible')),
        on ? field('Hôte', el('input', { type: 'text', value: g.host, style: 'width:140px', oninput: (e) => { g.host = e.target.value; touch(); } })) : null,
        on ? field('Port', el('input', { type: 'number', value: g.port, style: 'width:90px', oninput: (e) => { g.port = Number(e.target.value); touch(); } })) : null),
      el('p', { class: 'muted small', text: on ? 'Client du serveur d\'événements PHD2 (ligne JSON sur TCP). Lancez PHD2, sélectionnez l\'équipement, puis « Appliquer et connecter ».' : 'Le guidage reste désactivé. Choisissez PHD2 pour piloter le guidage et le dither depuis les plans.' }),
      s.connected ? el('div', { class: 'ctrl' },
        el('span', { class: 'small', text: `État ${d.state || '—'} · RMS ${rms}` }),
        el('span', { class: 'row gap' },
          el('button', { class: 'btn small-btn', onclick: (e) => run(e.currentTarget, () => api('/device/guide_start', {})) }, 'Guider'),
          el('button', { class: 'btn small-btn', onclick: (e) => run(e.currentTarget, () => api('/device/guide_dither', { pixels: 3 })) }, 'Dither'),
          el('button', { class: 'btn ghost small-btn', onclick: (e) => run(e.currentTarget, () => api('/device/guide_stop', {})) }, 'Arrêter'))) : null);
  }

  function segBtn(v, label, on) {
    return el('button', { class: 'seg-btn', role: 'radio', 'aria-checked': on ? 'true' : 'false', onclick: () => { st.profile.mode = v; touch(); render(); } }, label);
  }
  function field(label, input) { return el('label', { class: 'field' }, el('span', { text: label }), input); }

  function roleCard(r, label, hint, sim) {
    const cfg = roleCfg(r), s = roleState(r);
    const status = s.connected ? ['OK', 'ok'] : s.error ? ['Erreur', 'err'] : cfg.driver || cfg.device ? ['Déconnecté', 'off'] : ['Non utilisé', 'none'];
    const drivers = st.drivers.filter((d) => d.roles.includes(r));
    const groups = {};
    for (const d of drivers) (groups[d.manufacturer] = groups[d.manufacturer] || []).push(d);
    const driverSel = el('select', { 'aria-label': `Pilote pour ${label}`, disabled: sim, onchange: (e) => { cfg.driver = e.target.value || null; if (!cfg.driver) cfg.device = null; touch(); render(); } },
      option('', '— aucun —', !cfg.driver),
      Object.entries(groups).map(([m, list]) => el('optgroup', { label: m }, list.map((d) => option(d.executable, d.label + (d.installed ? '' : ' (non installé)'), d.executable === cfg.driver)))),
      cfg.driver && !drivers.some((d) => d.executable === cfg.driver) ? option(cfg.driver, cfg.driver, true) : null);
    const devs = st.devices.filter((d) => d.roles.includes(r));
    const deviceSel = el('select', { 'aria-label': `Appareil pour ${label}`, disabled: sim, onchange: (e) => { cfg.device = e.target.value || null; touch(); } },
      option('', 'automatique', !cfg.device),
      devs.map((d) => option(d.name, d.name + (d.driver ? ` (${d.driver})` : ''), d.name === cfg.device)),
      cfg.device && !devs.some((d) => d.name === cfg.device) ? option(cfg.device, cfg.device + ' (absent)', true) : null);
    return el('div', { class: 'card role' },
      el('div', { class: 'row between' }, el('strong', { text: label }), el('span', { class: 'pill-s ' + status[1], text: status[0] })),
      el('div', { class: 'muted small', text: s.device ? `${s.device}${s.error ? ' · ' + s.error : ''}` : (s.error || hint) }),
      sim ? null : field('Pilote', driverSel),
      sim ? null : field('Appareil', deviceSel),
      s.connected ? controls(r, s) : null);
  }

  function controls(r, s) {
    const d = s.details || {};
    const send = (cmd, body) => (e) => run(e.currentTarget, () => api('/device/' + cmd, body));
    switch (r) {
      case 'Main': case 'Guide': case 'Finder': case 'SlitViewer': {
        const t = el('input', { type: 'number', value: -10, step: 1, style: 'width:70px', 'aria-label': 'Consigne °C' });
        return el('div', { class: 'ctrl' }, el('span', { class: 'small', text: d.temperature != null ? `Capteur ${d.temperature.toFixed(1)} °C` : 'Pas de sonde de température' }),
          r === 'Main' && d.canCool ? el('span', { class: 'row gap' }, t, el('button', { class: 'btn small-btn', onclick: (e) => run(e.currentTarget, () => api('/device/cool', { target: Number(t.value) })) }, 'Refroidir'), el('button', { class: 'btn ghost small-btn', onclick: send('cool', { target: null }) }, 'Arrêt')) : null);
      }
      case 'Mount':
        return el('div', { class: 'ctrl' }, el('span', { class: 'small mono', text: d.raHours != null ? `${Astro.fmtRa(d.raHours * 15)} ${Astro.fmtDec(d.decDegrees)} · alt ${d.altitude.toFixed(0)}°${d.parked ? ' · parquée' : ''}` : '' }),
          el('button', { class: 'btn small-btn', onclick: send('park', {}) }, 'Parquer'));
      case 'Focuser': {
        const pos = d.position ?? 0;
        return el('div', { class: 'ctrl' }, el('span', { class: 'small', text: `Position ${pos}${d.temperature != null ? ` · ${d.temperature.toFixed(1)} °C` : ''}` }),
          el('span', { class: 'row gap' }, [-500, -50, 50, 500].map((dx) => el('button', { class: 'btn small-btn', onclick: send('focus', { position: pos + dx }) }, (dx > 0 ? '+' : '') + dx))));
      }
      case 'FilterWheel':
        return el('div', { class: 'ctrl' }, el('span', { class: 'row gap wrap' }, (d.filters || []).map((f, i) =>
          el('button', { class: 'btn small-btn' + (i === d.slot ? ' primary' : ''), onclick: send('filter', { slot: i }) }, f || `#${i + 1}`))));
      case 'FlatPanel':
        return el('div', { class: 'ctrl' }, el('span', { class: 'small', text: `Lumière ${d.light ? 'allumée' : 'éteinte'}${d.brightness != null ? ` (${d.brightness})` : ''}${d.hasCover ? ` · volet ${d.coverOpen ? 'ouvert' : 'fermé'}` : ''}` }),
          el('span', { class: 'row gap wrap' }, el('button', { class: 'btn small-btn', onclick: send('panel', { light: !d.light }) }, d.light ? 'Éteindre' : 'Allumer'),
            d.hasCover ? el('button', { class: 'btn small-btn', onclick: send('panel', { cover: !d.coverOpen }) }, d.coverOpen ? 'Fermer le volet' : 'Ouvrir le volet') : null));
    }
    return null;
  }

  function observerCard() {
    const o = st.profile.observer;
    const num = (k, step, w) => el('input', { type: 'number', step, value: o[k], style: `width:${w}px`, oninput: (e) => { o[k] = Number(e.target.value); touch(); } });
    return el('div', { class: 'card' },
      el('span', { class: 'label', text: 'Lieu d\'observation' }),
      el('div', { class: 'row gap wrap' },
        field('Nom', el('input', { type: 'text', value: o.name, oninput: (e) => { o.name = e.target.value; touch(); } })),
        field('Latitude (°N)', num('latitude', 0.0001, 110)),
        field('Longitude (°E)', num('longitude', 0.0001, 110)),
        field('Altitude (m)', num('elevation', 1, 90)),
        el('button', { class: 'btn', onclick: () => {
          if (!navigator.geolocation) { banner('Géolocalisation indisponible dans ce navigateur.'); return; }
          navigator.geolocation.getCurrentPosition((pos) => { o.latitude = +pos.coords.latitude.toFixed(4); o.longitude = +pos.coords.longitude.toFixed(4); if (pos.coords.altitude) o.elevation = Math.round(pos.coords.altitude); touch(); render(); },
            () => banner('Position refusée ou indisponible (les navigateurs ne la donnent qu\'en HTTPS ou sur localhost).'));
        } }, 'Utiliser ma position')),
      el('p', { class: 'muted small', text: 'Utilisé pour les altitudes, lever/coucher des objets, crépuscules et l\'aube de fin de plan.' }),
      el('button', { class: 'btn', onclick: (e) => run(e.currentTarget, async () => { await api('/profile?reconnect=false', st.profile, 'PUT'); st.dirty = false; banner('Lieu enregistré.', 'ok'); }) }, 'Enregistrer le lieu'));
  }

  async function apply() {
    await api('/profile?reconnect=true', st.profile, 'PUT');
    st.dirty = false;
    await refreshDevices();
    const failed = (AH.status.equipment.roles || []).filter((r) => r.configured && !r.connected);
    banner(failed.length ? `Connecté, sauf : ${failed.map((r) => r.label + (r.error ? ` (${r.error})` : '')).join(', ')}` : 'Équipement connecté.', failed.length ? 'warn' : 'ok');
  }

  async function refreshDevices() { st.devices = await apiJson('/indi/devices').catch(() => []); render(); }

  onStatus(() => { if (AH.current === 'gear' && st.profile && !st.dirty && !root.contains(document.activeElement)) render(); });

  AH.views.gear = { async onShow() { try { await load(); } catch (e) { banner('Équipement : ' + e.message); } } };
})();
