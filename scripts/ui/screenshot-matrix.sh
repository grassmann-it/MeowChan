#!/usr/bin/env bash
# Prepare and capture rendered UI acceptance screenshots in an isolated Linux Xvfb session.
# Reuses MeowChan.DesktopSmoke's private Xvfb/Openbox/DBus/profile runner (scripts/run-desktop-smoke.py
# and scripts/run-review-fixtures.py). Never touches ~/.oChan.1.2.0, host DISPLAY, or Wayland.
#
# Target acceptance matrix (default 108 cells):
#   Surfaces  : plugins, details, watchers, settings, firstrun, booru-gallery
#   Widths    : 800, 1414, 1920 px (DIP at scale 1)
#   Languages : de, en, ru
#   Themes    : light, dark
#
# Modes:
#   auto          Detect via `dotnet <assembly> --list-scenarios` whether `ui-render-matrix`
#                 is advertised by the smoke assembly's scenario registry;
#                 use direct-matrix if available, otherwise fall back to smoke-reuse.
#   smoke-reuse   Reuse existing MeowChan.DesktopSmoke scenarios (zero C# changes required)
#                 and report exact vs. reference vs. uncovered cells honestly in the manifest.
#   direct-matrix Require the dedicated `ui-render-matrix` scenario for full 108-cell coverage.
#
# Documentation: docs/development/ui-render-matrix.md

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd -P)"
SMOKE_RUNNER="$REPO_ROOT/scripts/run-desktop-smoke.py"
REVIEW_RUNNER="$REPO_ROOT/scripts/run-review-fixtures.py"

readonly ALL_SURFACES="plugins,details,watchers,settings,firstrun,booru-gallery"
readonly DEFAULT_WIDTHS="800,1414,1920"
readonly DEFAULT_LANGUAGES="de,en,ru"
readonly DEFAULT_THEMES="light,dark"
readonly DEFAULT_HEIGHT="920"
readonly DEFAULT_SCALE="1"
readonly DEFAULT_TIMEOUT="240"
readonly DEFAULT_WORK_VIEW="Simple"
readonly XVFB_MAX_WIDTH="3200"
readonly XVFB_MAX_HEIGHT="2000"
readonly WM_FLAKE_PATTERN='The isolated window manager (exited during startup|did not become ready)'

ASSEMBLY=""
OUTPUT=""
SURFACES_CSV="$ALL_SURFACES"
WIDTHS_CSV="$DEFAULT_WIDTHS"
LANGUAGES_CSV="$DEFAULT_LANGUAGES"
THEMES_CSV="$DEFAULT_THEMES"
HEIGHT="$DEFAULT_HEIGHT"
SCALE="$DEFAULT_SCALE"
TIMEOUT="$DEFAULT_TIMEOUT"
WORK_VIEW="$DEFAULT_WORK_VIEW"
MODE="auto"
REVIEW_ARTIFACTS=0
STRICT_MATRIX=0
DRY_RUN=0
GENERATE_HTML=1
ACTIVE_CHILD_PID=""

usage() {
    cat <<'EOF'
Usage: scripts/ui/screenshot-matrix.sh --output <fresh-dir> [options]

Capture rendered MeowChan 1.2.0 UI acceptance screenshots in an isolated Linux
Xvfb + Openbox + DBus session with disposable test profiles by reusing the
MeowChan.DesktopSmoke runner infrastructure.

Required:
  --output DIR             Fresh output directory (must not already exist;
                           never inside ~/.oChan*, ~/.config/MeowChan, or dogfood).

Options:
  --assembly PATH          Path to built MeowChan.DesktopSmoke.dll.
                           Default: auto-detect Release then Debug build under
                           tests/MeowChan.DesktopSmoke/bin/<Config>/net10.0/.
  --surfaces LIST          Comma-separated subset of:
                             plugins,details,watchers,settings,firstrun,booru-gallery
                           Default: all six surfaces.
  --widths LIST            Comma-separated window widths in DIP (positive ints).
                           Default: 800,1414,1920
  --height PX              Window height in DIP (default: 920).
  --languages LIST         Comma-separated UI language codes.
                           Default: de,en,ru
  --themes LIST            Comma-separated subset of: light,dark
                           Default: light,dark
  --work-view MODE         Work view for parameterized scenes: Barebones|Simple|Advanced
                           Default: Simple
  --scale FACTOR           Display scale factor: 1, 1.5, or 2 (default: 1).
                           Note: Xvfb screen is 3200x2000 px, so width*scale <= 3200
                           and height*scale <= 2000 are enforced before launch.
  --timeout SECONDS        Per-scenario timeout in seconds (default: 240).
  --mode MODE              Execution mode: auto | smoke-reuse | direct-matrix
                           Default: auto
  --review-artifacts       Forward --review-artifacts to run-desktop-smoke.py
                           (also writes control-tree.json, state.json, grayscale.png).
  --strict-matrix          Exit non-zero if any requested (surface,width,lang,theme)
                           cell is uncovered or missing (always on for direct-matrix).
  --no-html                Skip generating index.html (still writes JSON manifests).
  --dry-run                Print preflight checks, matrix plan, and exact commands
                           without launching Xvfb, DBus, or MeowChan.DesktopSmoke.
  -h, --help               Show this help and exit.

Build prerequisite (run separately before invoking this script):
  dotnet build tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj -c Release

Examples:
  # Preview planned matrix and exact commands without running anything:
  scripts/ui/screenshot-matrix.sh --output artifacts/ui-render-check --dry-run

  # Run full available smoke-reuse matrix on a Release build:
  scripts/ui/screenshot-matrix.sh \
    --assembly tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
    --output artifacts/ui-render-2026-12-05

  # Narrow subset with review artifact bundles (control tree + state + grayscale):
  scripts/ui/screenshot-matrix.sh \
    --output artifacts/ui-render-settings \
    --surfaces settings,plugins --widths 800,1414,1920 --review-artifacts
EOF
}

die() {
    printf 'ERROR: %s\n' "$*" >&2
    exit 2
}

warn() {
    printf 'WARNING: %s\n' "$*" >&2
}

info() {
    printf '[ui-matrix] %s\n' "$*"
}

cleanup_active_child() {
    if [[ -n "${ACTIVE_CHILD_PID:-}" ]]; then
        if kill -0 "$ACTIVE_CHILD_PID" 2>/dev/null; then
            kill -TERM "$ACTIVE_CHILD_PID" 2>/dev/null || true
            wait "$ACTIVE_CHILD_PID" 2>/dev/null || true
        fi
        ACTIVE_CHILD_PID=""
    fi
}

on_interrupt() {
    warn "Interrupted; forwarding SIGTERM to active runner child (if any)."
    cleanup_active_child
    exit 130
}

trap on_interrupt INT TERM

parse_args() {
    while [[ $# -gt 0 ]]; do
        case "$1" in
            --assembly)
                [[ $# -ge 2 ]] || die "--assembly requires a value"
                ASSEMBLY="$2"
                shift 2
                ;;
            --output)
                [[ $# -ge 2 ]] || die "--output requires a value"
                OUTPUT="$2"
                shift 2
                ;;
            --surfaces)
                [[ $# -ge 2 ]] || die "--surfaces requires a value"
                SURFACES_CSV="$2"
                shift 2
                ;;
            --widths)
                [[ $# -ge 2 ]] || die "--widths requires a value"
                WIDTHS_CSV="$2"
                shift 2
                ;;
            --height)
                [[ $# -ge 2 ]] || die "--height requires a value"
                HEIGHT="$2"
                shift 2
                ;;
            --languages)
                [[ $# -ge 2 ]] || die "--languages requires a value"
                LANGUAGES_CSV="$2"
                shift 2
                ;;
            --themes)
                [[ $# -ge 2 ]] || die "--themes requires a value"
                THEMES_CSV="$2"
                shift 2
                ;;
            --work-view)
                [[ $# -ge 2 ]] || die "--work-view requires a value"
                WORK_VIEW="$2"
                shift 2
                ;;
            --scale)
                [[ $# -ge 2 ]] || die "--scale requires a value"
                SCALE="$2"
                shift 2
                ;;
            --timeout)
                [[ $# -ge 2 ]] || die "--timeout requires a value"
                TIMEOUT="$2"
                shift 2
                ;;
            --mode)
                [[ $# -ge 2 ]] || die "--mode requires a value"
                MODE="$2"
                shift 2
                ;;
            --review-artifacts)
                REVIEW_ARTIFACTS=1
                shift
                ;;
            --strict-matrix)
                STRICT_MATRIX=1
                shift
                ;;
            --no-html)
                GENERATE_HTML=0
                shift
                ;;
            --dry-run)
                DRY_RUN=1
                shift
                ;;
            -h|--help)
                usage
                exit 0
                ;;
            *)
                die "Unknown argument: $1 (use --help for usage)"
                ;;
        esac
    done
}

# Split a comma-separated list into a bash array, stripping whitespace and rejecting empties/duplicates.
split_unique_csv() {
    local csv="$1"
    local label="$2"
    local -n out_array="$3"
    out_array=()
    local -A seen=()
    local IFS=','
    local raw item
    read -r -a raw <<< "$csv"
    for item in "${raw[@]}"; do
        item="${item#"${item%%[![:space:]]*}"}"
        item="${item%"${item##*[![:space:]]}"}"
        [[ -n "$item" ]] || die "Empty entry in --$label: '$csv'"
        if [[ -z "${seen[$item]+x}" ]]; then
            seen["$item"]=1
            out_array+=("$item")
        fi
    done
    [[ ${#out_array[@]} -gt 0 ]] || die "--$label must specify at least one value"
}

array_contains() {
    local needle="$1"
    shift
    local item
    for item in "$@"; do
        if [[ "$item" == "$needle" ]]; then
            return 0
        fi
    done
    return 1
}

resolve_path_no_exists() {
    python3 - "$1" <<'PY'
import os, sys
print(os.path.abspath(os.path.expanduser(sys.argv[1])))
PY
}

assert_safe_output_path() {
    local resolved="$1"
    python3 - "$resolved" "${HOME:-}" <<'PY'
import os, sys
from pathlib import Path

target = Path(sys.argv[1]).resolve(strict=False)
home = Path(sys.argv[2]).resolve(strict=False) if sys.argv[2] else None

forbidden = []
if home is not None:
    forbidden.extend([
        home / ".oChan",
        home / ".oChan.1.2.0",
        home / ".config" / "MeowChan",
        home / ".local" / "share" / "MeowChan",
    ])

for bad in forbidden:
    if target == bad or target.is_relative_to(bad):
        print(f"Refusing --output inside protected user profile path: {target} (protected: {bad})", file=sys.stderr)
        sys.exit(1)

if any(part == "oChan-120-dogfood" or part.startswith(".oChan") for part in target.parts):
    print(f"Refusing --output touching dogfood/profile directory: {target}", file=sys.stderr)
    sys.exit(1)
PY
}

validate_geometry_against_xvfb() {
    python3 - "$WIDTHS_CSV" "$HEIGHT" "$SCALE" "$XVFB_MAX_WIDTH" "$XVFB_MAX_HEIGHT" <<'PY'
import math, sys

widths = [int(x.strip()) for x in sys.argv[1].split(",") if x.strip()]
height = int(sys.argv[2])
scale = float(sys.argv[3])
max_w = int(sys.argv[4])
max_h = int(sys.argv[5])

if height < 480:
    print(f"--height {height} is below the minimum window height (480 DIP).", file=sys.stderr)
    sys.exit(1)

if math.ceil(height * scale) > max_h:
    print(
        f"Requested height {height} DIP at scale {scale}x requires {math.ceil(height * scale)} px, "
        f"exceeding the private Xvfb height of {max_h} px.",
        file=sys.stderr,
    )
    sys.exit(1)

for w in widths:
    if w < 640:
        print(f"Requested width {w} DIP is below MeowChan's Barebones minimum width (640 DIP).", file=sys.stderr)
        sys.exit(1)
    if math.ceil(w * scale) > max_w:
        print(
            f"Requested width {w} DIP at scale {scale}x requires {math.ceil(w * scale)} px, "
            f"exceeding the private Xvfb width of {max_w} px (see scripts/run-desktop-smoke.py). "
            f"Use --scale 1 or --scale 1.5 for 1920 DIP.",
            file=sys.stderr,
        )
        sys.exit(1)
PY
}

discover_assembly() {
    if [[ -n "$ASSEMBLY" ]]; then
        ASSEMBLY="$(resolve_path_no_exists "$ASSEMBLY")"
        if [[ "$DRY_RUN" -eq 0 && ! -f "$ASSEMBLY" ]]; then
            die "Smoke assembly not found: $ASSEMBLY (build first with: dotnet build tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj -c Release)"
        fi
        return 0
    fi

    local candidates=(
        "$REPO_ROOT/tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll"
        "$REPO_ROOT/tests/MeowChan.DesktopSmoke/bin/Debug/net10.0/MeowChan.DesktopSmoke.dll"
    )
    local c
    for c in "${candidates[@]}"; do
        if [[ -f "$c" ]]; then
            ASSEMBLY="$c"
            return 0
        fi
    done

    if [[ "$DRY_RUN" -eq 1 ]]; then
        ASSEMBLY="${candidates[0]}"
        warn "No built MeowChan.DesktopSmoke.dll found; dry-run uses placeholder path: $ASSEMBLY"
        return 0
    fi

    die "No built MeowChan.DesktopSmoke.dll found under Release or Debug. Build first or pass --assembly PATH."
}

check_prerequisites() {
    if [[ "$(uname -s)" != "Linux" ]]; then
        die "scripts/ui/screenshot-matrix.sh requires Linux with private Xvfb/Openbox/DBus isolation (no native desktop fallback)."
    fi
    [[ -f "$SMOKE_RUNNER" ]] || die "Missing smoke runner: $SMOKE_RUNNER"
    [[ -f "$REVIEW_RUNNER" ]] || die "Missing review fixture runner: $REVIEW_RUNNER"

    local required_tools=(python3 dotnet dbus-run-session xvfb-run Xvfb xauth openbox xprop)
    local missing=()
    local tool
    for tool in "${required_tools[@]}"; do
        if ! command -v "$tool" >/dev/null 2>&1; then
            missing+=("$tool")
        fi
    done

    if [[ ${#missing[@]} -gt 0 ]]; then
        if [[ "$DRY_RUN" -eq 1 ]]; then
            warn "Missing tools for actual execution: ${missing[*]}"
        else
            die "Required isolated Linux Xvfb tools missing: ${missing[*]} (install: xvfb xauth openbox x11-utils dbus-daemon libxtst6)"
        fi
    fi
}

# Check whether the built MeowChan.DesktopSmoke.dll advertises the dedicated `ui-render-matrix` scenario.
detect_execution_mode() {
    # Dry runs cannot query the assembly. Only discovery supplies executable arguments.
    DIRECT_MATRIX_INVOCATION=("<mode from --list-scenarios>" "<scenario for ui-render-matrix>")
    if [[ "$MODE" == "smoke-reuse" ]]; then
        EFFECTIVE_MODE="smoke-reuse"
        return 0
    fi

    if [[ ! -f "$ASSEMBLY" ]]; then
        if [[ "$MODE" == "direct-matrix" ]]; then
            if [[ "$DRY_RUN" -eq 1 ]]; then
                EFFECTIVE_MODE="direct-matrix"
                return 0
            fi
            die "Cannot verify ui-render-matrix scenario: assembly does not exist ($ASSEMBLY)"
        fi
        EFFECTIVE_MODE="smoke-reuse"
        return 0
    fi

    local has_direct=0 invocation
    if [[ "$DRY_RUN" -eq 0 ]]; then
        if invocation="$(env -u GIT_DIR -u GIT_WORK_TREE -u GIT_INDEX_FILE \
            dotnet "$ASSEMBLY" --list-scenarios 2>/dev/null \
            | python3 -c '
import json, sys
for line in sys.stdin:
    if not line.startswith("{"):
        continue
    entry = json.loads(line)
    if entry.get("id") == "ui-render-matrix" and not entry.get("error") and not entry.get("skip"):
        print(entry["mode"], entry["scenario"], *entry["environment"], sep="\n")
        sys.exit(0)
sys.exit(1)')"; then
            mapfile -t DIRECT_MATRIX_INVOCATION <<< "$invocation"
            has_direct=1
        fi
    fi

    if [[ "$MODE" == "direct-matrix" ]]; then
        if [[ "$DRY_RUN" -eq 0 && "$has_direct" -eq 0 ]]; then
            die "Requested --mode direct-matrix, but '$ASSEMBLY' does not register scenario 'ui-render-matrix'. Use --mode smoke-reuse or build a revision with UiRenderMatrixChecks."
        fi
        EFFECTIVE_MODE="direct-matrix"
    else
        if [[ "$has_direct" -eq 1 ]]; then
            EFFECTIVE_MODE="direct-matrix"
        else
            EFFECTIVE_MODE="smoke-reuse"
        fi
    fi
}

# Build a clean child environment array (strips inherited MEOWCHAN_*, OCHAN_*, GIT_*, and host display/bus vars).
build_clean_env_prefix() {
    local -n out_cmd="$1"
    out_cmd=(
        env
        -u DISPLAY
        -u WAYLAND_DISPLAY
        -u XAUTHORITY
        -u DBUS_SESSION_BUS_ADDRESS
        -u DBUS_STARTER_ADDRESS
        -u DBUS_STARTER_BUS_TYPE
        -u SESSION_MANAGER
        -u AT_SPI_BUS_ADDRESS
        -u XDG_CURRENT_DESKTOP
        -u XDG_SESSION_DESKTOP
        -u XDG_SESSION_ID
        -u DESKTOP_SESSION
        -u KDE_FULL_SESSION
        -u OCHAN_PROFILE
        -u MEOWCHAN_PROFILE
        -u AVALONIA_GLOBAL_SCALE_FACTOR
    )
    local var
    while IFS='=' read -r -d '' var _; do
        case "$var" in
            MEOWCHAN_*|OCHAN_*|GIT_*)
                if [[ "$var" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]]; then
                    out_cmd+=(-u "$var")
                fi
                ;;
        esac
    done < <(env -0)
}

# Execute a single isolated runner command with one automatic retry on the known Openbox startup flake.
# Records JSON line into $RUN_LEDGER.
RUN_LEDGER=""
RUNS_PASSED=0
RUNS_FAILED=0

run_isolated_step() {
    local step_id="$1"
    local surface="$2"
    local kind="$3"
    local out_dir="$4"
    shift 4
    # Remaining args: key=value env overrides, then "--", then actual command argv.
    local env_overrides=()
    while [[ $# -gt 0 && "$1" != "--" ]]; do
        env_overrides+=("$1")
        shift
    done
    [[ $# -gt 0 && "$1" == "--" ]] || die "Internal error: missing '--' separator in run_isolated_step"
    shift
    local runner_argv=("$@")

    local clean_prefix=()
    build_clean_env_prefix clean_prefix

    if [[ "$DRY_RUN" -eq 1 ]]; then
        local dry_env=()
        local dry_argv=()
        local item
        for item in ${env_overrides[@]+"${env_overrides[@]}"}; do
            dry_env+=("${item//__OUT_DIR__/$out_dir}")
        done
        for item in "${runner_argv[@]}"; do
            dry_argv+=("${item//__OUT_DIR__/$out_dir}")
        done
        printf '[dry-run] %-28s (%s) -> ' "$step_id" "$surface"
        if [[ ${#dry_env[@]} -gt 0 ]]; then
            printf '%q ' "${dry_env[@]}"
        fi
        printf '%q ' "${dry_argv[@]}"
        printf '\n'
        return 0
    fi

    local attempt=1
    local max_attempts=2
    local final_rc=1
    local final_dir="$out_dir"
    local final_log=""
    local retried=0

    while [[ $attempt -le $max_attempts ]]; do
        local attempt_dir="$out_dir"
        if [[ $attempt -eq 2 ]]; then
            attempt_dir="${out_dir}-retry"
            retried=1
            warn "$step_id hit known Openbox startup flake; retrying once in $attempt_dir"
        fi
        local attempt_log="${attempt_dir}.runner.log"
        mkdir -p "$(dirname "$attempt_dir")"

        # Replace placeholder __OUT_DIR__ in env_overrides and runner_argv with attempt_dir.
        local resolved_env=()
        local resolved_argv=()
        local item
        for item in ${env_overrides[@]+"${env_overrides[@]}"}; do
            resolved_env+=("${item//__OUT_DIR__/$attempt_dir}")
        done
        for item in "${runner_argv[@]}"; do
            resolved_argv+=("${item//__OUT_DIR__/$attempt_dir}")
        done

        info "Running $step_id ($surface, $kind, attempt $attempt)..."
        set +e
        "${clean_prefix[@]}" ${resolved_env[@]+"${resolved_env[@]}"} "${resolved_argv[@]}" >"$attempt_log" 2>&1 &
        ACTIVE_CHILD_PID=$!
        wait "$ACTIVE_CHILD_PID"
        final_rc=$?
        ACTIVE_CHILD_PID=""
        set -e

        final_dir="$attempt_dir"
        final_log="$attempt_log"

        if [[ $final_rc -eq 0 ]]; then
            break
        fi
        if [[ $attempt -lt $max_attempts ]] && grep -Eq "$WM_FLAKE_PATTERN" "$attempt_log" 2>/dev/null; then
            attempt=$((attempt + 1))
            continue
        fi
        break
    done

    if [[ $final_rc -eq 0 ]]; then
        RUNS_PASSED=$((RUNS_PASSED + 1))
        info "PASS: $step_id (output: $final_dir)"
    else
        RUNS_FAILED=$((RUNS_FAILED + 1))
        warn "FAIL (exit $final_rc): $step_id (see $final_log)"
    fi

    python3 - "$RUN_LEDGER" "$step_id" "$surface" "$kind" "$final_dir" "$final_log" "$final_rc" "$retried" <<'PY'
import json, sys
ledger, step_id, surface, kind, out_dir, log_path, rc, retried = sys.argv[1:]
record = {
    "id": step_id,
    "surface": surface,
    "kind": kind,
    "output_dir": out_dir,
    "runner_log": log_path,
    "exit_code": int(rc),
    "passed": int(rc) == 0,
    "retried_wm_flake": bool(int(retried)),
}
with open(ledger, "a", encoding="utf-8") as fh:
    fh.write(json.dumps(record, ensure_ascii=False) + "\n")
PY
}

run_smoke_scenario() {
    local step_id="$1"
    local surface="$2"
    local smoke_mode="$3"
    local expected_scenario="$4"
    local out_dir="$5"
    shift 5
    # Remaining args are env overrides (KEY=VALUE)
    local extra_env=("$@")

    local cmd=(
        python3 "$SMOKE_RUNNER"
        --assembly "$ASSEMBLY"
        --mode "$smoke_mode"
        --expect-scenario "$expected_scenario"
        --timeout "$TIMEOUT"
        --scale "$SCALE"
        --output "__OUT_DIR__/smoke"
    )
    if [[ "$REVIEW_ARTIFACTS" -eq 1 ]]; then
        cmd+=(--review-artifacts)
    fi

    run_isolated_step "$step_id" "$surface" "desktop-smoke" "$out_dir" ${extra_env[@]+"${extra_env[@]}"} -- "${cmd[@]}"
}

run_review_scene() {
    local step_id="$1"
    local surface="$2"
    local scene_id="$3"
    local media_count="$4"
    local out_dir="$5"

    local cmd=(
        python3 "$REVIEW_RUNNER"
        --assembly "$ASSEMBLY"
        --output "__OUT_DIR__"
        --media "$media_count"
        --view "$WORK_VIEW"
        --timeout "$TIMEOUT"
        --scene "$scene_id"
    )

    run_isolated_step "$step_id" "$surface" "review-fixture" "$out_dir" -- "${cmd[@]}"
}

write_matrix_plan() {
    python3 - "$OUTPUT/matrix-plan.json" "$ASSEMBLY" "$EFFECTIVE_MODE" "$SURFACES_CSV" \
        "$WIDTHS_CSV" "$HEIGHT" "$LANGUAGES_CSV" "$THEMES_CSV" "$WORK_VIEW" "$SCALE" \
        "$TIMEOUT" "$REVIEW_ARTIFACTS" "$STRICT_MATRIX" "$REPO_ROOT" <<'PY'
import datetime, hashlib, json, platform, shutil, subprocess, sys
from pathlib import Path

(
    dest, assembly, mode, surfaces_csv, widths_csv, height, languages_csv,
    themes_csv, work_view, scale, timeout, review_artifacts, strict_matrix, repo_root
) = sys.argv[1:]

asm_path = Path(assembly)
asm_sha = hashlib.sha256(asm_path.read_bytes()).hexdigest() if asm_path.is_file() else None

git_head = None
try:
    res = subprocess.run(
        ["git", "--no-pager", "-C", repo_root, "rev-parse", "HEAD"],
        capture_output=True, text=True, timeout=5, check=False,
    )
    if res.returncode == 0:
        git_head = res.stdout.strip()
except OSError:
    pass

surfaces = [s.strip() for s in surfaces_csv.split(",") if s.strip()]
widths = [int(w.strip()) for w in widths_csv.split(",") if w.strip()]
languages = [l.strip() for l in languages_csv.split(",") if l.strip()]
themes = [t.strip() for t in themes_csv.split(",") if t.strip()]

plan = {
    "schema_version": 1,
    "generated_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
    "repository_head": git_head,
    "host_platform": platform.platform(),
    "mode": mode,
    "assembly": str(asm_path),
    "assembly_sha256": asm_sha,
    "isolation": {
        "runner": "scripts/run-desktop-smoke.py (private Xvfb 3200x2000x24, Openbox, private DBus, disposable MEOWCHAN_PROFILE)",
        "host_display_used": False,
        "personal_profile_touched": False,
    },
    "matrix": {
        "surfaces": surfaces,
        "widths": widths,
        "height": int(height),
        "languages": languages,
        "themes": themes,
        "work_view": work_view,
        "scale": float(scale),
        "expected_cells": len(surfaces) * len(widths) * len(languages) * len(themes),
    },
    "options": {
        "timeout_seconds": int(timeout),
        "review_artifacts": bool(int(review_artifacts)),
        "strict_matrix": bool(int(strict_matrix)),
    },
    "tools": {
        name: shutil.which(name)
        for name in ("python3", "dotnet", "dbus-run-session", "xvfb-run", "Xvfb", "xauth", "openbox", "xprop")
    },
}

out = Path(dest)
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(plan, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
PY
}

collect_and_index_results() {
    python3 - "$OUTPUT" "$RUN_LEDGER" "$EFFECTIVE_MODE" "$SURFACES_CSV" \
        "$WIDTHS_CSV" "$HEIGHT" "$LANGUAGES_CSV" "$THEMES_CSV" "$SCALE" "$GENERATE_HTML" <<'PY'
import datetime
import hashlib
import html
import itertools
import json
import re
import shutil
import struct
import sys
from pathlib import Path

(
    output_arg, ledger_arg, mode, surfaces_csv, widths_csv, height_arg,
    languages_csv, themes_csv, scale_arg, generate_html_arg
) = sys.argv[1:]

output = Path(output_arg).resolve()
ledger_path = Path(ledger_arg)
surfaces = [s.strip() for s in surfaces_csv.split(",") if s.strip()]
widths = [int(w.strip()) for w in widths_csv.split(",") if w.strip()]
height = int(height_arg)
languages = [l.strip() for l in languages_csv.split(",") if l.strip()]
themes = [t.strip() for t in themes_csv.split(",") if t.strip()]
scale = float(scale_arg)
generate_html = bool(int(generate_html_arg))

SURFACE_LABELS = {
    "plugins": "Pluginseite (SourcesPage / PluginsPage)",
    "details": "Details-Leiste (Downloads-Inspector / ActionLabelRow)",
    "watchers": "Watcher-Reiter (Downloads -> Booru-Watcher)",
    "settings": "Einstellungen (SettingsEditor)",
    "firstrun": "Erststart (FirstRunSetupWindow)",
    "booru-gallery": "Booru-Galerie (BooruGalleryPanel)",
}

UNCOVERED_REASONS = {
    "plugins": "PluginPageCaptureChecks.cs captures fixed widths 1440/900/860 DIP in de/en only (no 800/1414/1920, no ru).",
    "details": "DownloadsInspectorChecks.cs captures 1440 DIP (light/dark) and 960 DIP compact in en only (no 800/1414/1920, no de/ru).",
    "watchers": "DownloadsBooruWatcherChecks.cs captures 1340 DIP wide and 500 DIP narrow in en and default theme only (no 800/1414/1920, no de/ru, no light/dark pair).",
    "settings": "ReviewFixtureScenes.cs covers exact widths in de/en only; PreviewLanguagePackChecks.cs captures ru only at default 1380x850 DIP.",
    "firstrun": "DialogFrameChecks.Shell.cs via dialog-gallery captures FirstRunSetupWindow at modal default/minimum size in en/de only (no ru, no 800/1414/1920 shell backdrop).",
    "booru-gallery": "BooruWorkbenchChecks.Gallery.cs captures gallery-toolbar-light.png at 1380 DIP in en/light only (no 800/1414/1920, no de/ru, no dark).",
}


def png_dimensions(path: Path) -> tuple[int | None, int | None]:
    try:
        header = path.read_bytes()[:24]
        if len(header) >= 24 and header[:8] == b"\x89PNG\r\n\x1a\n" and header[12:16] == b"IHDR":
            w, h = struct.unpack(">II", header[16:24])
            return int(w), int(h)
    except OSError:
        pass
    return None, None


def sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def copy_unique(src: Path, dest_dir: Path, preferred_name: str | None = None) -> Path:
    dest_dir.mkdir(parents=True, exist_ok=True)
    name = preferred_name or src.name
    candidate = dest_dir / name
    stem = candidate.stem
    suffix = candidate.suffix
    idx = 2
    while candidate.exists():
        candidate = dest_dir / f"{stem}-{idx}{suffix}"
        idx += 1
    shutil.copy2(src, candidate)
    return candidate


runs = []
if ledger_path.is_file():
    for line in ledger_path.read_text(encoding="utf-8").splitlines():
        if line.strip():
            runs.append(json.loads(line))

runs_by_id = {r["id"]: r for r in runs}
screenshots_root = output / "screenshots"
screenshots_root.mkdir(parents=True, exist_ok=True)

reference_captures = []
exact_files: dict[tuple[str, int, str, str], dict] = {}


def record_reference(surface: str, src: Path, source_run: str, preferred_name: str | None = None,
                     note: str = "") -> dict:
    copied = copy_unique(src, screenshots_root / surface, preferred_name)
    px_w, px_h = png_dimensions(copied)
    rel = copied.relative_to(output).as_posix()
    item = {
        "surface": surface,
        "source_run": source_run,
        "file": rel,
        "source_file": src.relative_to(output).as_posix() if src.is_relative_to(output) else str(src),
        "pixel_width": px_w,
        "pixel_height": px_h,
        "sha256": sha256_file(copied),
        "note": note,
    }
    reference_captures.append(item)
    return item


if mode == "direct-matrix":
    run = runs_by_id.get("direct-matrix")
    if run:
        shots_dir = Path(run["output_dir"]) / "matrix-shots"
        direct_meta_by_id = {}
        direct_manifest = shots_dir / "manifest.json"
        if direct_manifest.is_file():
            try:
                loaded = json.loads(direct_manifest.read_text(encoding="utf-8"))
                for item in loaded.get("cells", []):
                    if isinstance(item, dict) and item.get("id"):
                        direct_meta_by_id[item["id"]] = item
            except (OSError, ValueError):
                pass
        for surface, width, lang, theme in itertools.product(surfaces, widths, languages, themes):
            cell_key = f"{surface}-{width}-{lang}-{theme}"
            meta = direct_meta_by_id.get(cell_key, {})
            expected_name = f"{surface}-{width}x{height}-{lang}-{theme}.png"
            candidate = shots_dir / surface / expected_name
            if not candidate.is_file():
                candidate = shots_dir / expected_name
            if candidate.is_file():
                copied = copy_unique(candidate, screenshots_root / surface, expected_name)
                px_w, px_h = png_dimensions(copied)
                exact_files[(surface, width, lang, theme)] = {
                    "file": copied.relative_to(output).as_posix(),
                    "pixel_width": px_w,
                    "pixel_height": px_h,
                    "sha256": sha256_file(copied),
                    "source_run": "direct-matrix",
                    "is_modal": bool(meta.get("is_modal", False)),
                }
else:
    # smoke-reuse collection
    for run in runs:
        rid = run["id"]
        surface = run["surface"]
        rdir = Path(run["output_dir"])
        if not rdir.exists():
            continue

        if rid == "plugins-captures":
            for png in sorted((rdir / "smoke" / "plugins").glob("smoke-sources-page-*.png")):
                record_reference("plugins", png, rid, note="PluginPageCaptureChecks (1440/900/860, de/en, light/dark)")

        elif rid == "details-inspector":
            for png in sorted((rdir / "smoke" / "normal").glob("smoke-downloads-inspector-*.png")):
                record_reference("details", png, rid, note="DownloadsInspectorChecks (1440 post/media light/dark, 960 compact, en)")

        elif rid == "watchers-downloads":
            for png in sorted((rdir / "smoke" / "normal").glob("smoke-downloads-booru-watchers-*.png")):
                record_reference("watchers", png, rid, note="DownloadsBooruWatcherChecks (1340 wide, 500 narrow, en)")

        elif rid == "settings-categories":
            for png in sorted((rdir / "smoke" / "normal").glob("smoke-settings-*.png")):
                record_reference("settings", png, rid, note="RulesSettingsCaptureChecks (all categories, 1440/900, en/de, light/dark)")

        elif rid == "settings-preview-languages":
            normal_dir = rdir / "smoke" / "normal"
            for lang in languages:
                if lang in ("de", "en"):
                    continue
                for png in sorted(normal_dir.glob(f"smoke-language-{lang}-*-settings.png")):
                    record_reference("settings", png, rid, note=f"PreviewLanguagePackChecks ({lang}, light/dark, default width)")

        elif rid.startswith("settings-review-"):
            if not run.get("passed"):
                continue
            m = re.fullmatch(r"settings-review-(\d+)-(light|dark)-([a-zA-Z0-9_-]+)", rid)
            if m:
                w_val = int(m.group(1))
                theme_val = m.group(2)
                lang_val = m.group(3)
                scene_id = f"settings-{w_val}-{theme_val}-{lang_val}"
                shot = rdir / "run" / "review-artifacts" / scene_id / "screenshot.png"
                if shot.is_file():
                    pref = f"settings-{w_val}x920-{lang_val}-{theme_val}.png"
                    copied = copy_unique(shot, screenshots_root / "settings", pref)
                    px_w, px_h = png_dimensions(copied)
                    exact_files[(surface, w_val, lang_val, theme_val)] = {
                        "file": copied.relative_to(output).as_posix(),
                        "pixel_width": px_w,
                        "pixel_height": px_h,
                        "sha256": sha256_file(copied),
                        "source_run": rid,
                    }

        elif rid == "firstrun-dialog-gallery":
            dg_dir = rdir / "dialog-gallery"
            for png in sorted(dg_dir.glob("*first-run*.png")):
                record_reference("firstrun", png, rid, note="DialogGallery / DialogFrameChecks.Shell (FirstRunSetupWindow, en/de, light/dark)")

        elif rid == "booru-gallery-workbench":
            shots_dir = rdir / "booru-shots"
            for png in sorted(shots_dir.glob("*.png")):
                note = (
                    "BooruWorkbenchChecks.Gallery (BooruGalleryPanel toolbar)"
                    if "gallery" in png.name or "attribution" in png.name
                    else "BooruWorkbenchChecks (Booru workbench reference)"
                )
                record_reference("booru-gallery", png, rid, note=note)

# Build complete requested-matrix cell ledger
cells = []
for surface, width, lang, theme in itertools.product(surfaces, widths, languages, themes):
    cell_id = f"{surface}-{width}-{lang}-{theme}"
    exact = exact_files.get((surface, width, lang, theme))
    surface_refs = [r["file"] for r in reference_captures if r["surface"] == surface]
    if exact is not None:
        expected_px_w = round(width * scale)
        actual_px_w = exact["pixel_width"]
        is_modal = bool(exact.get("is_modal", False))
        width_ok = (
            actual_px_w is not None
            and (actual_px_w >= round(400 * scale) if is_modal else abs(actual_px_w - expected_px_w) <= 2)
        )
        if width_ok:
            cells.append({
                "id": cell_id,
                "surface": surface,
                "width_dip": width,
                "height_dip": height if mode == "direct-matrix" else 920,
                "language": lang,
                "theme": theme,
                "scale": scale,
                "status": "captured_exact",
                "file": exact["file"],
                "pixel_width": exact["pixel_width"],
                "pixel_height": exact["pixel_height"],
                "sha256": exact["sha256"],
                "source_run": exact["source_run"],
            })
        else:
            cells.append({
                "id": cell_id,
                "surface": surface,
                "width_dip": width,
                "height_dip": height,
                "language": lang,
                "theme": theme,
                "scale": scale,
                "status": "failed",
                "file": exact["file"],
                "pixel_width": actual_px_w,
                "pixel_height": exact["pixel_height"],
                "error": f"Expected pixel width ~{expected_px_w} px (width {width} DIP @ {scale}x), got {actual_px_w} px",
                "source_run": exact["source_run"],
            })
    else:
        if mode == "direct-matrix":
            status = "missing"
            reason = "Direct-matrix run did not produce this cell screenshot (inspect runs/direct-matrix/smoke/normal/output.log)."
        else:
            # Check if a review-fixture run was attempted for this exact cell and failed
            attempted_id = f"settings-review-{width}-{theme}-{lang}"
            if surface == "settings" and attempted_id in runs_by_id and not runs_by_id[attempted_id]["passed"]:
                status = "failed"
                reason = f"Review-fixture run {attempted_id} failed (exit {runs_by_id[attempted_id]['exit_code']})."
            elif surface == "settings" and lang in ("de", "en") and abs(scale - 1.0) > 1e-6:
                status = "uncovered_by_existing_smoke"
                reason = f"ReviewFixtureScenes runs at 1x scale only; skipped at requested scale {scale}x."
            else:
                status = "uncovered_by_existing_smoke"
                reason = UNCOVERED_REASONS.get(surface, "Not covered by existing DesktopSmoke scenarios.")
        cells.append({
            "id": cell_id,
            "surface": surface,
            "width_dip": width,
            "height_dip": height,
            "language": lang,
            "theme": theme,
            "scale": scale,
            "status": status,
            "reason": reason,
            "surface_reference_count": len(surface_refs),
            "closest_references": surface_refs[:4],
        })

counts = {
    "cells_total": len(cells),
    "cells_exact": sum(c["status"] == "captured_exact" for c in cells),
    "cells_uncovered": sum(c["status"] == "uncovered_by_existing_smoke" for c in cells),
    "cells_missing": sum(c["status"] == "missing" for c in cells),
    "cells_failed": sum(c["status"] == "failed" for c in cells),
    "reference_captures": len(reference_captures),
    "runs_total": len(runs),
    "runs_passed": sum(r["passed"] for r in runs),
    "runs_failed": sum(not r["passed"] for r in runs),
}

manifest = {
    "schema_version": 1,
    "generated_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
    "mode": mode,
    "matrix_complete": (
        counts["cells_exact"] == counts["cells_total"]
        and counts["cells_failed"] == 0
        and counts["runs_failed"] == 0
    ),
    "counts": counts,
    "runs": runs,
    "cells": cells,
    "reference_captures": reference_captures,
}

manifest_path = output / "matrix-manifest.json"
tmp_manifest = manifest_path.with_suffix(".json.tmp")
tmp_manifest.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
tmp_manifest.replace(manifest_path)

if generate_html:
    e = html.escape
    parts = [
        "<!doctype html><html lang=\"de\"><head><meta charset=\"utf-8\">",
        "<title>MeowChan 1.2.0 — UI-Abnahme Screenshot-Matrix</title>",
        "<style>",
        "body{font:14px/1.45 system-ui,-apple-system,sans-serif;margin:24px;background:#f4f4f5;color:#18181b}",
        "h1{margin:0 0 6px}h2{margin:32px 0 10px;border-bottom:2px solid #a1a1aa;padding-bottom:4px}",
        "h3{margin:20px 0 8px;font-size:15px}.meta{font-size:12px;color:#52525b;margin:0 0 12px}",
        ".summary{display:flex;flex-wrap:wrap;gap:12px;margin:14px 0}",
        ".card{background:#fff;border:1px solid #d4d4d8;border-radius:8px;padding:10px 14px;min-width:140px}",
        ".card b{display:block;font-size:20px}.ok{color:#15803d}.warn{color:#b45309}.err{color:#b91c1c}",
        ".filters{position:sticky;top:0;background:#f4f4f5;padding:8px 0;margin:12px 0;z-index:2;border-bottom:1px solid #d4d4d8}",
        ".grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(340px,1fr));gap:12px}",
        "figure{margin:0;background:#fff;border:1px solid #d4d4d8;border-radius:6px;padding:8px}",
        "figure.dark{background:#27272a;color:#e4e4e7;border-color:#3f3f46}",
        "img{max-width:100%;height:auto;display:block;margin:0 auto;border:1px solid #8883}",
        "figcaption{font-size:12px;margin-top:6px;word-break:break-word}",
        "table{border-collapse:collapse;width:100%;background:#fff;font-size:12px;margin-top:8px}",
        "th,td{border:1px solid #d4d4d8;padding:6px 8px;text-align:left;vertical-align:top}",
        "th{background:#e4e4e7}code{font-size:11px}nav a{margin-right:12px}",
        "</style></head><body>",
        "<h1>MeowChan 1.2.0 — Gerenderte UI-Abnahme (Screenshot-Matrix)</h1>",
        f"<p class=\"meta\">Modus: <code>{e(mode)}</code> &middot; Stand: {e(manifest['generated_utc'])} &middot; "
        f"Skalierung: {scale:g}x &middot; Vollst&auml;ndig: <b>{'JA' if manifest['matrix_complete'] else 'NEIN'}</b></p>",
        "<div class=\"summary\">",
        f"<div class=\"card\"><b>{counts['cells_exact']} / {counts['cells_total']}</b>Exakte Matrix-Zellen</div>",
        f"<div class=\"card\"><b class=\"{'ok' if counts['cells_uncovered'] == 0 else 'warn'}\">{counts['cells_uncovered']}</b>Nicht von Bestandssmokes abgedeckt</div>",
        f"<div class=\"card\"><b class=\"{'ok' if counts['cells_failed'] + counts['cells_missing'] == 0 else 'err'}\">{counts['cells_failed'] + counts['cells_missing']}</b>Fehlgeschlagen / fehlend</div>",
        f"<div class=\"card\"><b>{counts['reference_captures']}</b>Referenz-Screenshots (Bestandssmokes)</div>",
        f"<div class=\"card\"><b class=\"{'ok' if counts['runs_failed'] == 0 else 'err'}\">{counts['runs_passed']} / {counts['runs_total']}</b>Smoke-L&auml;ufe bestanden</div>",
        "</div>",
        "<nav>" + "".join(f"<a href=\"#s-{e(s)}\">{e(SURFACE_LABELS.get(s, s))}</a>" for s in surfaces)
        + "<a href=\"#matrix-table\">Matrix-Status-Tabelle</a></nav>",
        "<div class=\"filters\">Filter: "
        "<select id=\"f-surface\"><option value=\"\">alle Fl&auml;chen</option>"
        + "".join(f"<option value=\"{e(s)}\">{e(s)}</option>" for s in surfaces) + "</select> "
        "<select id=\"f-theme\"><option value=\"\">alle Themes</option><option value=\"light\">light</option><option value=\"dark\">dark</option></select> "
        "<select id=\"f-lang\"><option value=\"\">alle Sprachen</option>"
        + "".join(f"<option value=\"{e(l)}\">{e(l)}</option>" for l in languages) + "</select></div>",
    ]

    for surface in surfaces:
        parts.append(f"<h2 id=\"s-{e(surface)}\">{e(SURFACE_LABELS.get(surface, surface))}</h2>")
        exact_for_surface = [c for c in cells if c["surface"] == surface and c["status"] == "captured_exact"]
        refs_for_surface = [r for r in reference_captures if r["surface"] == surface]

        if exact_for_surface:
            parts.append(f"<h3>Exakte Matrix-Zellen ({len(exact_for_surface)})</h3><div class=\"grid\">")
            for c in exact_for_surface:
                cls = "dark" if c["theme"] == "dark" else ""
                parts.append(
                    f"<figure class=\"{cls}\" data-surface=\"{e(surface)}\" data-theme=\"{e(c['theme'])}\" data-lang=\"{e(c['language'])}\">"
                    f"<a href=\"{e(c['file'])}\"><img loading=\"lazy\" src=\"{e(c['file'])}\" alt=\"{e(c['id'])}\"></a>"
                    f"<figcaption><b>{e(c['id'])}</b><br>{c['width_dip']} DIP &middot; {c['pixel_width']}x{c['pixel_height']} px &middot; "
                    f"{e(c['language'].upper())} &middot; {e(c['theme'])} &middot; <code>{e(c['source_run'])}</code></figcaption></figure>"
                )
            parts.append("</div>")

        if refs_for_surface:
            parts.append(f"<h3>Referenz-Screenshots aus Bestandssmokes ({len(refs_for_surface)})</h3><div class=\"grid\">")
            for r in refs_for_surface:
                low = r["file"].lower()
                inferred_theme = "dark" if "dark" in low else ("light" if "light" in low else "")
                inferred_lang = next((l for l in ("de", "en", "ru") if re.search(rf"(^|[-_]){re.escape(l)}([-_.]|$)", low)), "")
                cls = "dark" if inferred_theme == "dark" else ""
                parts.append(
                    f"<figure class=\"{cls}\" data-surface=\"{e(surface)}\" data-theme=\"{e(inferred_theme)}\" data-lang=\"{e(inferred_lang)}\">"
                    f"<a href=\"{e(r['file'])}\"><img loading=\"lazy\" src=\"{e(r['file'])}\" alt=\"{e(r['file'])}\"></a>"
                    f"<figcaption><b>{e(Path(r['file']).name)}</b><br>{r['pixel_width']}x{r['pixel_height']} px &middot; "
                    f"<code>{e(r['source_run'])}</code><br>{e(r['note'])}</figcaption></figure>"
                )
            parts.append("</div>")

        if not exact_for_surface and not refs_for_surface:
            parts.append("<p class=\"meta err\">Keine Screenshots f&uuml;r diese Fl&auml;che erzeugt.</p>")

    parts.append("<h2 id=\"matrix-table\">Vollst&auml;ndige Matrix-Bilanz</h2>")
    parts.append("<table><thead><tr><th>Zelle</th><th>Fl&auml;che</th><th>Breite</th><th>Sprache</th><th>Theme</th><th>Status</th><th>Datei / Grund</th></tr></thead><tbody>")
    for c in cells:
        st = c["status"]
        st_cls = "ok" if st == "captured_exact" else ("warn" if st == "uncovered_by_existing_smoke" else "err")
        detail = f"<a href=\"{e(c['file'])}\">{e(c['file'])}</a> ({c.get('pixel_width')}x{c.get('pixel_height')} px)" if c.get("file") else e(c.get("reason") or c.get("error") or "")
        parts.append(
            f"<tr><td><code>{e(c['id'])}</code></td><td>{e(c['surface'])}</td><td>{c['width_dip']} px</td>"
            f"<td>{e(c['language'])}</td><td>{e(c['theme'])}</td><td class=\"{st_cls}\"><b>{e(st)}</b></td><td>{detail}</td></tr>"
        )
    parts.append("</tbody></table>")
    parts.append(
        "<script>const s=document.getElementById('f-surface'),t=document.getElementById('f-theme'),l=document.getElementById('f-lang');"
        "function apply(){document.querySelectorAll('figure').forEach(f=>{"
        "const ok=(!s.value||f.dataset.surface===s.value)&&(!t.value||!f.dataset.theme||f.dataset.theme===t.value)&&(!l.value||!f.dataset.lang||f.dataset.lang===l.value);"
        "f.style.display=ok?'':'none';});}[s,t,l].forEach(el=>el.onchange=apply);</script>"
    )
    parts.append("</body></html>\n")
    (output / "index.html").write_text("\n".join(parts), encoding="utf-8")

print(json.dumps(counts, ensure_ascii=False))
PY
}

main() {
    parse_args "$@"

    [[ -n "$OUTPUT" ]] || die "--output DIR is required (use --help for usage)"
    case "$MODE" in
        auto|smoke-reuse|direct-matrix) ;;
        *) die "Invalid --mode '$MODE' (expected: auto, smoke-reuse, direct-matrix)" ;;
    esac
    case "$SCALE" in
        1|1.5|2) ;;
        *) die "Invalid --scale '$SCALE' (expected: 1, 1.5, or 2)" ;;
    esac
    case "$WORK_VIEW" in
        Barebones|Simple|Advanced) ;;
        *) die "Invalid --work-view '$WORK_VIEW' (expected: Barebones, Simple, or Advanced)" ;;
    esac
    [[ "$HEIGHT" =~ ^[0-9]+$ && "$HEIGHT" -gt 0 ]] || die "--height must be a positive integer"
    [[ "$TIMEOUT" =~ ^[0-9]+$ && "$TIMEOUT" -gt 0 ]] || die "--timeout must be a positive integer"

    local SURFACES=() WIDTHS=() LANGUAGES=() THEMES=()
    split_unique_csv "$SURFACES_CSV" "surfaces" SURFACES
    split_unique_csv "$WIDTHS_CSV" "widths" WIDTHS
    split_unique_csv "$LANGUAGES_CSV" "languages" LANGUAGES
    split_unique_csv "$THEMES_CSV" "themes" THEMES

    SURFACES_CSV="$(IFS=','; printf '%s' "${SURFACES[*]}")"
    WIDTHS_CSV="$(IFS=','; printf '%s' "${WIDTHS[*]}")"
    LANGUAGES_CSV="$(IFS=','; printf '%s' "${LANGUAGES[*]}")"
    THEMES_CSV="$(IFS=','; printf '%s' "${THEMES[*]}")"

    local s w l t
    for s in "${SURFACES[@]}"; do
        case "$s" in
            plugins|details|watchers|settings|firstrun|booru-gallery) ;;
            *) die "Unknown surface '$s' (valid: $ALL_SURFACES)" ;;
        esac
    done
    for w in "${WIDTHS[@]}"; do
        [[ "$w" =~ ^[0-9]+$ && "$w" -gt 0 ]] || die "Invalid width '$w' in --widths"
    done
    for l in "${LANGUAGES[@]}"; do
        [[ "$l" =~ ^[a-zA-Z]{2,3}(-[a-zA-Z0-9]+)?$ ]] || die "Invalid language code '$l' in --languages"
    done
    for t in "${THEMES[@]}"; do
        case "$t" in
            light|dark) ;;
            *) die "Invalid theme '$t' in --themes (valid: light, dark)" ;;
        esac
    done

    check_prerequisites
    validate_geometry_against_xvfb || exit 2

    OUTPUT="$(resolve_path_no_exists "$OUTPUT")"
    assert_safe_output_path "$OUTPUT" || exit 2
    if [[ "$DRY_RUN" -eq 0 && -e "$OUTPUT" ]]; then
        die "--output already exists: $OUTPUT (choose a fresh directory so prior evidence is preserved)"
    fi

    discover_assembly
    detect_execution_mode
    if [[ "$EFFECTIVE_MODE" == "direct-matrix" ]]; then
        STRICT_MATRIX=1
    fi

    local total_cells=$(( ${#SURFACES[@]} * ${#WIDTHS[@]} * ${#LANGUAGES[@]} * ${#THEMES[@]} ))
    info "Mode=$EFFECTIVE_MODE | Assembly=$ASSEMBLY"
    info "Output=$OUTPUT | Scale=${SCALE}x | WorkView=$WORK_VIEW | Timeout=${TIMEOUT}s"
    info "Matrix=${#SURFACES[@]} surfaces x ${#WIDTHS[@]} widths x ${#LANGUAGES[@]} languages x ${#THEMES[@]} themes = $total_cells cells"

    if [[ "$DRY_RUN" -eq 0 ]]; then
        mkdir -p "$OUTPUT/runs" "$OUTPUT/screenshots"
        chmod 0700 "$OUTPUT"
        RUN_LEDGER="$OUTPUT/runs/ledger.jsonl"
        : > "$RUN_LEDGER"
        write_matrix_plan
    fi

    if [[ "$EFFECTIVE_MODE" == "direct-matrix" ]]; then
        run_smoke_scenario \
            "direct-matrix" \
            "all" \
            "${DIRECT_MATRIX_INVOCATION[0]}" \
            "${DIRECT_MATRIX_INVOCATION[1]}" \
            "$OUTPUT/runs/direct-matrix" \
            "${DIRECT_MATRIX_INVOCATION[@]:2}" \
            "MEOWCHAN_UI_MATRIX_SURFACES=$SURFACES_CSV" \
            "MEOWCHAN_UI_MATRIX_WIDTHS=$WIDTHS_CSV" \
            "MEOWCHAN_UI_MATRIX_HEIGHT=$HEIGHT" \
            "MEOWCHAN_UI_MATRIX_LANGUAGES=$LANGUAGES_CSV" \
            "MEOWCHAN_UI_MATRIX_THEMES=$THEMES_CSV" \
            "MEOWCHAN_UI_MATRIX_VIEW=$WORK_VIEW" \
            "MEOWCHAN_UI_MATRIX_OUTPUT=__OUT_DIR__/matrix-shots"
    else
        # Reuse existing MeowChan.DesktopSmoke scenarios per selected surface.
        if array_contains "plugins" "${SURFACES[@]}"; then
            run_smoke_scenario \
                "plugins-captures" \
                "plugins" \
                "plugins" \
                "plugins+MEOWCHAN_PLUGIN_PAGE_CAPTURES_ONLY" \
                "$OUTPUT/runs/plugins" \
                "MEOWCHAN_PLUGIN_PAGE_CAPTURES_ONLY=1"
        fi

        if array_contains "details" "${SURFACES[@]}"; then
            run_smoke_scenario \
                "details-inspector" \
                "details" \
                "normal" \
                "normal+MEOWCHAN_DOWNLOADS_INSPECTOR_ONLY" \
                "$OUTPUT/runs/details" \
                "MEOWCHAN_DOWNLOADS_INSPECTOR_ONLY=1"
        fi

        if array_contains "watchers" "${SURFACES[@]}"; then
            run_smoke_scenario \
                "watchers-downloads" \
                "watchers" \
                "normal" \
                "normal+MEOWCHAN_DOWNLOADS_BOORU_WATCHERS_ONLY" \
                "$OUTPUT/runs/watchers" \
                "MEOWCHAN_DOWNLOADS_BOORU_WATCHERS_ONLY=1"
        fi

        if array_contains "settings" "${SURFACES[@]}"; then
            # Exact-width Settings captures via ReviewFixtureScenes (supports custom widths in de/en at 1x scale).
            if [[ "$SCALE" == "1" ]]; then
                for l in "${LANGUAGES[@]}"; do
                    if [[ "$l" == "de" || "$l" == "en" ]]; then
                        for t in "${THEMES[@]}"; do
                            for w in "${WIDTHS[@]}"; do
                                run_review_scene \
                                    "settings-review-${w}-${t}-${l}" \
                                    "settings" \
                                    "settings-${w}-${t}-${l}" \
                                    "0" \
                                    "$OUTPUT/runs/settings-review/settings-${w}-${t}-${l}"
                            done
                        done
                    fi
                done
            else
                warn "Skipping ReviewFixtureScenes exact-width settings cells because --scale is ${SCALE}x (ReviewFixtureScenes captures at 1x only)."
            fi

            # All Settings categories at 1440/900 in en/de, light/dark.
            run_smoke_scenario \
                "settings-categories" \
                "settings" \
                "normal" \
                "normal+MEOWCHAN_RULES_SETTINGS_CAPTURES_ONLY" \
                "$OUTPUT/runs/settings-categories" \
                "MEOWCHAN_RULES_SETTINGS_CAPTURES_ONLY=1"

            # Bundled preview languages (e.g. ru) in light/dark.
            local need_preview_langs=0
            for l in "${LANGUAGES[@]}"; do
                if [[ "$l" != "de" && "$l" != "en" ]]; then
                    need_preview_langs=1
                    break
                fi
            done
            if [[ "$need_preview_langs" -eq 1 ]]; then
                run_smoke_scenario \
                    "settings-preview-languages" \
                    "settings" \
                    "normal" \
                    "normal+MEOWCHAN_PREVIEW_LANGUAGES_ONLY" \
                    "$OUTPUT/runs/settings-preview-languages" \
                    "MEOWCHAN_PREVIEW_LANGUAGES_ONLY=1"
            fi
        fi

        if array_contains "firstrun" "${SURFACES[@]}"; then
            run_smoke_scenario \
                "firstrun-dialog-gallery" \
                "firstrun" \
                "normal" \
                "normal+MEOWCHAN_DIALOG_GALLERY_ONLY" \
                "$OUTPUT/runs/firstrun" \
                "MEOWCHAN_DIALOG_GALLERY_ONLY=1" \
                "MEOWCHAN_DIALOG_GALLERY_SCENES=frame-shell" \
                "MEOWCHAN_DIALOG_GALLERY_OUTPUT=__OUT_DIR__/dialog-gallery" \
                "MEOWCHAN_DIALOG_FRAME_EVIDENCE=__OUT_DIR__/dialog-frame-evidence"
        fi

        if array_contains "booru-gallery" "${SURFACES[@]}"; then
            run_smoke_scenario \
                "booru-gallery-workbench" \
                "booru-gallery" \
                "normal" \
                "normal+MEOWCHAN_BOORU_WORKBENCH_ONLY" \
                "$OUTPUT/runs/booru-gallery" \
                "MEOWCHAN_BOORU_WORKBENCH_ONLY=1" \
                "MEOWCHAN_BOORU_SHOTS=__OUT_DIR__/booru-shots"
        fi
    fi

    if [[ "$DRY_RUN" -eq 1 ]]; then
        info "Dry-run complete. No Xvfb, DBus, or DesktopSmoke processes were started."
        exit 0
    fi

    local summary_json
    summary_json="$(collect_and_index_results)"
    info "Manifest written: $OUTPUT/matrix-manifest.json"
    if [[ "$GENERATE_HTML" -eq 1 ]]; then
        info "Review page written: $OUTPUT/index.html"
    fi
    info "Summary: $summary_json"

    if [[ "$RUNS_FAILED" -gt 0 ]]; then
        printf 'ERROR: One or more smoke runs failed (%d failed). Inspect %s/matrix-manifest.json and per-run logs.\n' \
            "$RUNS_FAILED" "$OUTPUT" >&2
        exit 1
    fi

    if [[ "$STRICT_MATRIX" -eq 1 ]]; then
        python3 - "$OUTPUT/matrix-manifest.json" <<'PY'
import json, sys
doc = json.loads(open(sys.argv[1], encoding="utf-8").read())
if not doc.get("matrix_complete"):
    c = doc["counts"]
    print(
        f"STRICT MATRIX FAILED: {c['cells_exact']}/{c['cells_total']} exact cells "
        f"(uncovered={c['cells_uncovered']}, missing={c['cells_missing']}, failed={c['cells_failed']}).",
        file=sys.stderr,
    )
    sys.exit(1)
PY
    fi
}

main "$@"
