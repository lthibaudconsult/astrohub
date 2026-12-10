#!/usr/bin/env bash
# Starts the official INDI simulators (camera + mount) for local testing.
# Uses the GSC star catalog when installed, so the CCD simulator draws real stars.
set -euo pipefail
if [ -d /usr/share/GSC ]; then export GSCDAT=/usr/share/GSC; fi
pkill indiserver 2>/dev/null || true
exec indiserver -v indi_simulator_ccd indi_simulator_telescope
