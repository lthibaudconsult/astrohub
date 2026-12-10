// Lightweight interactive planetarium: stereographic alt-az projection drawn on a canvas.
// Stars (BSC5 to mag 6), constellation lines, deep-sky objects, horizon, mount position.
'use strict';
(() => {
  const D2R = Math.PI / 180;
  const cv = $('skyCanvas'), wrap = $('skyWrap');
  const st = { az0: 180, alt0: 35, fov: 110, offsetH: 0, sel: null, drawn: [], showConst: true, showDso: true, showGrid: true, pending: false, ready: false };
  const pointers = new Map();
  let pinchDist = 0;

  const obs = () => (AH.status ? AH.status.observer : { latitude: 45, longitude: 5, name: '' });
  const when = () => new Date(Date.now() + st.offsetH * 3600000);
  const red = () => document.documentElement.dataset.red === 'true';

  function project(alt, az, R, cx, cy) {
    const lat = alt * D2R, lat0 = st.alt0 * D2R, dl = (az - st.az0) * D2R;
    const cosc = Math.sin(lat0) * Math.sin(lat) + Math.cos(lat0) * Math.cos(lat) * Math.cos(dl);
    if (cosc < -0.3) return null;
    const k = 2 / (1 + cosc);
    return [cx + R * k * Math.cos(lat) * Math.sin(dl), cy - R * k * (Math.cos(lat0) * Math.sin(lat) - Math.sin(lat0) * Math.cos(lat) * Math.cos(dl))];
  }

  function request() { if (st.pending) return; st.pending = true; requestAnimationFrame(draw); }

  function draw() {
    st.pending = false;
    if (!st.ready || AH.current !== 'sky') return;
    const dpr = window.devicePixelRatio || 1, W = wrap.clientWidth, H = wrap.clientHeight;
    if (cv.width !== Math.round(W * dpr) || cv.height !== Math.round(H * dpr)) { cv.width = Math.round(W * dpr); cv.height = Math.round(H * dpr); }
    const g = cv.getContext('2d'); g.setTransform(dpr, 0, 0, dpr, 0, 0);
    const o = obs(), t = when(), lst = Astro.lst(t, o.longitude), lat = o.latitude;
    const cx = W / 2, cy = H / 2, R = (Math.min(W, H) / 2) / (2 * Math.tan(st.fov / 4 * D2R));
    const r = red(), sunAlt = Astro.sunAlt(t, o);
    const C = r ? { sky: '#000', star: '#FF6A5A', line: 'rgba(255,90,70,.28)', grid: 'rgba(255,90,70,.18)', dso: '#E8513F', label: '#E8513F', hor: '#FF6A5A', ground: 'rgba(40,5,3,.65)', sel: '#FF6A5A' }
      : { sky: sunAlt > -6 ? '#0f1a2e' : sunAlt > -18 ? '#0a101c' : '#04060a', star: '#ffffff', line: 'rgba(120,170,255,.35)', grid: 'rgba(120,150,200,.18)', dso: '#7FD3FF', label: '#A3ABBD', hor: '#8FD694', ground: 'rgba(16,26,18,.72)', sel: '#F2C979' };
    g.fillStyle = C.sky; g.fillRect(0, 0, W, H);
    st.drawn = [];
    const mag = (m) => Math.max(0.7, (6.6 - m) * 0.75 * Math.min(2.2, Math.max(0.9, 90 / st.fov) ** 0.5));

    // ground: sample the horizon; dim everything below it afterwards
    const horizon = [];
    for (let az = 0; az <= 360; az += 2) { const p = project(0, az, R, cx, cy); horizon.push(p); }

    // grid
    if (st.showGrid) {
      g.strokeStyle = C.grid; g.lineWidth = 1;
      for (const a of [30, 60]) { g.beginPath(); let started = false; for (let az = 0; az <= 360; az += 3) { const p = project(a, az, R, cx, cy); if (!p) { started = false; continue; } if (started) g.lineTo(p[0], p[1]); else g.moveTo(p[0], p[1]); started = true; } g.stroke(); }
      for (let az = 0; az < 360; az += 45) { g.beginPath(); let started = false; for (let a = 0; a <= 90; a += 3) { const p = project(a, az, R, cx, cy); if (!p) { started = false; continue; } if (started) g.lineTo(p[0], p[1]); else g.moveTo(p[0], p[1]); started = true; } g.stroke(); }
    }

    const data = Catalog.data;
    if (data) {
      // constellation lines
      if (st.showConst) {
        g.strokeStyle = C.line; g.lineWidth = 1; g.beginPath();
        for (const segs of Object.values(data.constellations)) for (const s of segs) {
          const a = Astro.altazLst(s[0], s[1], lst, lat), b = Astro.altazLst(s[2], s[3], lst, lat);
          const p = project(a[0], a[1], R, cx, cy), q = project(b[0], b[1], R, cx, cy);
          if (p && q && Math.abs(p[0] - q[0]) < W && Math.abs(p[1] - q[1]) < H) { g.moveTo(p[0], p[1]); g.lineTo(q[0], q[1]); }
        }
        g.stroke();
      }
      // stars
      g.fillStyle = C.star;
      const limit = st.fov > 140 ? 5.0 : st.fov > 80 ? 5.6 : 6.0;
      for (const s of data.stars) {
        if (s[2] > limit) continue;
        const [alt, az] = Astro.altazLst(s[0], s[1], lst, lat);
        const p = project(alt, az, R, cx, cy); if (!p || p[0] < -5 || p[1] < -5 || p[0] > W + 5 || p[1] > H + 5) continue;
        g.globalAlpha = alt < 0 ? 0.18 : 1;
        g.beginPath(); g.arc(p[0], p[1], mag(s[2]) / 2, 0, 6.283); g.fill();
      }
      g.globalAlpha = 1;
      // named bright stars (labels when zoomed in a bit)
      g.font = '11px Inter, system-ui, sans-serif';
      for (const s of data.named) {
        const [alt, az] = Astro.altazLst(s[1], s[2], lst, lat);
        const p = project(alt, az, R, cx, cy); if (!p || p[0] < 0 || p[1] < 0 || p[0] > W || p[1] > H) continue;
        st.drawn.push({ x: p[0], y: p[1], o: { n: [s[0]], ra: s[1], dec: s[2], m: s[3], t: 'STAR' }, alt });
        if (st.fov < 100 && s[3] < 2.5 && alt > 0) { g.fillStyle = C.label; g.fillText(s[0], p[0] + 5, p[1] - 4); }
      }
      // deep-sky objects
      if (st.showDso) {
        const magLimit = st.fov > 100 ? -99 : st.fov > 50 ? 9 : st.fov > 20 ? 11 : 13;
        let labels = 0;
        g.strokeStyle = C.dso; g.lineWidth = 1.2;
        for (const o2 of data.dso) {
          const first = o2.n[0];
          const isM = /^M \d/.test(first), isC = /^C \d/.test(first);
          if (!isM && !isC && !((o2.m ?? 99) <= magLimit || (st.fov < 15 && o2.s > 3))) continue;
          const [alt, az] = Astro.altazLst(o2.ra, o2.dec, lst, lat);
          const p = project(alt, az, R, cx, cy); if (!p || p[0] < -20 || p[1] < -20 || p[0] > W + 20 || p[1] > H + 20) continue;
          const size = Math.max(4, Math.min(60, (o2.s || 5) / 60 * D2R * R * 2));
          g.globalAlpha = alt < 0 ? 0.25 : 0.95;
          symbol(g, o2.t, p[0], p[1], size);
          st.drawn.push({ x: p[0], y: p[1], o: o2, alt });
          if ((isM || st.fov < 45) && labels < 160 && alt > -5) { g.fillStyle = C.dso; g.fillText(first, p[0] + size / 2 + 3, p[1] + 4); labels++; }
        }
        g.globalAlpha = 1;
      }
    }

    // horizon line + cardinal points + ground tint below it
    g.strokeStyle = C.hor; g.lineWidth = 2; g.beginPath();
    let started = false;
    for (const p of horizon) { if (!p) { started = false; continue; } if (started) g.lineTo(p[0], p[1]); else g.moveTo(p[0], p[1]); started = true; }
    g.stroke();
    shadeGround(g, W, H, R, cx, cy, C.ground);
    g.font = 'bold 13px Inter, system-ui, sans-serif'; g.fillStyle = C.hor;
    for (const [lab, az] of [['N', 0], ['NE', 45], ['E', 90], ['SE', 135], ['S', 180], ['SO', 225], ['O', 270], ['NO', 315]]) {
      const p = project(0, az, R, cx, cy); if (p && p[0] > 0 && p[0] < W && p[1] > 0 && p[1] < H) g.fillText(lab, p[0] - 6, p[1] + 16);
    }

    // mount position
    const m = AH.status && roleByName(AH.status, 'Mount');
    if (m && m.details && m.details.raHours != null) {
      const [alt, az] = Astro.altazLst(m.details.raHours * 15, m.details.decDegrees, lst, lat);
      const p = project(alt, az, R, cx, cy);
      if (p) { g.strokeStyle = r ? '#FF6A5A' : '#FF8FA3'; g.lineWidth = 2; g.beginPath(); g.arc(p[0], p[1], 12, 0, 6.283); g.moveTo(p[0] - 18, p[1]); g.lineTo(p[0] - 6, p[1]); g.moveTo(p[0] + 6, p[1]); g.lineTo(p[0] + 18, p[1]); g.moveTo(p[0], p[1] - 18); g.lineTo(p[0], p[1] - 6); g.moveTo(p[0], p[1] + 6); g.lineTo(p[0], p[1] + 18); g.stroke(); g.fillStyle = g.strokeStyle; g.font = '11px Inter, sans-serif'; g.fillText('Monture', p[0] + 14, p[1] - 14); }
    }
    // selection
    if (st.sel) {
      const [alt, az] = Astro.altazLst(st.sel.ra, st.sel.dec, lst, lat);
      const p = project(alt, az, R, cx, cy);
      if (p) { g.strokeStyle = C.sel; g.lineWidth = 2; g.setLineDash([5, 4]); g.beginPath(); g.arc(p[0], p[1], 18, 0, 6.283); g.stroke(); g.setLineDash([]); }
    }
    $('skyTime').textContent = t.toLocaleString('fr-FR', { weekday: 'short', hour: '2-digit', minute: '2-digit' }) + (st.offsetH ? ` (${st.offsetH > 0 ? '+' : ''}${st.offsetH} h)` : ' · maintenant');
    $('skyFov').textContent = `champ ${Math.round(st.fov)}° · ${Math.round(st.az0)}° / ${Math.round(st.alt0)}°`;
  }

  function shadeGround(g, W, H, R, cx, cy, color) {
    // Sample a coarse grid; fill cells whose centre is below the horizon. Cheap and robust for any view.
    const step = 12;
    g.fillStyle = color;
    const lat0 = st.alt0 * D2R;
    for (let y = 0; y < H; y += step) for (let x = 0; x < W; x += step) {
      // inverse stereographic projection
      const px = (x + step / 2 - cx) / R, py = -(y + step / 2 - cy) / R, rho = Math.hypot(px, py);
      const c = 2 * Math.atan(rho / 2);
      const alt = rho === 0 ? lat0 : Math.asin(Math.cos(c) * Math.sin(lat0) + py * Math.sin(c) * Math.cos(lat0) / rho);
      if (alt < 0) g.fillRect(x, y, step, step);
    }
  }

  function symbol(g, type, x, y, s) {
    g.beginPath();
    if (['GALXY', 'GX+DN', 'GALCL'].includes(type)) { g.ellipse(x, y, s / 2, s / 4, -0.5, 0, 6.283); }
    else if (['OPNCL', 'LMCOC', 'SMCOC', 'ASTER'].includes(type)) { g.setLineDash([2, 2]); g.arc(x, y, s / 2, 0, 6.283); g.stroke(); g.setLineDash([]); return; }
    else if (['GLOCL', 'LMCGC', 'SMCGC'].includes(type)) { g.arc(x, y, s / 2, 0, 6.283); g.moveTo(x - s / 2, y); g.lineTo(x + s / 2, y); g.moveTo(x, y - s / 2); g.lineTo(x, y + s / 2); }
    else if (type === 'PLNNB') { g.arc(x, y, Math.max(3, s / 3), 0, 6.283); g.moveTo(x - s / 2, y); g.lineTo(x - s / 3, y); g.moveTo(x + s / 3, y); g.lineTo(x + s / 2, y); }
    else if (type === 'DRKNB') { g.setLineDash([1, 3]); g.rect(x - s / 2, y - s / 2, s, s); g.stroke(); g.setLineDash([]); return; }
    else { g.rect(x - s / 2, y - s / 2, s, s); }
    g.stroke();
  }

  // ------------------------------------------------------------ selection card
  function select(o) {
    st.sel = o; request();
    const card = $('skyCard');
    if (!o) { card.hidden = true; return; }
    const ob = obs(), t = when();
    const [alt, az] = Astro.altazJ2000(o.ra, o.dec, t, ob);
    const n = Astro.night(ob, t), from = n.dusk || n.sunset || n.start, to = n.dawn || n.sunrise || n.end;
    const v = Astro.summary(o.ra, o.dec, ob, n);
    const isStar = o.t === 'STAR';
    card.hidden = false;
    card.replaceChildren(
      el('div', { class: 'row between' }, el('strong', { text: o.n[0] + (o.c ? ' · ' + o.c : '') }), el('button', { class: 'btn ghost icon', 'aria-label': 'Fermer', onclick: () => select(null) }, '✕')),
      el('div', { class: 'small muted', text: [isStar ? 'Étoile' : Catalog.typeName(o), o.m != null ? `mag ${o.m}` : null, o.s ? `${o.s}′` : null, o.n.slice(1, 3).join(' · ')].filter(Boolean).join(' · ') }),
      el('div', { class: 'small mono', text: `${Astro.fmtRa(o.ra)}  ${Astro.fmtDec(o.dec)}` }),
      el('div', { class: 'small', text: `Altitude ${alt.toFixed(1)}° · azimut ${az.toFixed(0)}°` }),
      el('div', { class: 'small', text: v.text }),
      el('div', { class: 'row gap wrap' },
        isStar ? null : el('button', { class: 'btn primary', onclick: async () => { await AH.views.plan.addTarget(o); } }, 'Ajouter au plan'),
        el('button', { class: 'btn', disabled: alt < 0 || (AH.status && AH.status.sequence.running), onclick: (e) => run(e.currentTarget, async () => { await api('/mount/goto', { raHours: o.ra / 15, decDegrees: o.dec }); banner(`GoTo vers ${o.n[0]} terminé.`, 'ok'); }) }, 'GoTo'),
        el('button', { class: 'btn ghost', onclick: () => center(o) }, 'Centrer')));
  }

  function center(o, fov) {
    const [alt, az] = Astro.altazJ2000(o.ra, o.dec, when(), obs());
    st.az0 = az; st.alt0 = Math.max(-10, Math.min(90, alt)); if (fov) st.fov = fov; request();
  }

  // ------------------------------------------------------------ interaction
  cv.addEventListener('pointerdown', (e) => { cv.setPointerCapture(e.pointerId); pointers.set(e.pointerId, { x: e.clientX, y: e.clientY, x0: e.clientX, y0: e.clientY }); if (pointers.size === 2) { const [a, b] = [...pointers.values()]; pinchDist = Math.hypot(a.x - b.x, a.y - b.y); } });
  cv.addEventListener('pointermove', (e) => {
    const p = pointers.get(e.pointerId); if (!p) return;
    if (pointers.size === 1) {
      const R = (Math.min(wrap.clientWidth, wrap.clientHeight) / 2) / (2 * Math.tan(st.fov / 4 * D2R));
      st.az0 = Astro.norm(st.az0 - (e.clientX - p.x) / R / D2R / Math.max(0.3, Math.cos(st.alt0 * D2R)) * 0.9);
      st.alt0 = Math.max(-20, Math.min(90, st.alt0 + (e.clientY - p.y) / R / D2R * 0.9));
    } else if (pointers.size === 2) {
      p.x = e.clientX; p.y = e.clientY;
      const [a, b] = [...pointers.values()], d = Math.hypot(a.x - b.x, a.y - b.y);
      if (pinchDist) zoom(pinchDist / d); pinchDist = d; request(); return;
    }
    p.x = e.clientX; p.y = e.clientY; request();
  });
  const end = (e) => {
    const p = pointers.get(e.pointerId); pointers.delete(e.pointerId); if (pointers.size < 2) pinchDist = 0;
    if (p && Math.hypot(e.clientX - p.x0, e.clientY - p.y0) < 6) pick(e);
  };
  cv.addEventListener('pointerup', end); cv.addEventListener('pointercancel', (e) => pointers.delete(e.pointerId));
  cv.addEventListener('wheel', (e) => { e.preventDefault(); zoom(e.deltaY > 0 ? 1.15 : 1 / 1.15); request(); }, { passive: false });
  const zoom = (f) => { st.fov = Math.max(5, Math.min(200, st.fov * f)); };

  function pick(e) {
    const rect = cv.getBoundingClientRect(), x = e.clientX - rect.left, y = e.clientY - rect.top;
    let best = null, bd = 22;
    for (const d of st.drawn) { const dd = Math.hypot(d.x - x, d.y - y); if (dd < bd) { bd = dd; best = d; } }
    select(best ? best.o : null);
  }

  $('skyZoomIn').addEventListener('click', () => { zoom(1 / 1.4); request(); });
  $('skyZoomOut').addEventListener('click', () => { zoom(1.4); request(); });
  $('skyNow').addEventListener('click', () => { st.offsetH = 0; $('skySlider').value = 0; request(); });
  $('skySlider').addEventListener('input', (e) => { st.offsetH = Number(e.target.value); request(); });
  $('skyZenith').addEventListener('click', () => { st.alt0 = 90; st.fov = 180; request(); });
  for (const [id, key] of [['skyConst', 'showConst'], ['skyDso', 'showDso'], ['skyGrid', 'showGrid']]) $(id).addEventListener('change', (e) => { st[key] = e.target.checked; request(); });
  $('skyMount').addEventListener('click', () => { const m = AH.status && roleByName(AH.status, 'Mount'); if (m && m.details && m.details.raHours != null) center({ ra: m.details.raHours * 15, dec: m.details.decDegrees }, 40); else banner('Position de la monture inconnue.'); });
  let searchTimer;
  $('skySearch').addEventListener('keydown', (e) => {
    if (e.key !== 'Enter') return;
    const res = Catalog.search({ text: e.target.value, cat: 'all', limit: 5 });
    if (res.length) { center(res[0], 40); select(res[0]); } else banner('Objet introuvable dans le catalogue.');
  });
  $('skyPicker').addEventListener('click', () => Catalog.openPicker((o) => { center(o, 40); select(o); }));
  window.addEventListener('resize', request);
  setInterval(() => { if (AH.current === 'sky' && st.offsetH === 0) request(); }, 30000);
  onStatus(() => { if (AH.current === 'sky') request(); });

  AH.views.sky = {
    async onShow() { await Catalog.load(); st.ready = true; request(); },
    redraw: request,
    focus(o) { Catalog.load().then(() => { st.ready = true; center(o, 40); select(o); }); },
  };
})();
