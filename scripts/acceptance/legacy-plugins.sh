#!/usr/bin/env bash
# Abnahme „Alte Plugins“ (1.1.x-Fixtures, Kandidaten & Reparatur) für MeowChan 1.2.0
#
# Lädt eingecheckte 1.1.x-Plugin-Fixtures (1.1.0 FourChan & Danbooru sowie
# pre-account FourChan aus tests/MeowChan.PluginRuntime.Tests/Fixtures/LegacyCompatibility/)
# gegen einen gebauten 1.2.0-Stand im privaten stummen Xvfb mit Testprofil und prüft:
#   1. Integrität der eingecheckten 1.1.x-Fixtures gegen releases.lock.json.
#   2. Laden der echten 1.1.0- & pre-account-Plugin-DLLs im 1.2.0-PluginWorker
#      als Profil-Kandidaten (sdkVersion=1.1.0 neben gebündeltem 1.2.0-Stand).
#   3. Realistischer 1.1.x-V1-Profilzustand (state.json V1, fehlender Altpfad +
#      fremder lokaler Kandidat):
#      - Start ohne --accept-bundled-plugins: state.pre-v2.json + .sha256 exakt
#        gesichert, Altpfad als fehlend markiert, kein stilles Umschalten,
#        Quellprofil unverändert, Reparatur-Banner im privaten Xvfb.
#      - Reparatur/Neuwahl (--accept-bundled-plugins): state.pre-reselection.json
#        angelegt, gebündelter 1.2.0-Build aktiviert.
#      - Neustart ohne --accept-bundled-plugins: dauerhaft aktiv & revisionsstabil.
#   4. Manipulierte 1.1.0-DLL (Hash-Abweichung) wird fail-closed abgewiesen.
#   5. Optional (falls --smoke-assembly bereits gebaut vorliegt, kein dotnet build):
#      native GUI-Reparatur-/Reselection-Szenen via scripts/run-desktop-smoke.py.
#
# Verwendung:
#   scripts/acceptance/legacy-plugins.sh <gebauter-stand> [--output <dir>] [--smoke-assembly <dll>]

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/acceptance/_common.sh
source "$SCRIPT_DIR/_common.sh"

usage() {
    cat <<'EOF'
Verwendung:
  scripts/acceptance/legacy-plugins.sh <gebauter-stand> [Optionen]

Argumente:
  <gebauter-stand>          Verzeichnis mit gebautem MeowChan (z. B. bin/Release/net10.0
                            oder entpacktes Linux-Paket) oder direkter Pfad zu MeowChan.

Optionen:
  --output <dir>            Zielverzeichnis für Prüfprotokoll, Logs und Screenshots
                            (Standard: /tmp/mc120-acc-legacy-plugins-<Zeitstempel>).
  --fixtures-dir <dir>      Optional: eigenes Verzeichnis für LegacyCompatibility-Fixtures
                            (Standard: tests/MeowChan.PluginRuntime.Tests/Fixtures/LegacyCompatibility).
  --smoke-assembly <dll>    Optional: Pfad zu bereits gebauter MeowChan.DesktopSmoke.dll
                            für ergänzende native Reparatur-Dialog-Checks (kein Build).
  --no-smoke                Ergänzende DesktopSmoke-Prüfung auch bei vorhandener DLL überspringen.
  --keep-work               Temporäre Testprofile nach Lauf behalten.
  --timeout <sek>           Timeout je Xvfb-App-Lauf in Sekunden (Standard: 120).
  -h, --help                Diese Hilfe anzeigen.
EOF
}

STAND=""
OUTPUT_DIR=""
FIXTURES_DIR="$REPO_ROOT/tests/MeowChan.PluginRuntime.Tests/Fixtures/LegacyCompatibility"
SMOKE_ASSEMBLY=""
NO_SMOKE=0
KEEP_WORK=0
TIMEOUT_S=120

while (($# > 0)); do
    case "$1" in
        -h|--help)
            usage
            exit 0
            ;;
        --output)
            (($# >= 2)) || acc_die "--output benötigt einen Pfad"
            OUTPUT_DIR="$2"
            shift 2
            ;;
        --fixtures-dir)
            (($# >= 2)) || acc_die "--fixtures-dir benötigt einen Pfad"
            FIXTURES_DIR="$2"
            shift 2
            ;;
        --smoke-assembly)
            (($# >= 2)) || acc_die "--smoke-assembly benötigt einen Pfad"
            SMOKE_ASSEMBLY="$2"
            shift 2
            ;;
        --no-smoke)
            NO_SMOKE=1
            shift
            ;;
        --keep-work)
            KEEP_WORK=1
            shift
            ;;
        --timeout)
            (($# >= 2)) || acc_die "--timeout benötigt eine Zahl"
            TIMEOUT_S="$2"
            shift 2
            ;;
        -*)
            acc_die "Unbekannte Option: $1"
            ;;
        *)
            if [[ -z "$STAND" ]]; then
                STAND="$1"
                shift
            else
                acc_die "Unerwartetes Zusatzargument: $1"
            fi
            ;;
    esac
done

[[ -n "$STAND" ]] || { usage >&2; acc_die "Gebauter Stand als Argument erforderlich."; }

acc_require_tools python3 dbus-run-session xvfb-run Xvfb xauth openbox xprop

mapfile -t RESOLVED < <(acc_resolve_built_stand "$STAND")
APP_BIN="${RESOLVED[0]}"
APP_DIR="${RESOLVED[1]}"

if [[ -z "$OUTPUT_DIR" ]]; then
    OUTPUT_DIR="/tmp/mc120-acc-legacy-plugins-$(date +%Y%m%d-%H%M%S)"
fi
acc_assert_safe_workdir "$OUTPUT_DIR"
mkdir -p "$OUTPUT_DIR"

DETECTED_SMOKE=""
if ((NO_SMOKE == 0)); then
    DETECTED_SMOKE="$(acc_detect_smoke_assembly "$APP_DIR" "$SMOKE_ASSEMBLY")"
fi

EXTRA_ARGS=(
    --app-bin "$APP_BIN"
    --output "$OUTPUT_DIR"
    --fixtures-dir "$FIXTURES_DIR"
    --timeout "$TIMEOUT_S"
)
if [[ -n "$DETECTED_SMOKE" ]]; then
    EXTRA_ARGS+=(--smoke-assembly "$DETECTED_SMOKE")
fi
if ((KEEP_WORK == 1)); then
    EXTRA_ARGS+=(--keep-work)
fi

acc_info "Starte Altplugin-Abnahme (1.1.x-Fixtures, Kandidaten & Reparatur) im privaten Xvfb..."
exec python3 "$SCRIPT_DIR/_legacy_plugins_runner.py" "${EXTRA_ARGS[@]}"
