#!/usr/bin/env bash
# Abnahme „Laufwerkswechsel“ für MeowChan 1.2.0
#
# Simuliert echte getrennte Dateisysteme mit unterschiedlichen Linux-Volume-IDs
# (tmpfs + Bind-Mounts in einem isolierten unshare -r -m Mount-Namespace) und
# prüft einen gebauten 1.2.0-Stand im privaten stummen Xvfb mit Testprofil:
#   1. Volume-Bindung & Laufwerkswechsel A -> B -> A am selben Mountpfad
#      (0 Schreibzugriffe auf Fremdvolume B, gebundene targetVolume bleibt erhalten).
#   2. Abgebrochener Umzug (Copying -> Paused) zwischen zwei Volumes A -> B
#      inkl. Pre-Volume-Journal-Migration + .pre-volume-*-Backup.
#   3. Abgebrochener Umschaltvorgang (Switching): Blockade bei Fremdvolume C am
#      Zielpfad (StorageRelocationTargetRecoveryException / RecoveryFailed,
#      0 Schreibzugriffe auf C), danach automatischer Abschluss bei Rückkehr von
#      Original-Volume B (archive.db + work-state.sqlite umgeschaltet,
#      Follow-Up -> Completed) und idempotenter Zweitstart.
#
# Verwendung:
#   scripts/acceptance/drive-switch.sh <gebauter-stand> [--output <dir>] [--keep-work]
#
# Regeln: Kein dotnet build/test; nie Desktop/oChan, dogfood oder ~/.oChan* anfassen.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/acceptance/_common.sh
source "$SCRIPT_DIR/_common.sh"

usage() {
    cat <<'EOF'
Verwendung:
  scripts/acceptance/drive-switch.sh <gebauter-stand> [Optionen]

Argumente:
  <gebauter-stand>          Verzeichnis mit gebautem MeowChan (z. B. bin/Release/net10.0
                            oder entpacktes Linux-Paket) oder direkter Pfad zu MeowChan.

Optionen:
  --output <dir>            Zielverzeichnis für Prüfprotokoll, Logs und Screenshots
                            (Standard: /tmp/mc120-acc-drive-switch-<Zeitstempel>).
  --vol-a-dir <dir>         Optional: eigenes Verzeichnis auf Volume A (Fallback ohne unshare).
  --vol-b-dir <dir>         Optional: eigenes Verzeichnis auf Volume B mit anderer Volume-ID.
  --keep-work               Temporäre Testprofile/Arbeitsverzeichnisse nach Lauf behalten.
  --timeout <sek>           Timeout je Xvfb-App-Lauf in Sekunden (Standard: 90).
  -h, --help                Diese Hilfe anzeigen.
EOF
}

STAND=""
OUTPUT_DIR=""
VOL_A_DIR=""
VOL_B_DIR=""
KEEP_WORK=0
TIMEOUT_S=90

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
        --vol-a-dir)
            (($# >= 2)) || acc_die "--vol-a-dir benötigt einen Pfad"
            VOL_A_DIR="$2"
            shift 2
            ;;
        --vol-b-dir)
            (($# >= 2)) || acc_die "--vol-b-dir benötigt einen Pfad"
            VOL_B_DIR="$2"
            shift 2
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
    OUTPUT_DIR="/tmp/mc120-acc-drive-switch-$(date +%Y%m%d-%H%M%S)"
fi
acc_assert_safe_workdir "$OUTPUT_DIR"
mkdir -p "$OUTPUT_DIR"

EXTRA_ARGS=(
    --app-bin "$APP_BIN"
    --output "$OUTPUT_DIR"
    --timeout "$TIMEOUT_S"
)
if ((KEEP_WORK == 1)); then
    EXTRA_ARGS+=(--keep-work)
fi

if [[ -n "$VOL_A_DIR" || -n "$VOL_B_DIR" ]]; then
    [[ -n "$VOL_A_DIR" && -n "$VOL_B_DIR" ]] || acc_die "--vol-a-dir und --vol-b-dir müssen gemeinsam angegeben werden."
    acc_assert_safe_workdir "$VOL_A_DIR"
    acc_assert_safe_workdir "$VOL_B_DIR"
    exec python3 "$SCRIPT_DIR/_drive_switch_runner.py" \
        "${EXTRA_ARGS[@]}" \
        --mode external-dirs \
        --vol-a-dir "$VOL_A_DIR" \
        --vol-b-dir "$VOL_B_DIR"
fi

acc_require_tools unshare mount umount
acc_info "Starte Laufwerkswechsel-Abnahme im isolierten Mount-Namespace (unshare -r -m)..."
exec unshare -r -m python3 "$SCRIPT_DIR/_drive_switch_runner.py" \
    "${EXTRA_ARGS[@]}" \
    --mode unshare-tmpfs
