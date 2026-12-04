#!/usr/bin/env python3
"""Test acceptance routing with bundle fixtures and optional SDK-published apphosts."""
import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import tempfile
import unittest
from unittest import mock
import zipfile
import zlib

SCRIPTS = Path(__file__).resolve().parent


def load(filename):
    spec = importlib.util.spec_from_file_location(filename.replace('-', '_'), SCRIPTS / filename)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


boundary = load('apphost-acceptance-boundary.py')
DEBUG = b'RunDevelopmentHost\x01\x00\x05Debug\x00\x00' + b''.join(
    value.encode('utf-16-le') for value in boundary.SWITCHES.values())
RELEASE = b'\x01\x00\x07Release\x00\x00'
FORBIDDEN_SWITCH = '--smoke-boundary-fixture'
SDK_RUNTIME = os.environ.get('MEOWCHAN_BOUNDARY_FIXTURE_RID')


def bundle_bytes(entries, host_prefix=b'fixture host'):
    def text(value):
        utf8 = value.encode('utf-8')
        return bytes([len(utf8)]) + utf8  # All fixture names fit in one length byte.

    data = bytearray(host_prefix + bytes(8) + boundary.BUNDLE_SIGNATURE)
    records = []
    for name, kind, payload, compressed in [
        *entries, ('MeowChan.deps.json', 3, b'{}', False),
        ('MeowChan.runtimeconfig.json', 4, b'{}', False)
    ]:
        packed = zlib.compress(payload)[2:-4] if compressed else payload
        records.append((name, kind, len(data), len(payload), len(packed) if compressed else 0))
        data.extend(packed)
    struct.pack_into('<q', data, len(host_prefix), len(data))
    data += struct.pack('<IIi', 6, 0, len(records)) + text('fixture')
    deps, config = records[-2:]
    data += struct.pack('<qqqqQ', deps[2], deps[3], config[2], config[3], 0)
    for name, kind, offset, size, packed_size in records:
        data += struct.pack('<qqqB', offset, size, packed_size, kind) + text(name)
    return data


class BoundaryTests(unittest.TestCase):
    def test_every_runner_dry_run_checks_its_switch_and_starts_no_ui(self):
        with tempfile.TemporaryDirectory() as temporary:
            apphost = Path(temporary) / 'MeowChan'
            apphost.write_bytes(bundle_bytes([('MeowChan.dll', 1, DEBUG, True)]))
            for filename, switch in boundary.SWITCHES.items():
                with self.subTest(runner=filename):
                    runner = load(filename)
                    output = io.StringIO()
                    with mock.patch('subprocess.Popen', side_effect=AssertionError('No desktop in dry-run')), contextlib.redirect_stdout(output):
                        self.assertEqual(runner.main([str(apphost), '--dry-run']), 0)
                    proof = json.loads(output.getvalue())
                    self.assertEqual(proof['acceptanceConfiguration'], 'Debug')
                    self.assertEqual(proof['switch'], switch)
                    self.assertFalse(proof['acceptanceExecuted'])
                    self.assertFalse(proof['shippingArtifactExecuted'])
                    # Every runner must reject Release, not merely print a changed claim.
                    apphost.write_bytes(bundle_bytes([('MeowChan.dll', 1, RELEASE, True)]))
                    with self.assertRaisesRegex(ValueError, 'Debug apphost'):
                        runner.main([str(apphost), '--dry-run'])
                    apphost.write_bytes(bundle_bytes([('MeowChan.dll', 1, DEBUG, True)]))

    def test_configuration_and_hook_and_requested_switch_are_all_required(self):
        with tempfile.TemporaryDirectory() as temporary:
            apphost = Path(temporary) / 'MeowChan'
            managed = apphost.with_suffix('.dll')
            apphost.write_bytes(b'thin apphost' + bytes(8) + boundary.BUNDLE_SIGNATURE)
            runner, switch = next(iter(boundary.SWITCHES.items()))
            for bad in (RELEASE, DEBUG.replace(b'RunDevelopmentHost', b'other'),
                        DEBUG.replace(b'\x05Debug', b'\x07Release'),
                        DEBUG.replace(switch.encode('utf-16-le'), b'other')):
                managed.write_bytes(bad)
                with self.assertRaises(ValueError):
                    boundary.require_debug(apphost, runner)
            managed.write_bytes(RELEASE)
            boundary.require_release(apphost)
            managed.write_bytes(DEBUG)
            with self.assertRaises(ValueError):
                boundary.require_release(apphost)

    def test_release_rejects_even_unregistered_smoke_switches(self):
        with tempfile.TemporaryDirectory() as temporary:
            apphost = Path(temporary) / 'MeowChan'
            for marker in (b'RunDevelopmentHost', FORBIDDEN_SWITCH.encode('utf-16-le')):
                with self.subTest(marker=marker):
                    apphost.write_bytes(bundle_bytes([
                        ('MeowChan.dll', 1, RELEASE + marker, True)
                    ], host_prefix=RELEASE))
                    with self.assertRaisesRegex(ValueError, 'Shipping artifacts'):
                        boundary.require_release(apphost)

    def test_only_the_manifest_product_controls_the_boundary(self):
        with tempfile.TemporaryDirectory() as temporary:
            apphost = Path(temporary) / 'MeowChan.exe'
            sibling = apphost.with_suffix('.dll')
            runner = 'apphost-workflow-smoke.py'
            for compressed in (True, False):
                with self.subTest(compressed=compressed):
                    sibling.write_bytes(RELEASE)
                    apphost.write_bytes(bundle_bytes([('MeowChan.dll', 1, DEBUG, compressed)]))
                    boundary.require_debug(apphost, runner)
                    with self.assertRaisesRegex(ValueError, 'Shipping artifacts'):
                        boundary.require_release(apphost)
                    sibling.write_bytes(DEBUG)
                    apphost.write_bytes(bundle_bytes([
                        ('Other.dll', 1, DEBUG, False), ('MeowChan.dll', 1, RELEASE, compressed)
                    ], host_prefix=DEBUG))
                    boundary.require_release(apphost)
                    with self.assertRaisesRegex(ValueError, 'Debug apphost'):
                        boundary.require_debug(apphost, runner)

    def test_missing_ambiguous_or_damaged_product_cannot_use_an_external_dll(self):
        with tempfile.TemporaryDirectory() as temporary:
            apphost = Path(temporary) / 'MeowChan'
            apphost.with_suffix('.dll').write_bytes(RELEASE)
            product = ('MeowChan.dll', 1, RELEASE, True)
            damaged = bundle_bytes([product])
            first_payload = len(b'fixture host') + 8 + len(boundary.BUNDLE_SIGNATURE)
            damaged[first_payload] = 0xff  # Invalid raw DEFLATE block type.
            wrong_kind = ('MeowChan.dll', 5, RELEASE, True)
            for case, data in [('missing entry', bundle_bytes([])),
                               ('wrong type', bundle_bytes([wrong_kind])),
                               ('duplicate name', bundle_bytes([product, product])),
                               ('truncated manifest', bundle_bytes([product])[:-1]),
                               ('invalid DEFLATE', damaged)]:
                with self.subTest(case=case):
                    apphost.write_bytes(data)
                    with self.assertRaises(ValueError):
                        boundary.require_release(apphost)

    def test_raw_host_bytes_cannot_stand_in_for_the_product(self):
        with tempfile.TemporaryDirectory() as temporary:
            apphost = Path(temporary) / 'MeowChan'
            apphost.write_bytes(RELEASE)
            with self.assertRaisesRegex(ValueError, 'MeowChan.dll missing'):
                boundary.require_release(apphost)

    @unittest.skipUnless(SDK_RUNTIME, 'SDK bundle fixtures require MEOWCHAN_BOUNDARY_FIXTURE_RID')
    def test_sdk_published_compressed_debug_and_release_bundles(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            project = root / 'MeowChan.csproj'
            project.write_text('''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <EmbeddedResource Include="padding.bin" />
  </ItemGroup>
</Project>
''', encoding='utf-8')
            # Ensure the managed entry meets the SDK's compression threshold in both configurations.
            (root / 'padding.bin').write_bytes(bytes(16384))
            debug_body = '\n'.join(f'    Console.WriteLine("{switch}");' for switch in boundary.SWITCHES.values())
            (root / 'Program.cs').write_text(f'''using System;
#if DEBUG
RunDevelopmentHost();
static void RunDevelopmentHost()
{{
{debug_body}
}}
#else
Console.WriteLine("{FORBIDDEN_SWITCH}");
#endif
''', encoding='utf-8')
            for configuration in ('Debug', 'Release'):
                with self.subTest(configuration=configuration):
                    output = root / configuration
                    subprocess.run(['dotnet', 'publish', str(project), '-c', configuration, '-r', SDK_RUNTIME,
                                    '--self-contained', 'true', '-p:PublishSingleFile=true',
                                    '-p:EnableCompressionInSingleFile=true', '-o', str(output)],
                                   cwd=SCRIPTS.parent, check=True, timeout=300)
                    apphost = output / ('MeowChan.exe' if SDK_RUNTIME.startswith('win-') else 'MeowChan')
                    manifest = boundary.bundle_manifest(apphost.read_bytes())
                    self.assertGreater(manifest['entries']['MeowChan.dll']['compressedBytes'], 0)
                    if configuration == 'Debug':
                        for runner in boundary.SWITCHES:
                            boundary.require_debug(apphost, runner)
                    else:
                        payload = boundary.managed_payload(apphost)
                        self.assertIn(RELEASE, payload)
                        self.assertIn(FORBIDDEN_SWITCH.encode('utf-16-le'), payload)
                        with self.assertRaisesRegex(ValueError, 'Shipping artifacts'):
                            boundary.require_release(apphost)

    def test_thin_mac_host_is_not_enough_product_payload_must_match(self):
        with tempfile.TemporaryDirectory() as temporary:
            contents = Path(temporary) / 'MeowChan.app/Contents'
            native = contents / 'MacOS/MeowChan'
            managed = contents / 'Resources/application/MeowChan.dll'
            native.parent.mkdir(parents=True)
            managed.parent.mkdir(parents=True)
            native.write_bytes(DEBUG)  # must not hide a Release managed payload
            managed.write_bytes(RELEASE)
            with self.assertRaises(ValueError):
                boundary.require_debug(native, 'macos-apphost-smoke.py')
            managed.write_bytes(DEBUG)
            boundary.require_debug(native, 'macos-apphost-smoke.py')

    def test_apprun_inspects_the_actual_product(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / 'AppRun').write_text('launcher')
            product = root / 'usr/lib/meowchan/MeowChan'
            product.parent.mkdir(parents=True)
            product.write_bytes(bundle_bytes([('MeowChan.dll', 1, DEBUG, True)]))
            boundary.require_debug(root / 'AppRun', 'apphost-workflow-smoke.py')

    def test_workflow_routes_every_in_app_probe_to_acceptance_paths(self):
        text = (SCRIPTS.parent / '.github/workflows/dotnet-desktop.yml').read_text()
        direct = [line for line in text.splitlines() if 'run:' in line and any(
            filename in line for filename in boundary.SWITCHES)]
        self.assertEqual(len(direct), 5)  # macOS startup/playback/workflow; Windows playback/workflow
        for line in direct:
            self.assertIn('artifacts/acceptance-', line)
        for platform in ('macos', 'media', 'linux'):
            self.assertIn(f'artifacts/acceptance-{platform}-build', text)
            self.assertIn(f'artifacts/{platform}-publish', text)
        self.assertIn('--layout-only --package-dir artifacts/linux-packages', text)
        self.assertIn('--package-dir artifacts/acceptance-linux-packages', text)
        self.assertIn('boundary.validate_macos_release(', text)
        self.assertIn("output / 'evidence' / rid / 'debug-acceptance'", text)

    def test_linux_layout_only_is_forwarded_but_default_remains_full_acceptance(self):
        runner = load('linux-distribution-gates.py')
        args = mock.Mock(package_dir=Path('/packages'), manifest=Path('/packages/linux-x64-package-manifest.json'),
                         source_commit='a' * 40, runtime='linux-x64', scenario='bundled-vlc', layout_only=True)
        # This command-construction contract also runs in the Windows packaging
        # job, where POSIX identity APIs do not exist. No Docker is executed.
        with mock.patch.object(runner.os, 'getuid', return_value=1000, create=True), \
             mock.patch.object(runner.os, 'getgid', return_value=1000, create=True):
            cmd = runner.docker_command(args, 'sha256:' + 'b' * 64, 'owned', 'c' * 32,
                                        Path('/work'), Path('/evidence'), Path('/scripts'), Path('/fixtures'))
            self.assertIn('--layout-only', cmd)
            self.assertEqual('1000:1000', cmd[cmd.index('--user') + 1])
            args.layout_only = False
            self.assertNotIn('--layout-only', runner.docker_command(args, 'image', 'owned', 'c' * 32,
                             Path('/work'), Path('/evidence'), Path('/scripts'), Path('/fixtures')))

    def test_release_macos_binding_is_independent_of_debug_acceptance(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            packages, evidence = root / 'packages', root / 'evidence'
            packages.mkdir(); evidence.mkdir()
            dmg = packages / 'MeowChan-1.0-osx-arm64.dmg'
            archive = packages / 'MeowChan-1.0-osx-arm64.zip'
            dmg.write_bytes(b'release DMG')
            host = b'release native host'
            files = {'Contents/MacOS/MeowChan': __import__('hashlib').sha256(host).hexdigest(),
                     'Contents/Resources/application/MeowChan.dll': __import__('hashlib').sha256(RELEASE).hexdigest()}
            with zipfile.ZipFile(archive, 'w') as package:
                package.writestr('MeowChan.app/Contents/MacOS/MeowChan', host)
                package.writestr('MeowChan.app/Contents/Resources/application/MeowChan.dll', RELEASE)
            signatures = dict(runtime='osx-arm64', files=files, signatures_verified=True,
                              dependency_closure=True, coreclr_entitlements_verified=True)
            report = dict(runtime='osx-arm64', dmg=dmg.name, dmgSha256=boundary.sha256(dmg),
                          mountedAndCopied=True, applicationsShortcut='/Applications',
                          sourceSignatures={'files': files}, copiedSignatures={'files': files},
                          apphostSha256=files['Contents/MacOS/MeowChan'])
            for name, value in [('source.txt', 'a' * 40), ('version.txt', '1.0'),
                                ('archive.sha256', boundary.sha256(dmg))]:
                (evidence / name).write_text(value)
            (evidence / 'signatures.json').write_text(json.dumps(signatures))
            (evidence / 'dmg.json').write_text(json.dumps(report))
            _, proof = boundary.validate_macos_release(packages, evidence, '1.0', 'osx-arm64', 'a' * 40)
            self.assertEqual(proof['configuration'], 'Release')
            self.assertFalse(proof['executionClaim'])
            for key, value in [('mountedAndCopied', False), ('apphostSha256', '0' * 64),
                               ('applicationsShortcut', '/wrong')]:
                with self.subTest(key=key):
                    (evidence / 'dmg.json').write_text(json.dumps(dict(report, **{key: value})))
                    with self.assertRaises(ValueError):
                        boundary.validate_macos_release(packages, evidence, '1.0', 'osx-arm64', 'a' * 40)


if __name__ == '__main__':
    unittest.main()
