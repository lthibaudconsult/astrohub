// Licensed under the Mozilla Public License 2.0.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { FACTORY, resolve, moveUp, moveDown, setHidden, COLUMNS } from '../../src/AstroHub.Server/wwwroot/js/layout-model.js';

const deepFreeze = (o) => { Object.values(o || {}).forEach((v) => { if (v && typeof v === 'object') deepFreeze(v); }); return Object.freeze(o); };
const ids = ['image', 'exposure', 'sequence', 'log'];

test('no saved layout gives the factory layout filtered on known blocks', () => {
  const out = resolve(null, ids, 'wide');
  assert.deepEqual(out, FACTORY.wide.filter((p) => ids.includes(p.id)));
  assert.deepEqual(resolve({ wide: null, narrow: null }, ids, 'narrow').map((p) => p.id), FACTORY.narrow.filter((p) => ids.includes(p.id)).map((p) => p.id));
});

test('every factory placement fits the grid and every block has one', () => {
  for (const mode of ['wide', 'narrow']) {
    for (const p of FACTORY[mode]) assert.ok(p.x >= 0 && p.w >= 1 && p.x + p.w <= COLUMNS && p.h >= 1, `${mode}:${p.id}`);
    assert.equal(new Set(FACTORY[mode].map((p) => p.id)).size, FACTORY[mode].length);
  }
  assert.deepEqual(FACTORY.wide.map((p) => p.id).sort(), FACTORY.narrow.map((p) => p.id).sort());
});

test('an unknown saved block is dropped', () => {
  const saved = { wide: [{ id: 'ghost', x: 0, y: 0, w: 4, h: 4 }, { id: 'image', x: 0, y: 0, w: 8, h: 6 }] };
  assert.ok(!resolve(saved, ids, 'wide').some((p) => p.id === 'ghost'));
});

test('a block missing from the saved layout is appended at the end, visible', () => {
  const saved = { wide: [{ id: 'image', x: 0, y: 0, w: 8, h: 6, hidden: false }] };
  const out = resolve(saved, ['image', 'log'], 'wide');
  const log = out.find((p) => p.id === 'log');
  assert.ok(log, 'log added');
  assert.equal(log.hidden, false);
  assert.ok(log.y >= 6, `y=${log.y}`);
  assert.equal(out[out.length - 1].id, 'log');
});

test('sizes outside the grid are clamped', () => {
  const saved = { wide: [{ id: 'image', x: -3, y: -1, w: 40, h: 0 }, { id: 'log', x: 10, y: 2, w: 6, h: 3 }] };
  const [image, log] = resolve(saved, ['image', 'log'], 'wide');
  assert.deepEqual([image.x, image.y, image.w, image.h], [0, 0, 12, 1]);
  assert.ok(log.x + log.w <= 12);
});

test('duplicate saved ids keep the first placement', () => {
  const saved = { narrow: [{ id: 'log', x: 0, y: 0, w: 12, h: 2 }, { id: 'log', x: 0, y: 5, w: 12, h: 9 }] };
  const logs = resolve(saved, ['log'], 'narrow').filter((p) => p.id === 'log');
  assert.equal(logs.length, 1);
  assert.equal(logs[0].h, 2);
});

test('moveUp of the first block changes nothing, moveDown of the last neither', () => {
  const list = deepFreeze(resolve(null, ids, 'narrow'));
  assert.deepEqual(moveUp(list, list[0].id).map((p) => p.id), list.map((p) => p.id));
  assert.deepEqual(moveDown(list, list[list.length - 1].id).map((p) => p.id), list.map((p) => p.id));
});

test('moveUp and moveDown swap neighbours', () => {
  const list = deepFreeze(resolve(null, ids, 'narrow'));
  const order = list.map((p) => p.id);
  assert.deepEqual(moveUp(list, order[1]).map((p) => p.id), [order[1], order[0], ...order.slice(2)]);
  assert.deepEqual(moveDown(list, order[0]).map((p) => p.id), [order[1], order[0], ...order.slice(2)]);
});

test('setHidden only touches the target block', () => {
  const list = deepFreeze(resolve(null, ids, 'wide'));
  const out = setHidden(list, 'log', true);
  assert.equal(out.find((p) => p.id === 'log').hidden, true);
  for (const p of out.filter((q) => q.id !== 'log')) assert.deepEqual(p, list.find((q) => q.id === p.id));
});

test('no function mutates its arguments', () => {
  const saved = deepFreeze({ wide: [{ id: 'image', x: -1, y: 0, w: 40, h: 3 }], narrow: [{ id: 'log', x: 0, y: 0, w: 12, h: 2 }] });
  const blockIds = deepFreeze([...ids]);
  assert.doesNotThrow(() => resolve(saved, blockIds, 'wide'));
  assert.doesNotThrow(() => resolve(saved, blockIds, 'narrow'));
  const list = deepFreeze(resolve(saved, blockIds, 'narrow'));
  assert.doesNotThrow(() => { moveUp(list, 'log'); moveDown(list, 'image'); setHidden(list, 'image', true); });
});
