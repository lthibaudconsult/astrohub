#!/usr/bin/env bash
# AstroHub installer for Raspberry Pi 5 (Raspberry Pi OS Lite 64-bit, Bookworm or newer).
#
# Usage (on the Pi, from the folder produced by scripts/publish-rpi.ps1):
#   sudo ./install.sh                         # INDI + AstroHub + local astrometry.net solver
#   sudo ./install.sh --hotspot AstroHub motdepasse   # also turn the Pi into a Wi-Fi hotspot
#   sudo ./install.sh --minimal                       # skip the third-party camera/mount drivers
#   sudo ./install.sh --no-solver                     # skip the local plate solver (astrometry.net)
#   sudo ./install.sh --solver-wide                   # wide-field solver only (Tycho-2, ~150 MB, no 2MASS download)
#
# Re-running it upgrades AstroHub in place and keeps your settings and captures.
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
APP_DIR=/opt/astrohub
DATA_DIR=/var/lib/astrohub
SVC_USER=astrohub
HOTSPOT_SSID=""
HOTSPOT_PASS=""
# Third-party INDI drivers packaged by Debian (ZWO cameras/EAF/EFW, Player One, Canon/Nikon DSLR,
# Sky-Watcher EQMod, Starlight Xpress, Shelyak spectrographs, webcams). Use --minimal to skip them.
EXTRA_DRIVERS="indi-asi indi-playerone indi-gphoto indi-eqmod indi-sx indi-shelyak indi-webcam"
# Local plate solver, like the ASIAIR: astrometry.net plus index files.
#  - Tycho-2 (shipped, ~150 MB): fields 22'-2000', i.e. wide field up to ~2 m focal length.
#  - 2MASS 4'-22' (downloaded at install, ~2-3 GB): extends solving down to ~4 m focal length.
# Use --solver-wide to install only the small Tycho-2 set, or --no-solver to skip solving entirely.
INSTALL_SOLVER=1
SOLVER_WIDE="astrometry.net astrometry-data-tycho2"
SOLVER_FINE="astrometry-data-2mass-02 astrometry-data-2mass-03 astrometry-data-2mass-04 astrometry-data-2mass-05 astrometry-data-2mass-06"
SOLVER_PKGS="$SOLVER_WIDE $SOLVER_FINE"

while [ $# -gt 0 ]; do
  case "$1" in
    --minimal) EXTRA_DRIVERS=""; shift ;;
    --no-solver) INSTALL_SOLVER=0; shift ;;
    --solver-wide) SOLVER_PKGS="$SOLVER_WIDE"; shift ;;
    --hotspot) HOTSPOT_SSID="${2:?SSID manquant}"; HOTSPOT_PASS="${3:?mot de passe manquant}"; shift 3 ;;
    -h|--help) sed -n "2,12p" "$0"; exit 0 ;;
    *) echo "Option inconnue : $1" >&2; exit 1 ;;
  esac
done

[ "$(id -u)" -eq 0 ] || { echo "Lancez ce script avec sudo." >&2; exit 1; }
[ "${ASTROHUB_SKIP_ARCH_CHECK:-0}" = "1" ] || [ "$(uname -m)" = "aarch64" ] || { echo "Ce script attend un Raspberry Pi OS 64 bits (aarch64), trouvé : $(uname -m)." >&2; exit 1; }
[ -x "$HERE/astrohub-server/astrohub-server" ] || { echo "Dossier astrohub-server/ introuvable à côté du script. Lancez d'abord scripts/publish-rpi.ps1 sur le PC." >&2; exit 1; }
if [ -n "$HOTSPOT_PASS" ] && [ "${#HOTSPOT_PASS}" -lt 8 ]; then echo "Le mot de passe du hotspot doit faire au moins 8 caractères." >&2; exit 1; fi

echo "==> Paquets système (INDI, Avahi pour astrohub.local)"
apt-get -o DPkg::Lock::Timeout=600 update
DEBIAN_FRONTEND=noninteractive apt-get -o DPkg::Lock::Timeout=600 install -y indi-bin avahi-daemon libicu-dev
for pkg in $EXTRA_DRIVERS; do
  # Some packages live in "contrib" or may be missing on a given release: never fail the install for one driver.
  DEBIAN_FRONTEND=noninteractive apt-get -o DPkg::Lock::Timeout=600 install -y "$pkg" >/dev/null 2>&1 \
    && echo "  pilote $pkg installé" || echo "  pilote $pkg indisponible sur ce système (ignoré)"
done

if [ "$INSTALL_SOLVER" = "1" ]; then
  echo "==> Résolution d'images locale (astrometry.net + index)"
  echo "    Les index 2MASS se téléchargent à l'installation (~2-3 Go, connexion requise) ; --solver-wide pour éviter ce téléchargement."
  for pkg in $SOLVER_PKGS; do
    DEBIAN_FRONTEND=noninteractive apt-get -o DPkg::Lock::Timeout=600 install -y "$pkg" >/dev/null 2>&1 \
      && echo "  $pkg installé" || echo "  $pkg indisponible (ignoré)"
  done
  if command -v solve-field >/dev/null 2>&1; then
    echo "  solveur local prêt : $(command -v solve-field)"
    idx=$(find /usr/share/astrometry /var/lib/astrometry -name '*.fits' 2>/dev/null | wc -l)
    [ "$idx" -gt 0 ] \
      && echo "  $idx fichier(s) d'index installé(s)" \
      || echo "  ATTENTION : aucun index trouvé (téléchargement 2MASS échoué ?). Ajoutez le jeu adapté à votre focale (paquets astrometry-data-*)."
  else
    echo "  astrometry.net non installé : la résolution restera indisponible (réessayez sans --no-solver, ou installez-le à la main)."
  fi
fi

echo "==> Utilisateur de service et dossiers"
id -u "$SVC_USER" >/dev/null 2>&1 || useradd --system --home "$DATA_DIR" --shell /usr/sbin/nologin "$SVC_USER"
for g in dialout plugdev video gpio; do getent group "$g" >/dev/null && usermod -aG "$g" "$SVC_USER"; done
install -d -o "$SVC_USER" -g "$SVC_USER" "$DATA_DIR" "$DATA_DIR/captures"

echo "==> Installation d'AstroHub dans $APP_DIR"
systemctl stop astrohub.service 2>/dev/null || true
rm -rf "$APP_DIR.new"
cp -r "$HERE/astrohub-server" "$APP_DIR.new"
chmod +x "$APP_DIR.new/astrohub-server"
rm -rf "$APP_DIR.old"; [ -d "$APP_DIR" ] && mv "$APP_DIR" "$APP_DIR.old"
mv "$APP_DIR.new" "$APP_DIR"
# Files copied with scp from Windows can arrive owner-only (700): make the app readable by the service user.
chown -R root:root "$APP_DIR"
chmod -R u=rwX,go=rX "$APP_DIR"
chmod 755 "$APP_DIR/astrohub-server"

echo "==> Réglages (conservés s'ils existent déjà)"
[ -f /etc/default/astrohub ] || install -m 644 "$HERE/astrohub.env" /etc/default/astrohub
# Upgrades from 0.1: profile, plans and sequence now live in the data folder.
grep -q '^AstroHub__DataFolder=' /etc/default/astrohub || echo "AstroHub__DataFolder=$DATA_DIR" >> /etc/default/astrohub

echo "==> Services systemd"
# Since 0.2 AstroHub starts indiserver and the drivers itself (chosen in the Équipement screen).
# (no grep -q pipe here: with pipefail, SIGPIPE made this test silently false)
if [ -f /etc/systemd/system/astrohub-indi.service ]; then
  systemctl disable --now astrohub-indi.service 2>/dev/null || true
  rm -f /etc/systemd/system/astrohub-indi.service /etc/default/astrohub-indi
fi
install -m 644 "$HERE/astrohub.service" /etc/systemd/system/astrohub.service
systemctl daemon-reload
systemctl enable astrohub.service
systemctl restart astrohub.service

if [ -n "$HOTSPOT_SSID" ]; then
  echo "==> Point d'accès Wi-Fi « $HOTSPOT_SSID »"
  command -v nmcli >/dev/null || { echo "NetworkManager (nmcli) absent : hotspot ignoré." >&2; }
  if command -v nmcli >/dev/null; then
    nmcli connection delete astrohub-hotspot >/dev/null 2>&1 || true
    nmcli connection add type wifi ifname wlan0 con-name astrohub-hotspot autoconnect yes ssid "$HOTSPOT_SSID" \
      802-11-wireless.mode ap 802-11-wireless.band bg ipv4.method shared \
      wifi-sec.key-mgmt wpa-psk wifi-sec.psk "$HOTSPOT_PASS"
    nmcli connection up astrohub-hotspot || echo "Le hotspot démarrera au prochain redémarrage."
  fi
fi

sleep 3
echo
systemctl --no-pager --lines=0 status astrohub.service || true
echo
echo "AstroHub est installé."
echo "  Interface : http://$(hostname).local:8624  (ou http://$(hostname -I | awk '{print $1}'):8624)"
[ -n "$HOTSPOT_SSID" ] && echo "  Via le hotspot « $HOTSPOT_SSID » : http://10.42.0.1:8624"
echo "  Pilotes INDI : à choisir dans l'écran Équipement de l'interface (AstroHub démarre indiserver)"
[ "$INSTALL_SOLVER" = "1" ] && command -v solve-field >/dev/null 2>&1 \
  && echo "  Résolution   : astrometry.net local actif (Résoudre / GoTo & centrer dans l'écran Maintenant)"
echo "  Journaux     : journalctl -u astrohub -f"
