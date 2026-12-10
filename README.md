# AstroHub — prototype du moteur de séquences

> **🚧 Travail en cours (WIP)** — prototype en développement actif. Les API, le format des séquences et l'interface peuvent changer à tout moment ; pas encore prévu pour une utilisation en conditions réelles.

Premier jalon du projet « ASIAIR ouvert » : un moteur de séquences headless en .NET 10, inspiré
de l'Advanced Sequencer de N.I.N.A., piloté par INDI, avec la notion de **rôle de caméra**
(Main, Guide, Finder, SlitViewer) indispensable à la spectroscopie.

## Contenu

| Projet | Rôle |
| --- | --- |
| `src/AstroHub.Sequencer.Core` | Entités (items, conteneurs, conditions, déclencheurs), stratégies séquentielle et parallèle, gestion d'erreurs (tentatives, continuer / abandonner / sauter le conteneur), événements, sérialisation JSON et catalogue pour l'éditeur client |
| `src/AstroHub.Equipment.Abstractions` | Interfaces `ICamera`, `IMount`, registre d'équipement par rôle, appareils simulés en mémoire |
| `src/AstroHub.Equipment.Indi` | Client INDI (XML/TCP 7624) : propriétés, BLOB, attente d'état ; `IndiCamera`, `IndiMount` |
| `src/AstroHub.Sequencer.Items` | Instructions : `TakeExposure` (par rôle), `SlewToTarget`, `WaitForTimeSpan` ; stockage des images |
| `src/AstroHub.Cli` | Outil `astrohub` : catalogue, exemple, liste des appareils INDI, exécution d'une séquence |
| `src/AstroHub.Server` | Serveur web : API REST, WebSocket temps réel, interface web (`wwwroot`), aperçu FITS vers PNG étiré |
| `scripts/` | Démarrage local (`start-dev.ps1`), simulateurs INDI dans WSL, publication et installation Raspberry Pi 5 |
| `tests/AstroHub.Tests` | Tests xUnit : sémantique du moteur, sérialisation, client INDI contre un faux serveur, intégration avec les vrais simulateurs INDI |

## Prérequis

- SDK .NET 10 (`dotnet --list-sdks` doit afficher une version 10.x).
- Pour le test avec de vrais pilotes : les simulateurs INDI, par exemple dans WSL Ubuntu :
  `sudo apt install indi-bin`.

## Interface web (le plus simple pour essayer)

```powershell
.\scripts\start-dev.ps1        # simulateurs INDI dans WSL + serveur, ouvre http://localhost:8624
.\scripts\start-dev.ps1 -Sim   # sans WSL : appareils simulés intégrés (images avec étoiles)
```

L'interface fonctionne sur PC, tablette et téléphone (même réseau : `http://<ip>:8624`). Écrans :

| Écran | Contenu |
| --- | --- |
| Maintenant | Séquence en direct, dernière image, aperçu par caméra, état de chaque appareil, événements |
| Plan | Plans façon ASIAIR : réglages de nuit (début, fin à l'aube, refroidissement, parking, flats), frise des altitudes, cibles avec créneau (horaire ou altitude mini), groupes de poses par filtre, rotation des filtres. Onglet Avancé : les blocs compilés et l'édition JSON |
| Ciel | Planétarium : étoiles (BSC, mag 6), constellations, ciel profond, horizon, position de la monture, heure réglable ; touchez un objet pour l'ajouter au plan ou faire un GoTo |
| Équipement | Simulation intégrée ou pilotes INDI ; un pilote et un appareil par rôle (caméra principale, guidage, chercheur, monture, focuser, roue à filtres, panneau à flats, caméra de fente), commandes rapides, lieu d'observation |
| Journal | Tous les événements de la session |

Catalogue : 14 222 objets (Messier, NGC, IC, Caldwell, Sharpless, LBN, LDN, Barnard, Abell…) issus de la base
d'objets de N.I.N.A. (MPL-2.0), avec altitude max de la nuit, lever, passage au méridien et coucher.

Le serveur garde tout l'état : fermer le navigateur n'arrête jamais la séquence, et plusieurs écrans
peuvent suivre la même session. Sur Linux (Raspberry Pi), AstroHub démarre lui-même `indiserver` et les
pilotes choisis dans l'écran Équipement.

## Raspberry Pi 5

Sur le PC :

```powershell
.\scripts\publish-rpi.ps1                       # produit dist\rpi (application ARM64 autonome, sans .NET à installer)
scp -r dist\rpi pi@raspberrypi.local:~/astrohub
```

Sur le Pi (Raspberry Pi OS Lite 64 bits, flashé avec Raspberry Pi Imager, SSH activé) :

```bash
cd ~/astrohub && chmod +x install.sh
sudo ./install.sh                                  # ou : sudo ./install.sh --hotspot AstroHub motdepasse
```

Le script installe INDI et le service `astrohub` (redémarrage automatique), puis affiche l'adresse de
l'interface (`http://<nom-du-pi>.local:8624`). Les pilotes et appareils se choisissent dans l'écran Équipement. Le script a été
validé sous systemd dans Ubuntu (WSL), pas encore sur un Pi réel. Les pilotes tiers (ZWO, QHY, Player One...)
ne sont pas dans les dépôts Debian : ils seront à installer à part.

## Utilisation en ligne de commande

```powershell
dotnet build
dotnet test                                    # le test INDI réel est ignoré sans ASTROHUB_INDI

dotnet run --project src/AstroHub.Cli -- sample m42.sequence.json
dotnet run --project src/AstroHub.Cli -- run m42.sequence.json --sim          # appareils simulés en mémoire
```

Avec les simulateurs INDI officiels (dans WSL, le port 7624 est accessible depuis Windows) :

```powershell
wsl -d Ubuntu -- indiserver indi_simulator_ccd indi_simulator_telescope
# dans un autre terminal
dotnet run --project src/AstroHub.Cli -- devices
dotnet run --project src/AstroHub.Cli -- run m42.sequence.json --camera "CCD Simulator" --mount "Telescope Simulator"
$env:ASTROHUB_INDI = "localhost:7624"; dotnet test
```

Les images sont enregistrées dans `captures/<cible>/<rôle>/`.

## Format des séquences

```json
{
  "type": "Core.Sequential", "name": "Night plan",
  "conditions": [], "triggers": [],
  "items": [
    { "type": "Core.Target", "name": "M42", "targetName": "M42", "raHours": 5.5881, "decDegrees": -5.3911,
      "items": [
        { "type": "Items.SlewToTarget", "attempts": 2, "errorBehavior": "SkipContainerOnError" },
        { "type": "Core.Sequential", "name": "Imaging loop",
          "conditions": [ { "type": "Core.Loop", "iterations": 2 } ],
          "items": [ { "type": "Items.TakeExposure", "role": "Main", "exposureSeconds": 2, "count": 3 } ] }
      ] }
  ]
}
```

`astrohub catalog` décrit tous les types et leurs paramètres (unité, bornes, valeurs possibles) :
c'est ce que l'interface utilisera pour générer l'éditeur sans code spécifique à chaque instruction.

## Sémantique (reprise de N.I.N.A., avec deux différences)

- Un conteneur sans condition s'exécute une fois ; avec des conditions, il boucle tant qu'elles sont vraies.
- Les conditions sont vérifiées avant chaque item. **Différence :** celles des conteneurs parents
  sont aussi vérifiées, donc « boucler jusqu'à 5 h » sur une cible arrête aussi les boucles internes.
- Les déclencheurs du conteneur et de ses parents sont évalués avant chaque item ; un déclencheur
  en échec est signalé mais n'arrête jamais la séquence.
- **Différence :** les équipements sont résolus par rôle (`IEquipmentRegistry.GetCamera(role)`)
  au lieu des médiateurs à appareil unique de N.I.N.A.

## Limites connues du prototype

- BLOB INDI compressés (`.z`) non gérés.
- Images du simulateur INDI sans étoiles tant que le catalogue GSC n'est pas installé (dépôt PPA d'INDI).
- Pas encore d'autofocus, de dithering, de guidage PHD2 ni de retournement au méridien (affichés « à venir »).
- Pas encore d'authentification : à n'utiliser que sur un réseau local de confiance.
- Pas encore de persistance de l'état d'exécution (reprise après redémarrage) ni d'import des séquences N.I.N.A.

## Licence

MPL-2.0 (voir `LICENSE`). Le modèle d'entités suit la conception du séquenceur de
[N.I.N.A.](https://nighttime-imaging.eu) (MPL-2.0), réimplémentée sans dépendance d'interface.
