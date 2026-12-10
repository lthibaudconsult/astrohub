// Licensed under the Mozilla Public License 2.0.
// Bloc Pose : caméra, durée, déclenchement d'un aperçu. Indisponible pendant une séquence.

import { fmtNumber } from '../i18n.js';

const CAMERAS = ['Main', 'Guide', 'Finder', 'SlitViewer'];
const DURATIONS = [0.5, 1, 2, 5, 10, 30, 60, 120, 300];
const pref = (k, v) => { try { if (v === undefined) return localStorage.getItem('astrohub.exposure.' + k); localStorage.setItem('astrohub.exposure.' + k, v); } catch { return null; } return null; };

export default {
  id: 'exposure',
  titleKey: 'block.exposure.title',
  min: { w: 3, h: 3 },
  requires: 'Main',
  mount(body, { t, el, store, api, run }) {
    const role = el('select', { class: 'select kv-input', 'aria-label': t('block.exposure.camera') });
    const seconds = el('select', { class: 'select kv-input', 'aria-label': t('block.exposure.duration') },
      DURATIONS.map((d) => el('option', { value: String(d) }, `${fmtNumber(d)} s`)));
    seconds.value = pref('seconds') || '2';
    seconds.addEventListener('change', () => pref('seconds', seconds.value));
    role.addEventListener('change', () => pref('role', role.value));
    const temp = el('span', { class: 'kv-val' }, '—');
    const shoot = el('button', { class: 'btn primary big-btn', type: 'button' }, t('block.exposure.shoot'));
    const note = el('p', { class: 'block-note small' });

    shoot.addEventListener('click', () => run(shoot, () => api('/camera/preview', { seconds: Number(seconds.value), role: role.value || 'Main' })));

    body.append(
      el('div', { class: 'kv' },
        el('span', { class: 'kv-key' }, t('block.exposure.camera')), role,
        el('span', { class: 'kv-key' }, t('block.exposure.duration')), seconds,
        el('span', { class: 'kv-key' }, t('block.exposure.sensor')), temp),
      el('div', { class: 'block-pad' }, shoot),
      note);

    function update(s) {
      const cams = (s?.equipment?.roles || []).filter((r) => CAMERAS.includes(r.role) && r.connected);
      const wanted = role.value || pref('role') || 'Main';
      const ids = cams.map((c) => c.role).join(',');
      if (role.dataset.ids !== ids) {
        role.dataset.ids = ids;
        role.replaceChildren(...cams.map((c) => el('option', { value: c.role }, t(`role.${c.role}`))));
        role.value = cams.some((c) => c.role === wanted) ? wanted : (cams[0]?.role || '');
      }
      const cam = cams.find((c) => c.role === role.value);
      const tc = cam?.details?.temperature;
      temp.textContent = typeof tc === 'number' ? `${fmtNumber(tc, 1)} °C` : '—';
      const running = !!s?.sequence?.running;
      const busy = s?.equipment?.activeExposure;
      shoot.disabled = running || !!busy || cams.length === 0;
      shoot.textContent = busy ? busy : t('block.exposure.shoot');
      note.textContent = running ? t('block.exposure.busy') : '';
      note.hidden = !running;
    }
    update(store.status);
    return { update };
  },
};
