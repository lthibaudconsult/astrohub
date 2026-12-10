// Licensed under the Mozilla Public License 2.0.
// Petites séries temporelles pour les courbes des blocs (pur, testé sous Node).

export const SERIES_MAX = 60;

/** Ajoute une valeur numérique et garde les `max` dernières ; ne modifie pas la liste reçue. */
export function pushSample(list, value, max = SERIES_MAX) {
  if (typeof value !== 'number' || !Number.isFinite(value)) return [...list];
  const out = [...list, value];
  return out.length > max ? out.slice(out.length - max) : out;
}

const r1 = (v) => +v.toFixed(1);

/** Points SVG d'une courbe dans une boîte width × height ; 0 en bas, `scale` (ou plus) en haut. */
export function polyline(values, width, height, scale) {
  if (!values.length) return '';
  const y = (v) => r1(height - (Math.min(Math.max(v, 0), scale) / scale) * height);
  if (values.length === 1) return `0,${y(values[0])} ${width},${y(values[0])}`;
  const step = width / (values.length - 1);
  return values.map((v, i) => `${r1(i * step)},${y(v)}`).join(' ');
}
