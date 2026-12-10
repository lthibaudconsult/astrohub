// Licensed under the Mozilla Public License 2.0.
// Résumés de séquence composés côté client, dans la langue choisie, à partir de node.typeName et node.params.
// Pur : aucune dépendance au DOM, testé sous Node.

import { fmtNumber, fmtDuration, has } from './i18n.js';
import { fmtRa, fmtDec } from './lib/astro.js';

const GENERIC = new Set(['attempts', 'errorBehavior', 'enabled', 'name']);
const n = (v) => fmtNumber(Number(v));
const join = (...parts) => parts.filter((x) => x !== '' && x != null && x !== false).join(' · ');
const coords = (p) => `${fmtRa(Number(p.raHours) * 15)} ${fmtDec(Number(p.decDegrees))}`;

const SUMMARIES = {
  'Items.TakeExposure': (p, t) => join(
    `${p.count} × ${n(p.exposureSeconds)} s`,
    p.filter || '',
    p.imageType && String(p.imageType).toUpperCase() !== 'LIGHT' ? p.imageType : '',
    p.role && p.role !== 'Main' ? t(`role.${p.role}`) : ''),
  'Items.SlewToTarget': (p, t) => (p.inheritFromTarget ? t('summary.toTarget') : coords(p)),
  'Items.CenterTarget': (p, t) => join(p.inheritFromTarget ? t('summary.toTarget') : coords(p), `± ${n(p.toleranceArcmin)}′`),
  'Core.Target': (p) => coords(p),
  'Items.Wait': (p) => fmtDuration(p.seconds),
  'Items.WaitUntilTime': (p) => p.time || '',
  'Items.WaitForAltitude': (p) => `≥ ${n(p.minAltitude)}°`,
  'Items.SwitchFilter': (p) => p.filter || '',
  'Items.CoolCamera': (p) => `${n(p.targetCelsius)} °C`,
  'Items.PlateSolve': (p, t) => join(`${n(p.seconds)} s`, p.syncMount ? t('summary.sync') : ''),
  'Items.Dither': (p) => `${n(p.pixels)} px`,
  'Items.StartGuiding': (p, t) => (p.recalibrate ? t('summary.recalibrate') : ''),
  'Items.FlatPanel': (p, t) => join(p.lightOn ? t('summary.lightOn', { v: p.brightness ?? '' }) : t('summary.lightOff'), p.coverOpen ? t('summary.coverOpen') : t('summary.coverClosed')),
  'Core.Loop': (p) => `× ${p.iterations}`,
  'Core.LoopForDuration': (p) => fmtDuration(p.durationSeconds),
  'Core.LoopUntilTime': (p, t) => t('summary.until', { time: p.until }),
  'Core.StopAtTime': (p, t) => t('summary.at', { time: p.until }),
  'Core.AltitudeAbove': (p) => `≥ ${n(p.minAltitude)}°`,
  'Triggers.DitherAfterN': (p, t) => t('summary.every', { n: p.afterExposures }),
  'Core.Sequential': () => '',
  'Core.Parallel': () => '',
};

/** Résumé d'un nœud de l'arbre de séquence ; type inconnu → « clé : valeur » des paramètres propres. */
export function summarize(node, t) {
  if (!node || !node.params) return '';
  const fn = SUMMARIES[node.typeName];
  if (fn) return fn(node.params, t);
  return Object.entries(node.params)
    .filter(([k, v]) => !GENERIC.has(k) && v !== null && v !== undefined && v !== '')
    .map(([k, v]) => {
      const key = `entity.${node.typeName}.param.${k}`;
      return `${has(key) ? t(key) : k} : ${typeof v === 'number' ? n(v) : v}`;
    })
    .join(' · ');
}

/** Ligne d'avancement : « pose 12 / 40 · reste 56 min 00 s », ou le texte d'attente sans séquence. */
export function progressLine(progress, t) {
  if (!progress) return t('block.sequence.idle');
  const frames = progress.frameIndex
    ? t('block.sequence.frame', { i: progress.frameIndex, n: progress.frameCount })
    : t('block.sequence.frames', { done: progress.framesDone ?? 0, total: progress.framesTotal ?? 0 });
  return join(frames, t('block.sequence.remaining', { time: fmtDuration(progress.remainingSeconds) }));
}
