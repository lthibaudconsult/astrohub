// Licensed under the Mozilla Public License 2.0.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { setDictionary, t, tMessage, pickInitialLanguage, fmtNumber, fmtDuration } from '../../src/AstroHub.Server/wwwroot/js/i18n.js';

const i18n = (lang) => JSON.parse(readFileSync(fileURLToPath(new URL(`../../src/AstroHub.Server/wwwroot/i18n/${lang}.json`, import.meta.url)), 'utf8'));

test('t fills placeholders', () => {
  setDictionary('en', { 'ui.frames': '{n} frames' });
  assert.equal(t('ui.frames', { n: 12 }), '12 frames');
});

test('t keeps a placeholder whose argument is missing', () => {
  setDictionary('en', { 'ui.frames': '{n} frames' });
  assert.equal(t('ui.frames', {}), '{n} frames');
});

test('t returns the key when it is missing', () => {
  setDictionary('en', {});
  assert.equal(t('ui.nope'), 'ui.nope');
});

test('t formats numbers in the current language', () => {
  setDictionary('fr', { 'ui.hfr': 'HFR {v}' });
  assert.equal(t('ui.hfr', { v: 2.5 }), 'HFR 2,5');
  assert.equal(fmtNumber(1234.5, 1), '1 234,5');
});

test('tMessage translates a known code', () => {
  setDictionary('en', { 'msg.item.exposing': 'Frame {i}/{count}' });
  assert.equal(tMessage({ code: 'msg.item.exposing', args: { i: 2, count: 4 }, message: 'Pose 2/4' }), 'Frame 2/4');
});

test('tMessage with an unknown code falls back to the server message', () => {
  setDictionary('en', {});
  assert.equal(tMessage({ code: 'msg.unknown', message: 'texte du serveur' }), 'texte du serveur');
});

test('tMessage never returns an empty string when a code exists', () => {
  setDictionary('en', {});
  assert.equal(tMessage({ code: 'msg.unknown' }), 'msg.unknown');
});

test('tMessage without code nor message is empty', () => {
  assert.equal(tMessage({}), '');
  assert.equal(tMessage(null), '');
});

test('pickInitialLanguage', () => {
  assert.equal(pickInitialLanguage('de-DE', null), 'en');
  assert.equal(pickInitialLanguage('fr-CA', null), 'fr');
  assert.equal(pickInitialLanguage('en-US', 'fr'), 'fr');
  assert.equal(pickInitialLanguage(undefined, 'xx'), 'en');
});

test('fmtDuration', () => {
  setDictionary('fr', {});
  assert.equal(fmtDuration(45), '45 s');
  assert.equal(fmtDuration(125), '2 min 05 s');
  assert.equal(fmtDuration(3 * 3600 + 7 * 60), '3 h 07');
});

test('ui keys exist in both dictionaries with the same set of keys', () => {
  const fr = Object.keys(i18n('fr')).sort();
  const en = Object.keys(i18n('en')).sort();
  assert.deepEqual(fr, en);
  assert.ok(fr.some((k) => k.startsWith('ui.')), 'no ui.* key');
});
