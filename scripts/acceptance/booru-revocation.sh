#!/usr/bin/env bash
# Abnahme „Booru-Widerruf“ (Verschärfung der Booru-Rating-Grenze) für MeowChan 1.2.0
#
# Prüft einen gebauten 1.2.0-Stand im privaten stummen Xvfb mit isoliertem Testprofil:
#   1. Baseline unter maximumRating="explicit" / sensitivePreviewTreatment="show":
#      Verknüpfte lokale Booru-Originale (General 123, Sensitive 124, Explicit 125),
#      offenes Pending-Original (Explicit 126), Chan-Kontrollthread (4chan/g/900),
#      Favoriten (123 + 125) und gespeicherte Booru-Tabs (Version 3) mit eingebetteten
#      PNG-Vorschaubytes bleiben unter explicit vollständig sichtbar/erhalten.
#   2. Verschärfung auf maximumRating="general" / sensitivePreviewTreatment="hide":
#      - Tabs & eingebettete Vorschauen (booru-search-tabs.json): Sensitive (124) und
#        Explicit (125) werden sofort auf schlüsselonly (fields=0, preview=null)
#        redigiert; General (123) bleibt samt Vorschau erhalten.
#      - Medien & Vorschauen (MediaPage / BooruPage): gesperrte Kacheln/Vorschauen
#        verschwinden sofort (Screenshot-Vergleich + Cache-/Katalogprüfung);
#        Originale auf Datenträger bleiben nicht-destruktiv erhalten;
#        Pending-Explicit (126) bleibt blockiert (0 Downloads).
#      - Export-Sperre: keine gesperrten Originale im Exportziel; zweite Verschärfung
#        über globale Blacklist ("cat_ears") sperrt auch den verbleibenden Tab-Eintrag 123.
#   3. Optional (falls --smoke-assembly bereits gebaut vorliegt, kein dotnet build):
#      Live-Sperre im laufenden Prozess (media-comparison-content + booru-media):
#      Rating-Verschärfung schließt offenen Vergleichs- & Kontaktbogen-Exportdialog
#      sofort, leert Pixel/Titel und verhindert jede Exportdatei.
#
# Verwendung:
#   scripts/acceptance/booru-revocation.sh <gebauter-stand> [--output <dir>] [--smoke-assembly <dll>]

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/acceptance/_common.sh
source "$SCRIPT_DIR/_common.sh"

usage() {
    cat <<'EOF'
Verwendung:
  scripts/acceptance/booru-revocation.sh <gebauter-stand> [Optionen]

Argumente:
  <gebauter-stand>          Verzeichnis mit gebautem MeowChan (z. B. bin/Release/net10.0
                            oder entpacktes Linux-Paket) oder direkter Pfad zu MeowChan.

Optionen:
  --output <dir>            Zielverzeichnis für Prüfprotokoll, Logs und Screenshots
                            (Standard: /tmp/mc120-acc-booru-revocation-<Zeitstempel>).
  --smoke-assembly <dll>    Optional: Pfad zu bereits gebauter MeowChan.DesktopSmoke.dll
                            für ergänzende Live-Export-/Vergleichs-Checks (kein Build).
  --no-smoke                Ergänzende DesktopSmoke-Prüfung auch bei vorhandener DLL überspringen.
  --keep-work               Temporäre Testprofile nach Lauf behalten.
  --timeout <sek>           Timeout je Xvfb-App-Lauf in Sekunden (Standard: 120).
  -h, --help                Diese Hilfe anzeigen.
EOF
}

STAND=""
OUTPUT_DIR=""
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
    OUTPUT_DIR="/tmp/mc120-acc-booru-revocation-$(date +%Y%m%d-%H%M%S)"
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
    --timeout "$TIMEOUT_S"
)
if [[ -n "$DETECTED_SMOKE" ]]; then
    EXTRA_ARGS+=(--smoke-assembly "$DETECTED_SMOKE")
fi
if ((KEEP_WORK == 1)); then
    EXTRA_ARGS+=(--keep-work)
fi

acc_info "Starte Booru-Widerruf-Abnahme (Medien/Tabs/Vorschauen/Export) im privaten Xvfb..."
exec python3 "$SCRIPT_DIR/_booru_revocation_runner.py" "${EXTRA_ARGS[@]}"
