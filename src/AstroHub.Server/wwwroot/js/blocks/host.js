// Licensed under the Mozilla Public License 2.0.
// Héberge un bloc dans un conteneur (tableau de bord ou tiroir du rail) : contenu si son appareil est connecté,
// sinon la raison (« Aucun focuser connecté ») — un bloc ne disparaît jamais sans explication.

import { el, clear } from '../dom.js';
import { t, tMessage } from '../i18n.js';
import { store, api, apiJson } from '../store.js';
import { run, notify } from '../shell.js';
import * as registry from './registry.js';

export const ctx = { t, tMessage, api, apiJson, store, el, run, notify };

export function roleConnected(status, role) {
  if (!role) return true;
  return (status?.equipment?.roles || []).some((r) => r.role === role && r.connected);
}

/** Monte le bloc `id` dans `body`. Retourne { refresh(status), destroy() }. */
export function hostBlock(id, body) {
  const block = registry.get(id);
  let inst = null;
  let available = null;

  function destroyInstance() {
    if (inst && inst.destroy) { try { inst.destroy(); } catch (e) { console.error(e); } }
    inst = null;
  }

  function refresh(status) {
    const ok = roleConnected(status, block.requires);
    if (ok !== available) {
      available = ok;
      destroyInstance();
      clear(body);
      if (ok) {
        try { inst = block.mount(body, ctx) || null; } catch (e) { console.error(e); body.append(el('p', { class: 'block-note' }, String(e.message || e))); }
      } else {
        body.append(el('p', { class: 'block-note' }, t(`block.unavailable.${block.requires}`)));
      }
    }
    if (ok && inst && inst.update && status) {
      try { inst.update(status); } catch (e) { console.error(e); }
    }
  }

  refresh(store.status);
  return { refresh, destroy: destroyInstance };
}
