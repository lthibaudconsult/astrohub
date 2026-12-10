// Licensed under the Mozilla Public License 2.0.
// Bloc Nuit : phase en cours (jour, crépuscule, nuit noire), prochain événement, heures de la nuit, site.

import { fmtNumber, fmtTime, fmtDuration } from '../i18n.js';
import { nightPhase } from '../lib/night.js';

const EVENTS = ['sunset', 'dusk', 'dawn', 'sunrise'];

export default {
  id: 'night',
  titleKey: 'block.night.title',
  min: { w: 3, h: 3 },
  mount(body, { t, el, store }) {
    const phase = el('div', { class: 'big-value' });
    const next = el('div', { class: 'muted small' });
    const rows = el('div', { class: 'kv' });
    const site = el('p', { class: 'block-note small' });
    body.append(el('div', { class: 'block-pad' }, phase, next), rows, site);

    function update(s) {
      const night = s?.night;
      const p = nightPhase(night, new Date());
      phase.textContent = t(`block.night.phase.${p.phase}`);
      next.textContent = p.next
        ? t('block.night.next', { event: t(`block.night.${p.next}`), time: fmtTime(p.at, false), in: fmtDuration((new Date(p.at) - Date.now()) / 1000) })
        : '';
      rows.replaceChildren(...EVENTS.flatMap((k) => [
        el('span', { class: 'kv-key' }, t(`block.night.${k}`)),
        el('span', { class: 'kv-val' }, night?.[k] ? fmtTime(night[k], false) : '—'),
      ]));
      const o = s?.observer;
      site.textContent = o ? t('block.night.site', { name: o.name, lat: fmtNumber(o.latitude, 2), lon: fmtNumber(o.longitude, 2) }) : '';
    }
    update(store.status);
    const timer = setInterval(() => update(store.status), 30000);
    return { update, destroy() { clearInterval(timer); } };
  },
};
