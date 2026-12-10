// Licensed under the Mozilla Public License 2.0.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { pushSample, polyline } from '../../src/AstroHub.Server/wwwroot/js/lib/series.js';
import { nightPhase } from '../../src/AstroHub.Server/wwwroot/js/lib/night.js';

test('pushSample keeps the last 60 values without touching the input', () => {
  let list = Object.freeze([]);
  for (let i = 0; i < 75; i++) list = Object.freeze(pushSample(list, i));
  assert.equal(list.length, 60);
  assert.equal(list[0], 15);
  assert.equal(list[59], 74);
});

test('pushSample ignores non numeric values', () => {
  assert.deepEqual(pushSample([1], null), [1]);
  assert.deepEqual(pushSample([1], NaN), [1]);
});

test('polyline maps values to the box, zero at the bottom', () => {
  assert.equal(polyline([0, 1, 2], 100, 50, 2), '0,50 50,25 100,0');
});

test('polyline clamps values above the scale and handles a single value', () => {
  assert.equal(polyline([4], 100, 50, 2), '0,0 100,0');
  assert.equal(polyline([], 100, 50, 2), '');
});

const night = {
  sunset: '2026-11-20T16:55:00+01:00',
  dusk: '2026-11-20T18:40:00+01:00',
  dawn: '2026-11-21T06:20:00+01:00',
  sunrise: '2026-11-21T08:00:00+01:00',
};
const at = (iso) => new Date(iso);

test('nightPhase walks through day, twilight, dark, twilight, day', () => {
  assert.deepEqual(nightPhase(night, at('2026-11-20T14:00:00+01:00')), { phase: 'day', next: 'sunset', at: night.sunset });
  assert.deepEqual(nightPhase(night, at('2026-11-20T17:30:00+01:00')), { phase: 'twilight', next: 'dusk', at: night.dusk });
  assert.deepEqual(nightPhase(night, at('2026-11-20T23:00:00+01:00')), { phase: 'dark', next: 'dawn', at: night.dawn });
  assert.deepEqual(nightPhase(night, at('2026-11-21T07:00:00+01:00')), { phase: 'twilight', next: 'sunrise', at: night.sunrise });
  assert.deepEqual(nightPhase(night, at('2026-11-21T09:00:00+01:00')), { phase: 'day', next: null, at: null });
});

test('nightPhase without astronomical darkness never reports dark', () => {
  const summer = { sunset: '2026-06-21T21:50:00+02:00', dusk: null, dawn: null, sunrise: '2026-06-22T05:50:00+02:00' };
  assert.deepEqual(nightPhase(summer, at('2026-06-22T01:00:00+02:00')), { phase: 'twilight', next: 'sunrise', at: summer.sunrise });
});

test('nightPhase with no data is unknown', () => {
  assert.deepEqual(nightPhase(null, new Date()), { phase: 'unknown', next: null, at: null });
});
