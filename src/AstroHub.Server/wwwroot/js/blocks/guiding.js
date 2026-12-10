// Licensed under the Mozilla Public License 2.0.
// Bloc Guidage (PHD2 ou simulateur) : état, RMS, courbe des 60 derniers RMS, Guider / Dither / Arrêter.

import { fmtNumber } from '../i18n.js';
import { pushSample, polyline } from '../lib/series.js';

// Série gardée au niveau du module : elle survit aux re-rendus et au tiroir (une seule entrée par état reçu).
let series = [];
let lastStamp = null;

function sample(status) {
  const g = (status?.equipment?.roles || []).find((r) => r.role === 'Guider')?.details;
  const stamp = status?.server?.time;
  if (!g || stamp === lastStamp) return g;
  lastStamp = stamp;
  if (g.state === 'Guiding') series = pushSample(series, g.arcsec ?? g.rms);
  return g;
}

export default {
  id: 'guiding',
  titleKey: 'block.guiding.title',
  min: { w: 3, h: 3 },
  requires: 'Guider',
  mount(body, { t, el, store, api, run }) {
    const state = el('span', { class: 'kv-val' });
    const rms = el('span', { class: 'kv-val' });
    const steps = el('span', { class: 'kv-val' });
    const ns = 'http://www.w3.org/2000/svg';
    const chart = document.createElementNS(ns, 'svg');
    chart.setAttribute('viewBox', '0 0 240 56');
    chart.setAttribute('class', 'spark');
    chart.setAttribute('role', 'img');
    const base = document.createElementNS(ns, 'path');
    base.setAttribute('d', 'M0 55.5H240');
    base.setAttribute('class', 'spark-base');
    const line = document.createElementNS(ns, 'polyline');
    line.setAttribute('class', 'spark-line');
    chart.append(base, line);
    const send = (cmd, payload) => (e) => run(e.currentTarget, () => api(`/device/${cmd}`, payload));
    const guide = el('button', { class: 'btn primary', type: 'button', onclick: send('guide_start', {}) }, t('block.guiding.start'));
    const dither = el('button', { class: 'btn', type: 'button', onclick: send('guide_dither', { pixels: 3 }) }, t('block.guiding.dither'));
    const stop = el('button', { class: 'btn', type: 'button', onclick: send('guide_stop', {}) }, t('block.guiding.stop'));

    body.append(
      el('div', { class: 'kv' },
        el('span', { class: 'kv-key' }, t('block.guiding.state')), state,
        el('span', { class: 'kv-key' }, t('block.guiding.rms')), rms,
        el('span', { class: 'kv-key' }, t('block.guiding.steps')), steps),
      el('div', { class: 'block-pad' }, chart),
      el('div', { class: 'btn-row' }, guide, dither, stop));

    function update(s) {
      const g = sample(s) || {};
      state.textContent = g.state ? t(`block.guiding.st.${g.state}`) : '—';
      rms.textContent = typeof g.arcsec === 'number' ? `${fmtNumber(g.arcsec, 2)}″` : typeof g.rms === 'number' ? `${fmtNumber(g.rms, 2)} px` : '—';
      steps.textContent = typeof g.steps === 'number' ? fmtNumber(g.steps) : '—';
      const scale = Math.max(1, ...series) * 1.2;
      line.setAttribute('points', polyline(series, 240, 55, scale));
      chart.setAttribute('aria-label', t('block.guiding.chart', { n: series.length }));
      const guiding = g.state === 'Guiding';
      const busy = !!s?.sequence?.running;
      guide.disabled = busy || guiding || g.state === 'Calibrating';
      dither.disabled = busy || !guiding;
      stop.disabled = busy || !g.state || g.state === 'Stopped';
    }
    update(store.status);
    return { update };
  },
};
