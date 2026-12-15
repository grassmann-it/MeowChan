#!/usr/bin/env bash
# Prepare and capture curated MeowChan 1.2.0 release gallery screenshots in an
# isolated Linux Xvfb + Openbox + DBus session over a neutral SFW demo profile.
#
# Reuses:
#   - tests/Fixtures/demo-profile/generate-demo-profile.py (neutral SFW fixture)
#   - scripts/ui/screenshot-matrix.sh (isolated matrix capture infrastructure)
#   - scripts/run-desktop-smoke.py (private Xvfb/Openbox/DBus/disposable profile)
#
# Never touches ~/.oChan*, ~/.config/MeowChan, oChan-120-dogfood, host DISPLAY,
# or Wayland. Never uses pkill -f. All reported sizes use IEC KiB/MiB/GiB units.
#
# Curated 1.2.0 motifs (default 9 motifs x 2 languages x 2 themes = 36 PNGs):
#   downloads-details  Downloads with docked Details inspector
#   reader             Thread reader with posts, replies & media sidebar
#   media-gallery      Media page / Gallery viewer with filmstrip & ratings
#   tagging            Tagging queue & quick-tag surface
#   booru-gallery      Booru search & inline gallery (SFW General-rated demo)
#   booru-watchers     Booru watchers overview (SFW demo watchers)
#   plugins            Sources & Plugins page
#   settings           Settings editor
#   status-performance Status / Statistics / Performance & Diagnostics page
#
# Documentation: docs/development/release-gallery.md

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd -P)"
MATRIX_SCRIPT="$SCRIPT_DIR/screenshot-matrix.sh"
SMOKE_RUNNER="$REPO_ROOT/scripts/run-desktop-smoke.py"
DEMO_GENERATOR="$REPO_ROOT/tests/Fixtures/demo-profile/generate-demo-profile.py"
DEFAULT_PUBLISH_DIR="$REPO_ROOT/Assets/screenshots/1.2.0"

readonly ALL_MOTIFS="downloads-details,reader,media-gallery,tagging,booru-gallery,booru-watchers,plugins,settings,status-performance"
readonly DEFAULT_LANGUAGES="en,de"
readonly DEFAULT_THEMES="light,dark"
readonly DEFAULT_WIDTH="1600"
readonly DEFAULT_HEIGHT="1000"
readonly DEFAULT_SCALE="1"
readonly DEFAULT_WORK_VIEW="Simple"
readonly DEFAULT_TIMEOUT="300"
readonly XVFB_MAX_WIDTH="3200"
readonly XVFB_MAX_HEIGHT="2000"
readonly WM_FLAKE_PATTERN='The isolated window manager (exited during startup|did not become ready)'

ASSEMBLY=""
OUTPUT=""
MOTIFS_CSV="$ALL_MOTIFS"
LANGUAGES_CSV="$DEFAULT_LANGUAGES"
THEMES_CSV="$DEFAULT_THEMES"
WIDTH="$DEFAULT_WIDTH"
HEIGHT="$DEFAULT_HEIGHT"
SCALE="$DEFAULT_SCALE"
WORK_VIEW="$DEFAULT_WORK_VIEW"
TIMEOUT="$DEFAULT_TIMEOUT"
MODE="auto"
GEOMETRY_POLICY="strict"
OPTIMIZER="auto"
PUBLISH_DIR=""
ACTIVATE_DOCS=0
STRICT=0
GENERATE_HTML=1
DRY_RUN=0
ACTIVE_CHILD_PID=""

usage() {
    cat <<'EOF'
Usage: scripts/ui/release-gallery.sh [ASSEMBLY_PATH] --output <fresh-dir> [options]

Capture curated MeowChan 1.2.0 release screenshots in a fixed 1600x1000 layout
(light and dark, English for README/Help.md and German for Help.md) using the
neutral SFW demo profile and isolated Linux Xvfb DesktopSmoke infrastructure,
followed by lossless PNG optimization.

Arguments:
  ASSEMBLY_PATH            Optional positional path to a built MeowChan.DesktopSmoke.dll
                           (equivalent to --assembly PATH).

Required (unless --activate-docs is used standalone):
  --output DIR             Fresh output directory (must not already exist;
                           never inside ~/.oChan*, ~/.config/MeowChan, or dogfood).

Options:
  --assembly PATH          Path to built MeowChan.DesktopSmoke.dll.
                           Default: auto-detect Release then Debug build under
                           tests/MeowChan.DesktopSmoke/bin/<Config>/net10.0/.
  --motifs LIST            Comma-separated subset of:
                             downloads-details,reader,media-gallery,tagging,
                             booru-gallery,booru-watchers,plugins,settings,
                             status-performance
                           Default: all 9 motifs.
  --languages LIST         Comma-separated UI languages (default: en,de).
  --themes LIST            Comma-separated themes: light,dark (default: light,dark).
  --width PX               Target window width in DIP (default: 1600).
  --height PX              Target window height in DIP (default: 1000).
  --scale FACTOR           Display scale factor: 1, 1.5, or 2 (default: 1).
  --work-view MODE         Work view: Barebones | Simple | Advanced (default: Simple).
  --mode MODE              Execution mode: auto | direct-gallery | smoke-reuse
                           Default: auto (uses direct-gallery if the assembly
                           registers scenario 'release-gallery', else smoke-reuse).
  --geometry-policy POL    How to handle reference captures whose pixel dimensions
                           differ from WxH in smoke-reuse mode:
                             strict  Keep original unedited pixels and record honest
                                     dimensions/status in gallery-manifest.json (default).
                             pad     Center smaller reference PNGs onto a theme-matched
                                     WxH canvas without scaling/distortion (marked
                                     geometry_adapted=true in manifest).
  --optimizer TOOL         Lossless PNG optimizer:
                             auto | oxipng | optipng | pngcrush | pillow | none
                           Default: auto (oxipng -> optipng -> pngcrush -> pillow/zlib).
  --publish-dir DIR        Copy curated optimized PNGs to DIR (e.g. Assets/screenshots/1.2.0)
                           after capture and optimization.
  --activate-docs          Verify all expected curated PNGs exist in Assets/screenshots/1.2.0
                           and uncomment the 1.2.0 placeholder blocks in README.md and
                           docs/Help.md. Can be combined with --publish-dir or run alone.
  --strict                 Exit non-zero if any motif x language x theme cell is missing
                           or does not match exact WxH pixel dimensions.
  --timeout SECONDS        Per-runner timeout in seconds (default: 300).
  --no-html                Skip generating index.html (still writes gallery-manifest.json).
  --dry-run                Validate inputs, print planned demo-profile and capture
                           commands without starting Xvfb, DBus, or dotnet.
  -h, --help               Show this help and exit.

Build prerequisite (run separately before invoking this script):
  dotnet build tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj -c Release

Examples:
  # Preview planned commands without starting any GUI or build:
  scripts/ui/release-gallery.sh \
    tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
    --output artifacts/release-gallery-preview --dry-run

  # Capture and optimize curated 1.2.0 gallery into a staging folder for Opus review:
  scripts/ui/release-gallery.sh \
    tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
    --output artifacts/release-gallery-1.2.0

  # Promote verified PNGs into Assets/screenshots/1.2.0 and activate README/Help.md blocks:
  scripts/ui/release-gallery.sh \
    tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
    --output artifacts/release-gallery-1.2.0 \
    --publish-dir Assets/screenshots/1.2.0 --activate-docs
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
    printf '[release-gallery] %s\n' "$*"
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
    warn "Interrupted; forwarding SIGTERM to active child process (if any)."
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
            --motifs)
                [[ $# -ge 2 ]] || die "--motifs requires a value"
                MOTIFS_CSV="$2"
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
            --width)
                [[ $# -ge 2 ]] || die "--width requires a value"
                WIDTH="$2"
                shift 2
                ;;
            --height)
                [[ $# -ge 2 ]] || die "--height requires a value"
                HEIGHT="$2"
                shift 2
                ;;
            --scale)
                [[ $# -ge 2 ]] || die "--scale requires a value"
                SCALE="$2"
                shift 2
                ;;
            --work-view)
                [[ $# -ge 2 ]] || die "--work-view requires a value"
                WORK_VIEW="$2"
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
            --geometry-policy)
                [[ $# -ge 2 ]] || die "--geometry-policy requires a value"
                GEOMETRY_POLICY="$2"
                shift 2
                ;;
            --optimizer)
                [[ $# -ge 2 ]] || die "--optimizer requires a value"
                OPTIMIZER="$2"
                shift 2
                ;;
            --publish-dir)
                [[ $# -ge 2 ]] || die "--publish-dir requires a value"
                PUBLISH_DIR="$2"
                shift 2
                ;;
            --activate-docs)
                ACTIVATE_DOCS=1
                shift
                ;;
            --strict)
                STRICT=1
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
            -*)
                die "Unknown option: $1 (use --help for usage)"
                ;;
            *)
                if [[ -z "$ASSEMBLY" ]]; then
                    ASSEMBLY="$1"
                    shift
                else
                    die "Unexpected positional argument: $1 (assembly already set to '$ASSEMBLY')"
                fi
                ;;
        esac
    done
}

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

assert_safe_path() {
    local label="$1"
    local resolved="$2"
    python3 - "$label" "$resolved" "${HOME:-}" <<'PY'
import sys
from pathlib import Path

label, raw_target, home_arg = sys.argv[1:]
target = Path(raw_target).resolve(strict=False)
home = Path(home_arg).resolve(strict=False) if home_arg else None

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
        print(f"Refusing {label} inside protected user profile path: {target} (protected: {bad})", file=sys.stderr)
        sys.exit(1)

if any(part == "oChan-120-dogfood" or part.startswith(".oChan") for part in target.parts):
    print(f"Refusing {label} touching protected dogfood/profile directory: {target}", file=sys.stderr)
    sys.exit(1)
PY
}

validate_geometry() {
    python3 - "$WIDTH" "$HEIGHT" "$SCALE" "$XVFB_MAX_WIDTH" "$XVFB_MAX_HEIGHT" <<'PY'
import math, sys

w, h, scale, max_w, max_h = int(sys.argv[1]), int(sys.argv[2]), float(sys.argv[3]), int(sys.argv[4]), int(sys.argv[5])
if w < 640:
    print(f"--width {w} is below MeowChan's minimum width (640 DIP).", file=sys.stderr)
    sys.exit(1)
if h < 480:
    print(f"--height {h} is below MeowChan's minimum height (480 DIP).", file=sys.stderr)
    sys.exit(1)
if math.ceil(w * scale) > max_w or math.ceil(h * scale) > max_h:
    print(
        f"Requested {w}x{h} DIP at scale {scale:g}x requires {math.ceil(w*scale)}x{math.ceil(h*scale)} px, "
        f"exceeding the private Xvfb screen of {max_w}x{max_h} px.",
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

    die "No built MeowChan.DesktopSmoke.dll found. Pass the built stand as positional argument or --assembly PATH."
}

check_prerequisites() {
    if [[ "$(uname -s)" != "Linux" ]]; then
        die "scripts/ui/release-gallery.sh requires Linux with private Xvfb/Openbox/DBus isolation."
    fi
    [[ -f "$MATRIX_SCRIPT" ]] || die "Missing screenshot matrix script: $MATRIX_SCRIPT"
    [[ -f "$SMOKE_RUNNER" ]] || die "Missing smoke runner: $SMOKE_RUNNER"
    [[ -f "$DEMO_GENERATOR" ]] || die "Missing neutral demo profile generator: $DEMO_GENERATOR"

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
            die "Required isolated Linux Xvfb tools missing: ${missing[*]}"
        fi
    fi

    if [[ "$OPTIMIZER" != "auto" && "$OPTIMIZER" != "pillow" && "$OPTIMIZER" != "none" ]]; then
        if ! command -v "$OPTIMIZER" >/dev/null 2>&1; then
            if [[ "$DRY_RUN" -eq 1 ]]; then
                warn "Requested optimizer '$OPTIMIZER' is not installed on PATH."
            else
                die "Requested --optimizer '$OPTIMIZER' was not found on PATH."
            fi
        fi
    fi
}

detect_execution_mode() {
    DIRECT_GALLERY_INVOCATION=(normal release-gallery)
    if [[ "$MODE" == "smoke-reuse" ]]; then
        EFFECTIVE_MODE="smoke-reuse"
        return 0
    fi

    if [[ ! -f "$ASSEMBLY" ]]; then
        if [[ "$MODE" == "direct-gallery" ]]; then
            if [[ "$DRY_RUN" -eq 1 ]]; then
                EFFECTIVE_MODE="direct-gallery"
                return 0
            fi
            die "Cannot verify release-gallery scenario: assembly does not exist ($ASSEMBLY)"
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
    if entry.get("id") == "release-gallery" and not entry.get("error") and not entry.get("skip"):
        print(entry["mode"], entry["scenario"], *entry["environment"], sep="\n")
        sys.exit(0)
sys.exit(1)')"; then
            mapfile -t DIRECT_GALLERY_INVOCATION <<< "$invocation"
            has_direct=1
        fi
    fi

    if [[ "$MODE" == "direct-gallery" ]]; then
        if [[ "$DRY_RUN" -eq 0 && "$has_direct" -eq 0 ]]; then
            die "Requested --mode direct-gallery, but '$ASSEMBLY' does not register scenario 'release-gallery'. Use --mode smoke-reuse or build a revision with ReleaseGalleryChecks."
        fi
        EFFECTIVE_MODE="direct-gallery"
    else
        if [[ "$has_direct" -eq 1 ]]; then
            EFFECTIVE_MODE="direct-gallery"
        else
            EFFECTIVE_MODE="smoke-reuse"
        fi
    fi
}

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

RUN_LEDGER=""
RUNS_PASSED=0
RUNS_FAILED=0

run_isolated_step() {
    local step_id="$1"
    local kind="$2"
    local out_dir="$3"
    shift 3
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
        local item dry_env=() dry_argv=()
        for item in ${env_overrides[@]+"${env_overrides[@]}"}; do
            dry_env+=("${item//__OUT_DIR__/$out_dir}")
        done
        for item in "${runner_argv[@]}"; do
            dry_argv+=("${item//__OUT_DIR__/$out_dir}")
        done
        printf '[dry-run] %-26s (%s) -> ' "$step_id" "$kind"
        if [[ ${#dry_env[@]} -gt 0 ]]; then
            printf '%q ' "${dry_env[@]}"
        fi
        printf '%q ' "${dry_argv[@]}"
        printf '\n'
        return 0
    fi

    local attempt=1 max_attempts=2 final_rc=1 final_dir="$out_dir" final_log="" retried=0
    while [[ $attempt -le $max_attempts ]]; do
        local attempt_dir="$out_dir"
        if [[ $attempt -eq 2 ]]; then
            attempt_dir="${out_dir}-retry"
            retried=1
            warn "$step_id hit known Openbox startup flake; retrying once in $attempt_dir"
        fi
        local attempt_log="${attempt_dir}.runner.log"
        mkdir -p "$(dirname "$attempt_dir")"

        local resolved_env=() resolved_argv=() item
        for item in ${env_overrides[@]+"${env_overrides[@]}"}; do
            resolved_env+=("${item//__OUT_DIR__/$attempt_dir}")
        done
        for item in "${runner_argv[@]}"; do
            resolved_argv+=("${item//__OUT_DIR__/$attempt_dir}")
        done

        info "Running $step_id ($kind, attempt $attempt)..."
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

    python3 - "$RUN_LEDGER" "$step_id" "$kind" "$final_dir" "$final_log" "$final_rc" "$retried" <<'PY'
import json, sys
ledger, step_id, kind, out_dir, log_path, rc, retried = sys.argv[1:]
rec = {
    "id": step_id,
    "kind": kind,
    "output_dir": out_dir,
    "runner_log": log_path,
    "exit_code": int(rc),
    "passed": int(rc) == 0,
    "retried_wm_flake": bool(int(retried)),
}
with open(ledger, "a", encoding="utf-8") as fh:
    fh.write(json.dumps(rec, ensure_ascii=False) + "\n")
PY
}

curate_and_optimize() {
    python3 - "$OUTPUT" "$RUN_LEDGER" "$EFFECTIVE_MODE" "$MOTIFS_CSV" "$LANGUAGES_CSV" "$THEMES_CSV" \
        "$WIDTH" "$HEIGHT" "$SCALE" "$GEOMETRY_POLICY" "$OPTIMIZER" "$GENERATE_HTML" "$ASSEMBLY" "$REPO_ROOT" "$PUBLISH_DIR" <<'PY'
from __future__ import annotations

import datetime
import hashlib
import html
import itertools
import json
import shutil
import struct
import subprocess
import sys
from pathlib import Path

try:
    from PIL import Image
except ImportError:
    Image = None

(
    output_arg, ledger_arg, mode, motifs_csv, languages_csv, themes_csv,
    width_arg, height_arg, scale_arg, geom_policy, optimizer_pref,
    gen_html_arg, assembly_arg, repo_root_arg, publish_dir_arg
) = sys.argv[1:]

output = Path(output_arg).resolve()
ledger_path = Path(ledger_arg)
motifs = [x.strip() for x in motifs_csv.split(",") if x.strip()]
languages = [x.strip() for x in languages_csv.split(",") if x.strip()]
themes = [x.strip() for x in themes_csv.split(",") if x.strip()]
target_w = int(width_arg)
target_h = int(height_arg)
scale = float(scale_arg)
expected_px_w = round(target_w * scale)
expected_px_h = round(target_h * scale)
gen_html = bool(int(gen_html_arg))
publish_dir = Path(publish_dir_arg).resolve() if publish_dir_arg else None

MOTIF_META = {
    "downloads-details": ("Downloads with Details", "Downloads mit Details"),
    "reader": ("Thread Reader", "Thread-Leser"),
    "media-gallery": ("Media & Gallery", "Medien-Galerie"),
    "tagging": ("Tagging Queue & Panel", "Tagging"),
    "booru-gallery": ("Booru Search & Gallery", "Booru-Galerie"),
    "booru-watchers": ("Booru Watchers", "Booru-Watcher"),
    "plugins": ("Sources & Plugins", "Pluginseite"),
    "settings": ("Settings", "Einstellungen"),
    "status-performance": ("Status & Performance", "Status & Leistung"),
}


def fmt_iec(num_bytes: int) -> str:
    if num_bytes >= 1024 * 1024:
        return f"{num_bytes / (1024 * 1024):.2f} MiB"
    if num_bytes >= 1024:
        return f"{num_bytes / 1024:.1f} KiB"
    return f"{num_bytes} B"


def png_size(path: Path) -> tuple[int | None, int | None]:
    try:
        hdr = path.read_bytes()[:24]
        if len(hdr) >= 24 and hdr[:8] == b"\x89PNG\r\n\x1a\n" and hdr[12:16] == b"IHDR":
            w, h = struct.unpack(">II", hdr[16:24])
            return int(w), int(h)
    except OSError:
        pass
    return None, None


def sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def adapt_geometry_if_requested(dest: Path, theme: str) -> tuple[bool, int | None, int | None]:
    pw, ph = png_size(dest)
    if geom_policy != "pad" or pw is None or ph is None:
        return False, pw, ph
    if pw == expected_px_w and ph == expected_px_h:
        return False, pw, ph
    if pw > expected_px_w or ph > expected_px_h or Image is None:
        return False, pw, ph
    bg = (24, 24, 27) if theme == "dark" else (244, 244, 245)
    with Image.open(dest) as src:
        rgb = src.convert("RGBA")
        canvas = Image.new("RGBA", (expected_px_w, expected_px_h), (*bg, 255))
        x = (expected_px_w - pw) // 2
        y = (expected_px_h - ph) // 2
        canvas.alpha_composite(rgb, dest=(x, y))
        canvas.convert("RGB").save(dest, format="PNG", optimize=True, compress_level=9)
    nw, nh = png_size(dest)
    return True, nw, nh


def optimize_png(path: Path, pref: str) -> tuple[str, int, int]:
    before = path.stat().st_size
    if pref == "none":
        return "none", before, before

    def try_tool(name: str, cmd: list[str]) -> bool:
        if not shutil.which(name):
            return False
        res = subprocess.run(cmd, capture_output=True, text=True, check=False)
        return res.returncode == 0 and path.is_file() and path.stat().st_size > 0

    used = "none"
    if pref in ("auto", "oxipng") and try_tool("oxipng", ["oxipng", "-o", "4", "--strip", "safe", "--quiet", str(path)]):
        used = "oxipng"
    elif pref in ("auto", "optipng") and try_tool("optipng", ["optipng", "-o4", "-strip", "all", "-quiet", str(path)]):
        used = "optipng"
    elif pref in ("auto", "pngcrush"):
        tmp = path.with_suffix(".crush.png")
        if try_tool("pngcrush", ["pngcrush", "-q", "-rem", "alla", "-brute", str(path), str(tmp)]):
            if tmp.is_file() and tmp.stat().st_size <= before:
                tmp.replace(path)
            else:
                tmp.unlink(missing_ok=True)
            used = "pngcrush"
    if used == "none" and pref in ("auto", "pillow") and Image is not None:
        tmp = path.with_suffix(".opt.png")
        with Image.open(path) as img:
            img.save(tmp, format="PNG", optimize=True, compress_level=9)
        if tmp.is_file() and tmp.stat().st_size < before:
            tmp.replace(path)
        else:
            tmp.unlink(missing_ok=True)
        used = "pillow-zlib9"

    after = path.stat().st_size
    return used, before, after


runs = []
if ledger_path.is_file():
    for line in ledger_path.read_text(encoding="utf-8").splitlines():
        if line.strip():
            runs.append(json.loads(line))
runs_by_id = {r["id"]: r for r in runs}


def find_direct_shot(motif: str, lang: str, theme: str) -> tuple[Path | None, str]:
    run = runs_by_id.get("direct-gallery")
    if not run:
        return None, ""
    shots_dir = Path(run["output_dir"]) / "gallery-shots"
    for candidate in (
        shots_dir / f"{motif}-{lang}-{theme}.png",
        shots_dir / motif / f"{motif}-{lang}-{theme}.png",
        shots_dir / f"{motif}-{target_w}x{target_h}-{lang}-{theme}.png",
    ):
        if candidate.is_file():
            return candidate, "direct-gallery"
    return None, ""


def find_smoke_reuse_shot(motif: str, lang: str, theme: str) -> tuple[Path | None, str, str]:
    """Select the highest-fidelity screenshot produced by existing screenshot-matrix/DesktopSmoke runs."""
    theme_cap = "Dark" if theme == "dark" else "Light"
    ui_run = runs_by_id.get("ui-catalog-curated")
    ui_dir = (Path(ui_run["output_dir"]) / "ui-catalog") if ui_run else None
    mx_run = runs_by_id.get("matrix-reuse")
    mx_dir = (Path(mx_run["output_dir"]) / "screenshots") if mx_run else None
    st_run = runs_by_id.get("status-statistics")
    st_dir = (Path(st_run["output_dir"]) / "smoke" / "normal") if st_run else None

    def first_existing(candidates: list[tuple[Path | None, str, str]]) -> tuple[Path | None, str, str]:
        for path, src_run, note in candidates:
            if path is not None and path.is_file():
                return path, src_run, note
        return None, "", ""

    def ui(key: str) -> Path | None:
        if ui_dir is None:
            return None
        return ui_dir / f"{key}__standard-1380x850__{theme_cap}-{lang}.png"

    if motif == "downloads-details":
        cands: list[tuple[Path | None, str, str]] = []
        if mx_dir is not None and lang == "en":
            cands.append((mx_dir / "details" / f"smoke-downloads-inspector-post-{theme}.png", "matrix-reuse", "DownloadsInspectorChecks (1440x920, docked post inspector, en)"))
            cands.append((mx_dir / "details" / f"smoke-downloads-inspector-media-{theme}.png", "matrix-reuse", "DownloadsInspectorChecks (1440x920, docked media inspector, en)"))
        cands.append((ui("page-downloads"), "ui-catalog-curated", f"UiCatalog page-downloads ({lang}/{theme}, 1380x850)"))
        return first_existing(cands)

    if motif == "reader":
        return first_existing([
            (ui("reader-sidebar"), "ui-catalog-curated", f"UiCatalog reader-sidebar ({lang}/{theme}, 1380x850)"),
            (ui("page-reader"), "ui-catalog-curated", f"UiCatalog page-reader ({lang}/{theme}, 1380x850)"),
        ])

    if motif == "media-gallery":
        return first_existing([
            (ui("gallery-filmstrip"), "ui-catalog-curated", f"UiCatalog gallery-filmstrip ({lang}/{theme}, 1380x850)"),
            (ui("page-gallery"), "ui-catalog-curated", f"UiCatalog page-gallery ({lang}/{theme}, 1380x850)"),
            (ui("page-media"), "ui-catalog-curated", f"UiCatalog page-media ({lang}/{theme}, 1380x850)"),
        ])

    if motif == "tagging":
        return first_existing([
            (ui("page-tagging"), "ui-catalog-curated", f"UiCatalog page-tagging ({lang}/{theme}, 1380x850)"),
            (ui("gallery-tagging-mode"), "ui-catalog-curated", f"UiCatalog gallery-tagging-mode ({lang}/{theme}, 1380x850)"),
        ])

    if motif == "booru-gallery":
        cands = []
        if mx_dir is not None and lang == "en" and theme == "light":
            cands.append((mx_dir / "booru-gallery" / "booru-gallery-toolbar-light.png", "matrix-reuse", "BooruWorkbenchChecks.Gallery (1380x850, en/light)"))
        cands.append((ui("page-booru"), "ui-catalog-curated", f"UiCatalog page-booru ({lang}/{theme}, 1380x850)"))
        return first_existing(cands)

    if motif == "booru-watchers":
        cands = [(ui("page-booru-watchers"), "ui-catalog-curated", f"UiCatalog page-booru-watchers ({lang}/{theme}, 1380x850)")]
        if mx_dir is not None and lang == "en":
            cands.append((mx_dir / "watchers" / "smoke-downloads-booru-watchers-wide.png", "matrix-reuse", "DownloadsBooruWatcherChecks (1340x850, en)"))
        return first_existing(cands)

    if motif == "plugins":
        cands = []
        if mx_dir is not None:
            cands.append((mx_dir / "plugins" / f"smoke-sources-page-1440-source-{lang}-{theme}.png", "matrix-reuse", f"PluginPageCaptureChecks (1440x920, {lang}/{theme})"))
            cands.append((mx_dir / "plugins" / f"smoke-sources-page-1440-initial-all-{lang}-{theme}.png", "matrix-reuse", f"PluginPageCaptureChecks initial ({lang}/{theme})"))
        cands.append((ui("page-plugins"), "ui-catalog-curated", f"UiCatalog page-plugins ({lang}/{theme}, 1380x850)"))
        cands.append((ui("page-sources"), "ui-catalog-curated", f"UiCatalog page-sources ({lang}/{theme}, 1380x850)"))
        return first_existing(cands)

    if motif == "settings":
        cands = []
        if mx_dir is not None:
            cands.append((mx_dir / "settings" / f"settings-{target_w}x920-{lang}-{theme}.png", "matrix-reuse", f"screenshot-matrix ReviewFixtureScenes ({target_w}x920, {lang}/{theme})"))
            cands.append((mx_dir / "settings" / f"smoke-settings-interface-1440-{lang}-{theme}.png", "matrix-reuse", f"RulesSettingsCaptureChecks (1440x920, {lang}/{theme})"))
        cands.append((ui("page-settings"), "ui-catalog-curated", f"UiCatalog page-settings ({lang}/{theme}, 1380x850)"))
        return first_existing(cands)

    if motif == "status-performance":
        cands = []
        if st_dir is not None:
            if lang == "de" and theme == "light":
                cands.append((st_dir / "smoke-stats-page-light-de.png", "status-statistics", "StatisticsChecks live synthetic traffic graph (de/light)"))
            elif lang == "en":
                cands.append((st_dir / f"smoke-stats-page-{theme}.png", "status-statistics", f"StatisticsChecks live synthetic traffic graph (en/{theme})"))
        cands.append((ui("page-status-statistics"), "ui-catalog-curated", f"UiCatalog page-status-statistics ({lang}/{theme}, 1380x850)"))
        cands.append((ui("page-status-diagnostics"), "ui-catalog-curated", f"UiCatalog page-status-diagnostics ({lang}/{theme}, 1380x850)"))
        return first_existing(cands)

    return None, "", ""


curated_dir = output / "curated"
curated_dir.mkdir(parents=True, exist_ok=True)

entries = []
total_before = 0
total_after = 0

for motif, lang, theme in itertools.product(motifs, languages, themes):
    filename = f"{motif}-{lang}-{theme}.png"
    target_file = curated_dir / filename
    if mode == "direct-gallery":
        src_path, src_run = find_direct_shot(motif, lang, theme)
        note = f"Direct release-gallery capture ({target_w}x{target_h}, {lang}/{theme})"
    else:
        src_path, src_run, note = find_smoke_reuse_shot(motif, lang, theme)

    if src_path is None:
        entries.append({
            "id": f"{motif}-{lang}-{theme}",
            "motif": motif,
            "language": lang,
            "theme": theme,
            "file": f"curated/{filename}",
            "publish_path": f"Assets/screenshots/1.2.0/{filename}",
            "status": "missing",
            "reason": "No matching capture produced by runner.",
        })
        continue

    shutil.copy2(src_path, target_file)
    orig_w, orig_h = png_size(target_file)
    adapted, final_w, final_h = adapt_geometry_if_requested(target_file, theme)
    opt_used, b_before, b_after = optimize_png(target_file, optimizer_pref)
    total_before += b_before
    total_after += b_after
    exact_geom = (
        final_w is not None and final_h is not None
        and abs(final_w - expected_px_w) <= 2 and abs(final_h - expected_px_h) <= 2
    )
    status = "exact" if (exact_geom and not adapted) else ("adapted_canvas" if adapted else "reference_size")
    entries.append({
        "id": f"{motif}-{lang}-{theme}",
        "motif": motif,
        "language": lang,
        "theme": theme,
        "file": f"curated/{filename}",
        "publish_path": f"Assets/screenshots/1.2.0/{filename}",
        "status": status,
        "source_run": src_run,
        "source_file": src_path.relative_to(output).as_posix() if src_path.is_relative_to(output) else str(src_path),
        "source_pixel_width": orig_w,
        "source_pixel_height": orig_h,
        "pixel_width": final_w,
        "pixel_height": final_h,
        "geometry_adapted": adapted,
        "optimizer": opt_used,
        "bytes_before": b_before,
        "bytes_after": b_after,
        "size_iec": fmt_iec(b_after),
        "sha256": sha256_file(target_file),
        "note": note,
    })

git_head = None
try:
    res = subprocess.run(["git", "--no-pager", "-C", repo_root_arg, "rev-parse", "HEAD"],
                         capture_output=True, text=True, timeout=5, check=False)
    if res.returncode == 0:
        git_head = res.stdout.strip()
except OSError:
    pass

asm_path = Path(assembly_arg)
asm_sha = sha256_file(asm_path) if asm_path.is_file() else None

counts = {
    "total": len(entries),
    "exact": sum(e["status"] == "exact" for e in entries),
    "adapted_canvas": sum(e["status"] == "adapted_canvas" for e in entries),
    "reference_size": sum(e["status"] == "reference_size" for e in entries),
    "missing": sum(e["status"] == "missing" for e in entries),
    "bytes_before": total_before,
    "bytes_after": total_after,
    "saved_iec": fmt_iec(max(0, total_before - total_after)),
    "total_iec": fmt_iec(total_after),
}

manifest = {
    "schema_version": 1,
    "release": "1.2.0",
    "generated_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
    "repository_head": git_head,
    "mode": mode,
    "geometry_policy": geom_policy,
    "target_window_dip": {"width": target_w, "height": target_h, "scale": scale},
    "assembly": str(asm_path),
    "assembly_sha256": asm_sha,
    "demo_profile": "demo-profile",
    "privacy": "Neutral SFW demo profile only; no personal profile or NSFW content.",
    "counts": counts,
    "runs": runs,
    "entries": entries,
}

manifest_path = output / "gallery-manifest.json"
tmp_manifest = manifest_path.with_suffix(".json.tmp")
tmp_manifest.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
tmp_manifest.replace(manifest_path)

if publish_dir is not None:
    publish_dir.mkdir(parents=True, exist_ok=True)
    published = 0
    for item in entries:
        if item["status"] != "missing":
            shutil.copy2(output / item["file"], publish_dir / Path(item["file"]).name)
            published += 1
    pub_manifest = publish_dir / "gallery-manifest.json"
    pub_manifest.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"[release-gallery] Published {published} optimized PNG(s) into {publish_dir}", file=sys.stderr)

if gen_html:
    e = html.escape
    parts = [
        "<!doctype html><html lang=\"de\"><head><meta charset=\"utf-8\">",
        "<title>MeowChan 1.2.0 — Release-Screenshot-Galerie</title>",
        "<style>",
        "body{font:14px/1.45 system-ui,-apple-system,sans-serif;margin:24px;background:#f4f4f5;color:#18181b}",
        "h1{margin:0 0 6px}h2{margin:30px 0 10px;border-bottom:2px solid #a1a1aa;padding-bottom:4px}",
        ".meta{font-size:12px;color:#52525b;margin:0 0 14px}",
        ".summary{display:flex;flex-wrap:wrap;gap:12px;margin:14px 0}",
        ".card{background:#fff;border:1px solid #d4d4d8;border-radius:8px;padding:10px 14px;min-width:140px}",
        ".card b{display:block;font-size:20px}.ok{color:#15803d}.warn{color:#b45309}.err{color:#b91c1c}",
        ".grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(420px,1fr));gap:14px}",
        "figure{margin:0;background:#fff;border:1px solid #d4d4d8;border-radius:6px;padding:8px}",
        "figure.dark{background:#27272a;color:#e4e4e7;border-color:#3f3f46}",
        "img{max-width:100%;height:auto;display:block;margin:0 auto;border:1px solid #8883}",
        "figcaption{font-size:12px;margin-top:6px;word-break:break-word}code{font-size:11px}",
        "</style></head><body>",
        "<h1>MeowChan 1.2.0 — Kuratierte Release-Screenshot-Galerie</h1>",
        f"<p class=\"meta\">Modus: <code>{e(mode)}</code> &middot; Zielgröße: {target_w}x{target_h} DIP (@{scale:g}x) &middot; "
        f"Stand: {e(manifest['generated_utc'])} &middot; Gesamtgröße: {e(counts['total_iec'])} (gespart: {e(counts['saved_iec'])})</p>",
        "<div class=\"summary\">",
        f"<div class=\"card\"><b class=\"ok\">{counts['exact']}</b>Exakt {expected_px_w}x{expected_px_h} px</div>",
        f"<div class=\"card\"><b class=\"warn\">{counts['reference_size'] + counts['adapted_canvas']}</b>Referenz / angepasst</div>",
        f"<div class=\"card\"><b class=\"{'ok' if counts['missing'] == 0 else 'err'}\">{counts['missing']}</b>Fehlend</div>",
        f"<div class=\"card\"><b>{e(counts['total_iec'])}</b>Optimierte PNGs gesamt</div>",
        "</div>",
    ]
    for motif in motifs:
        label_en, label_de = MOTIF_META.get(motif, (motif, motif))
        parts.append(f"<h2>{e(label_de)} / {e(label_en)} (<code>{e(motif)}</code>)</h2><div class=\"grid\">")
        for item in [x for x in entries if x["motif"] == motif]:
            if item["status"] == "missing":
                parts.append(f"<figure><figcaption class=\"err\"><b>{e(item['id'])}</b> — FEHLEND: {e(item['reason'])}</figcaption></figure>")
            else:
                cls = "dark" if item["theme"] == "dark" else ""
                parts.append(
                    f"<figure class=\"{cls}\"><a href=\"{e(item['file'])}\"><img loading=\"lazy\" src=\"{e(item['file'])}\" alt=\"{e(item['id'])}\"></a>"
                    f"<figcaption><b>{e(Path(item['file']).name)}</b> &middot; {item['pixel_width']}x{item['pixel_height']} px &middot; "
                    f"{e(item['size_iec'])} ({e(item['optimizer'])})<br>Status: <code>{e(item['status'])}</code> &middot; {e(item['note'])}</figcaption></figure>"
                )
        parts.append("</div>")
    parts.append("</body></html>\n")
    (output / "index.html").write_text("\n".join(parts), encoding="utf-8")

print(json.dumps(counts, ensure_ascii=False))
PY
}

activate_doc_placeholders() {
    local target_dir="${PUBLISH_DIR:-$DEFAULT_PUBLISH_DIR}"
    python3 - "$REPO_ROOT" "$target_dir" "$MOTIFS_CSV" "$LANGUAGES_CSV" "$THEMES_CSV" "$DRY_RUN" <<'PY'
import re, sys
from pathlib import Path

repo_root = Path(sys.argv[1]).resolve()
assets_dir = Path(sys.argv[2]).resolve()
motifs = [x.strip() for x in sys.argv[3].split(",") if x.strip()]
languages = [x.strip() for x in sys.argv[4].split(",") if x.strip()]
themes = [x.strip() for x in sys.argv[5].split(",") if x.strip()]
dry_run = bool(int(sys.argv[6]))

missing = []
for m in motifs:
    for l in languages:
        for t in themes:
            f = assets_dir / f"{m}-{l}-{t}.png"
            if not f.is_file():
                missing.append(str(f))

if missing:
    print(f"ERROR: Cannot activate doc placeholders; {len(missing)} PNG(s) missing under {assets_dir}:", file=sys.stderr)
    for item in missing[:10]:
        print(f"  - {item}", file=sys.stderr)
    sys.exit(1)

pattern = re.compile(
    r"(<!-- RELEASE-GALLERY-1\.2\.0:START(?::[a-z0-9-]+)? -->\n)<!--\n(.*?)\n-->(\n<!-- RELEASE-GALLERY-1\.2\.0:END -->)",
    re.DOTALL,
)

for rel in ("README.md", "docs/Help.md"):
    path = repo_root / rel
    text = path.read_text(encoding="utf-8")
    updated, count = pattern.subn(r"\1\2\3", text)
    if dry_run:
        print(f"[dry-run] Would activate {count} release-gallery placeholder block(s) in {rel}")
    elif count > 0:
        tmp = path.with_suffix(path.suffix + ".tmp")
        tmp.write_text(updated, encoding="utf-8")
        tmp.replace(path)
        print(f"[release-gallery] Activated {count} placeholder block(s) in {rel}")
    else:
        print(f"[release-gallery] No pending commented blocks found in {rel}")
PY
}

main() {
    parse_args "$@"

    local MOTIFS=() LANGUAGES=() THEMES=()
    split_unique_csv "$MOTIFS_CSV" "motifs" MOTIFS
    split_unique_csv "$LANGUAGES_CSV" "languages" LANGUAGES
    split_unique_csv "$THEMES_CSV" "themes" THEMES

    MOTIFS_CSV="$(IFS=','; printf '%s' "${MOTIFS[*]}")"
    LANGUAGES_CSV="$(IFS=','; printf '%s' "${LANGUAGES[*]}")"
    THEMES_CSV="$(IFS=','; printf '%s' "${THEMES[*]}")"

    local m l t
    for m in "${MOTIFS[@]}"; do
        case "$m" in
            downloads-details|reader|media-gallery|tagging|booru-gallery|booru-watchers|plugins|settings|status-performance) ;;
            *) die "Unknown motif '$m' (valid: $ALL_MOTIFS)" ;;
        esac
    done
    for l in "${LANGUAGES[@]}"; do
        [[ "$l" =~ ^[a-zA-Z]{2,3}(-[a-zA-Z0-9]+)?$ ]] || die "Invalid language '$l'"
    done
    for t in "${THEMES[@]}"; do
        case "$t" in
            light|dark) ;;
            *) die "Invalid theme '$t' (valid: light, dark)" ;;
        esac
    done

    # Allow standalone --activate-docs after manual curation without re-running captures.
    if [[ "$ACTIVATE_DOCS" -eq 1 && -z "$OUTPUT" ]]; then
        if [[ -n "$PUBLISH_DIR" ]]; then
            PUBLISH_DIR="$(resolve_path_no_exists "$PUBLISH_DIR")"
            assert_safe_path "--publish-dir" "$PUBLISH_DIR" || exit 2
        fi
        activate_doc_placeholders
        exit 0
    fi

    [[ -n "$OUTPUT" ]] || die "--output DIR is required (use --help for usage)"
    case "$MODE" in
        auto|direct-gallery|smoke-reuse) ;;
        *) die "Invalid --mode '$MODE' (expected: auto, direct-gallery, smoke-reuse)" ;;
    esac
    case "$GEOMETRY_POLICY" in
        strict|pad) ;;
        *) die "Invalid --geometry-policy '$GEOMETRY_POLICY' (expected: strict, pad)" ;;
    esac
    case "$OPTIMIZER" in
        auto|oxipng|optipng|pngcrush|pillow|none) ;;
        *) die "Invalid --optimizer '$OPTIMIZER'" ;;
    esac
    case "$SCALE" in
        1|1.5|2) ;;
        *) die "Invalid --scale '$SCALE' (expected: 1, 1.5, or 2)" ;;
    esac
    case "$WORK_VIEW" in
        Barebones|Simple|Advanced) ;;
        *) die "Invalid --work-view '$WORK_VIEW' (expected: Barebones, Simple, or Advanced)" ;;
    esac
    [[ "$WIDTH" =~ ^[0-9]+$ && "$WIDTH" -gt 0 ]] || die "--width must be a positive integer"
    [[ "$HEIGHT" =~ ^[0-9]+$ && "$HEIGHT" -gt 0 ]] || die "--height must be a positive integer"
    [[ "$TIMEOUT" =~ ^[0-9]+$ && "$TIMEOUT" -gt 0 ]] || die "--timeout must be a positive integer"

    check_prerequisites
    validate_geometry || exit 2

    OUTPUT="$(resolve_path_no_exists "$OUTPUT")"
    assert_safe_path "--output" "$OUTPUT" || exit 2
    if [[ "$DRY_RUN" -eq 0 && -e "$OUTPUT" ]]; then
        die "--output already exists: $OUTPUT (choose a fresh directory)"
    fi
    if [[ -n "$PUBLISH_DIR" ]]; then
        PUBLISH_DIR="$(resolve_path_no_exists "$PUBLISH_DIR")"
        assert_safe_path "--publish-dir" "$PUBLISH_DIR" || exit 2
    fi

    discover_assembly
    detect_execution_mode

    local expected_images=$(( ${#MOTIFS[@]} * ${#LANGUAGES[@]} * ${#THEMES[@]} ))
    info "Mode=$EFFECTIVE_MODE | Assembly=$ASSEMBLY"
    info "Output=$OUTPUT | Window=${WIDTH}x${HEIGHT} DIP (@${SCALE}x) | WorkView=$WORK_VIEW"
    info "Selection=${#MOTIFS[@]} motifs x ${#LANGUAGES[@]} languages x ${#THEMES[@]} themes = $expected_images curated PNGs"
    info "GeometryPolicy=$GEOMETRY_POLICY | Optimizer=$OPTIMIZER"

    local demo_profile_dir="$OUTPUT/demo-profile"
    if [[ "$DRY_RUN" -eq 1 ]]; then
        printf '[dry-run] %-26s (%s) -> ' "demo-profile" "fixture-gen"
        printf '%q ' python3 "$DEMO_GENERATOR" --output "$demo_profile_dir" --width "$WIDTH" --height "$HEIGHT" --work-view "$WORK_VIEW" --language "${LANGUAGES[0]}" --theme Light
        printf '\n'
    else
        mkdir -p "$OUTPUT/runs" "$OUTPUT/curated"
        chmod 0700 "$OUTPUT"
        RUN_LEDGER="$OUTPUT/runs/ledger.jsonl"
        : > "$RUN_LEDGER"
        info "Generating neutral SFW demo profile in $demo_profile_dir..."
        python3 "$DEMO_GENERATOR" \
            --output "$demo_profile_dir" \
            --width "$WIDTH" \
            --height "$HEIGHT" \
            --work-view "$WORK_VIEW" \
            --language "${LANGUAGES[0]}" \
            --theme Light >/dev/null
    fi

    if [[ "$EFFECTIVE_MODE" == "direct-gallery" ]]; then
        local cmd=(
            python3 "$SMOKE_RUNNER"
            --assembly "$ASSEMBLY"
            --mode "${DIRECT_GALLERY_INVOCATION[0]}"
            --expect-scenario "${DIRECT_GALLERY_INVOCATION[1]}"
            --timeout "$TIMEOUT"
            --scale "$SCALE"
            --output "__OUT_DIR__/smoke"
        )
        run_isolated_step "direct-gallery" "desktop-smoke" "$OUTPUT/runs/direct-gallery" \
            "${DIRECT_GALLERY_INVOCATION[@]:2}" \
            "MEOWCHAN_RELEASE_GALLERY_PROFILE=$demo_profile_dir" \
            "MEOWCHAN_RELEASE_GALLERY_MOTIFS=$MOTIFS_CSV" \
            "MEOWCHAN_RELEASE_GALLERY_LANGUAGES=$LANGUAGES_CSV" \
            "MEOWCHAN_RELEASE_GALLERY_THEMES=$THEMES_CSV" \
            "MEOWCHAN_RELEASE_GALLERY_WIDTH=$WIDTH" \
            "MEOWCHAN_RELEASE_GALLERY_HEIGHT=$HEIGHT" \
            "MEOWCHAN_RELEASE_GALLERY_VIEW=$WORK_VIEW" \
            "MEOWCHAN_RELEASE_GALLERY_OUTPUT=__OUT_DIR__/gallery-shots" \
            -- "${cmd[@]}"
    else
        # 1. Reuse scripts/ui/screenshot-matrix.sh for overlapping 1.2.0 surfaces.
        local matrix_surfaces=()
        array_contains "downloads-details" "${MOTIFS[@]}" && matrix_surfaces+=("details")
        array_contains "booru-gallery" "${MOTIFS[@]}" && matrix_surfaces+=("booru-gallery")
        array_contains "booru-watchers" "${MOTIFS[@]}" && matrix_surfaces+=("watchers")
        array_contains "plugins" "${MOTIFS[@]}" && matrix_surfaces+=("plugins")
        array_contains "settings" "${MOTIFS[@]}" && matrix_surfaces+=("settings")

        if [[ ${#matrix_surfaces[@]} -gt 0 ]]; then
            local matrix_surfaces_csv
            matrix_surfaces_csv="$(IFS=','; printf '%s' "${matrix_surfaces[*]}")"
            local matrix_cmd=(
                bash "$MATRIX_SCRIPT"
                --assembly "$ASSEMBLY"
                --output "__OUT_DIR__"
                --mode smoke-reuse
                --surfaces "$matrix_surfaces_csv"
                --widths "$WIDTH"
                --height "$HEIGHT"
                --languages "$LANGUAGES_CSV"
                --themes "$THEMES_CSV"
                --work-view "$WORK_VIEW"
                --scale "$SCALE"
                --timeout "$TIMEOUT"
                --no-html
            )
            run_isolated_step "matrix-reuse" "screenshot-matrix" "$OUTPUT/runs/matrix" -- "${matrix_cmd[@]}"
        fi

        # 2. Reuse DesktopSmoke ui-catalog for unified Light/Dark x EN/DE showcase pages.
        local ui_scenes=()
        array_contains "downloads-details" "${MOTIFS[@]}" && ui_scenes+=("page-downloads")
        array_contains "reader" "${MOTIFS[@]}" && ui_scenes+=("reader")
        array_contains "media-gallery" "${MOTIFS[@]}" && ui_scenes+=("media" "gallery")
        array_contains "tagging" "${MOTIFS[@]}" && ui_scenes+=("page-tagging" "gallery-tagging")
        if array_contains "booru-gallery" "${MOTIFS[@]}" || array_contains "booru-watchers" "${MOTIFS[@]}"; then
            ui_scenes+=("booru")
        fi
        array_contains "plugins" "${MOTIFS[@]}" && ui_scenes+=("page-plugins" "page-sources")
        array_contains "settings" "${MOTIFS[@]}" && ui_scenes+=("settings")
        array_contains "status-performance" "${MOTIFS[@]}" && ui_scenes+=("page-status-statistics" "page-status-diagnostics")

        if [[ ${#ui_scenes[@]} -gt 0 ]]; then
            local ui_scenes_csv
            ui_scenes_csv="$(IFS=','; printf '%s' "${ui_scenes[*]}")"
            local ui_cmd=(
                python3 "$SMOKE_RUNNER"
                --assembly "$ASSEMBLY"
                --mode normal
                --expect-scenario "normal+MEOWCHAN_UI_CATALOG_ONLY"
                --timeout "$TIMEOUT"
                --scale "$SCALE"
                --output "__OUT_DIR__/smoke"
            )
            run_isolated_step "ui-catalog-curated" "desktop-smoke" "$OUTPUT/runs/ui-catalog" \
                "MEOWCHAN_UI_CATALOG_ONLY=1" \
                "MEOWCHAN_UI_CATALOG_SCENES=$ui_scenes_csv" \
                "MEOWCHAN_UI_CATALOG_OUTPUT=__OUT_DIR__/ui-catalog" \
                -- "${ui_cmd[@]}"
        fi

        # 3. Capture live synthetic traffic graphs on Status/Statistics when status-performance is requested.
        if array_contains "status-performance" "${MOTIFS[@]}"; then
            local stats_cmd=(
                python3 "$SMOKE_RUNNER"
                --assembly "$ASSEMBLY"
                --mode normal
                --expect-scenario "normal+MEOWCHAN_STATISTICS_ONLY"
                --timeout "$TIMEOUT"
                --scale "$SCALE"
                --output "__OUT_DIR__/smoke"
            )
            run_isolated_step "status-statistics" "desktop-smoke" "$OUTPUT/runs/status-statistics" \
                "MEOWCHAN_STATISTICS_ONLY=1" \
                -- "${stats_cmd[@]}"
        fi
    fi

    if [[ "$DRY_RUN" -eq 1 ]]; then
        info "Dry-run complete. No demo profile, Xvfb, DBus, or DesktopSmoke processes were started."
        exit 0
    fi

    local summary_json
    summary_json="$(curate_and_optimize)"
    info "Gallery manifest written: $OUTPUT/gallery-manifest.json"
    if [[ "$GENERATE_HTML" -eq 1 ]]; then
        info "Visual curation review page written: $OUTPUT/index.html"
    fi
    info "Summary: $summary_json"

    if [[ "$ACTIVATE_DOCS" -eq 1 ]]; then
        activate_doc_placeholders
    fi

    if [[ "$RUNS_FAILED" -gt 0 ]]; then
        printf 'ERROR: %d capture step(s) failed. Inspect %s/gallery-manifest.json and per-run logs.\n' \
            "$RUNS_FAILED" "$OUTPUT" >&2
        exit 1
    fi

    if [[ "$STRICT" -eq 1 ]]; then
        python3 - "$OUTPUT/gallery-manifest.json" <<'PY'
import json, sys
doc = json.loads(open(sys.argv[1], encoding="utf-8").read())
c = doc["counts"]
if c["missing"] > 0 or c["exact"] != c["total"]:
    print(
        f"STRICT GALLERY FAILED: {c['exact']}/{c['total']} exact 1600x1000 images "
        f"(reference={c['reference_size']}, adapted={c['adapted_canvas']}, missing={c['missing']}).",
        file=sys.stderr,
    )
    sys.exit(1)
PY
    fi
}

main "$@"
