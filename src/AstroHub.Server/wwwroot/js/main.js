// Licensed under the Mozilla Public License 2.0.
// Point d'entrée de l'interface Pupitre : langue, coque, connexion temps réel.

import { loadLanguage, pickInitialLanguage, storedLanguage } from './i18n.js';
import { buildShell } from './shell.js';
import { connect } from './store.js';

await loadLanguage(pickInitialLanguage(navigator.language, storedLanguage()));
buildShell(document.getElementById('app'));
// Écrans : chacun s'enregistre auprès de la coque à l'import.
await import('./blocks/index.js');
await import('./dashboard.js');
// Rail gauche : chaque appareil ouvre son bloc dans un tiroir.
const { openDrawer } = await import('./drawer.js');
const { setDeviceHandler } = await import('./shell.js');
const RAIL_BLOCK = { mount: 'mount', guiding: 'guiding', focuser: 'focuser', filters: 'filters', solver: 'pointing' };
setDeviceHandler((device) => openDrawer(RAIL_BLOCK[device]));
connect();
