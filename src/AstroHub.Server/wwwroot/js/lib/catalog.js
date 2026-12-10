// Licensed under the Mozilla Public License 2.0.
// Recherche simple dans le catalogue du ciel profond (/data/dso.json, chargé à la première recherche).
// Le sélecteur complet (filtres, visibilité de la nuit) est porté à l'étape 10.

let objects = null;
let loading = null;

const normalize = (s) => String(s || '').toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[\s\-·.]+/g, '');

export function loadCatalog() {
  if (objects) return Promise.resolve(objects);
  if (!loading) {
    loading = fetch('/data/dso.json').then((r) => r.json()).then((d) => {
      objects = d.objects.map((o) => ({ o, key: normalize(o.n.join(' ') + ' ' + (o.c || '')) }));
      return objects;
    }).catch((e) => { loading = null; throw e; });
  }
  return loading;
}

/** Cible prête à l'emploi : { name, raHours, decDegrees, type }. */
export const toTarget = (o) => ({ name: o.n[0] + (o.c ? ` · ${o.c}` : ''), raHours: o.ra / 15, decDegrees: o.dec, type: o.t });

/** Objets dont une désignation contient le texte ; les correspondances exactes en tête. */
export async function searchObjects(text, limit = 8) {
  const q = normalize(text);
  if (!q) return [];
  const all = await loadCatalog();
  const exact = [], partial = [];
  for (const { o, key } of all) {
    if (!key.includes(q)) continue;
    (o.n.some((n) => normalize(n) === q) ? exact : partial).push(o);
    if (exact.length + partial.length >= limit * 6) break;
  }
  return [...exact, ...partial].slice(0, limit).map(toTarget);
}
