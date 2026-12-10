// Licensed under the Mozilla Public License 2.0.
// Bloc Historique : bandeau des dernières vignettes (50, puis les plus anciennes au défilement) ; un appui
// passe l'image en revue dans le bloc Image.

import { fmtNumber, fmtTime } from '../i18n.js';

const PAGE = 50;

export default {
  id: 'history',
  titleKey: 'block.history.title',
  min: { w: 3, h: 2 },
  mount(body, { t, el, store, apiJson }) {
    const strip = el('div', { class: 'thumbs', role: 'list' });
    const empty = el('p', { class: 'block-note', hidden: true }, t('block.history.empty'));
    body.append(strip, empty);
    const entries = [];
    let selected = null, loading = false, exhausted = false;

    const thumb = (e) => el('button', {
      class: 'thumb', type: 'button', role: 'listitem', dataset: { id: String(e.id) },
      'aria-pressed': selected === e.id ? 'true' : 'false',
      'aria-label': t('block.history.open', { time: fmtTime(e.time) }),
      onclick: () => { selected = selected === e.id ? null : e.id; store.emit('review', selected ? e : null); paint(); },
    },
    el('img', { src: `/api/images/${e.id}/thumb.png`, alt: '', loading: 'lazy' }),
    el('span', { class: 'thumb-cap' },
      el('span', null, fmtTime(e.time, false)),
      el('span', null, e.preview ? t('block.history.preview') : (typeof e.hfr === 'number' ? t('block.history.hfr', { v: fmtNumber(e.hfr, 1) }) : e.filter || ''))));

    function paint() {
      strip.replaceChildren(...entries.map(thumb));
      strip.hidden = entries.length === 0;
      empty.hidden = entries.length > 0;
    }

    async function load(before) {
      if (loading || (before && exhausted)) return;
      loading = true;
      try {
        const page = await apiJson(`/images?limit=${PAGE}${before ? `&before=${before}` : ''}`);
        if (!before) entries.length = 0;
        for (const e of page) if (!entries.some((x) => x.id === e.id)) entries.push(e);
        exhausted = page.length < PAGE;
        paint();
      } catch { /* hors ligne : on garde ce qu'on a */ } finally { loading = false; }
    }

    strip.addEventListener('scroll', () => {
      if (strip.scrollLeft + strip.clientWidth >= strip.scrollWidth - 80 && entries.length) load(entries[entries.length - 1].id);
    });
    const offImage = store.on('image', (msg) => { if (msg.entry && !entries.some((x) => x.id === msg.entry.id)) { entries.unshift(msg.entry); paint(); } });
    const offReview = store.on('review', (e) => { const id = e ? e.id : null; if (id !== selected) { selected = id; paint(); } });
    const offConn = store.on('connection', (on) => { if (on) load(); });
    load();
    return { update() {}, destroy() { offImage(); offReview(); offConn(); } };
  },
};
