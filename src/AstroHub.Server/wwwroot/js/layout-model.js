// Licensed under the Mozilla Public License 2.0.
// Modèle pur des dispositions du tableau de bord (aucun DOM, aucune mutation des arguments).
// Une disposition = liste ordonnée de { id, x, y, w, h, hidden } sur une grille de 12 colonnes.

export const COLUMNS = 12;
export const MAX_ROWS = 48;

const p = (id, x, y, w, h) => ({ id, x, y, w, h, hidden: false });

/** Dispositions d'usine, tirées de la maquette A « Pupitre » : image au centre, pose / pointage / séquence à droite. */
export const FACTORY = Object.freeze({
  wide: Object.freeze([
    p('image', 0, 0, 8, 7),
    p('exposure', 8, 0, 4, 4),
    p('pointing', 8, 4, 4, 3),
    p('sequence', 8, 7, 4, 3),
    p('history', 0, 7, 8, 3),
    p('guiding', 0, 10, 4, 3),
    p('mount', 4, 10, 4, 3),
    p('focuser', 8, 10, 4, 3),
    p('filters', 0, 13, 4, 3),
    p('camera', 4, 13, 4, 3),
    p('night', 8, 13, 4, 3),
    p('log', 0, 16, 12, 3),
  ].map(Object.freeze)),
  narrow: Object.freeze(stack([
    ['image', 6], ['exposure', 4], ['sequence', 3], ['pointing', 3], ['history', 3], ['guiding', 3],
    ['mount', 3], ['focuser', 3], ['filters', 3], ['camera', 3], ['night', 3], ['log', 3],
  ]).map(Object.freeze)),
});

function stack(entries) {
  let y = 0;
  return entries.map(([id, h]) => { const out = p(id, 0, y, COLUMNS, h); y += h; return out; });
}

const clampInt = (v, lo, hi, dflt) => {
  const n = Number.isFinite(+v) ? Math.round(+v) : dflt;
  return Math.min(hi, Math.max(lo, n));
};

function clean(placement) {
  const w = clampInt(placement.w, 1, COLUMNS, 4);
  return {
    id: placement.id,
    x: clampInt(placement.x, 0, COLUMNS - w, 0),
    y: clampInt(placement.y, 0, 10000, 0),
    w,
    h: clampInt(placement.h, 1, MAX_ROWS, 3),
    hidden: placement.hidden === true,
  };
}

/**
 * Disposition complète pour un mode ('wide' | 'narrow') :
 * disposition enregistrée nettoyée (blocs inconnus écartés, doublons ignorés, tailles bornées),
 * puis blocs connus absents ajoutés à la fin, visibles. Sans disposition enregistrée : disposition d'usine.
 */
export function resolve(saved, blockIds, mode) {
  const known = new Set(blockIds);
  const factory = FACTORY[mode] || FACTORY.wide;
  const list = saved && Array.isArray(saved[mode]) ? saved[mode] : null;
  if (!list) return factory.filter((f) => known.has(f.id)).map((f) => ({ ...f }));

  const seen = new Set();
  const out = [];
  for (const placement of list) {
    if (!placement || !known.has(placement.id) || seen.has(placement.id)) continue;
    seen.add(placement.id);
    out.push(clean(placement));
  }
  let bottom = out.reduce((m, q) => Math.max(m, q.y + q.h), 0);
  for (const id of blockIds) {
    if (seen.has(id)) continue;
    seen.add(id);
    const f = factory.find((q) => q.id === id) || p(id, 0, 0, mode === 'narrow' ? COLUMNS : 4, 3);
    out.push({ ...f, x: mode === 'narrow' ? 0 : 0, y: bottom, hidden: false });
    bottom += f.h;
  }
  return out;
}

function swap(list, i, j) {
  if (i < 0 || j < 0 || i >= list.length || j >= list.length) return list.map((q) => ({ ...q }));
  const out = list.map((q) => ({ ...q }));
  [out[i], out[j]] = [out[j], out[i]];
  // Écran étroit : l'ordre de la liste fait foi, on recalcule les y en pile.
  let y = 0;
  for (const q of out) { q.y = y; y += q.h; }
  return out;
}

export const moveUp = (list, id) => { const i = list.findIndex((q) => q.id === id); return swap(list, i, i - 1); };
export const moveDown = (list, id) => { const i = list.findIndex((q) => q.id === id); return swap(list, i, i + 1); };

export const setHidden = (list, id, hidden) => list.map((q) => (q.id === id ? { ...q, hidden: !!hidden } : q));
