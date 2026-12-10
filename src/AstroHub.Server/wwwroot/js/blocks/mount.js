// Licensed under the Mozilla Public License 2.0.
// Bloc Monture : position, hauteur / azimut, état ; GoTo vers la cible choisie, Parquer.

import { fmtNumber } from '../i18n.js';
import { fmtRa, fmtDec } from '../lib/astro.js';

export default {
  id: 'mount',
  titleKey: 'block.mount.title',
  min: { w: 3, h: 3 },
  requires: 'Mount',
  mount(body, { t, el, store, api, run, notify }) {
    const name = el('span', { class: 'kv-val' });
    const radec = el('span', { class: 'kv-val' });
    const altaz = el('span', { class: 'kv-val' });
    const state = el('span', { class: 'kv-val' });
    const gotoBtn = el('button', { class: 'btn', type: 'button' }, t('block.mount.goto'));
    const park = el('button', { class: 'btn', type: 'button' }, t('block.mount.park'));
    gotoBtn.addEventListener('click', () => run(gotoBtn, async () => {
      const tg = store.target;
      if (!tg) return;
      await api('/mount/goto', { raHours: tg.raHours, decDegrees: tg.decDegrees });
      notify(t('block.mount.arrived', { name: tg.name }), 'ok');
    }));
    park.addEventListener('click', () => run(park, () => api('/device/park', {})));

    body.append(
      el('div', { class: 'kv' },
        el('span', { class: 'kv-key' }, t('block.mount.device')), name,
        el('span', { class: 'kv-key' }, t('block.mount.radec')), radec,
        el('span', { class: 'kv-key' }, t('block.mount.altaz')), altaz,
        el('span', { class: 'kv-key' }, t('block.mount.state')), state),
      el('div', { class: 'btn-row' }, gotoBtn, park));

    function update(s) {
      const m = (s?.equipment?.roles || []).find((r) => r.role === 'Mount');
      const d = m?.details || {};
      name.textContent = m?.device || '—';
      radec.textContent = typeof d.raHours === 'number' ? `${fmtRa(d.raHours * 15)} ${fmtDec(d.decDegrees)}` : '—';
      altaz.textContent = typeof d.altitude === 'number' ? `${fmtNumber(d.altitude, 1)}° · ${fmtNumber(d.azimuth, 1)}°` : '—';
      state.textContent = d.parked ? t('ui.status.parked') : t('ui.status.tracking');
      const busy = !!(s?.sequence?.running || s?.equipment?.activeExposure);
      gotoBtn.disabled = busy || !store.target;
      gotoBtn.title = store.target ? t('block.mount.gotoTarget', { name: store.target.name }) : t('block.mount.noTarget');
      park.disabled = busy || !!d.parked;
    }
    const offTarget = store.on('target', () => update(store.status));
    update(store.status);
    return { update, destroy: offTarget };
  },
};
