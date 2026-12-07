#!/usr/bin/env bash
# Executable acceptance test: Upgrade a MeowChan 1.1.3 profile copy to 1.2.0
# inside a private, silent Xvfb + Openbox + DBus session.
#
# Usage:
#   scripts/acceptance/upgrade-113.sh <built-1.2.0-path> [options]
#   scripts/acceptance/upgrade-113.sh --prepare-only [--output /tmp/...]
#
# Profile source:
#   - Uses a locally available v1.1.3 release package ONLY if already present
#     locally (--v113-package PATH, $MEOWCHAN_V113_PACKAGE, or
#     ${XDG_CACHE_HOME:-$HOME/.cache}/meowchan-acceptance/v1.1.3).
#   - Never runs `gh release download v1.1.3` automatically.
#   - Otherwise materializes realistic v1.1.3 and early-1.2 test profiles from
#     the checked-in fixtures under tests/MeowChan.DesktopTests/Fixtures/.
#
# Verified gates (7):
#   1. Profil migriert (.1.2.0/profile + before-upgrade Snapshot + 2 Starts)
#   2. Journal / Manifeste / Quittungen (24 -> 72 h, WAL-Recovery, Volumes)
#   3. Endchan + magrathea (Split, Routentrennung, keine Rechte-Vererbung)
#   4. Plugin-Kandidaten bereinigt (V1->V2, pre-inventory, lokale behalten)
#   5. Booru-Katalog (Schema 1, Tabs, Inhaltsregeln, Bit 29)
#   6. Einstellungen mit neuen 1.2.0-Defaults (+ Original im Vorab-Snapshot)
#   7. Keine Datenverluste (Dateizählung & Integrität vorher/nachher)
#
# Documentation: docs/development/acceptance-upgrade-113.md
# Exit codes: 0 = PASS, 1 = FAIL, 2 = usage/environment error.
set -euo pipefail

SCRIPT_DIR="$(CDPATH="" cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
RUNNER="${SCRIPT_DIR}/upgrade_113_runner.py"

if [[ ! -f "${RUNNER}" ]]; then
  printf 'FEHLER: Runner fehlt: %s\n' "${RUNNER}" >&2
  exit 2
fi

# Prefer system python3 (>= 3.11) so python-dbus / PyGObject are available for
# the private StatusNotifierWatcher even when a virtualenv is active.
PYTHON_BIN=""
if [[ -x "/usr/bin/python3" ]] && /usr/bin/python3 -c 'import sys; raise SystemExit(0 if sys.version_info >= (3, 11) else 1)' 2>/dev/null; then
  PYTHON_BIN="/usr/bin/python3"
elif command -v python3 >/dev/null 2>&1 && python3 -c 'import sys; raise SystemExit(0 if sys.version_info >= (3, 11) else 1)' 2>/dev/null; then
  PYTHON_BIN="$(command -v python3)"
else
  printf 'FEHLER: python3 (>= 3.11) wird benötigt.\n' >&2
  exit 2
fi

exec "${PYTHON_BIN}" "${RUNNER}" "$@"
