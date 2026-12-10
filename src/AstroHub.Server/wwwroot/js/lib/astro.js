// Licensed under the Mozilla Public License 2.0.
// Formats astronomiques partagés (pur, testable sous Node). Complété à l'étape 10 (portage du ciel et des plans).

const pad = (n, w = 2) => String(n).padStart(w, '0');

/** Ascension droite en degrés → « 05h35m17s ». */
export function fmtRa(raDegrees) {
  if (typeof raDegrees !== 'number' || !Number.isFinite(raDegrees)) return '—';
  let s = Math.round((((raDegrees % 360) + 360) % 360) / 15 * 3600);
  s %= 86400;
  return `${pad(Math.floor(s / 3600))}h${pad(Math.floor((s % 3600) / 60))}m${pad(s % 60)}s`;
}

/** Déclinaison en degrés → « +41°16′09″ ». */
export function fmtDec(decDegrees) {
  if (typeof decDegrees !== 'number' || !Number.isFinite(decDegrees)) return '—';
  const sign = decDegrees < 0 ? '−' : '+';
  const s = Math.round(Math.abs(decDegrees) * 3600);
  return `${sign}${pad(Math.floor(s / 3600))}°${pad(Math.floor((s % 3600) / 60))}′${pad(s % 60)}″`;
}
