// Licensed under the Mozilla Public License 2.0.
// Bloc Séquence : « où j'en suis » — cible, étape, pose n / N, temps restant, fin, étape suivante ;
// Démarrer / Arrêter ; arbre complet dépliable.

import { fmtTime, has } from '../i18n.js';
import { summarize, progressLine } from '../sequence-summary.js';

const OUTCOME = { Completed: 'ok', Cancelled: 'warn', Aborted: 'error', InvalidSequence: 'error' };

export default {
  id: 'sequence',
  titleKey: 'block.sequence.title',
  min: { w: 3, h: 3 },
  mount(body, { t, el, store, api, run }) {
    const target = el('div', { class: 'seq-target' });
    const step = el('div', { class: 'seq-step' });
    const line = el('div', { class: 'seq-line' });
    const fill = el('div', { class: 'bar-fill' });
    const bar = el('div', { class: 'bar', role: 'progressbar', 'aria-valuemin': '0', 'aria-valuemax': '100' }, fill);
    const next = el('div', { class: 'seq-next' });
    const outcome = el('p', { class: 'block-note small seq-outcome', hidden: true });
    const start = el('button', { class: 'btn primary', type: 'button', onclick: () => run(start, () => api('/sequence/start', {})) }, t('block.sequence.start'));
    const stop = el('button', { class: 'btn danger', type: 'button', hidden: true, onclick: () => run(stop, () => api('/sequence/stop', {})) }, t('block.sequence.stop'));
    const toggle = el('button', { class: 'link-btn', type: 'button', 'aria-expanded': 'false' }, t('block.sequence.showTree'));
    const tree = el('ol', { class: 'seq-tree', hidden: true });
    toggle.addEventListener('click', () => {
      const open = tree.hidden;
      tree.hidden = !open;
      toggle.setAttribute('aria-expanded', String(open));
      toggle.textContent = t(open ? 'block.sequence.hideTree' : 'block.sequence.showTree');
      if (open) paintTree(store.status);
    });

    body.append(
      el('div', { class: 'block-pad stack' }, target, step, line, bar, next, outcome),
      el('div', { class: 'btn-row' }, start, stop),
      el('div', { class: 'block-pad' }, toggle, tree));

    const typeLabel = (node) => (has(`entity.${node.typeName}.name`) ? t(`entity.${node.typeName}.name`) : node.type || node.typeName);

    function paintTree(s) {
      const root = s?.sequence?.tree;
      if (!root) { tree.replaceChildren(el('li', { class: 'muted' }, t('block.sequence.empty'))); return; }
      const item = (node) => {
        const summary = summarize(node, t);
        const kids = [...(node.conditions || []), ...(node.triggers || []), ...(node.items || [])];
        return el('li', { class: `seq-node st-${node.status}` },
          el('div', { class: 'seq-node-row' },
            el('span', { class: 'seq-node-name' }, node.name || typeLabel(node)),
            summary ? el('span', { class: 'seq-node-sum' }, summary) : null,
            el('span', { class: 'seq-node-st' }, t(`status.${node.status}`))),
          kids.length ? el('ol', null, kids.map(item)) : null);
      };
      tree.replaceChildren(...(root.items || []).map(item));
    }

    function update(s) {
      const seq = s?.sequence;
      const p = seq?.progress;
      const running = !!seq?.running;
      start.hidden = running;
      stop.hidden = !running;
      start.disabled = !!s?.equipment?.activeExposure;
      target.textContent = p?.target || (running ? '' : t('block.sequence.ready'));
      step.textContent = running && p?.currentName ? t('block.sequence.current', { name: p.currentName }) : '';
      step.hidden = !step.textContent;
      line.textContent = p && (running || p.framesTotal > 0) ? progressLine(p, t) : progressLine(null, t);
      const pct = p && p.framesTotal > 0 ? Math.round((100 * p.framesDone) / p.framesTotal) : 0;
      fill.style.width = `${pct}%`;
      bar.setAttribute('aria-valuenow', String(pct));
      const parts = [];
      if (running && p?.nextName) parts.push(t('block.sequence.next', { name: p.nextName }));
      if (running && p?.estimatedEnd) parts.push(t('block.sequence.end', { time: fmtTime(p.estimatedEnd, false) }));
      next.textContent = parts.join(' · ');
      next.hidden = parts.length === 0;
      if (!running && seq?.outcome) {
        outcome.hidden = false;
        outcome.dataset.kind = OUTCOME[seq.outcome] || 'warn';
        outcome.textContent = t(`block.sequence.outcome.${seq.outcome}`, { error: seq.error || (seq.problems || []).join(' ; ') });
      } else outcome.hidden = true;
      if (!tree.hidden) paintTree(s);
    }
    update(store.status);
    return { update };
  },
};
