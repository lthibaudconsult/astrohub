// Licensed under the Mozilla Public License 2.0.
// Bloc Journal : derniers événements, traduits par leur code (le texte du serveur ne sert que de repli).

import { fmtTime, has } from '../i18n.js';

const MAX = 100;

export default {
  id: 'log',
  titleKey: 'block.log.title',
  min: { w: 3, h: 2 },
  mount(body, { t, tMessage, el, store }) {
    const list = el('ol', { class: 'log-list', 'aria-live': 'polite' });
    body.append(list);

    const source = (e) => {
      if (e.entityType === 'Server' && has(`source.${e.entityName}`)) return t(`source.${e.entityName}`);
      return e.entityName;
    };
    const row = (e) => el('li', { class: `log-row st-${e.status}` },
      el('time', { class: 'log-time' }, fmtTime(e.time)),
      el('span', { class: 'log-src' }, source(e)),
      el('span', { class: 'log-msg' }, tMessage(e) || t(`status.${e.status}`)));

    function paint() {
      list.replaceChildren(...store.journal.slice(-MAX).reverse().map(row));
    }
    const offEvent = store.on('event', (e) => {
      list.prepend(row(e));
      while (list.children.length > MAX) list.lastElementChild.remove();
    });
    const offJournal = store.on('journal', paint);
    paint();
    return { update() {}, destroy() { offEvent(); offJournal(); } };
  },
};
