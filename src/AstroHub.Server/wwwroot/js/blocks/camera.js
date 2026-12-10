// Licensed under the Mozilla Public License 2.0.
// Bloc Caméra : température des caméras connectées ; refroidissement de la caméra principale.

import { fmtNumber } from '../i18n.js';

const CAMERAS = ['Main', 'Guide', 'Finder', 'SlitViewer'];

export default {
  id: 'camera',
  titleKey: 'block.camera.title',
  min: { w: 3, h: 3 },
  requires: 'Main',
  mount(body, { t, el, store, api, run }) {
    const list = el('div', { class: 'kv' });
    const target = el('input', { class: 'text-input', type: 'number', step: '1', min: '-40', max: '30', value: '-10', 'aria-label': t('block.camera.target') });
    const cool = el('button', { class: 'btn', type: 'button' }, t('block.camera.cool'));
    const warm = el('button', { class: 'btn', type: 'button' }, t('block.camera.warm'));
    const coolRow = el('div', { class: 'block-pad inline' }, target, el('span', { class: 'muted' }, '°C'), cool, warm);
    cool.addEventListener('click', () => run(cool, () => api('/device/cool', { target: Number(target.value) })));
    warm.addEventListener('click', () => run(warm, () => api('/device/cool', { target: null })));
    body.append(list, coolRow);

    function update(s) {
      const cams = (s?.equipment?.roles || []).filter((r) => CAMERAS.includes(r.role) && r.connected);
      list.replaceChildren(...cams.flatMap((c) => [
        el('span', { class: 'kv-key' }, t(`role.${c.role}`)),
        el('span', { class: 'kv-val' }, typeof c.details?.temperature === 'number' ? `${fmtNumber(c.details.temperature, 1)} °C` : t('block.camera.noSensor')),
      ]));
      const main = cams.find((c) => c.role === 'Main');
      coolRow.hidden = !main?.details?.canCool;
      const busy = !!s?.sequence?.running;
      cool.disabled = busy;
      warm.disabled = busy;
    }
    update(store.status);
    return { update };
  },
};
