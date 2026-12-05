#!/usr/bin/env bash
# Shared isolation, built-stand resolution, private silent Xvfb execution,
# and safety guards for MeowChan 1.2.0 acceptance scripts.
#
# Guardrails (verbindlich):
# - Never touch /home/tomka/Desktop/oChan*, *dogfood*, or ~/.oChan*
# - Never run dotnet build / dotnet test
# - Never use pkill -f (always tear down owned process groups via PGID)

set -euo pipefail
export PYTHONDONTWRITEBYTECODE=1

ACCEPTANCE_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$ACCEPTANCE_DIR/../.." && pwd)"
HELPERS_PY="$ACCEPTANCE_DIR/_helpers.py"

acc_die() {
    printf 'ABBRUCH: %s\n' "$*" >&2
    exit 2
}

acc_fail() {
    printf 'FEHLER: %s\n' "$*" >&2
    exit 1
}

acc_info() {
    printf '[acc] %s\n' "$*"
}

acc_require_tools() {
    local missing=()
    local tool
    for tool in "$@"; do
        if ! command -v "$tool" >/dev/null 2>&1; then
            missing+=("$tool")
        fi
    done
    if ((${#missing[@]} > 0)); then
        acc_die "Benötigte Systemwerkzeuge fehlen: ${missing[*]}"
    fi
}

# Validate that a writable directory/profile is NEVER a forbidden path
# (Tom's repo, dogfood checkout, Tom's personal ~/.oChan* profile, or repo root).
acc_assert_safe_workdir() {
    local candidate="$1"
    python3 "$HELPERS_PY" assert-safe-path --repo-root "$REPO_ROOT" --path "$candidate"
}

# Resolve a built 1.2.0 stand passed as a directory (e.g. bin/Release/net10.0 or
# extracted Linux package dir) or as the MeowChan executable path itself.
# Prints two lines: APP_BIN and APP_DIR.
acc_resolve_built_stand() {
    local target="$1"
    python3 "$HELPERS_PY" resolve-stand --stand "$target"
}

# Create a short private workspace under /tmp (<= 50 bytes) so AF_UNIX sockets
# for private dbus-daemon stay well below Linux's 108-byte sun_path limit.
acc_create_workspace() {
    local prefix="$1"
    local base="${ACC_WORK_BASE:-/tmp}"
    mkdir -p "$base"
    local dir
    dir="$(mktemp -d "$base/${prefix}-XXXXXX")"
    chmod 700 "$dir"
    acc_assert_safe_workdir "$dir"
    printf '%s\n' "$dir"
}

# Run a single command inside an isolated private silent Xvfb + Openbox + DBus
# session. Uses Python start_new_session + killpg cleanup (never pkill -f).
acc_run_in_private_xvfb() {
    python3 "$HELPERS_PY" run-xvfb "$@"
}

# Optionally detect an already-built MeowChan.DesktopSmoke.dll next to the built
# stand (NEVER builds anything). Prints the path if found, empty otherwise.
acc_detect_smoke_assembly() {
    local app_dir="$1"
    local explicit="${2:-}"
    if [[ -n "$explicit" ]]; then
        [[ -f "$explicit" ]] || acc_die "Angegebenes --smoke-assembly nicht gefunden: $explicit"
        printf '%s\n' "$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$explicit")"
        return 0
    fi
    local candidate
    for candidate in \
        "$app_dir/../../../tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll" \
        "$app_dir/../../../tests/MeowChan.DesktopSmoke/bin/Debug/net10.0/MeowChan.DesktopSmoke.dll"; do
        if [[ -f "$candidate" ]]; then
            printf '%s\n' "$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$candidate")"
            return 0
        fi
    done
    printf '\n'
}
