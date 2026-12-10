#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
current_revision="$(git --no-pager rev-parse --verify HEAD)"
status="$(git --no-pager status --porcelain --untracked-files=all)"
if [[ -n "$status" ]]; then
    printf 'Run the local CI gate from a clean checkout of HEAD.\n%s\n' "$status" >&2
    exit 1
fi

host_os="$(uname -s)"
host_arch="$(uname -m)"
case "$host_os/$host_arch" in
    Linux/x86_64) plugin_rid=linux-x64 ;;
    Linux/aarch64) plugin_rid=linux-arm64 ;;
    MINGW*/x86_64 | MSYS*/x86_64) plugin_rid=win-x64 ;;
    Darwin/x86_64) plugin_rid=osx-x64 ;;
    Darwin/arm64) plugin_rid=osx-arm64 ;;
    *) printf 'Unsupported validation host %s/%s\n' "$host_os" "$host_arch" >&2; exit 1 ;;
esac

export MEOWCHAN_DISABLE_UPDATE_CHECK=1
mkdir -p artifacts/build-evidence
printf '%s\n' "$current_revision" > artifacts/build-evidence/source-commit.txt
printf 'Validating %s on %s\n' "$current_revision" "$plugin_rid"

# Match the restore and build commands in dotnet-desktop.yml (validate, scenario all).
dotnet build MeowChan.csproj -warnaserror:NU1900
dotnet restore MeowChan.sln -p:Configuration=Release --locked-mode -warnaserror:NU1900
dotnet build MeowChan.sln --configuration Release --no-restore
if [[ "$host_os" != Darwin ]]; then
    dotnet build tests/PluginReauthorizationProbe/PluginReauthorizationProbe.csproj --configuration Release --no-restore
fi
dotnet restore tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj -p:Configuration=Release --locked-mode -warnaserror:NU1900
dotnet build tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj --configuration Release --no-restore

python scripts/package-plugins.py --verify bin/Release/net10.0 --runtime "$plugin_rid" --development --report artifacts/build-evidence/desktop-plugins.json
python scripts/package-plugins.py --verify tests/MeowChan.DesktopSmoke/bin/Release/net10.0 --runtime "$plugin_rid" --development --report artifacts/build-evidence/smoke-plugins.json

scenario_list=artifacts/build-evidence/desktop-smoke-scenarios.jsonl
dotnet tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll --list-scenarios > "$scenario_list"
python - "$scenario_list" <<'PY'
import json
import sys
from pathlib import Path

entries = [json.loads(line) for line in Path(sys.argv[1]).read_text(encoding="utf-8").splitlines()]
if not entries:
    sys.exit("DesktopSmoke listed no scenarios.")
errors = [f"{entry['id']}: {entry['error']}" for entry in entries if entry["error"] is not None]
if errors:
    sys.exit("\n".join(errors))
print(f"DesktopSmoke listed {len(entries)} scenarios in {sys.argv[1]}")
PY

# The 1.0.2 replay also compiles a pinned generator and two current-source projects.
fixture="$(mktemp -d artifacts/ci-local-upgrade-102.XXXXXX)"
source="$fixture/released102-source"
released_revision=eec6c0169f8d52f7481ea0bf7febfd20981e97c3
python tests/fixtures/upgrade-v1.0.2/prepare.py "$source"
python tests/fixtures/upgrade-v1.0.2/check.py --source "$source"
generator="$source/tests/Upgrade102FixtureGenerator/UpgradeFixtureGenerator.csproj"
dotnet restore "$generator" -p:Configuration=Debug --locked-mode -p:NuGetAudit=false -warnaserror:NU1900
dotnet build "$generator" --configuration Debug --no-restore -p:SourceRevisionId="$released_revision" -p:UseSharedCompilation=false -nodeReuse:false
consumer=tests/fixtures/upgrade-v1.0.2/current/UpgradeConsumer.csproj
dotnet restore "$consumer" -p:Configuration=Debug --locked-mode -warnaserror:NU1900
dotnet build "$consumer" --configuration Debug --no-restore -p:SourceRevisionId="$current_revision" -p:UseSharedCompilation=false -nodeReuse:false
test_project=tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj
dotnet restore "$test_project" -p:Configuration=Debug -warnaserror:NU1900
dotnet build "$test_project" --configuration Debug --no-restore -p:SourceRevisionId="$current_revision" -p:UseSharedCompilation=false -nodeReuse:false
