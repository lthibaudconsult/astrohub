// Licensed under the Mozilla Public License 2.0.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { setDictionary, t } from '../../src/AstroHub.Server/wwwroot/js/i18n.js';
import { summarize, progressLine } from '../../src/AstroHub.Server/wwwroot/js/sequence-summary.js';

const dict = (lang) => JSON.parse(readFileSync(fileURLToPath(new URL(`../../src/AstroHub.Server/wwwroot/i18n/${lang}.json`, import.meta.url)), 'utf8'));
const exposure = (params) => ({ typeName: 'Items.TakeExposure', params });

test('take exposure summary is the same in both languages', () => {
  for (const lang of ['fr', 'en']) {
    setDictionary(lang, dict(lang));
    assert.equal(summarize(exposure({ count: 4, exposureSeconds: 5, filter: 'L' }), t), '4 × 5 s · L');
  }
});

test('exposure decimal separator follows the language', () => {
  setDictionary('fr', dict('fr'));
  assert.equal(summarize(exposure({ count: 4, exposureSeconds: 2.5, filter: 'L' }), t), '4 × 2,5 s · L');
  setDictionary('en', dict('en'));
  assert.equal(summarize(exposure({ count: 4, exposureSeconds: 2.5, filter: 'L' }), t), '4 × 2.5 s · L');
});

test('an empty filter is left out', () => {
  setDictionary('en', dict('en'));
  assert.equal(summarize(exposure({ count: 10, exposureSeconds: 120, filter: null, imageType: 'LIGHT' }), t), '10 × 120 s');
  assert.equal(summarize(exposure({ count: 10, exposureSeconds: 1, imageType: 'FLAT' }), t), '10 × 1 s · FLAT');
});

test('slew to the enclosing target is described in words', () => {
  setDictionary('fr', dict('fr'));
  assert.equal(summarize({ typeName: 'Items.SlewToTarget', params: { inheritFromTarget: true } }, t), t('summary.toTarget'));
  assert.notEqual(t('summary.toTarget'), 'summary.toTarget');
});

test('unknown type lists key : value pairs, without the generic parameters', () => {
  setDictionary('en', dict('en'));
  const s = summarize({ typeName: 'Plugin.Thing', params: { speed: 3, mode: 'fast', attempts: 1, enabled: true, errorBehavior: 'ContinueOnError' } }, t);
  assert.equal(s, 'speed : 3 · mode : fast');
});

test('a node without params gives an empty summary', () => {
  assert.equal(summarize({ typeName: 'Core.Sequential' }, t), '');
  assert.equal(summarize(null, t), '');
});

test('progressLine shows the current frame and the time left', () => {
  setDictionary('fr', dict('fr'));
  const line = progressLine({ frameIndex: 12, frameCount: 40, framesDone: 11, framesTotal: 40, remainingSeconds: 3360 }, t);
  assert.ok(line.includes('12 / 40'), line);
  assert.ok(line.includes('56 min'), line);
});

test('progressLine without a current frame shows frames done', () => {
  setDictionary('en', dict('en'));
  const line = progressLine({ frameIndex: null, frameCount: null, framesDone: 0, framesTotal: 20, remainingSeconds: 2460 }, t);
  assert.ok(line.includes('0 / 20'), line);
});

test('progressLine with no progress is the idle text', () => {
  setDictionary('fr', dict('fr'));
  assert.equal(progressLine(null, t), t('block.sequence.idle'));
  assert.notEqual(t('block.sequence.idle'), 'block.sequence.idle');
});
