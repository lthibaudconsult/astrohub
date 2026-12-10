# Interface « Pupitre » — document de conception

Date : 16/11/2026. Chantier 1 sur 4 de la refonte d'AstroHub.
Les trois suivants (matériel « tout inclus », routines Démarrage/Arrêt, version ASIAIR Pro/Plus reflashé) auront chacun leur document.

## Intention

AstroHub doit s'utiliser comme un ASIAIR : un boîtier, une interface, tout s'enchaîne. Aujourd'hui l'interface fonctionne mais Lucas lui reproche trois choses :

- elle a un aspect générique (« AI slop ») : fond bleu nuit, cartes arrondies, accent cyan ;
- elle manque d'ergonomie : écrans figés, pas de vue d'ensemble de la séquence, pas d'historique des images ;
- elle n'existe qu'en français.

Ce chantier remplace l'interface web par une nouvelle, dans la direction visuelle « A · Pupitre » que Lucas a choisie sur maquette (canevas « AstroHub — directions d'interface », artboard `Main.dc.html`).

## Objectifs

1. **Style Pupitre** : tableau de bord d'instrument. Filets fins, aucun arrondi, données en police à chasse fixe, un seul accent ambre, fond presque noir.
2. **Tableau de bord en blocs** que l'utilisateur déplace, redimensionne, masque et rajoute. Disposition enregistrée sur le boîtier.
3. **Bloc Séquence** qui répond à « où j'en suis » : cible, étape en cours, pose n sur N, temps restant, heure de fin, étape suivante.
4. **Historique des images** : bandeau des dernières poses, avec revue d'une image et de ses mesures.
5. **Français et anglais**, bascule dans la barre du haut, y compris pour les messages venant du serveur.
6. **Mode nuit rouge** : bascule qui passe toute l'interface en rouge sur noir et agrandit les zones tactiles (reprise de la direction B comme habit de nuit).

## Hors périmètre

- Nouvelles fonctions d'acquisition (autofocus, empilement en direct, dither automatique dans les plans).
- Nouveaux pilotes, détection automatique du matériel, ports d'alimentation : chantier 2.
- Routines Démarrage/Arrêt : chantier 3.
- Refonte fonctionnelle des écrans Plan, Ciel et Équipement : ils sont repris tels quels dans le nouveau style et traduits, sans changer ce qu'ils font.

## Ce qui ferait de ce chantier un échec, même s'il « marche »

- Un rendu qui retombe dans le générique : cartes arrondies, dégradés, ombres portées, emoji, bleu nuit + cyan.
- Une interface qui a besoin d'Internet (polices ou bibliothèques chargées depuis un CDN) : sur le terrain le boîtier est hors ligne.
- Une interface anglaise à moitié en français.
- Une fonction absente sans explication : un bloc sans matériel s'affiche avec la raison (« Aucun focuseur connecté »), il ne disparaît pas.
- Un rechargement de page ou une déconnexion du téléphone qui interrompt la nuit. Le serveur reste propriétaire de tout l'état.

## Contraintes

- Servie par le serveur .NET existant depuis `wwwroot`, **sans étape de compilation** (modules JavaScript natifs).
- Tout est embarqué : bibliothèques et polices dans `wwwroot/vendor`. Licences compatibles MPL-2.0.
- Cibles : Raspberry Pi 5 côté serveur ; navigateur de téléphone, tablette et PC côté client.
- L'API actuelle reste compatible. L'ancienne interface reste accessible sous `/classic/` jusqu'à ce que la nouvelle couvre tout, puis elle est supprimée.
- Le dépôt n'est pas sous git aujourd'hui.

## Approches envisagées

1. **Retoucher l'interface actuelle** : rapide, mais les textes sont en dur en français partout et le glisser-déposer fait main serait fragile au doigt. Écartée.
2. **Réécrire l'interface en modules, sans changer le serveur** : un module par bloc, bibliothèque de grille éprouvée, dictionnaires de langue. **Retenue par Lucas** : elle règle aspect, ergonomie et bilingue à la fois, et ajouter une fonction revient ensuite à ajouter un bloc.
3. **Framework (React ou Svelte) avec chaîne de compilation** : poids et complexité sans bénéfice visible pour une interface servie par un Pi. Écartée.

## Conception

Sauf mention « décidé par Lucas », ce qui suit sont les choix du concepteur.

### Structure générale

- **Barre du haut** : onglets Prise de vue, Plan, Ciel, Équipement, Journal ; bascule FR | EN ; bascule nuit rouge ; temps sidéral local et heure.
- **Rail gauche** (écrans larges) : raccourcis vers les appareils (monture, guidage, mise au point, filtres, astrométrie). Un appui ouvre le panneau de l'appareil par-dessus le tableau de bord. Un appareil absent est grisé.
- **Barre d'état en bas** : monture et suivi, altitude et azimut, temps avant le méridien, espace disque, nombre d'appareils connectés.
- **Prise de vue** est le tableau de bord en blocs. Les autres onglets sont des écrans pleins.

### Blocs (décidé par Lucas : déplaçables, avec Séquence et Historique)

Chaque bloc est un module qui déclare : identifiant, clé de titre, taille minimale, rôle matériel requis (facultatif), fonction de rendu à partir de l'état poussé par le serveur.

Blocs de la première version : Image, Pose (durée, gain, bin, déclencher), Pointage (cible, résoudre, centrer), Séquence, Historique, Guidage, Monture, Mise au point, Filtres, Caméra (température, refroidissement), Nuit (crépuscules), Journal.

**Mode disposition** : un bouton « Disposition » fait apparaître les poignées. On déplace, redimensionne, masque un bloc, ou on en ajoute un depuis la liste des blocs masqués. Enregistrer ou Annuler. « Réinitialiser » remet la disposition d'usine.

- Écran large (tablette, PC) : grille de 12 colonnes gérée par **GridStack** (MIT, sans dépendance, tactile).
- Écran étroit (téléphone, moins de 700 px) : une seule colonne. En mode disposition on réordonne avec des boutons monter/descendre et on masque ; pas de glisser libre.
- Deux dispositions enregistrées séparément (`wide`, `narrow`) dans `layouts.json` du dossier de données. API : `GET /api/layout`, `PUT /api/layout`. La disposition est partagée par tous les écrans de même catégorie.

### Bloc Séquence

Le serveur ajoute à l'état un résumé `sequence.progress` : cible en cours, étape en cours, pose i sur N de l'étape, poses faites sur poses prévues au total, secondes restantes, heure de fin estimée, nom de l'étape suivante. Le bloc affiche ce résumé et une barre de progression ; un appui déplie l'arbre complet de la séquence. Démarrer et Arrêter sont dans ce bloc.

### Historique des images

- À chaque pose enregistrée, le serveur ajoute une ligne à `captures/index.jsonl` : identifiant, heure, cible, rôle de caméra, filtre, type, durée, gain, chemin du fichier, médiane, HFR médian, nombre d'étoiles. Il écrit une vignette PNG de 320 px dans `captures/.thumbs/`.
- Les aperçus manuels ne sont pas enregistrés sur disque : les 20 derniers restent en mémoire et apparaissent dans l'historique avec une marque « aperçu ».
- API : `GET /api/images?limit=&before=` (liste, plus récentes d'abord), `GET /api/images/{id}/thumb.png`, `GET /api/images/{id}/preview.png` (image étirée, régénérée à la demande depuis le FITS).
- Le bloc Historique est un bandeau de vignettes. Un appui affiche l'image dans le bloc Image avec ses mesures ; « Revenir au direct » rétablit la dernière pose.
- **Mesure HFR et nombre d'étoiles** : nouvelle mesure côté serveur, calculée sur l'image réduite (seuil médiane + 5 sigma, taches connexes, demi-flux par étoile, médiane). Elle sert à repérer une pose ratée, pas à faire de la photométrie.
- L'index est plafonné aux 5 000 dernières poses ; les fichiers FITS ne sont jamais supprimés par l'historique.

### Français et anglais

- Dictionnaires `i18n/fr.json` et `i18n/en.json`, fonction `t(clé, paramètres)`. Nombres, dates et heures formatés par `Intl` selon la langue.
- Langue choisie par navigateur (mémorisée localement), par défaut celle du navigateur si c'est le français ou l'anglais, sinon l'anglais.
- **Messages du serveur** : chaque message destiné à l'utilisateur (journal, erreurs d'API, noms et paramètres des blocs de séquence) porte un code et des arguments en plus de son texte. L'interface traduit par le code ; le texte ne sert que de repli. Tous les messages actuels de `Session` et des items de séquence sont migrés.
- Le profil gagne un réglage `language` pour la langue des textes de repli et des journaux écrits sur disque.

### Style

- Jetons de couleur : fond `#0b0b0a`, filets `#2c2a25`, texte `#e4dfd2`, texte secondaire `#a39d8d`, accent ambre `#f2a33a`. Aucun `border-radius`, aucune ombre, aucun dégradé décoratif.
- Polices embarquées : IBM Plex Sans Condensed (libellés) et IBM Plex Mono (données), licence OFL.
- Nuit rouge : mêmes composants, jetons rouges sur noir pur (`#ff5a4d`, filets `#5c1d18`), image teintée en rouge, zones tactiles d'au moins 60 px.
- Hors nuit rouge, zones tactiles d'au moins 44 px sur écran tactile. Contraste de texte d'au moins 4,5:1. Tout est utilisable au clavier.

### Écrans repris

Plan, Ciel (planétarium), Équipement et Journal sont portés dans la nouvelle coque : mêmes fonctions, nouveau style, textes traduits. Le sélecteur de catalogue est conservé.

## Laissé au réalisateur

- Découpage exact des modules et des fichiers, version de GridStack.
- Tailles par défaut des blocs et dispositions d'usine, en partant de la maquette A.
- Détails de l'algorithme HFR.
- Outillage de test de l'interface. Côté serveur, des tests unitaires couvrent au minimum : index de l'historique, stockage des dispositions, résumé de progression, mesure HFR.

## Vérification attendue

En mode simulation, sur PC et à largeur téléphone : déplacer et masquer des blocs puis recharger la page (la disposition tient) ; lancer une séquence et suivre le bloc Séquence jusqu'à la fin ; revoir une pose dans l'historique ; basculer FR/EN pendant une séquence (aucun texte ne reste dans l'autre langue) ; basculer en nuit rouge ; couper le réseau du client pendant une séquence et constater qu'elle continue.
