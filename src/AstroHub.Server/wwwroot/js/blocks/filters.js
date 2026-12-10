// Licensed under the Mozilla Public License 2.0.
// Bloc Filtres : un bouton par position, le filtre en place est marqué.

export default {
  id: 'filters',
  titleKey: 'block.filters.title',
  min: { w: 3, h: 2 },
  requires: 'FilterWheel',
  mount(body, { t, el, store, api, run }) {
    const grid = el('div', { class: 'filter-grid', role: 'group', 'aria-label': t('block.filters.title') });
    body.append(grid);
    let signature = '';

    function update(s) {
      const w = (s?.equipment?.roles || []).find((r) => r.role === 'FilterWheel')?.details || {};
      const names = w.filters || [];
      const busy = !!s?.sequence?.running;
      const sig = `${names.join('|')}#${w.slot}#${busy}`;
      if (sig === signature) return;
      signature = sig;
      grid.replaceChildren(...(names.length ? names.map((f, i) => el('button', {
        class: 'btn filter-btn', type: 'button', disabled: busy,
        'aria-pressed': i === w.slot ? 'true' : 'false',
        onclick: (e) => run(e.currentTarget, () => api('/device/filter', { slot: i })),
      }, f || t('block.filters.slot', { n: i + 1 }))) : [el('p', { class: 'block-note' }, t('block.filters.none'))]));
    }
    update(store.status);
    return { update };
  },
};
