// Licensed under the Mozilla Public License 2.0.
// Registre des blocs du tableau de bord.
// Contrat d'un bloc : { id, titleKey, min: { w, h }, requires?: 'Mount'|'Guider'|'Focuser'|'FilterWheel'|'Main',
//                       mount(body, ctx) → { update(status), destroy?() } }
// ctx = { t, tMessage, api, apiJson, store, el, run, notify }

const blocks = new Map();
const listeners = new Set();

export function register(block) {
  if (!block || !block.id || typeof block.mount !== 'function') throw new Error('invalid block');
  blocks.set(block.id, { min: { w: 2, h: 2 }, ...block });
  for (const fn of listeners) { try { fn(); } catch (e) { console.error(e); } }
}

export const all = () => [...blocks.values()];
export const get = (id) => blocks.get(id);
export const onChange = (fn) => { listeners.add(fn); return () => listeners.delete(fn); };
