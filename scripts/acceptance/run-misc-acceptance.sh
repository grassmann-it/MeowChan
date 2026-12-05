#!/usr/bin/env bash
# Gesamtlauf der drei Abnahmen aus acc-misc gegen einen gebauten MeowChan-1.2.0-Stand:
#   1. drive-switch.sh     (Laufwerkswechsel, Umzug, Wiederanlauf nach Abbruch)
#   2. legacy-plugins.sh   (1.1.x-Plugin-Fixtures, Kandidaten & Reparatur)
#   3. booru-revocation.sh (Booru-Rating-Verschärfung: Medien/Tabs/Vorschauen/Export)
#
# Verwendung:
#   scripts/acceptance/run-misc-acceptance.sh <gebauter-stand> [--output <dir>] [--smoke-assembly <dll>]

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/acceptance/_common.sh
source "$SCRIPT_DIR/_common.sh"

usage() {
    cat <<'EOF'
Verwendung:
  scripts/acceptance/run-misc-acceptance.sh <gebauter-stand> [Optionen]

Optionen:
  --output <dir>            Ausgabeordner für Einzelprotokolle + Gesamtprotokoll
                            (Standard: /tmp/mc120-acc-misc-<Zeitstempel>).
  --smoke-assembly <dll>    Optional: bereits gebaute MeowChan.DesktopSmoke.dll (kein Build).
  --no-smoke                Ergänzende DesktopSmoke-Checks überspringen.
  --keep-work               Temporäre Testprofile behalten.
  --timeout <sek>           Timeout je App-Lauf (Standard: 120).
  -h, --help                Diese Hilfe anzeigen.
EOF
}

STAND=""
OUTPUT_DIR=""
PASS_ARGS=()
DRIVE_ARGS=()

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
            PASS_ARGS+=(--smoke-assembly "$2")
            shift 2
            ;;
        --no-smoke)
            PASS_ARGS+=(--no-smoke)
            shift
            ;;
        --keep-work)
            PASS_ARGS+=(--keep-work)
            DRIVE_ARGS+=(--keep-work)
            shift
            ;;
        --timeout)
            (($# >= 2)) || acc_die "--timeout benötigt eine Zahl"
            PASS_ARGS+=(--timeout "$2")
            DRIVE_ARGS+=(--timeout "$2")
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

if [[ -z "$OUTPUT_DIR" ]]; then
    OUTPUT_DIR="/tmp/mc120-acc-misc-$(date +%Y%m%d-%H%M%S)"
fi
acc_assert_safe_workdir "$OUTPUT_DIR"
mkdir -p "$OUTPUT_DIR"

RC_DRIVE=0
RC_PLUGINS=0
RC_BOORU=0

acc_info "=== 1/3 Laufwerkswechsel ==="
"$SCRIPT_DIR/drive-switch.sh" "$STAND" --output "$OUTPUT_DIR/drive-switch" "${DRIVE_ARGS[@]}" || RC_DRIVE=$?

acc_info "=== 2/3 Alte Plugins ==="
"$SCRIPT_DIR/legacy-plugins.sh" "$STAND" --output "$OUTPUT_DIR/legacy-plugins" "${PASS_ARGS[@]}" || RC_PLUGINS=$?

acc_info "=== 3/3 Booru-Widerruf ==="
"$SCRIPT_DIR/booru-revocation.sh" "$STAND" --output "$OUTPUT_DIR/booru-revocation" "${PASS_ARGS[@]}" || RC_BOORU=$?

python3 - "$OUTPUT_DIR" "$RC_DRIVE" "$RC_PLUGINS" "$RC_BOORU" <<'PY'
import datetime as dt
import json
from pathlib import Path
import sys

out = Path(sys.argv[1])
rcs = {
    "drive-switch": int(sys.argv[2]),
    "legacy-plugins": int(sys.argv[3]),
    "booru-revocation": int(sys.argv[4]),
}
suites = []
for name, rc in rcs.items():
    p = out / name / "protocol.json"
    doc = json.loads(p.read_text(encoding="utf-8")) if p.is_file() else None
    suites.append({
        "suite": name,
        "returncode": rc,
        "overall": doc["overall"] if doc else "FAIL",
        "passed": doc["passed"] if doc else 0,
        "failed": doc["failed"] if doc else 1,
        "skipped": doc["skipped"] if doc else 0,
        "protocol_md": str(out / name / "protocol.md"),
    })

all_ok = all(s["returncode"] == 0 and s["overall"] == "PASS" for s in suites)
now = dt.datetime.now(dt.timezone.utc).astimezone().isoformat(timespec="seconds")
summary = {"timestamp": now, "overall": "PASS" if all_ok else "FAIL", "suites": suites}
(out / "summary.json").write_text(json.dumps(summary, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

lines = [
    "# Gesamt-Prüfprotokoll: Abnahmen 1.2.0 (`acc-misc`)",
    "",
    f"- **Zeitpunkt:** `{now}`",
    f"- **Gesamtergebnis:** **{'BESTANDEN (PASS)' if all_ok else 'FEHLGESCHLAGEN (FAIL)'}**",
    "",
    "| Abnahme | Exit-Code | Ergebnis | PASS / FAIL / SKIP | Protokoll |",
    "|---|---:|---|---|---|",
]
for s in suites:
    lines.append(
        f"| `{s['suite']}` | `{s['returncode']}` | **{s['overall']}** | "
        f"{s['passed']} / {s['failed']} / {s['skipped']} | `{s['protocol_md']}` |"
    )
lines.append("")
(out / "summary.md").write_text("\n".join(lines), encoding="utf-8")
print(f"\nGesamt-Prüfprotokoll geschrieben: {out / 'summary.md'}")
sys.exit(0 if all_ok else 1)
PY
