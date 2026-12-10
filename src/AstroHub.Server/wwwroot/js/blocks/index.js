// Licensed under the Mozilla Public License 2.0.
// Enregistre les blocs livrés. Ajouter une fonction = ajouter un module de bloc ici.

import { register } from './registry.js';
import image from './image.js';
import exposure from './exposure.js';
import pointing from './pointing.js';
import sequence from './sequence.js';
import history from './history.js';
import guiding from './guiding.js';
import mount from './mount.js';
import focuser from './focuser.js';
import filters from './filters.js';
import camera from './camera.js';
import night from './night.js';
import log from './log.js';

for (const block of [image, exposure, pointing, sequence, history, guiding, mount, focuser, filters, camera, night, log]) register(block);
