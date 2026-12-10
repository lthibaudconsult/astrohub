// Licensed under the Mozilla Public License 2.0.
// Bloc Pointage : choisir une cible dans le catalogue, résoudre, centrer (auto-GoTo) ; dernier résultat du solveur.

import { fmtNumber } from '../i18n.js';
import { fmtRa, fmtDec } from '../lib/astro.js';
import { searchObjects } from '../lib/catalog.js';

export default {
  id: 'pointing',
  titleKey: 'block.pointing.title',
  min: { w: 3, h: 3 },
  mount(body, { t, el, store, apiJson, run, notify }) {
    const name = el('div', { class: 'target-name' });
    const coord = el('div', { class: 'target-coord' });
    const input = el('input', { class: 'text-input', type: 'search', placeholder: t('block.pointing.search'), 'aria-label': t('block.pointing.search'), autocomplete: 'off' });
    const results = el('ul', { class: 'results', role: 'listbox', 'aria-label': t('block.pointing.results'), hidden: true });
    const solve = el('button', { class: 'btn', type: 'button' }, t('block.pointing.solve'));
    const center = el('button', { class: 'btn primary', type: 'button' }, t('block.pointing.center'));
    const info = el('p', { class: 'block-note small' });

    function setTarget(target) {
      store.target = target;
      store.emit('target', target);
      paintTarget();
      update(store.status);
    }
    function paintTarget() {
      const tg = store.target;
      name.textContent = tg ? tg.name : t('block.pointing.none');
      coord.textContent = tg ? `${fmtRa(tg.raHours * 15)}  ${fmtDec(tg.decDegrees)}` : '';
    }

    let timer = 0, seq = 0;
    input.addEventListener('input', () => {
      clearTimeout(timer);
      const text = input.value;
      timer = setTimeout(async () => {
        const mine = ++seq;
        if (!text.trim()) { results.hidden = true; return; }
        results.hidden = false;
        results.replaceChildren(el('li', { class: 'muted' }, t('block.pointing.loading')));
        let found = [];
        try { found = await searchObjects(text, 8); } catch { /* catalogue indisponible */ }
        if (mine !== seq) return;
        results.replaceChildren(...(found.length ? found.map((o) => el('li', null,
          el('button', { class: 'result-btn', type: 'button', role: 'option', onclick: () => { setTarget(o); input.value = ''; results.hidden = true; } },
            el('span', null, o.name), el('span', { class: 'muted' }, `${fmtRa(o.raHours * 15)} ${fmtDec(o.decDegrees)}`))))
          : [el('li', { class: 'muted' }, t('block.pointing.noResult'))]));
      }, 150);
    });
    input.addEventListener('keydown', (e) => { if (e.key === 'Escape') { input.value = ''; results.hidden = true; } });

    solve.addEventListener('click', () => run(solve, async () => {
      const r = await apiJson('/solve', { role: 'Main' });
      notify(r.success ? t('block.pointing.solvedToast', { ra: fmtRa(r.raHours * 15), dec: fmtDec(r.decDegrees) }) : t('block.pointing.failed', { engine: r.engine, error: r.error || '' }), r.success ? 'ok' : 'warn');
    }));
    center.addEventListener('click', () => run(center, async () => {
      const tg = store.target;
      if (!tg) return;
      const r = await apiJson('/mount/center', { raHours: tg.raHours, decDegrees: tg.decDegrees, role: 'Main' });
      notify(r.success ? t('block.pointing.centered', { name: tg.name }) : t('block.pointing.centerIncomplete', { error: r.error || '' }), r.success ? 'ok' : 'warn');
    }));

    body.append(
      el('div', { class: 'block-pad stack' }, el('div', null, name, coord), el('div', { class: 'search' }, input, results)),
      el('div', { class: 'btn-row' }, solve, center),
      info);

    function update(s) {
      const sv = s?.solver || {};
      const busy = !!(s?.sequence?.running || s?.equipment?.activeExposure);
      solve.disabled = busy || !sv.available;
      center.disabled = busy || !sv.available || !store.target || !(s?.equipment?.roles || []).some((r) => r.role === 'Mount' && r.connected);
      const last = sv.last;
      info.textContent = !sv.available ? t('block.pointing.noSolver')
        : last ? (last.success
          ? t('block.pointing.solved', { engine: last.engine, ra: fmtRa(last.raHours * 15), dec: fmtDec(last.decDegrees), scale: fmtNumber(last.pixelScaleArcsec, 2), rot: Math.round(last.rotationDeg), seconds: fmtNumber(last.elapsedSeconds, 1) })
          : t('block.pointing.failed', { engine: last.engine, error: last.error || '' }))
          : t('block.pointing.solverReady', { engine: sv.engine });
    }
    const offTarget = store.on('target', paintTarget);
    paintTarget();
    update(store.status);
    return { update, destroy() { offTarget(); clearTimeout(timer); } };
  },
};
