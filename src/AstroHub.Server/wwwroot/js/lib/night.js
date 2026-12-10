// Licensed under the Mozilla Public License 2.0.
// Phase de la nuit à partir des heures calculées par le serveur (status.night) — pur, testé sous Node.

const time = (iso) => (iso ? new Date(iso).getTime() : NaN);

/**
 * { phase: 'day' | 'twilight' | 'dark' | 'unknown', next: 'sunset' | 'dusk' | 'dawn' | 'sunrise' | null, at: iso | null }.
 * Sans nuit astronomique (été en latitude haute), le crépuscule dure du coucher au lever du Soleil.
 */
export function nightPhase(night, now) {
  if (!night || (!night.sunset && !night.sunrise)) return { phase: 'unknown', next: null, at: null };
  const t = now.getTime();
  const steps = [
    ['sunset', 'day'],
    ['dusk', 'twilight'],
    ['dawn', 'dark'],
    ['sunrise', 'twilight'],
  ].filter(([key]) => night[key]);
  for (const [key, before] of steps) {
    if (t < time(night[key])) {
      // Sans « dusk », la phase avant « sunrise » reste le crépuscule, jamais la nuit noire.
      return { phase: before, next: key, at: night[key] };
    }
  }
  return { phase: 'day', next: null, at: null };
}
