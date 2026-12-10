// Licensed under the Mozilla Public License 2.0.
// Bloc Image : dernière pose (direct) ou pose passée en revue depuis l'historique, avec incrustations.

import { fmtNumber, fmtTime } from '../i18n.js';
import { fmtRa, fmtDec } from '../lib/astro.js';

export default {
  id: 'image',
  titleKey: 'block.image.title',
  min: { w: 4, h: 4 },
  mount(body, { t, el, store, apiJson }) {
    let review = null;      // entrée d'historique affichée, ou null = direct
    let liveEntry = null;   // mesures de la dernière pose (HFR, étoiles)
    let shownSrc = '';
    let reviewNonce = 0;    // chaque revue recharge l'image : le FITS a pu disparaître depuis

    const img = el('img', { class: 'image-pic', alt: t('block.image.title'), hidden: true });
    const empty = el('p', { class: 'image-empty' }, t('block.image.empty'));
    const tl = el('div', { class: 'ov tl' });
    const tr = el('div', { class: 'ov tr' });
    const bl = el('div', { class: 'ov bl' });
    const live = el('button', { class: 'btn ov-btn', type: 'button', hidden: true, onclick: () => store.emit('review', null) }, t('block.image.live'));
    const view = el('div', { class: 'image-view' }, img, empty, tl, tr, bl, el('div', { class: 'ov br' }, live));
    body.append(view);

    img.addEventListener('error', () => {
      img.hidden = true;
      empty.hidden = false;
      empty.textContent = review ? t('block.image.missing') : t('block.image.empty');
    });
    img.addEventListener('load', () => { img.hidden = false; empty.hidden = true; });

    const setSrc = (src) => { if (src && src !== shownSrc) { shownSrc = src; img.src = src; } };
    const lines = (node, rows) => node.replaceChildren(...rows.filter(Boolean).map((r, i) => el('div', { class: i === 0 && node === tl ? 'ov-title' : null }, r)));

    function measures(e) {
      if (!e) return [];
      return [
        e.stars > 0 && typeof e.hfr === 'number' ? t('block.image.stats', { hfr: fmtNumber(e.hfr, 2), stars: e.stars }) : t('block.image.noStars'),
        typeof e.median === 'number' ? t('block.image.median', { median: Math.round(e.median) }) : null,
      ];
    }

    function render(status) {
      const s = status || store.status;
      live.hidden = !review;
      if (review) {
        setSrc(`/api/images/${review.id}/preview.png?r=${reviewNonce}`);
        lines(tl, [review.target || t('block.image.preview'), t('block.image.reviewing', { time: fmtTime(review.time) })]);
        lines(tr, [t(`role.${review.role}`), t('block.image.exposure', { seconds: fmtNumber(review.exposureSeconds), gain: review.gain ?? '—', filter: review.filter || '—' })]);
        lines(bl, measures(review));
        return;
      }
      const image = s?.image;
      if (!image) { img.hidden = true; empty.hidden = false; empty.textContent = t('block.image.empty'); tl.replaceChildren(); tr.replaceChildren(); bl.replaceChildren(); return; }
      setSrc(image.url);
      const last = s?.solver?.last;
      const target = store.target?.name || s?.sequence?.progress?.target || '';
      lines(tl, [
        target || null,
        last && last.success ? `${fmtRa(last.raHours * 15)}  ${fmtDec(last.decDegrees)}` : null,
        last && last.success ? t('block.image.solved', { seconds: fmtNumber(last.elapsedSeconds, 1), scale: fmtNumber(last.pixelScaleArcsec, 2), rot: Math.round(last.rotationDeg) }) : null,
      ]);
      lines(tr, [`${image.device} · ${image.width}×${image.height}`, t('block.image.liveExposure', { seconds: fmtNumber(image.exposureSeconds), time: fmtTime(image.time) })]);
      lines(bl, liveEntry ? measures(liveEntry) : [t('block.image.median', { median: Math.round(image.median) })]);
    }

    const offImage = store.on('image', (msg) => { if (msg.entry) liveEntry = msg.entry; if (!review) render(); });
    const offReview = store.on('review', (entry) => { review = entry; reviewNonce += 1; render(); });
    const offTarget = store.on('target', () => render());
    apiJson('/images?limit=1').then((list) => { if (!liveEntry && list[0]) { liveEntry = list[0]; render(); } }).catch(() => {});
    render();

    return { update: render, destroy() { offImage(); offReview(); offTarget(); } };
  },
};
