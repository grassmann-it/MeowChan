#!/usr/bin/env python3
"""AP04 final run: upgrade from the released 1.0.2 to the frozen candidate, one command.

    python3 tests/fixtures/upgrade-v1.0.2/ap04_run.py --candidate-sha <40-hex> \\
        --out-root /tmp/ap04 --out /tmp/ap04/run-1 --linux-package-dir <stable-candidate linux-packages> \\
        --sha256sums <SHA256SUMS of the same stable-candidate run>

Run it from a CLEAN, FRESH detached worktree of exactly the candidate commit (never the live checkout). It
refuses to run on a dirty tree, another commit or a tree with ignored build outputs (bin/, obj/, *.dll ...:
stale binaries), and it refuses to write a PASS if the tree is dirty or the commit differs at any later
point (builds included). PASS needs the package set for the candidate commit and its product version:
the Linux package manifest and the SHA256SUMS of the same stable-candidate run. `--allow-no-package` runs a source-only
diagnosis whose verdict is SOURCE-ONLY, never PASS. Every report line names the commit and the
checksums of what was run. Only a fresh temporary profile below --out is ever opened; no GUI, no network
(private network namespace for every current process), no download. `--dry-run` prints the plan only.
Waiting for heavy.lock is bounded by --lock-wait and reported apart from command timeouts.

Steps: preflight, candidate, release-artifact (optional checksum of an owner-supplied 1.0.2 download),
released-source/-build/-generate (the exact 1.0.2 code, built from the local pinned Git object, writes the
profile), current-build (+ seal of the built bytes), cycles (upgrade + two offline restarts, existing xunit
test), migrated-check, writes (settings, queue options, pause state, tag, v1 -> v2 with v1 backup), two
read-back restarts, post-check (writes and backups checked, Dobrochan enabled and reopened), downgrade-notes,
final-verify. Evidence of the earlier steps is never reused: a failed attempt is kept and a new --out is used.
"""
import argparse
import datetime
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(ROOT / 'scripts'))
import ap04_candidate as candidate_lib  # noqa: E402
import check_writes  # noqa: E402
import legacy102_process as process_runner  # noqa: E402
from legacy102_process import CommandFailed, CommandTimedOut, CommandUnavailable  # noqa: E402
RELEASE_REVISION = 'eec6c0169f8d52f7481ea0bf7febfd20981e97c3'
ALLOWED_OUT = Path.home() / '.cache/meowchan/ap4'
LOCK = Path(os.environ.get('OCHAN_HEAVY_LOCK') or ALLOWED_OUT.parent / 'heavy.lock')
# flock --conflict-exit-code: heavy.lock was not acquired within --lock-wait, so the command never started.
LOCK_BUSY = 75
DEFAULT_LOCK_WAIT = 3600
DEFAULT_NAMESPACE_BACKEND = 'bwrap'
BWRAP_ROOT_LAUNCHER = HERE / 'bwrap-root-accessible.sh'
NAMESPACE_BACKENDS = ('bwrap', 'bwrap-root', 'unshare')
FEED = Path.home() / '.nuget/packages'
TEST_NAME = 'ReleasedProviderProfileSurvivesCurrentOpenAndTwoOfflineProcessRestarts'
TEST_FULL_NAME = 'MeowChan.DesktopTests.Released102RestPackageUpgradeTests.' + TEST_NAME
MIN_FREE_BYTES = 6 * 1024**3
# A display or desktop session of the person running this must never reach a child.
DROPPED = ('DISPLAY', 'WAYLAND_DISPLAY', 'XAUTHORITY', 'DBUS_SESSION_BUS_ADDRESS', 'SESSION_MANAGER', 'XDG_RUNTIME_DIR',
           'MEOWCHAN_PROFILE', 'OCHAN_PROFILE', 'DOTNET_HOST_PATH')
REAL_PROFILES = ('.oChan', '.ochan', '.meowchan', '.MeowChan')
REQUIRED_NOTES = (
    ('no supported downgrade', 'There is no supported downgrade'),
    ('v1 backup file named', 'private-tags.v1.bak'),
    ('way back', 'restore `private-tags.v1.bak` as `private-tags.json`'),
    ('old build refuses archive', 'A 1.0.2 build refuses it as an unsupported schema'),
    ('full backup advice', 'back up your entire profile and media folders'),
)
STEP_NAMES = ('preflight', 'candidate', 'release-artifact', 'released-source', 'released-build', 'released-generate',
              'current-build', 'cycles', 'migrated-check', 'writes', 'readbacks', 'post-check', 'downgrade-notes')


class Context:
    def __init__(self, args):
        self.root = Path(args.root).resolve()
        self.sha = args.candidate_sha
        self.out = Path(args.out).absolute()
        self.args = args
        self.out_root = Path(getattr(args, "out_root", ALLOWED_OUT)).absolute()
        self.feed = Path(getattr(args, "offline_feed", FEED)).absolute()
        self.lock = Path(getattr(args, "heavy_lock", LOCK)).absolute()
        self.netns = not args.no_netns
        self.namespace_verified = False
        self.namespace_backend = getattr(args, 'namespace_backend', DEFAULT_NAMESPACE_BACKEND)
        if self.namespace_backend not in NAMESPACE_BACKENDS:
            raise ValueError('unsupported namespace backend: ' + self.namespace_backend)
        self.lock_wait = args.lock_wait
        self.fix = self.root / 'tests/fixtures/upgrade-v1.0.2'
        self.src, self.profile = self.out / 'rel', self.out / 'p'
        self.results, self.writes, self.logs = self.out / 'cycles', self.out / 'w', self.out / 'logs'
        self.evidence = self.out / 'evidence'
        self.consumer_dir = self.fix / 'current/bin/Debug/net10.0'
        self.consumer_dll = self.consumer_dir / 'MeowChan.DesktopTests.dll'
        self.test_project = 'tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj'
        self.consumer_project = 'tests/fixtures/upgrade-v1.0.2/current/UpgradeConsumer.csproj'
        self.generator_project = self.src / 'tests/Upgrade102FixtureGenerator/UpgradeFixtureGenerator.csproj'
        self.generator_dll = self.src / 'tests/Upgrade102FixtureGenerator/bin/Debug/net10.0/MeowChan.DesktopTests.dll'
        self.nuget_config = self.out / 'offline.nuget.config'
        self.candidate_path = self.out / 'candidate.json'
        self.candidate = None

    def env(self):
        env = {k: v for k, v in os.environ.items() if k not in DROPPED}
        env.update(HOME=str(self.out / 'home'), TMPDIR=str(self.out / 'tmp'), DOTNET_CLI_HOME=str(self.out / 'dotnet-cli'),
                   XDG_CONFIG_HOME=str(self.out / 'home/.config'), XDG_STATE_HOME=str(self.out / 'home/.local/state'),
                   XDG_CACHE_HOME=str(self.out / 'home/.cache'), NUGET_PACKAGES=str(self.feed), DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
                   DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1', MEOWCHAN_DISABLE_UPDATE_CHECK='1')
        if self.netns and self.namespace_backend == 'bwrap-root':
            # Root only creates a runner-rooted outer user namespace; bwrap
            # setup and the child then resolve paths as the runner itself.
            env.update(MEOWCHAN_RELEASED102_BWRAP_PATH=str(BWRAP_ROOT_LAUNCHER),
                       MEOWCHAN_RELEASED102_REAL_BWRAP_PATH=shutil.which('bwrap') or '')
        return env

    def heavy(self, argv):
        return ['flock', '--close', '--wait', str(self.lock_wait), '--conflict-exit-code', str(LOCK_BUSY), str(self.lock),
                'nice', '-n', '19', *argv]

    def _bwrap(self, argv, bind_worktrees, environment=None):
        # The hosted ARM image denies an unprivileged bwrap uid_map write. The
        # explicit bwrap-root backend runs only bwrap's setup through sudo;
        # the actual command is still entered into a fresh netns and loses all
        # capabilities before it starts. It is never a fallback to the host
        # namespace or to handler-only blocking.
        privileged = self.namespace_backend == 'bwrap-root'
        real_bwrap = shutil.which('bwrap') or 'bwrap'
        bwrap = (os.environ.get('MEOWCHAN_RELEASED102_BWRAP_PATH') or str(BWRAP_ROOT_LAUNCHER)) if privileged else real_bwrap
        unshare = shutil.which('unshare') or 'unshare'
        setpriv = shutil.which('setpriv') or 'setpriv'
        command = ([shutil.which('sudo') or 'sudo', '-n', bwrap] if privileged else [bwrap])
        if privileged:
            # sudo may reset the launcher environment; pass the reviewed
            # executable explicitly and fail closed if it is unavailable.
            command += ['--real-bwrap', real_bwrap]
        command += ['--die-with-parent', '--unshare-user',
                    '--cap-add', 'CAP_SYS_ADMIN', '--cap-add', 'CAP_SETPCAP',
                    '--disable-userns']
        if privileged:
            command += ['--uid', str(os.getuid()), '--gid', str(os.getgid())]
        command += ['--ro-bind', '/', '/', '--proc', '/proc', '--dev', '/dev', '--tmpfs', '/tmp']
        if bind_worktrees:
            command += ['--bind', str(self.root), str(self.root), '--bind', str(self.out), str(self.out),
                        '--ro-bind', str(self.feed), str(self.feed)]
        # sudo env_reset must not discard the bounded child home or probe identity.
        # Forward only explicit owned values, never sudo -E / the desktop environment.
        environment = self.env() if environment is None else environment
        keys = ('HOME', 'TMPDIR', 'DOTNET_CLI_HOME', 'XDG_CONFIG_HOME', 'XDG_STATE_HOME',
                'XDG_CACHE_HOME', 'NUGET_PACKAGES', 'DOTNET_SKIP_FIRST_TIME_EXPERIENCE',
                'DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_NOLOGO', 'MEOWCHAN_DISABLE_UPDATE_CHECK',
                'MEOWCHAN_HOST_NETNS', 'MEOWCHAN_EXPECTED_UID', 'MEOWCHAN_EXPECTED_GID',
                'MEOWCHAN_EXPECTED_ROOT', 'MEOWCHAN_EXPECTED_OUT', 'MEOWCHAN_EXPECT_BINDS')
        for key in keys:
            if key in environment:
                command += ['--setenv', key, environment[key]]
        dotnet = shutil.which('dotnet')
        command += ['--setenv', 'PATH', (str(Path(dotnet).parent) + ':' if dotnet else '') + os.defpath]
        command += ['--', unshare, '--net', '--', setpriv,
                    '--bounding-set=-all', '--inh-caps=-all', '--ambient-caps=-all', '--nnp', '--', *argv]
        return command

    def isolated(self, argv):
        if not self.netns:
            return list(argv)
        if self.namespace_backend in ('bwrap', 'bwrap-root'):
            # Keep the root read-only, then re-open only the candidate and AP04
            # output trees for the writes owned by this command. Network and
            # user namespaces are both mandatory; there is no best-effort mode.
            return self._bwrap(argv, bind_worktrees=True)
        return ['unshare', '-Urn', '--', *argv]

    def namespace_probe(self, bind_worktrees=False):
        if self.namespace_backend in ('bwrap', 'bwrap-root'):
            bwrap = shutil.which('bwrap')
            unshare = shutil.which('unshare')
            setpriv = shutil.which('setpriv')
            if not bwrap:
                return None, 'bubblewrap (bwrap) is not installed'
            if not unshare or not setpriv:
                return None, 'unshare and setpriv are required for the hosted netns launcher'
            sudo = shutil.which('sudo')
            if self.namespace_backend == 'bwrap-root':
                if not sudo:
                    return None, 'sudo is required for the privileged bubblewrap setup'
                root = subprocess.run([sudo, '-n', 'id', '-u'], capture_output=True, text=True)
                if root.returncode != 0 or root.stdout.strip() != '0':
                    return root, 'non-interactive sudo is not authorized for root-owned bubblewrap setup'
            probe = r"""set -eu
 test "$(readlink /proc/self/ns/net)" != "$MEOWCHAN_HOST_NETNS"
 test "$(id -u)" = "$MEOWCHAN_EXPECTED_UID"
 test "$(id -g)" = "$MEOWCHAN_EXPECTED_GID"
 if test "${MEOWCHAN_EXPECT_BINDS:-0}" = 1; then
   test -d "$MEOWCHAN_EXPECTED_ROOT"
   test -d "$MEOWCHAN_EXPECTED_OUT"
   # An unmapped host owner shows up as 65534: proves the host identity, not
   # only the namespace-local id -u view.
   test "$(stat -c %u "$MEOWCHAN_EXPECTED_ROOT")" = "$MEOWCHAN_EXPECTED_UID"
   test "$(stat -c %u "$MEOWCHAN_EXPECTED_OUT")" = "$MEOWCHAN_EXPECTED_UID"
   test -w "$MEOWCHAN_EXPECTED_OUT"
 fi
 for cap in CapInh CapPrm CapEff CapBnd CapAmb; do
   test "$(awk -v key="$cap:" '$1 == key { print $2 }' /proc/self/status)" = 0000000000000000
 done
 awk -F: 'NR > 2 && $1 !~ /^[[:space:]]*lo[[:space:]]*$/ { bad=1 } END { exit bad+0 }' /proc/net/dev
 awk 'NR > 1 && NF { bad=1 } END { exit bad+0 }' /proc/net/route
"""
            env = self.env()
            env.update(MEOWCHAN_HOST_NETNS=os.readlink('/proc/self/ns/net'),
                       MEOWCHAN_EXPECTED_UID=str(os.getuid()), MEOWCHAN_EXPECTED_GID=str(os.getgid()),
                       MEOWCHAN_EXPECTED_ROOT=str(self.root), MEOWCHAN_EXPECTED_OUT=str(self.out),
                       MEOWCHAN_EXPECT_BINDS='1' if bind_worktrees else '0')
            command = self._bwrap(['/bin/sh', '-eu', '-c', probe], bind_worktrees=bind_worktrees, environment=env)
            return subprocess.run(command, env=env, capture_output=True, text=True), bwrap
        return subprocess.run(['unshare', '-Urn', '--', 'true'], capture_output=True), 'unshare'

    def dotnet(self, verb, project, *extra, timeout=900):
        return self.heavy(['timeout', f'{timeout}s', 'dotnet', verb, str(project), *extra])

    def restore(self, project):
        return self.dotnet('restore', project, '--configfile', str(self.nuget_config), '--source', str(self.feed),
                           '--locked-mode', '-p:NuGetAudit=false', '-p:Configuration=Debug',
                           '-p:UseSharedCompilation=false', '-m:1', '-nodeReuse:false')

    def build(self, project, revision):
        return self.dotnet('build', project, '--no-restore', '--configuration', 'Debug', f'-p:SourceRevisionId={revision}',
                           '-p:UseSharedCompilation=false', '-m:1', '-nodeReuse:false')

    def test_command(self):
        return self.heavy(['timeout', '1200s', 'dotnet', 'test', self.test_project, '--no-build', '--no-restore', '--configuration', 'Debug',
                           '--filter', 'FullyQualifiedName~MeowChan.DesktopTests.Released102RestPackageUpgradeTests',
                           '--results-directory', str(self.out / 'test-results'), '--logger', 'trx;LogFileName=ap04.trx',
                           '-p:UseSharedCompilation=false', '-m:1', '-nodeReuse:false'])

    def test_env(self):
        env = self.env()
        env.update(MEOWCHAN_RELEASED102_PROFILE=str(self.profile),
                   MEOWCHAN_RELEASED102_SOURCE_MANIFEST=str(self.src / 'UPGRADE-102-SOURCE.json'),
                   MEOWCHAN_RELEASED102_CONSUMER_DLL=str(self.consumer_dll), MEOWCHAN_RELEASED102_RESULTS=str(self.results))
        if self.netns:
            env['MEOWCHAN_RELEASED102_NETWORK_NAMESPACE'] = self.namespace_backend
            if self.namespace_backend in ('bwrap', 'bwrap-root'):
                env['MEOWCHAN_RELEASED102_BWRAP_PATH'] = (str(BWRAP_ROOT_LAUNCHER) if self.namespace_backend == 'bwrap-root'
                                                              else shutil.which('bwrap') or 'bwrap')
                env['MEOWCHAN_RELEASED102_REAL_BWRAP_PATH'] = shutil.which('bwrap') or ''
                env['MEOWCHAN_RELEASED102_UNSHARE_PATH'] = shutil.which('unshare') or 'unshare'
                env['MEOWCHAN_RELEASED102_SETPRIV_PATH'] = shutil.which('setpriv') or 'setpriv'
                if self.namespace_backend == 'bwrap-root':
                    env['MEOWCHAN_RELEASED102_BWRAP_SUDO'] = shutil.which('sudo') or 'sudo'
                    env['MEOWCHAN_RELEASED102_BWRAP_UID'] = str(os.getuid())
                    env['MEOWCHAN_RELEASED102_BWRAP_GID'] = str(os.getgid())
        return env

    def consumer_command(self, result, mode):
        # Consumer starts are native smoke processes.  They are serialized just like restore,
        # build and test; otherwise a write/read-back could race a separate heavy build.
        return self.heavy(self.isolated(['dotnet', str(self.consumer_dll), str(self.profile), str(result), mode]))

    def tokens(self):
        if self.candidate:
            return candidate_lib.tokens(self.candidate)
        return {'commit': self.sha, 'bin': 'unsealed', 'pkg': 'none'}


class StepFailed(Exception):
    pass


def require(value, message):
    if not value:
        raise StepFailed(message)


def _finalize_run_log(log, argv, outcome):
    """Keep the command header, bounded helper tail, and a deterministic outcome line.

    ``run_bounded_command`` has already limited the captured output in its
    file. Reading that file here is bounded too, and avoids expanding arbitrary child bytes
    through a Unicode re-encode while restoring AP04's historical log shape.
    """
    try:
        captured = log.read_bytes() if log.exists() else b''
        with log.open('wb') as stream:
            stream.write(('COMMAND ' + shlex.join(map(str, argv)) + '\n').encode('utf-8'))
            stream.write(captured)
            stream.write(('\n' + outcome.rstrip('\n') + '\n').encode('utf-8'))
        return log.read_text(encoding='utf-8', errors='replace')
    except OSError:
        raise


def _best_effort_log(log, argv, outcome):
    try:
        _finalize_run_log(log, argv, outcome)
    except BaseException:
        # Preserve KeyboardInterrupt/BaseException and the helper's cleanup
        # result even if the diagnostic log itself cannot be finalized.
        pass


def run(ctx, name, argv, env=None, cwd=None, timeout=1500, check=True):
    """Run one owned process group with a separate heavy.lock allowance.

    ``flock --wait`` is part of the owned process group.  Its lock wait is
    added to the command budget so exit 75 remains a distinct lock-busy result,
    while the helper kills flock and all descendants on command timeout or any
    exceptional interruption.  Output/logs retain only the helper's bounded
    tail; required first-line scanners fail closed if that tail no longer
    contains their sentinel.
    """
    ctx.logs.mkdir(parents=True, exist_ok=True)
    log = ctx.logs / f'{name}.log'
    arguments = list(map(str, argv))
    locked = bool(arguments) and arguments[0] == 'flock'
    budget = timeout + (ctx.lock_wait if locked else 0)
    environment = env or ctx.env()
    working_directory = Path(cwd or ctx.root)
    try:
        process_runner.run_bounded_command(
            arguments,
            working_directory,
            environment,
            log,
            budget,
            name,
        )
    except CommandTimedOut:
        _finalize_run_log(log, arguments, f'TIMEOUT after {budget}s')
        raise StepFailed(f'{name}: timeout after {budget}s (see {log})') from None
    except CommandFailed as error:
        text = _finalize_run_log(log, arguments, f'EXIT {error.returncode}')
        if locked and error.returncode == LOCK_BUSY:
            raise StepFailed(f'{name}: {ctx.lock.name} not acquired within {ctx.lock_wait}s (another build holds it); '
                             f'nothing ran, retry with a new --out (see {log})')
        if check:
            raise StepFailed(f'{name}: exit {error.returncode} (see {log})')
        return text
    except CommandUnavailable as error:
        _finalize_run_log(log, arguments, f'START-FAILED {error}')
        raise OSError(f'{name}: {error}') from error
    except BaseException as error:
        _best_effort_log(log, arguments, f'ABORTED {type(error).__name__}')
        raise
    return _finalize_run_log(log, arguments, 'EXIT 0')


def first_line(text, prefix):
    for line in text.splitlines():
        if line.startswith(prefix):
            return line.strip()
    raise StepFailed('expected output line starting with ' + repr(prefix))


def guard_out(out, out_root=None):
    """Fresh path below the allowed temp root; never a real profile and never anything that exists."""
    resolved = Path(os.path.abspath(out))
    require(not resolved.exists(), f'--out exists (a failed attempt is kept, use a new one): {resolved}')
    # A lexical prefix is not enough: an existing symlink component could redirect all evidence
    # outside the bounded AP04 root while the path still appears to be below it.
    allowed = Path(out_root if out_root is not None else ALLOWED_OUT).absolute()
    require(allowed == allowed.resolve(), "--out-root must not contain symlinks")
    parent = resolved.parent.resolve()
    require(parent == allowed or allowed in parent.parents, f'--out must be below {allowed}: {resolved}')
    home = Path.home()
    for name in REAL_PROFILES:
        real = home / name
        require(real != resolved and real not in resolved.parents and resolved not in real.parents, 'refusing a real profile path: ' + str(real))
    require(len(str(resolved)) <= 64, 'use a short --out path (sockets and package paths): ' + str(resolved))


def require_runner_in_candidate(root):
    """The code that judges the run (this runner, ap04_candidate, check_writes) must be the candidate's own files.

    `--root` may only name the worktree this script lives in: with another root the report would carry the
    candidate SHA while the helpers imported here come from a different (possibly dirty or older) checkout."""
    runner_root = Path(ROOT).resolve()
    require(Path(root).resolve() == runner_root,
            f'--root {root} is not the checkout of this runner ({runner_root}): run ap04_run.py from the detached candidate worktree itself')


# 1.0.2 release assets are named MeowChan-1.0.2-<platform>... (the published AppImage carries a numeric prefix).
RELEASE_ASSET_NAME = re.compile(r'(?:[0-9]+-)?MeowChan-1\.0\.2-[A-Za-z0-9._-]+')


# ---- steps -------------------------------------------------------------------------------------------------

def step_preflight(ctx):
    guard_out(ctx.out, ctx.out_root)
    namespace_tool = 'bwrap' if ctx.namespace_backend in ('bwrap', 'bwrap-root') else 'unshare'
    for tool in ('git', 'python3', 'dotnet', 'flock', 'nice', 'timeout') + ((namespace_tool,) if ctx.netns else ()):
        require(shutil.which(tool), 'missing tool: ' + tool)
    if ctx.netns:
        # Probe isolation before creating an attempt, so a refused candidate
        # leaves no output. The writable-source bind probe runs below after
        # the frozen candidate checks and fresh output roots exist.
        probe, detail = ctx.namespace_probe()
        require(probe is not None and probe.returncode == 0,
                f'{ctx.namespace_backend} namespace capability is unavailable ({detail}); '
                'the replay requires an OS-level private network namespace and will not fall back silently')
    require(ctx.feed.is_dir() and ctx.feed == ctx.feed.resolve(), f'offline package feed missing or symlinked: {ctx.feed}')
    require(ctx.lock == ctx.lock.resolve() and not ctx.lock.is_dir(), 'invalid heavy lock path')
    if ctx.lock.exists():
        candidate_lib.ordinary_path(ctx.lock, 'heavy lock')
    require(ctx.root != ctx.lock and ctx.root not in ctx.lock.parents, 'heavy lock must be outside candidate')
    require(ctx.out != ctx.lock and ctx.out not in ctx.lock.parents, 'heavy lock must be outside fresh output')
    require(ctx.feed != ctx.root and ctx.root not in ctx.feed.parents and ctx.feed not in ctx.root.parents,
            'offline feed must be disjoint from candidate')
    require(ctx.out not in ctx.feed.parents and ctx.out != ctx.feed and ctx.feed not in ctx.out.parents,
            'offline feed must be warmed outside fresh output')
    ctx.out_root.mkdir(parents=True, exist_ok=True)
    ctx.lock.parent.mkdir(parents=True, exist_ok=True)
    require(shutil.disk_usage(ctx.out_root).free >= MIN_FREE_BYTES, 'less than 6 GiB free for the build and the profile')
    state = candidate_lib.require_frozen(ctx.root, ctx.sha)
    candidate_lib.require_fresh_outputs(ctx.root)
    require_runner_in_candidate(ctx.root)
    require(state['branch'] is None, 'the candidate must be a fresh detached worktree (use git worktree add --detach)')
    version = candidate_lib.product_version(ctx.root, state['commit'])
    commit = subprocess.run(['git', 'cat-file', '-e', RELEASE_REVISION + '^{commit}'], cwd=ctx.root).returncode == 0
    require(commit, 'pinned 1.0.2 commit is not available as a local Git object (no fetch is attempted)')
    tag = subprocess.run(['git', 'rev-parse', '--verify', '-q', 'v1.0.2^{commit}'], cwd=ctx.root, capture_output=True, text=True)
    note = 'tag-v1.0.2=same' if tag.stdout.strip() == RELEASE_REVISION else 'tag-v1.0.2=not-local'
    for path in (ctx.out, ctx.out / 'home', ctx.out / 'tmp', ctx.out / 'dotnet-cli', ctx.logs, ctx.evidence):
        path.mkdir(parents=True, exist_ok=True)
    if ctx.netns:
        probe, detail = ctx.namespace_probe(bind_worktrees=True)
        require(probe is not None and probe.returncode == 0,
                f'{ctx.namespace_backend} accessible writable bind is unavailable ({detail}); '
                'the replay refuses to run without its explicit bind design')
        ctx.namespace_verified = True
    capture_status(ctx, 'status-before.txt')
    config = ET.Element('configuration')
    sources = ET.SubElement(config, 'packageSources')
    ET.SubElement(sources, 'clear')
    ET.SubElement(sources, 'add', key='local-cache', value=str(ctx.feed))
    ET.ElementTree(config).write(ctx.nuget_config, encoding='utf-8', xml_declaration=True)
    return (f"commit={ctx.sha} clean=yes fresh=yes version={version} "
            f"network={ctx.namespace_backend if ctx.netns else 'handler-only'} lock-wait={ctx.lock_wait}s {note}")


def step_candidate(ctx):
    ctx.candidate = candidate_lib.identity(ctx.root, ctx.sha, ctx.args.linux_package_dir, ctx.args.rid, ctx.args.sha256sums)
    ctx.candidate_path.write_text(json.dumps(ctx.candidate, indent=2, sort_keys=True) + '\n', encoding='utf-8')
    package = ctx.candidate['package']
    if package is None:
        require(ctx.args.allow_no_package, 'no --linux-package-dir/--sha256sums: the package set is part of the candidate '
                '(--allow-no-package runs a source-only diagnosis that can never PASS)')
        return 'package=none (source-only diagnosis: the verdict cannot be PASS)'
    require(package['sha256sums_checked'], 'the package set needs --sha256sums of the same stable-candidate run')
    return ('package=' + ','.join(f"{a['flavor']}:{a['sha256'][:16]}" for a in package['artifacts'])
            + f" manifest={package['manifest_sha256'][:16]} sha256sums={package['sha256sums_sha256'][:16]}")


def step_release_artifact(ctx):
    if not ctx.args.release_artifact:
        return 'real-artifact=not supplied (release code is the pinned Git object eec6c016, built locally)'
    require(ctx.args.release_sums, '--release-artifact needs --release-sums (the published 1.0.2 SHA256SUMS)')
    # Same fail-closed rule as the package root: no symlink component, single-link regular files only.
    artifact = candidate_lib.ordinary_path(ctx.args.release_artifact, '--release-artifact')
    sums = candidate_lib.ordinary_path(ctx.args.release_sums, '--release-sums')
    require(RELEASE_ASSET_NAME.fullmatch(artifact.name),
            f'{artifact.name} is not a 1.0.2 release asset name (MeowChan-1.0.2-...)')
    for path in (artifact, sums):
        require(ctx.root != path and ctx.root not in path.parents, f'{path} lies inside the candidate source root: source and artifact roots must stay apart')
    package = (ctx.candidate or {}).get('package')
    if package:
        version = ctx.candidate['version']
        package_dir = Path(package['directory'])
        require(package_dir not in artifact.parents and package_dir not in sums.parents,
                f'{artifact.name}: the 1.0.2 inputs must not come from the {version} package root {package_dir}')
        require(not (package.get('sha256sums') and os.path.samefile(sums, package['sha256sums'])),
                f'--release-sums is the SHA256SUMS of the {version} candidate; use the published 1.0.2 release')
        require(artifact.name not in {a['file'] for a in package['artifacts']}
                and candidate_lib.digest_file(artifact) not in {a['sha256'] for a in package['artifacts']},
                f'{artifact.name} is a {version} candidate package')
    listed = candidate_lib.parse_sha256sums(sums).get(artifact.name)
    actual = candidate_lib.digest_file(artifact)
    require(listed is not None, f'{artifact.name} is not listed in {sums.name}')
    require(listed == actual, f'{artifact.name} does not match its published checksum')
    (ctx.evidence / 'release-artifact.json').write_text(json.dumps({'file': artifact.name, 'sha256': actual,
                                                                    'sha256sums_sha256': candidate_lib.digest_file(sums),
                                                                    'executed': False}, indent=2) + '\n', encoding='utf-8')
    return f'real-artifact={artifact.name} sha256={actual[:16]} matches SHA256SUMS (not executed: release code is the pinned source build)'


def step_released_source(ctx):
    py = ['python3', '-I']
    out = run(ctx, 'released-prepare', ['nice', '-n', '19', 'timeout', '180s', *py, ctx.fix / 'prepare.py', ctx.src], timeout=240)
    first_line(out, 'SYNTHETIC SOURCE EXPORTED')
    text = run(ctx, 'released-source-check', [*py, ctx.fix / 'check.py', '--source', ctx.src], timeout=120)
    line = first_line(text, 'SOURCE OK')
    require(f'revision={RELEASE_REVISION}' in line, 'source export is not the pinned 1.0.2 revision')
    return line


def step_released_build(ctx):
    run(ctx, 'released-restore', ctx.restore(ctx.generator_project), timeout=1000)
    run(ctx, 'released-build', ctx.build(ctx.generator_project, RELEASE_REVISION), timeout=1000)
    require(ctx.generator_dll.is_file(), 'generator build output missing')
    return 'generator=' + candidate_lib.digest_file(ctx.generator_dll)[:16] + f' stamped=1.0.2+{RELEASE_REVISION[:8]}'


def step_released_generate(ctx):
    run(ctx, 'released-generate', ctx.heavy(ctx.isolated(
        ['dotnet', ctx.generator_dll, ctx.profile, ctx.src / 'UPGRADE-102-SOURCE.json'])), timeout=200)
    text = run(ctx, 'released-receipt-check', ['python3', '-I', ctx.fix / 'check.py', '--source', ctx.src, '--profile', ctx.profile], timeout=120)
    line = first_line(text, 'RECEIPT OK')
    shutil.copy2(ctx.profile / 'v102-receipt.json', ctx.evidence / 'released-receipt.json')
    shutil.copy2(ctx.src / 'UPGRADE-102-SOURCE.json', ctx.evidence / 'released-source-manifest.json')
    return line


def step_current_build(ctx):
    # Every file sealed and executed below must come from this build of the candidate, not from an earlier one.
    candidate_lib.require_fresh_outputs(ctx.root)
    for project in (ctx.consumer_project, ctx.test_project):
        name = Path(project).stem
        run(ctx, f'{name}-restore', ctx.restore(project), timeout=1500)
        run(ctx, f'{name}-build', ctx.build(project, ctx.sha), timeout=2400)
    require(ctx.consumer_dll.is_file(), 'consumer build output missing')
    sealed = candidate_lib.seal(ctx.candidate, 'consumer', ctx.consumer_dir)
    candidate_lib.seal(ctx.candidate, 'tests', ctx.root / 'tests/MeowChan.DesktopTests/bin/Debug/net10.0')
    ctx.candidate_path.write_text(json.dumps(ctx.candidate, indent=2, sort_keys=True) + '\n', encoding='utf-8')
    problems = candidate_lib.verify(ctx.root, ctx.candidate)
    require(not problems, 'the build changed the candidate: ' + '; '.join(problems))
    files = ctx.candidate['trees']['consumer']['files']
    return f"consumer-bin={sealed[:16]} files={len(files)} MeowChan.dll={files['MeowChan.dll'][:16]} libmeowchan.dll={files['libmeowchan.dll'][:16]}"


def trx_outcome(path):
    outcomes = {}
    for element in ET.parse(path).getroot().iter():
        if element.tag.endswith('UnitTestResult'):
            name = element.get('testName')
            require(name and name not in outcomes, f'duplicate TRX result: {name or "<unnamed>"}')
            outcomes[name] = element.get('outcome')
    return outcomes


def trx_upgrade_outcome(outcomes):
    """Accept the two exact adapter names for the upgrade fact, never a suffix.

    VSTest/xUnit emits the fully-qualified name; older adapter fixtures use
    the bare method name. A result in another class is not upgrade evidence,
    and receiving both aliases is ambiguous even if both report Passed.
    """
    matches = [name for name in (TEST_FULL_NAME, TEST_NAME) if name in outcomes]
    require(len(matches) <= 1, 'ambiguous upgrade TRX results: ' + ', '.join(matches))
    return outcomes[matches[0]] if matches else None


def step_cycles(ctx):
    # Passing TRX files can precede a testhost/teardown failure. The process must
    # also succeed; an earlier failed step must never become green from its files.
    text = run(ctx, 'cycles-test', ctx.test_command(), env=ctx.test_env(), timeout=1500)
    trx = ctx.out / 'test-results/ap04.trx'
    require(trx.is_file(), 'no TRX produced (see logs/cycles-test.log)')
    outcomes = trx_outcome(trx)
    upgrade = trx_upgrade_outcome(outcomes)
    require(upgrade == 'Passed', f'the upgrade test did not pass or was skipped: {upgrade or "absent"}')
    require(all(v == 'Passed' for v in outcomes.values()), 'a test of the class failed: ' + ', '.join(k for k, v in outcomes.items() if v != 'Passed'))
    for name in ('current-result.json', 'cycle-0.json', 'cycle-1.json', 'cycle-2.json', 'released-receipt.json'):
        require((ctx.results / name).is_file(), 'missing ' + name)
    cycles = [json.loads((ctx.results / f'cycle-{index}.json').read_bytes()) for index in range(3)]
    require(all(cycle.get('Mode') == 'observe' for cycle in cycles), 'cycle result is not an observe restart')
    expected_stamp = f"{ctx.candidate['version']}+{ctx.sha}"
    require(all(cycle.get('CurrentVersion') == expected_stamp for cycle in cycles),
            f'a restart result does not have the candidate stamp {expected_stamp}')
    require(len({cycle.get('Profile') for cycle in cycles}) == 1, 'restart results do not use one profile')
    summary = [line for line in text.splitlines() if line.startswith('Passed!')]
    return f"tests={len(outcomes)} upgrade=Passed cycles=3 {summary[0] if summary else ''}".strip()


def capture_status(ctx, name):
    """`git status --porcelain=v1` of the candidate worktree, kept as evidence; check_migrated.py demands them empty."""
    path = ctx.evidence / name
    path.write_bytes(subprocess.run(['git', 'status', '--porcelain=v1', '--untracked-files=all'], cwd=ctx.root, check=True,
                                    capture_output=True).stdout)
    return path


def step_migrated_check(ctx):
    statuses = [capture_status(ctx, 'status-after-test.txt'), ctx.evidence / 'status-before.txt']
    text = run(ctx, 'migrated-check', ['python3', '-I', ctx.fix / 'check_migrated.py', '--profile', ctx.profile, '--results', ctx.results,
                                       '--expect-revision', ctx.sha, *[a for path in statuses for a in ('--status', path)]], timeout=300)
    line = first_line(text, 'MIGRATED OK')
    require(f'current={ctx.sha} revision=expected source=clean' in line, 'migrated check did not bind the revision and a clean source tree')
    expected_stamp = f"{ctx.candidate['version']}+{ctx.sha}"
    for index in range(3):
        cycle = json.loads((ctx.results / f'cycle-{index}.json').read_bytes())
        require(cycle['CurrentVersion'] == expected_stamp, f"cycle-{index} was built as {cycle['CurrentVersion']}, expected {expected_stamp}")
    return line


def snapshot_before(ctx):
    directory = ctx.writes / 'snapshot-before'
    directory.mkdir(parents=True, exist_ok=True)
    for name in ('settings.json', 'saved_urls.json'):
        shutil.copy2(ctx.profile / name, directory / name)


def step_writes(ctx):
    ctx.writes.mkdir(parents=True, exist_ok=True)
    snapshot_before(ctx)
    require(not (ctx.profile / 'private-tags.json').exists() and not (ctx.profile / check_writes.V1_BACKUP).exists(),
            'tag files exist before the first write')
    env = ctx.env()
    run(ctx, 'write-host', ctx.consumer_command(ctx.writes / 'write-host.json', 'write-host'), env=env, cwd=ctx.consumer_dir, timeout=300)
    tags = ctx.profile / 'private-tags.json'
    require(tags.is_file(), 'the thread tag write did not create private-tags.json')
    data = tags.read_bytes()
    require(json.loads(data)['Version'] == 1, 'the first tag write did not create a version 1 file')
    require(not (ctx.profile / check_writes.V1_BACKUP).exists(), 'a v1 backup exists before the conversion')
    snapshot = ctx.writes / 'snapshot-v1'
    snapshot.mkdir()
    (snapshot / 'private-tags.json').write_bytes(data)
    (snapshot / 'meta.json').write_text(json.dumps({'sha256': candidate_lib.digest_file(snapshot / 'private-tags.json'),
                                                    'bytes': len(data), 'v1_backup_existed_before': False}) + '\n', encoding='utf-8')
    run(ctx, 'write-local-tag', ctx.consumer_command(ctx.writes / 'write-local-tag.json', 'write-local-tag'), env=env,
        cwd=ctx.consumer_dir, timeout=300)
    backup = ctx.profile / check_writes.V1_BACKUP
    require(backup.is_file() and not backup.is_symlink(), 'the conversion did not create the permanent v1 backup')
    (ctx.writes / 'backup-observations.json').write_text(json.dumps([{
        'stage': 'after-conversion', 'bytes': backup.stat().st_size,
        'sha256': candidate_lib.digest_file(backup),
    }], sort_keys=True) + '\n', encoding='utf-8')
    return f"settings+queue+pause+thread-tag written; v1 file {len(data)} bytes sha256={candidate_lib.digest_file(snapshot / 'private-tags.json')[:16]}; conversion done"


def step_readbacks(ctx):
    observations = json.loads((ctx.writes / 'backup-observations.json').read_bytes())
    for index in (1, 2):
        run(ctx, f'readback-{index}', ctx.consumer_command(ctx.writes / f'readback-{index}.json', 'readback'), env=ctx.env(),
            cwd=ctx.consumer_dir, timeout=300)
        result = ctx.writes / f'readback-{index}.json'
        require(result.is_file(), f'missing readback-{index}.json')
        backup = ctx.profile / check_writes.V1_BACKUP
        require(backup.is_file() and not backup.is_symlink(), 'permanent v1 backup disappeared during read-back')
        observations.append({'stage': f'readback-{index}', 'bytes': backup.stat().st_size,
                             'sha256': candidate_lib.digest_file(backup)})
    (ctx.writes / 'backup-observations.json').write_text(json.dumps(observations, sort_keys=True) + '\n', encoding='utf-8')
    return 'offline restarts after the writes=2'


def step_post_check(ctx):
    version = ctx.candidate['version']
    lines = check_writes.check_writes(ctx.profile, ctx.results, ctx.writes, ctx.sha, version)
    shutil.copyfile(ctx.profile / 'chan-sources.json', ctx.writes / 'chan-sources-before-opt-in.json')
    for name, mode in (('opt-in-dobrochan', 'opt-in-dobrochan'), ('opt-in-readback', 'readback')):
        run(ctx, name, ctx.consumer_command(ctx.writes / f'{name}.json', mode), cwd=ctx.consumer_dir, timeout=300)
    lines.append(check_writes.check_dobrochan_activation(ctx.profile, ctx.writes, ctx.sha, version))
    (ctx.evidence / 'post-check.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8')
    return ' | '.join(lines)


def step_downgrade_notes(ctx):
    text = (ctx.root / 'docs/releases/v1.1.0.md').read_text(encoding='utf-8')
    flat = ' '.join(text.split())
    missing = [label for label, phrase in REQUIRED_NOTES if ' '.join(phrase.split()) not in flat]
    require(not missing, 'docs/releases/v1.1.0.md lacks: ' + ', '.join(missing))
    # The way back, executed on bytes only: restoring the backup yields the version 1 document the tags were created with.
    restored = (ctx.profile / check_writes.V1_BACKUP).read_bytes()
    require(restored == (ctx.writes / 'snapshot-v1/private-tags.json').read_bytes() and json.loads(restored)['Version'] == 1,
            'restoring the backup would not give the original version 1 file')
    return f'notes={len(REQUIRED_NOTES)}/{len(REQUIRED_NOTES)} present; restore-of-backup=version 1 bytes'


STEPS = (('preflight', step_preflight), ('candidate', step_candidate), ('release-artifact', step_release_artifact),
         ('released-source', step_released_source), ('released-build', step_released_build),
         ('released-generate', step_released_generate), ('current-build', step_current_build), ('cycles', step_cycles),
         ('migrated-check', step_migrated_check), ('writes', step_writes), ('readbacks', step_readbacks),
         ('post-check', step_post_check), ('downgrade-notes', step_downgrade_notes))


# ---- report ------------------------------------------------------------------------------------------------

def verdict(records, final_problems, package_bound, sums_checked, network_isolated=True):
    """PASS needs every step PASS, an unchanged frozen candidate and its bound package set: the Linux package
    manifest whose source_commit is the candidate AND the SHA256SUMS of the same stable-candidate run. A complete run
    without them is SOURCE-ONLY, a diagnosis and never an acceptance; --allow-no-package only permits running it."""
    if final_problems or any(r['status'] == 'FAIL' for r in records):
        return 'FAIL'
    expected = tuple(name for name, _ in STEPS)
    observed = tuple(r.get('name') for r in records)
    if observed != expected or any(r.get('status') != 'PASS' for r in records):
        return 'INCOMPLETE'
    if not (package_bound and sums_checked and network_isolated):
        return 'SOURCE-ONLY'
    return 'PASS'


def prefix(tokens):
    return f"AP04 candidate={tokens['commit']} bin={tokens['bin']} pkg={tokens['pkg']}"


def render(tokens, records, final_problems, result, out):
    lines = [f"{prefix(tokens)} out={out}"]
    for record in records:
        lines.append(f"{prefix(tokens)} step={record['name']} status={record['status']} seconds={record['seconds']} {record['detail']}".rstrip())
    for problem in final_problems:
        lines.append(f'{prefix(tokens)} step=final-verify status=FAIL {problem}')
    complete = tuple(record.get('name') for record in records) == tuple(name for name, _ in STEPS) \
        and all(record.get('status') == 'PASS' for record in records)
    if not final_problems and complete:
        lines.append(f'{prefix(tokens)} step=final-verify status=PASS same commit, clean worktree, built files and package root unchanged')
    elif not final_problems:
        lines.append(f'{prefix(tokens)} step=final-verify status=NOT-RUN run was incomplete; acceptance was not verified')
    if result == 'SOURCE-ONLY':
        lines.append(f'{prefix(tokens)} NOTE package binding or OS network isolation absent: source-only diagnosis, NOT an AP04 acceptance')
    lines.append(f'{prefix(tokens)} VERDICT={result}')
    lines.append(f'{prefix(tokens)} SCOPE source-upgrade evidence only: synthetic profile written by the released 1.0.2 code from the pinned Git object; '
                 'DesktopSessionHost and PluginSession processes, no window; loose-file tag conversion at store level; packaged-release verification '
                 'was not executed (package root/checksums are provenance only); NOT a real-profile, UI, platform, Danbooru-network or release acceptance')
    return lines


def dry_run(ctx):
    print('AP04 DRY RUN: nothing is executed, nothing is written, no evidence is produced.')
    print(f'candidate={ctx.sha} out={ctx.out} network={ctx.namespace_backend if ctx.netns else "handler-only"} lock={ctx.lock} '
          f'lock-wait<={ctx.lock_wait}s per heavy command')
    package = (f'package set of {ctx.args.linux_package_dir} + {ctx.args.sha256sums}' if ctx.args.linux_package_dir
               else 'NO package: source-only diagnosis, the verdict cannot be PASS')
    show = [
        ('preflight', f'git status/rev-parse, no ignored build outputs (fresh worktree), tool + `{ctx.namespace_backend} namespace` probe, '
                      'disk, offline feed, pinned 1.0.2 object'),
        ('candidate', 'ap04_candidate.identity (commit, tree, version, ' + package + ')'),
        ('release-artifact', 'SHA-256 of --release-artifact against --release-sums (optional)'),
        ('released-source', shlex.join(['python3', '-I', str(ctx.fix / 'prepare.py'), str(ctx.src)])),
        ('released-build', shlex.join(map(str, ctx.restore(ctx.generator_project))) + '\n      ' + shlex.join(map(str, ctx.build(ctx.generator_project, RELEASE_REVISION)))),
        ('released-generate', shlex.join(map(str, ctx.heavy(ctx.isolated(
            ['dotnet', str(ctx.generator_dll), str(ctx.profile), str(ctx.src / 'UPGRADE-102-SOURCE.json')]))))),
        ('current-build', shlex.join(map(str, ctx.restore(ctx.consumer_project))) + '\n      ' + shlex.join(map(str, ctx.build(ctx.consumer_project, ctx.sha)))
         + '\n      (same for ' + ctx.test_project + ', then seal of both bin directories)'),
        ('cycles', shlex.join(map(str, ctx.test_command())) + '\n      env MEOWCHAN_RELEASED102_* -> ' + str(ctx.profile)),
        ('migrated-check', 'python3 -I check_migrated.py --profile ... --results ... --expect-revision ' + ctx.sha),
        ('writes', shlex.join(map(str, ctx.consumer_command(ctx.writes / 'write-host.json', 'write-host'))) + '\n      copy private-tags.json (version 1), then mode write-local-tag'),
        ('readbacks', shlex.join(map(str, ctx.consumer_command(ctx.writes / 'readback-N.json', 'readback'))) + '  (N = 1, 2)'),
        ('post-check', 'check writes and backup bytes, confirm Dobrochan opt-in and verify it after restart'),
        ('downgrade-notes', 'docs/releases/v1.1.0.md phrases + restore-of-backup on bytes'),
    ]
    for name, text in show:
        print(f'  {name}: {text}')
    print('  final-verify: ap04_candidate.verify (same commit, clean, sealed files and package unchanged), report.txt/report.json')


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--candidate-sha', required=True, help='the frozen full commit id the worktree must be at')
    parser.add_argument('--out', type=Path, required=True, help=f'new directory below {ALLOWED_OUT} (short path)')
    parser.add_argument('--out-root', type=Path, default=ALLOWED_OUT, help='allowed evidence parent; no symlink components')
    parser.add_argument('--offline-feed', type=Path, default=FEED, help='prewarmed local NuGet feed; no downloads')
    parser.add_argument('--heavy-lock', type=Path, default=LOCK, help='shared serialization lock path')
    parser.add_argument('--root', type=Path, default=ROOT, help='clean detached worktree of the candidate (default: this checkout)')
    parser.add_argument('--linux-package-dir', type=Path, help='stable-candidate `linux-packages` directory (manifest source_commit must equal the SHA)')
    parser.add_argument('--rid', default='linux-x64')
    parser.add_argument('--sha256sums', type=Path,
                        help='SHA256SUMS of the same stable-candidate run (required with --linux-package-dir; must list the same checksums)')
    parser.add_argument('--allow-no-package', action='store_true',
                        help='run without the package set as a source-only diagnosis: the verdict is then SOURCE-ONLY, never PASS')
    parser.add_argument('--lock-wait', type=int, default=DEFAULT_LOCK_WAIT,
                        help=f'seconds each restore/build/test may wait for {LOCK.name} on top of its own timeout (default {DEFAULT_LOCK_WAIT})')
    parser.add_argument('--release-artifact', type=Path, help='owner-supplied published 1.0.2 asset (checksum only)')
    parser.add_argument('--release-sums', type=Path, help='the published 1.0.2 SHA256SUMS')
    parser.add_argument('--namespace-backend', choices=NAMESPACE_BACKENDS, default=DEFAULT_NAMESPACE_BACKEND,
                        help='OS namespace launcher (default: bwrap; bwrap-root is for hosted images denying unprivileged uid_map writes; unshare is explicit only)')
    parser.add_argument('--no-netns', action='store_true', help='skip the private network namespace (handler-only blocking; never an implicit fallback)')
    parser.add_argument('--dry-run', action='store_true', help='print the plan; execute and write nothing')
    args = parser.parse_args(argv)
    if not candidate_lib.SHA1.fullmatch(args.candidate_sha):
        parser.error('--candidate-sha must be a full lowercase 40-hex commit id')
    if args.lock_wait < 1:
        parser.error('--lock-wait must be at least 1 second')
    if args.allow_no_package and (args.linux_package_dir or args.sha256sums):
        parser.error('--allow-no-package contradicts --linux-package-dir/--sha256sums')
    if bool(args.release_artifact) != bool(args.release_sums):
        parser.error('--release-artifact and --release-sums belong together: the published 1.0.2 asset and its SHA256SUMS')
    if bool(args.linux_package_dir) != bool(args.sha256sums):
        parser.error('--linux-package-dir and --sha256sums belong together: the package manifest and SHA256SUMS of one stable-candidate run')
    if not args.dry_run and not args.linux_package_dir and not args.allow_no_package:
        parser.error('no candidate package set: pass --linux-package-dir and --sha256sums of the stable-candidate run, '
                     'or --allow-no-package for a source-only diagnosis that can never PASS')
    ctx = Context(args)
    if args.dry_run:
        dry_run(ctx)
        return 0
    records, stopped = [], False
    for name, function in STEPS:
        started = time.monotonic()
        if stopped:
            records.append({'name': name, 'status': 'SKIP', 'seconds': 0, 'detail': 'not run after an earlier failure'})
            continue
        try:
            detail, status = function(ctx), 'PASS'
        except (StepFailed, ValueError, OSError, KeyError, IndexError, TypeError, json.JSONDecodeError, subprocess.SubprocessError) as error:
            detail, status, stopped = 'REASON ' + str(error).replace('\n', ' '), 'FAIL', True
        records.append({'name': name, 'status': status, 'seconds': round(time.monotonic() - started), 'detail': detail})
        print(f"{name}: {status} {detail}", flush=True)
        if name == 'preflight' and status == 'FAIL':
            print('AP04 refused: nothing was created.', file=sys.stderr)
            return 2
    final_problems = []
    stopped_at = next((record['name'] for record in records if record['status'] == 'FAIL'), None)
    if ctx.candidate is not None:
        final_problems = candidate_lib.verify(ctx.root, ctx.candidate)
    else:
        try:
            candidate_lib.require_frozen(ctx.root, ctx.sha)
        except ValueError as error:
            final_problems.append(str(error))
    if stopped_at:
        final_problems.append(f'run stopped after {stopped_at}; final acceptance was not verified')
    package = ctx.candidate.get('package') if ctx.candidate else None
    result = verdict(records, final_problems, package is not None, bool(package and package.get('sha256sums_checked')),
                     network_isolated=ctx.netns)
    lines = render(ctx.tokens(), records, final_problems, result, str(ctx.out))
    (ctx.out / 'report.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8')
    (ctx.out / 'report.json').write_text(json.dumps({'candidate': ctx.tokens(), 'verdict': result, 'steps': records,
                                                     'final_problems': final_problems,
                                                     'execution': {'root': str(ctx.root), 'netns': ctx.netns, 'namespace_backend': ctx.namespace_backend,
                                                                   'namespace_verified': ctx.namespace_verified,
                                                                   'offline_feed': str(ctx.feed), 'heavy_lock': str(ctx.lock),
                                                                   'out_root': str(ctx.out_root)},
                                                     'source_upgrade': {'synthetic_profile': True, 'released_revision': RELEASE_REVISION,
                                                                       'executed': bool(ctx.candidate and not stopped_at)},
                                                     'packaged_release': {'verification': 'not-executed',
                                                                          'artifact_root_bound': bool(package),
                                                                          'sha256sums_bound': bool(package and package.get('sha256sums_checked'))},
                                                     'finished_utc': datetime.datetime.now(datetime.timezone.utc).isoformat()}, indent=2) + '\n',
                                         encoding='utf-8')
    print('\n'.join(lines))
    return 0 if result == 'PASS' else 1


if __name__ == '__main__':
    sys.exit(main())
