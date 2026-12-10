// Licensed under the Mozilla Public License 2.0.
// Bloc Mise au point : position et température ; pas ±50 / ±500 ; position absolue.

import { fmtNumber } from '../i18n.js';

export default {
  id: 'focuser',
  titleKey: 'block.focuser.title',
  min: { w: 3, h: 3 },
  requires: 'Focuser',
  mount(body, { t, el, store, api, run }) {
    let position = 0;
    const pos = el('div', { class: 'big-value' });
    const temp = el('div', { class: 'muted small' });
    const move = (to, button) => run(button, () => api('/device/focus', { position: Math.max(0, Math.round(to)) }));
    const steps = [-500, -50, 50, 500].map((dx) => el('button', {
      class: 'btn', type: 'button', 'aria-label': t(dx < 0 ? 'block.focuser.in' : 'block.focuser.out', { n: Math.abs(dx) }),
      onclick: (e) => move(position + dx, e.currentTarget),
    }, `${dx > 0 ? '+' : '−'}${Math.abs(dx)}`));
    const target = el('input', { class: 'text-input', type: 'number', min: '0', step: '1', inputmode: 'numeric', 'aria-label': t('block.focuser.target') });
    const go = el('button', { class: 'btn', type: 'button' }, t('block.focuser.go'));
    go.addEventListener('click', () => { if (target.value !== '') move(Number(target.value), go); });
    target.addEventListener('keydown', (e) => { if (e.key === 'Enter') go.click(); });

    body.append(
      el('div', { class: 'block-pad' }, pos, temp),
      el('div', { class: 'btn-row four' }, steps),
      el('div', { class: 'block-pad inline' }, target, go));

    function update(s) {
      const f = (s?.equipment?.roles || []).find((r) => r.role === 'Focuser')?.details || {};
      position = typeof f.position === 'number' ? f.position : position;
      pos.textContent = typeof f.position === 'number' ? fmtNumber(f.position) : '—';
      temp.textContent = typeof f.temperature === 'number' ? t('block.focuser.temperature', { v: fmtNumber(f.temperature, 1) }) : '';
      const busy = !!s?.sequence?.running;
      for (const b of [...steps, go]) b.disabled = busy;
    }
    update(store.status);
    return { update };
  },
};
