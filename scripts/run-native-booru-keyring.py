#!/usr/bin/env python3
"""Exercise a disposable hosted job's native vault. Pass --mac-cleanup for the A/B retry proof."""

from contextlib import contextmanager, nullcontext
import ctypes
import importlib
import os
from pathlib import Path
import secrets
import signal
import stat
import subprocess
import sys
import tempfile
from uuid import uuid4
import xml.etree.ElementTree as ET

shards = importlib.import_module('run-dotnet-shards')
PROJECT = Path('tests/MeowChan.PluginRuntime.Tests/MeowChan.PluginRuntime.Tests.csproj')
ASSEMBLY = PROJECT.parent / 'bin' / 'Release' / 'net10.0' / f'{PROJECT.stem}.dll'
TEST_CLASS = 'MeowChan.PluginRuntime.Tests.BooruSecretStoreTests'
PHASES = ('Native01Write', 'Native02ReopenAndReplace', 'Native03ReopenAndDelete', 'Native04ConfirmDeletion')
MAC_CLEANUP_PHASES = ('MacCleanup01SaveInA', 'MacCleanup02RevokeInLockedA', 'MacCleanup03RetryInB',
                      'MacCleanup04RetryInOriginalA')
RUN_ID_ENV = 'MEOWCHAN_TEST_NATIVE_BOORU_STORE_ID'
MAC_CLEANUP_ROOT = 'MEOWCHAN_TEST_MAC_CLEANUP_ROOT'
TARGET_PREFIX = 'MeowChan.Booru.ApiKey.Test.'


def security(command, *args):
    # Keep even diagnostics private: argv can contain the temporary password.
    try:
        return subprocess.run(['/usr/bin/security', command, *args], stdin=subprocess.DEVNULL,
                              capture_output=True, encoding='utf-8', timeout=10,
                              env={**os.environ, 'LC_ALL': 'C'})
    except (OSError, subprocess.SubprocessError, UnicodeError) as error:
        raise RuntimeError(f'macOS {command} could not complete ({type(error).__name__})') from None


def change_keychain(command, *args):
    result = security(command, *args)
    if result.returncode:
        raise RuntimeError(f'macOS {command} failed (exit {result.returncode})')


def keychain_paths(command, *args):
    result = security(command, *args)
    if (command == 'default-keychain' and result.returncode == 1 and not result.stdout
            and result.stderr.strip().endswith(': A default keychain could not be found.')):
        return []
    if result.returncode or result.stderr:
        raise RuntimeError(f'macOS {command} state could not be read (exit {result.returncode})')
    paths = []
    for line in result.stdout.splitlines():
        line = line.strip()
        if not (line.startswith('"/') and line.endswith('"')):
            raise RuntimeError(f'macOS {command} returned an invalid keychain path')
        paths.append(line[1:-1])
    if command == 'default-keychain' and len(paths) != 1:
        raise RuntimeError('macOS default-keychain returned an ambiguous result')
    return paths


@contextmanager
def private_keychain(directory, name='booru-test.keychain-db'):
    domain = ('-d', 'user')
    search_list = keychain_paths('list-keychains', *domain)
    default = keychain_paths('default-keychain', *domain)
    # Creating a keychain can itself set the default, and its setter has no clear operation.
    if not default:
        raise RuntimeError('No macOS user default keychain to restore')
    if keychain_paths('default-keychain') != default:
        raise RuntimeError('The effective macOS default keychain does not match the user default')
    original_default = default[0]
    # The setter requires an existing, mutable keychain owned by the runner.
    try:
        original_file = Path(original_default).stat()
    except OSError:
        raise RuntimeError('The original macOS default keychain file is unavailable') from None
    owner_rw = stat.S_IRUSR | stat.S_IWUSR
    immutable = stat.UF_IMMUTABLE | stat.SF_IMMUTABLE
    if (not stat.S_ISREG(original_file.st_mode) or original_file.st_uid != (os.geteuid() or os.getuid())
            or original_file.st_mode & owner_rw != owner_rw or getattr(original_file, 'st_flags', 0) & immutable):
        raise RuntimeError('The original macOS default keychain cannot be restored by this user')

    keychain = directory / name
    password = secrets.token_hex(32)
    restore_default = False
    try:
        change_keychain('create-keychain', '-p', password, str(keychain))
        change_keychain('unlock-keychain', '-p', password, str(keychain))
        change_keychain('list-keychains', *domain, '-s', str(keychain))
        restore_default = True  # A failed or interrupted setter may already have changed the default.
        change_keychain('default-keychain', *domain, '-s', str(keychain))
        # The store uses SecKeychainCopyDefault, so verify the effective default too.
        if (keychain_paths('default-keychain') != [str(keychain)]
                or keychain_paths('list-keychains', *domain) != [str(keychain)]):
            raise RuntimeError('The temporary macOS keychain is not isolated')
        yield keychain, password
    finally:
        cleanup = []
        if restore_default:
            cleanup.append(('default-keychain', *domain, '-s', original_default))
        if keychain.exists():
            cleanup.append(('delete-keychain', str(keychain)))
        cleanup.append(('list-keychains', *domain, '-s', *search_list))
        failures = []
        for command, *args in cleanup:
            try:
                change_keychain(command, *args)
            except RuntimeError as error:
                failures.append(str(error))
        if failures:
            raise RuntimeError('macOS keychain cleanup failed. ' + ' '.join(failures))
        if (keychain.exists() or keychain_paths('list-keychains', *domain) != search_list
                or keychain_paths('default-keychain', *domain) != default
                or keychain_paths('default-keychain') != default):
            raise RuntimeError('The temporary macOS keychain was not deleted or the job state was not restored')


def delete_windows_target(run_id):
    from ctypes import wintypes

    delete = ctypes.WinDLL('advapi32.dll', use_last_error=True).CredDeleteW
    delete.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD]
    delete.restype = wintypes.BOOL
    if not delete(TARGET_PREFIX + run_id, 1, 0):  # CRED_TYPE_GENERIC
        status = ctypes.get_last_error()
        if status != 1168:  # ERROR_NOT_FOUND, expected after Native04.
            raise RuntimeError(f'Windows test credential cleanup failed (Win32 error {status})')


def require_passed(trx, phase):
    if list(trx.parent.glob('*.trx')) != [trx]:
        raise RuntimeError(f'{phase} did not produce exactly one TRX')
    try:
        root = ET.parse(trx).getroot()
    except (OSError, ET.ParseError):
        raise RuntimeError(f'{phase} produced no readable TRX') from None
    summaries = root.findall('./{*}ResultSummary')
    results = root.findall('./{*}Results/*')
    definitions = root.findall('./{*}TestDefinitions/*')
    if len(summaries) != 1 or len(results) != 1 or len(definitions) != 1:
        raise RuntimeError(f'{phase} did not produce exactly one test result and definition')
    summary, result, definition = summaries[0], results[0], definitions[0]
    counters = summary.find('./{*}Counters')
    method = definition.find('./{*}TestMethod')
    if (summary.get('outcome') not in ('Completed', 'Passed') or counters is None
            or any(counters.get(key) != '1' for key in ('total', 'executed', 'passed'))
            or result.tag.rsplit('}', 1)[-1] != 'UnitTestResult'
            or definition.tag.rsplit('}', 1)[-1] != 'UnitTest'
            or result.get('outcome') != 'Passed' or not result.get('testId')
            or not result.get('executionId') or result.get('testId') != definition.get('id')
            or method is None or method.get('className') != TEST_CLASS or method.get('name') != phase):
        raise RuntimeError(f'{phase} did not report one passed result for the exact method')


def run_phase(directory, phase, run_id):
    results = directory / phase
    results.mkdir()
    command = ['dotnet', 'test', str(PROJECT), '--configuration', 'Release', '--no-build', '--no-restore',
               '-m:1', '--filter', f'FullyQualifiedName={TEST_CLASS}.{phase}',
               '--results-directory', str(results), '--logger', 'trx;LogFileName=phase.trx']
    print(f'{phase} running', flush=True)
    env = {**os.environ, RUN_ID_ENV: run_id}
    if phase in MAC_CLEANUP_PHASES:
        env[MAC_CLEANUP_ROOT] = str(directory)
    with subprocess.Popen(command, env=env, stdin=subprocess.DEVNULL,
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                          **shards.process_creation_kwargs()) as process:
        try:
            status = process.wait(timeout=60)
        except (subprocess.TimeoutExpired, KeyboardInterrupt) as error:
            shards.terminate_process_tree(process, cleanup_grace_seconds=3)
            raise RuntimeError(f'{phase} did not complete ({type(error).__name__})') from None
    if status:
        raise RuntimeError(f'{phase} failed (dotnet exit {status})')
    require_passed(results / 'phase.trx', phase)
    print(f'{phase} passed', flush=True)


def interrupt(_signum, _frame):
    raise KeyboardInterrupt


def run_mac_cleanup(directory, run_id, keychain, password):
    save, revoke, retry_other, retry_original = MAC_CLEANUP_PHASES
    run_phase(directory, save, run_id)
    change_keychain('lock-keychain', str(keychain))
    run_phase(directory, revoke, run_id)
    change_keychain('unlock-keychain', '-p', password, str(keychain))
    with private_keychain(directory, 'booru-alternate.keychain-db'):
        run_phase(directory, retry_other, run_id)
    # Leaving the nested fixture verifies that A is again the only keychain and effective default.
    run_phase(directory, retry_original, run_id)


def main(*, mac_cleanup=False):
    runner_os = {'win32': 'Windows', 'darwin': 'macOS'}.get(sys.platform)
    if (os.environ.get('GITHUB_ACTIONS') != 'true' or os.environ.get('RUNNER_ENVIRONMENT') != 'github-hosted'
            or runner_os is None or os.environ.get('RUNNER_OS') != runner_os):
        raise RuntimeError('Native Booru evidence requires a GitHub-hosted Windows or macOS job')
    if mac_cleanup and runner_os != 'macOS':
        raise RuntimeError('The two-keychain cleanup proof requires macOS')
    if not ASSEMBLY.is_file():
        raise RuntimeError('The Release PluginRuntime test assembly is missing')
    signal.signal(signal.SIGTERM, interrupt)
    run_id = uuid4().hex
    with tempfile.TemporaryDirectory(prefix='booru-keyring-', dir=os.environ['RUNNER_TEMP']) as temporary:
        directory = Path(temporary).resolve()
        vault = private_keychain(directory) if runner_os == 'macOS' else nullcontext()
        try:
            with vault as keychain:
                if mac_cleanup:
                    run_mac_cleanup(directory, run_id, *keychain)
                else:
                    for phase in PHASES:
                        run_phase(directory, phase, run_id)
        finally:
            if runner_os == 'Windows':
                delete_windows_target(run_id)
    print('Native Booru keyring evidence complete and vault cleanup verified.', flush=True)


if __name__ == '__main__':
    try:
        if sys.argv[1:] not in ([], ['--mac-cleanup']):
            sys.exit('Usage: run-native-booru-keyring.py [--mac-cleanup]')
        main(mac_cleanup=bool(sys.argv[1:]))
    except RuntimeError as error:
        sys.exit(str(error))
    except (OSError, KeyboardInterrupt, KeyError) as error:
        sys.exit(f'Native Booru keyring evidence incomplete ({type(error).__name__})')
