#!/usr/bin/env bash
set -euo pipefail

script_dir=$(dirname -- "$(realpath -- "$0")")
exec /usr/bin/python3 "$script_dir/meowperf-real.py" "$@"
