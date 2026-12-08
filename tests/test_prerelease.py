"""Current-source prerelease/stable assembly; synthetic native evidence is never native proof."""
import contextlib
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import plistlib
import re
import runpy
import shutil
import subprocess
import sys
import tarfile
import tempfile
import textwrap
import unittest
from types import SimpleNamespace
from unittest.mock import patch
import zipfile

try:
    from tests import workflow_shell
except ModuleNotFoundError:
    import workflow_shell
workflow_bash = workflow_shell.workflow_bash

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('alpha_assembly', ROOT / 'scripts/assemble-prerelease.py')
A = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(A)
VERSION = '1.0.0-alpha.2'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def data_json(value):
    return json.dumps(value, sort_keys=True).encode()


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data if isinstance(data, bytes) else data.encode())
    return path


def record(path, value):
    return write(path, json.dumps(value, sort_keys=True))


def tar(path, values):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tarfile.open(path, 'w:gz') as archive:
        for name, data in values.items():
            info = tarfile.TarInfo(name)
            info.size = len(data)
            archive.addfile(info, io.BytesIO(data))
    return path


class WorkflowBashResolutionTests(unittest.TestCase):
    def test_windows_uses_git_installation_not_path_wsl_bash(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory) / 'Git with spaces'
            git = write(root / 'mingw64/bin/git.exe', b'')
            bash = write(root / 'bin/bash.exe', b'')
            with patch.object(workflow_shell, 'os', SimpleNamespace(name='nt', environ={})), \
                    patch.object(shutil, 'which', side_effect=lambda name: str(git) if name == 'git' else 'WSL/bash.exe'):
                # macOS /var aliases and Windows 8.3 temp paths canonicalize
                # while resolving git.exe. Compare the same canonical file path.
                self.assertEqual(str(bash.resolve()), workflow_bash())

    def test_windows_missing_git_bash_fails_instead_of_using_wsl(self):
        with patch.object(workflow_shell, 'os', SimpleNamespace(name='nt', environ={})), \
                patch.object(shutil, 'which', side_effect=lambda name: None if name == 'git' else 'WSL/bash.exe'):
            with self.assertRaisesRegex(RuntimeError, 'Git for Windows Bash'):
                workflow_bash()

    def test_posix_uses_path_bash(self):
        with patch.object(workflow_shell, 'os', SimpleNamespace(name='posix')), \
                patch.object(shutil, 'which', return_value='/bin/bash'):
            self.assertEqual('/bin/bash', workflow_bash())


class SourceArchivePathTests(unittest.TestCase):
    def test_windows_7z_display_uses_only_validated_stored_member_names(self):
        video = A.retained.video
        archive = Path('fixture.7z').resolve()
        target = Path('destination')
        header = 'Type = 7z\nMethod = LZMA2\nSolid = +\n\n----------\n'
        display = header + 'Path = README.md\nPath = manifest.json\nPath = base\nPath = base\\COPYING\n'
        stored = 'README.md\nmanifest.json\nbase/\n'
        for member, error in [('base/COPYING', None), (r'base\COPYING', 'Unsafe source path'),
                              ('base/../COPYING', 'Unsafe source path'), ('/COPYING', 'Unsafe source path'),
                              ('base/other', 'listings disagree')]:
            with self.subTest(member=member), \
                    patch.object(video, 'os', SimpleNamespace(name='nt', environ={'SystemRoot': 'Windows'})), \
                    patch.object(subprocess, 'check_output', side_effect=[display, stored + member + '\n']) as listing, \
                    patch.object(subprocess, 'run') as extract:
                if error:
                    with self.assertRaisesRegex(ValueError, error):
                        video.unpack(archive, target)
                    extract.assert_not_called()
                else:
                    video.unpack(archive, target)
                    extract.assert_called_once()
                self.assertEqual([str(Path('Windows/System32/tar.exe')), '-tf', str(archive)],
                                 listing.call_args.args[0])

    def test_windows_uses_cmake_listing_only_for_missing_lzma_codec(self):
        video = A.retained.video
        archive = Path('fixture.7z').resolve()
        target = Path('destination')
        display = 'Type = 7z\nMethod = LZMA2\nSolid = +\n\n----------\nPath = README.md\nPath = manifest.json\n'
        members = 'README.md\nmanifest.json\n'
        tar = [str(Path('Windows/System32/tar.exe')), '-tf', str(archive)]
        cmake = ['cmake', '-E', 'tar', 'tf', str(archive)]
        no_lzma = subprocess.CalledProcessError(1, tar, stderr='tar.exe: LZMA codec is unsupported')
        bad_archive = subprocess.CalledProcessError(1, tar, stderr='Invalid archive')
        bad_fallback = subprocess.CalledProcessError(1, cmake)
        for results, calls, error in [
                ([no_lzma, members], [tar, cmake], None),
                ([bad_archive], [tar], subprocess.CalledProcessError),
                ([no_lzma, bad_fallback], [tar, cmake], subprocess.CalledProcessError),
                ([no_lzma, 'README.md\nother.json\n'], [tar, cmake], ValueError)]:
            with self.subTest(results=results), \
                    patch.object(video, 'os', SimpleNamespace(name='nt', environ={'SystemRoot': 'Windows'})), \
                    patch.object(subprocess, 'check_output', side_effect=[display, *results]) as listing, \
                    patch.object(subprocess, 'run') as extract:
                if error:
                    with self.assertRaises(error):
                        video.unpack(archive, target)
                    extract.assert_not_called()
                else:
                    video.unpack(archive, target)
                    extract.assert_called_once()
                self.assertEqual(calls, [call.args[0] for call in listing.call_args_list[1:]])


class PrereleaseFixtures(unittest.TestCase):
    version = VERSION
    channel = 'prerelease'

    defect = None
    vlc_version = '3.0.24+' + '1' * 40

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.directory = Path(self.tmp.name)
        self.current = A.retained.video.current_layout(self.version)
        self.root = self.directory / 'candidates'
        self.root.mkdir()
        self.repo = self.directory / 'repo'
        self.repo.mkdir()
        self.legal = {name: (name + ' legal fixture\nsecond line\n').encode() for name in A.layout.LEGAL_FILES}
        self.legal['docs/native-video-licenses.txt'] += b'upstream mixed endings\r\nretained verbatim\n'
        for name, data in self.legal.items():
            write(self.repo / name, data)
        write(self.repo / 'Directory.Build.props', f'<Project><PropertyGroup><Version>{self.version}</Version></PropertyGroup></Project>')
        for project in A.public_api.PROJECTS:
            for kind in ('Shipped', 'Unshipped'):
                write(self.repo / project / ('PublicAPI.' + kind + '.txt'), '#nullable enable\n')
        if self.current:
            record(self.repo / A.retained.video.WINDOWS_REFERENCE, {
                'rid': 'win-x64', 'version': self.vlc_version, 'nuget_version': '3.0.24',
                'files': {'libvlc.dll': sha(b'fixture Windows VLC')}})
            pinned = A.retained.video.linux_sources.RUNTIME_INPUTS
            self.appimage_inputs = [{**row, 'sha256': sha(row['file'].encode()), 'bytes': len(row['file'])}
                                    for row in pinned]
            runtime_patch = patch.object(A.retained.video.linux_sources, 'RUNTIME_INPUTS', self.appimage_inputs)
            runtime_patch.start()
            self.addCleanup(runtime_patch.stop)
        # Apply the real shipping byte policy BEFORE the first git add. Otherwise
        # inherited Windows autocrlf normalizes the mixed-ending legal fixture.
        write(self.repo / '.gitattributes', (ROOT / '.gitattributes').read_bytes())
        self.git('init', '--quiet')
        self.git('add', '.')
        self.git('-c', 'user.name=Alpha fixture', '-c', 'user.email=alpha@example.invalid', 'commit', '--quiet', '-m', 'fixture')
        self.source = self.git('rev-parse', 'HEAD').strip()
        for name, expected in self.legal.items():
            self.assertEqual(expected, subprocess.check_output(
                ['git', '-C', str(self.repo), 'show', f'{self.source}:{name}']), name)
        self.base = self.make_current_source_base() if self.current else write(
            self.directory / A.retained.BASE_NAME, b'fixture native corresponding-source base')
        self.patch = patch.multiple(A.retained, BASE_BYTES=self.base.stat().st_size, BASE_SHA=A.digest(self.base))
        self.patch.start()
        self.addCleanup(self.patch.stop)
        self.output = self.directory / 'output'
        self.make_windows()
        self.make_mac()
        for rid in ('linux-x64', 'linux-arm64'):
            self.make_linux(rid)
        self.make_nuget()
        self.split_acceptance()

    def make_current_source_base(self):
        core = b'VLC source with contrib patches and build recipes'
        binding = b'LibVLCSharp source'
        contrib = b'fixture native contrib sources'
        return tar(self.directory / A.retained.BASE_NAME, {
            'MeowChan-video-sources/' + name: data for name, data in {
                'docs/native-video-source-manifest.json': data_json({
                    'vlc_release': '3.0.24', 'vlc_commit': self.vlc_version.split('+')[1],
                    'core_source': {'file': 'vlc.tar.xz', 'bytes': len(core), 'sha256': sha(core)},
                    'managed_binding_source': {'file': 'binding.tar.gz', 'bytes': len(binding),
                                               'sha256': sha(binding), 'tag': '3.10.2'},
                    'inputs': [{'name': 'contrib.tar.gz', 'bytes': len(contrib), 'sha256': sha(contrib),
                                'in_companion_source_asset': True}]}),
                'docs/native-video-licenses.txt': b'shared VLC licenses',
                'THIRD-PARTY-NOTICES.md': b'fixture upstream notices',
                'windows-publish-byte-map.json': data_json([['libvlc.dll', True]]),
                'vlc.tar.xz': core, 'binding.tar.gz': binding, 'contrib-inputs/contrib.tar.gz': contrib,
            }.items()})

    def git(self, *args):
        return subprocess.check_output(['git', '-C', str(self.repo), *args], text=True)

    def workflow(self, rid):
        return {'acceptanceConfiguration': 'Debug', 'shippingArtifactExecuted': False,
                'passed': True, 'completed': True, 'declaredSourceCommit': self.source,
                'declaredRuntime': rid, 'scales': [{'passed': True, 'phases': [
                    {'phase': phase, 'passed': True, 'assemblyInformationalVersion': self.version + '+' + self.source}
                    for phase in A.PHASES]}]}

    def make_windows(self):
        root = self.root / 'native-media-candidate-win-x64'
        archive = root / 'media-packages/MeowChan-win-x64.zip'
        archive.parent.mkdir(parents=True)
        with zipfile.ZipFile(archive, 'w') as package:
            package.writestr('MeowChan.exe', b'actual fixture apphost')
            if self.current:
                package.writestr('libvlc/win-x64/libvlc.dll', b'fixture Windows VLC')
            for name, data in self.legal.items():
                package.writestr(name, data)
        apphost_hash = hashlib.sha256(b'actual fixture apphost').hexdigest()
        workflow = self.workflow('win-x64')
        workflow.update(apphostSha256=apphost_hash, archiveBinding={
            'sha256': A.digest(archive), 'member': 'MeowChan.exe', 'memberSha256': apphost_hash})
        evidence = root / 'media-evidence'
        write(evidence / 'source.txt', self.source)
        write(evidence / 'archive.sha256', A.digest(archive) + '  ' + archive.name)
        record(evidence / 'playback/playback.json', {'passed': True})
        record(evidence / 'workflow/workflow.json', workflow)

    def make_mac(self):
        root = self.root / ('macos-paired-candidate-' + self.source)
        write(root / 'source.txt', self.source)
        write(root / 'version.txt', self.version)
        base = {'file': A.retained.BASE_NAME, 'bytes': A.retained.BASE_BYTES, 'sha256': A.retained.BASE_SHA}
        record(root / 'source-base.json', base)
        architectures, entries, originals = {}, {}, {}
        for rid in ('osx-arm64', 'osx-x64'):
            dmg = write(root / f'MeowChan-{self.version}-{rid}.dmg', (rid + ' DMG').encode())
            archive = root / 'evidence' / rid / f'MeowChan-{self.version}-{rid}.zip'
            archive.parent.mkdir(parents=True)
            relative = 'lib/libvlc.dylib'
            zip_path = f'MeowChan.app/Contents/Resources/application/libvlc/{rid}/{relative}'
            native = (rid + ' signed VLC').encode()
            with zipfile.ZipFile(archive, 'w') as package:
                if self.current:
                    package.writestr(zip_path, native)
                package.writestr('MeowChan.app/Contents/Info.plist', plistlib.dumps({
                    'CFBundleShortVersionString': self.version.split('-')[0], 'CFBundleVersion': self.version.split('-')[0], 'MeowChanProductVersion': self.version}))
                for name, data in self.legal.items():
                    package.writestr('MeowChan.app/Contents/Resources/application/' + name, data)
            workflow = self.workflow(rid)
            workflow['archiveBinding'] = {'sha256': A.digest(archive)}
            validation = {
                'source_commit': self.source, 'rid': rid, 'dmg_sha256': A.digest(dmg),
                'inventory_zip_sha256': A.digest(archive), 'workflow': workflow,
                'dmg_validation': {'dmgSha256': A.digest(dmg), 'mountedAndCopied': True, 'applicationsShortcut': '/Applications'},
                'signatures': {'runtime': rid, 'signatures_verified': True, 'dependency_closure': True, 'coreclr_entitlements_verified': True},
                'startup': {'passed': True}, 'playback': {'passed': True}}
            architectures[rid] = {'signed_dmg': {'file': dmg.name, 'sha256': A.digest(dmg)}}
            if self.current:
                validation['dmg_validation']['copiedSignatures'] = {'files': {
                    zip_path.removeprefix('MeowChan.app/'): sha(native)}}
                self.add_mac_source_inventory(entries, originals, architectures, rid, archive, dmg,
                                              validation, relative, zip_path, native)
            record(root / f'{rid}-native-validation.json', validation)
        manifest = {'schema': 'meowchan.macos-source-overlay.v1', 'version': self.version,
                    'application_source_commit': self.source, 'source_base': base, 'architectures': architectures}
        if self.current:
            inputs = data_json({
                'vlc': {'release': '3.0.24', 'exact_commit': self.vlc_version.split('+')[1]},
                'native_package': {'nuget_version': '3.1.3.2'}, 'architectures': originals,
                'contrib_comparison': {'rows': [{'base_inputs': [{'name': 'contrib.tar.gz',
                    'sha256': sha(b'fixture native contrib sources')}]}]}})
            entries.update({
                'release-source/docs/native-video-macos-source-manifest.json': inputs,
                'release-source/docs/native-video-macos-COPYING': b'Mac fixture license',
                'release-source/MeowChan.csproj': b'<Project><ItemGroup>'
                    b'<PackageReference Include="LibVLCSharp.Avalonia" Version="3.10.2"/>'
                    b'<PackageReference Include="VideoLAN.LibVLC.Windows" Version="3.0.24"/>'
                    b'<PackageReference Include="VideoLAN.LibVLC.Mac" Version="3.1.3.2"/>'
                    b'</ItemGroup></Project>',
                'application-source.tar': b'Mac application source fixture',
            })
            for name in ('scripts/native-video/package-nuget-mac.sh', 'scripts/package-macos.py', 'scripts/macos-signing.py'):
                entries['release-source/' + name] = name.encode()
            manifest.update(source_input_manifest_sha256=sha(inputs),
                            application_source_archive_sha256=sha(entries['application-source.tar']))
        entries['manifest.json'] = data_json(manifest)
        tar(root / f'MeowChan-{self.version}-macos-video-source-overlay.tar.gz', entries)
        self.mac_checksums()

    def add_mac_source_inventory(self, entries, originals, architectures, rid, archive, dmg,
                                 validation, relative, zip_path, native):
        inventory_name = f'binary-inventories/{rid}.json'
        report_name = f'binary-inventories/{rid}-native-validation.json'
        report = data_json(validation)
        original_sha = sha(b'Mac upstream VLC library')
        originals[rid] = {'original_files': [{'path': relative, 'sha256': original_sha}]}
        signed_zip = A.retained.video.binary_record(archive, archive.name)
        signed_dmg = A.retained.video.binary_record(dmg, dmg.name)
        architectures[rid] = {'signed_dmg': signed_dmg, 'inventory_zip': signed_zip, 'inventory': inventory_name}
        entries[report_name] = report
        entries[inventory_name] = data_json({
            'rid': rid, 'signed_zip': signed_zip, 'signed_dmg': signed_dmg,
            'native_files': [{'original_path': relative, 'original_sha256': original_sha,
                              'zip_path': zip_path, 'packaged_sha256': sha(native)}],
            'native_validation_report': {'path': report_name, 'sha256': sha(report)},
        })

    def mac_checksums(self):
        root = self.root / ('macos-paired-candidate-' + self.source)
        write(root / 'SHA256SUMS', ''.join(A.digest(path) + '  ' + path.relative_to(root).as_posix() + '\n'
              for path in sorted(root.rglob('*')) if path.is_file() and path.name != 'SHA256SUMS'))

    def make_linux(self, rid):
        root = self.root / ('linux-distribution-candidate-' + rid)
        packages = root / 'linux-packages'
        write(root / 'linux-evidence/source.txt', self.source)
        artifacts = []
        native = b'fixture exact native runtime inventory'
        source_entries = {}
        if self.current:
            native, source_entries = self.make_linux_source_inventory(rid)
        native_hash = sha(native)
        for flavor, suffix in [('system-vlc', '-system-vlc.tar.gz'), ('bundled-vlc', '-bundled-vlc.tar.gz'), ('appimage', '.AppImage')]:
            path = write(packages / f'MeowChan-{self.version}-{rid}{suffix}', (rid + flavor).encode())
            prefix = 'usr/lib/meowchan/' if flavor == 'appimage' else ''
            artifacts.append({'file': path.name, 'flavor': flavor, 'bytes': path.stat().st_size,
                              'sha256': A.digest(path), 'payload_files': {prefix + name: hashlib.sha256(data).hexdigest() for name, data in self.legal.items()}})
        package_manifest = {'schema': 'meowchan.linux-packages.v1', 'version': self.version,
                            'source_commit': self.source, 'runtime': rid,
                            'runtime_manifest_sha256': native_hash, 'artifacts': artifacts}
        source_manifest = {'schema': 'meowchan.linux-sources.v1', 'source_commit': self.source,
                           'runtimes': {rid: {'sha256': native_hash}}}
        if self.current:
            native_files = json.loads(native)['files']
            for row in artifacts:
                if row['flavor'] != 'system-vlc':
                    prefix = 'usr/lib/meowchan/' if row['flavor'] == 'appimage' else ''
                    row['payload_files'].update({prefix + f'libvlc/{rid}/' + name: checksum
                                                 for name, checksum in native_files.items()})
            package_manifest['appimage_inputs'] = A.retained.video.linux_sources.common.tool_assets(rid)
            source_manifest.update(source_entries.pop('source-metadata'))
            source_manifest['runtimes'][rid]['native_runtime_files'] = native_files
        manifest = record(packages / (rid + '-package-manifest.json'), package_manifest)
        source_archive = tar(packages / f'MeowChan-{self.version}-{rid}-video-sources.tar.gz', {
            'manifest.json': data_json(source_manifest),
            'inventories/' + rid + '-runtime-manifest.json': native,
            **source_entries})
        record(source_archive.with_name(source_archive.name + '.json'), {
            'schema': 'meowchan.linux-source-artifact.v1', 'source_commit': self.source, 'runtimes': [rid],
            'file': source_archive.name, 'bytes': source_archive.stat().st_size, 'sha256': A.digest(source_archive)})
        rows = []
        for scenario in ['bundled-vlc', 'system-vlc', 'missing-system-vlc', 'appimage']:
            evidence = root / 'linux-evidence/distributions' / scenario
            proof = {'passed': True, 'completed': True, 'sourceCommit': self.source,
                     'runtime': rid, 'manifestSha256': A.digest(manifest)}
            if scenario != 'missing-system-vlc':
                for label in (['extracted', 'extract-and-run'] if scenario == 'appimage' else ['extracted']):
                    workflow = record(evidence / label / 'workflow/workflow.json', self.workflow(rid))
                    proof['positive' if label == 'extracted' else 'extractAndRun'] = {'workflow': {'reportSha256': A.digest(workflow)}}
            path = record(evidence / 'scenario.json', proof)
            rows.append({'scenario': scenario, 'passed': True, 'reportSha256': A.digest(path)})
        record(root / 'linux-evidence/distributions/linux-distribution-gates.json', {
            'passed': True, 'completed': True, 'sourceCommit': self.source, 'runtime': rid,
            'manifestSha256': A.digest(manifest), 'scenarios': rows})

    def make_linux_source_inventory(self, rid):
        owner, distro_version = 'vlc-fixture', '3.0.21-1'
        arch = 'amd64' if rid == 'linux-x64' else 'arm64'
        if self.defect == 'wrong architecture' and rid == 'linux-arm64':
            arch = 'amd64'
        library, copyright_name = 'lib/libvlc.so.5', owner + '.copyright'
        native_sha, copyright_content = sha(rid.encode()), b'Ubuntu license fixture'
        native = data_json({'schema': 'meowchan.linux-runtime.v1', 'runtime': rid,
                            'files': {library: native_sha},
                            'mappings': [{'file': library, 'package': owner, 'sha256': native_sha}],
                            'packages': [{'package': owner, 'source': owner,
                                          'source_version': distro_version, 'architecture': arch}],
                            'licenses': {copyright_name: sha(copyright_content)}})
        distro = {'vlc.orig.tar.xz': b'upstream distro source',
                  'vlc.debian.tar.xz': b'distro patches and build rules'}
        descriptor = f'Source: {owner}\nVersion: {distro_version}\nChecksums-Sha256:\n'
        descriptor += ''.join(f' {sha(data)} {len(data)} {name}\n' for name, data in distro.items())
        distro['vlc.dsc'] = descriptor.encode()
        directory = 'distro/vlc-fixture'
        binding = b'LibVLCSharp source'
        distro_row = {'source': owner, 'version': distro_version, 'directory': directory,
                      'inputs': {name: sha(data) for name, data in distro.items()}}
        if self.defect == 'missing patch' and rid == 'linux-arm64':
            del distro['vlc.debian.tar.xz']
        entries = {directory + '/' + name: data for name, data in distro.items()}
        entries.update({
            f'licenses/{rid}/{copyright_name}': copyright_content,
            'managed-binding/binding.tar.gz': binding,
            'packaging/docs/native-video-appimage-runtime-LICENSE': b'fixture runtime license',
            'source-metadata': {'distro_sources': [distro_row], 'appimage_runtime': self.appimage_inputs,
                                'managed_binding': {'file': 'binding.tar.gz', 'bytes': len(binding),
                                                    'sha256': sha(binding)}},
        })
        for item in self.appimage_inputs:
            entries['appimage-runtime/' + item['file']] = item['file'].encode()
        for name in A.retained.video.LINUX_RECIPES:
            entries['packaging/' + name] = name.encode()
        return native, entries

    def split_acceptance(self):
        # Synthetic split artifacts are deliberately byte-distinct. Existing failure
        # tests keep all their assertions but now mutate the executed Debug evidence.
        windows = self.root / 'native-media-candidate-win-x64'
        shutil.copytree(windows / 'media-evidence', windows / 'acceptance-media-evidence')
        shutil.copytree(windows / 'media-packages', windows / 'acceptance-media-packages')
        archive = windows / 'acceptance-media-packages/MeowChan-win-x64.zip'
        with zipfile.ZipFile(archive, 'a') as package:
            package.writestr('non-shipping-debug-fixture', b'Debug')
        path = windows / 'acceptance-media-evidence/workflow/workflow.json'
        workflow = json.loads(path.read_text())
        workflow['archiveBinding']['sha256'] = A.digest(archive)
        record(path, workflow)
        record(windows / 'acceptance-media-evidence/playback/playback.json',
               {'passed': True, 'acceptanceConfiguration': 'Debug', 'shippingArtifactExecuted': False})
        mac = self.root / ('macos-paired-candidate-' + self.source)
        for rid in ('osx-arm64', 'osx-x64'):
            archive = mac / 'evidence' / rid / f'MeowChan-{self.version}-{rid}.zip'
            debug = archive.parent / 'debug-acceptance' / archive.name
            debug.parent.mkdir()
            shutil.copyfile(archive, debug)
            with zipfile.ZipFile(debug, 'a') as package:
                package.writestr('non-shipping-debug-fixture', b'Debug')
            path = mac / f'{rid}-native-validation.json'
            value = json.loads(path.read_text())
            value['acceptanceConfiguration'] = 'Debug'
            value['debugAcceptance'] = {'inventory_zip_sha256': A.digest(debug)}
            value['workflow']['archiveBinding']['sha256'] = A.digest(debug)
            record(path, value)
        self.mac_checksums()
        for rid in ('linux-x64', 'linux-arm64'):
            root = self.root / ('linux-distribution-candidate-' + rid)
            shutil.copytree(root / 'linux-packages', root / 'acceptance-linux-packages')
            path = root / 'acceptance-linux-packages' / (rid + '-package-manifest.json')
            manifest = json.loads(path.read_text())
            for artifact in manifest['artifacts']:
                package = path.parent / artifact['file']
                package.write_bytes(package.read_bytes() + b'Debug')
                artifact.update(sha256=A.digest(package), bytes=package.stat().st_size)
            record(path, manifest)
            evidence = root / 'linux-evidence/distributions'
            shutil.copytree(evidence, root / 'linux-evidence/release-layouts')
            layout_path = root / 'linux-evidence/release-layouts/linux-distribution-gates.json'
            layouts = json.loads(layout_path.read_text())
            layouts.update(configuration='Release', layoutOnly=True)
            for row in layouts['scenarios']:
                scenario_path = layout_path.parent / row['scenario'] / 'scenario.json'
                proof = json.loads(scenario_path.read_text())
                proof.update(configuration='Release', layoutOnly=True)
                record(scenario_path, proof)
                row['reportSha256'] = A.digest(scenario_path)
            record(layout_path, layouts)
            gate_path = evidence / 'linux-distribution-gates.json'
            gates = json.loads(gate_path.read_text())
            gates.update(configuration='Debug', layoutOnly=False, manifestSha256=A.digest(path))
            for row in gates['scenarios']:
                scenario_path = evidence / row['scenario'] / 'scenario.json'
                proof = json.loads(scenario_path.read_text())
                proof['manifestSha256'] = A.digest(path)
                record(scenario_path, proof)
                row['reportSha256'] = A.digest(scenario_path)
            record(gate_path, gates)

    def make_nuget(self):
        for package_id in A.PACKAGE_IDS:
            path = self.root / 'library-package-candidate' / f'{package_id}.{self.version}.nupkg'
            path.parent.mkdir(parents=True, exist_ok=True)
            with zipfile.ZipFile(path, 'w') as archive:
                archive.writestr(package_id + '.nuspec', f'<package><metadata><id>{package_id}</id><version>{self.version}</version><repository commit="{self.source}" /></metadata></package>')
                archive.writestr('LICENSE', self.legal['LICENSE'])
                archive.writestr(f'lib/net10.0/{package_id}.dll', b'fixture assembly')

    def assemble(self):
        A.assemble(self.root, self.source, self.version, self.base, self.output, self.repo, '123', self.channel)

    def reject(self, message):
        with self.assertRaisesRegex(ValueError, message):
            self.assemble()
        self.assertFalse(self.output.exists())

    def current_fixture(self, defect=None):
        fixture = PrereleaseFixtures()
        fixture.channel = self.channel
        fixture.version = '1.2.0' if self.channel == 'stable' else '1.2.0-rc.1'
        fixture.defect = defect
        self.addCleanup(fixture.doCleanups)
        fixture.setUp()
        return fixture

    def test_current_archive_covers_every_package_and_is_the_only_source_asset(self):
        if shutil.which('7z') is None:
            self.skipTest('7z is required for current video source archive fixtures')
        fixture = self.current_fixture()
        fixture.assemble()
        name = f'MeowChan-{fixture.version}-current-video-sources.7z'
        archive = fixture.output / name
        inventory = A.read_json(fixture.output / 'candidate-inventory.json')
        self.assertEqual(name, inventory['current_video_sources']['file'])
        self.assertEqual(A.digest(archive), inventory['current_video_sources']['sha256'])
        self.assertEqual(13, len(inventory['assets']))
        self.assertEqual([name], [row['file'] for row in inventory['assets'] if 'video-source' in row['file']])
        unpacked = fixture.directory / 'extracted'
        unpacked.mkdir()
        A.retained.video.unpack(archive, unpacked)
        manifest = A.read_json(unpacked / 'manifest.json')
        self.assertEqual({'win-x64', 'linux-x64', 'linux-arm64', 'osx-arm64', 'osx-x64'}, manifest['runtimes'].keys())
        self.assertEqual(9, sum(len(runtime['packages']) for runtime in manifest['runtimes'].values()))
        source_files = A.retained.video.SourceFiles(unpacked, manifest['files'])
        for rid in ('linux-arm64', 'linux-x64'):
            patch_path, = manifest['runtimes'][rid]['components']['vlc-fixture=3.0.21-1']['patches']
            self.assertEqual(b'distro patches and build rules', source_files.get(patch_path).read_bytes())
        self.assertEqual(source_files.get('linux-x64/managed-binding/binding.tar.gz'),
                         source_files.get('linux-arm64/managed-binding/binding.tar.gz'))
        if fixture.channel == 'stable':
            staged = fixture.directory / 'publication'
            A.retained.stage_candidate(fixture.output, fixture.source, fixture.version, '123', staged, fixture.repo)
            self.assertEqual(archive.read_bytes(), (staged / name).read_bytes())
            self.assertIn(f'{A.digest(archive)}  {name}', (staged / 'SHA256SUMS').read_text().splitlines())
            self.assertEqual(11, len(list(staged.iterdir())))

    def test_current_candidate_rejects_missing_patch_and_wrong_architecture(self):
        for defect, message in (('missing patch', 'vlc.debian.tar.xz'), ('wrong architecture', 'owner/architecture')):
            with self.subTest(defect=defect):
                fixture = self.current_fixture(defect)
                fixture.reject(message)

    def test_complete_inventory_preserves_source_base_identity_and_checksums(self):
        self.assemble()
        inventory = json.loads((self.output / 'candidate-inventory.json').read_text())
        self.assertEqual('meowchan.' + self.channel + '-candidate.v1', inventory['schema'])
        self.assertEqual(self.channel, inventory['channel'])
        self.assertEqual(16, len(inventory['assets']))
        self.assertEqual(self.version, inventory['version'])
        self.assertEqual('123', inventory['actions_run_id'])
        self.assertEqual(18, len(list(self.output.iterdir())))
        self.assertEqual(17, len((self.output / 'SHA256SUMS').read_text().splitlines()))
        for row in inventory['assets']:
            self.assertEqual(A.digest(self.output / row['file']), row['sha256'])
            self.assertEqual(None if row['file'] == A.retained.BASE_NAME else self.source, row['source_commit'])

    def test_inventory_explicitly_disclaims_release_execution(self):
        self.assemble()
        inventory = json.loads((self.output / 'candidate-inventory.json').read_text())
        self.assertEqual('Debug', inventory['acceptance_configuration'])
        self.assertIs(False, inventory['shipping_binary_execution_claim'])

    def test_windows_release_zip_cannot_replace_debug_execution_binding(self):
        root = self.root / 'native-media-candidate-win-x64'
        path = root / 'acceptance-media-evidence/workflow/workflow.json'
        value = json.loads(path.read_text())
        value['archiveBinding']['sha256'] = A.digest(root / 'media-packages/MeowChan-win-x64.zip')
        record(path, value)
        self.reject('SHA-256 mismatch')

    def test_linux_debug_archive_bytes_are_verified_independently(self):
        path = next((self.root / 'linux-distribution-candidate-linux-x64/acceptance-linux-packages').glob('*.AppImage'))
        write(path, b'changed acceptance artifact')
        self.reject('Linux Debug acceptance asset length mismatch')

    def test_linux_release_layout_evidence_cannot_be_tampered(self):
        path = self.root / 'linux-distribution-candidate-linux-x64/linux-evidence/release-layouts/system-vlc/scenario.json'
        write(path, '{}')
        self.reject('SHA-256 mismatch')

    def test_mac_release_zip_cannot_replace_debug_execution_binding(self):
        root = self.root / ('macos-paired-candidate-' + self.source)
        path = root / 'osx-arm64-native-validation.json'
        value = json.loads(path.read_text())
        value['workflow']['archiveBinding']['sha256'] = value['inventory_zip_sha256']
        record(path, value)
        self.mac_checksums()
        self.reject('Mac native workflow differs')

    def test_old_binary_cannot_be_renamed_with_current_declarations(self):
        path = self.root / 'native-media-candidate-win-x64/acceptance-media-evidence/workflow/workflow.json'
        value = json.loads(path.read_text())
        value['scales'][0]['phases'][0]['assemblyInformationalVersion'] = '0.9.0+' + self.source
        record(path, value)
        self.reject('Executed managed version/source')

    def test_stale_mac_managed_commit_is_rejected(self):
        path = self.root / ('macos-paired-candidate-' + self.source) / 'osx-arm64-native-validation.json'
        value = json.loads(path.read_text())
        value['workflow']['scales'][0]['phases'][2]['assemblyInformationalVersion'] = self.version + '+' + 'b' * 40
        record(path, value)
        self.reject('Executed managed version/source')

    def test_linux_runtime_source_pairing_is_required(self):
        path = self.root / 'linux-distribution-candidate-linux-x64/linux-packages/linux-x64-package-manifest.json'
        value = json.loads(path.read_text())
        value['runtime_manifest_sha256'] = 'f' * 64
        record(path, value)
        self.reject('corresponding sources differ')

    def test_changed_native_evidence_is_rejected(self):
        path = self.root / 'linux-distribution-candidate-linux-x64/linux-evidence/distributions/system-vlc/scenario.json'
        write(path, '{}')
        self.reject('SHA-256 mismatch')

    def test_committed_version_is_checked(self):
        with self.assertRaisesRegex(ValueError, 'Committed product version'):
            A.committed_legal(self.repo, self.source, '1.0.0-alpha.3')

    def test_uncommitted_legal_files_do_not_change_source_binding(self):
        write(self.repo / 'LICENSE', b'local uncommitted notice')
        self.assemble()
        self.assertEqual(hashlib.sha256(self.legal['LICENSE']).hexdigest(), json.loads((self.output / 'candidate-inventory.json').read_text())['legal_sha256']['LICENSE'])

    def test_autocrlf_checkout_preserves_exact_shipped_legal_and_nuget_license_bytes(self):
        write(self.repo / '.gitattributes', (ROOT / '.gitattributes').read_bytes())
        write(self.repo / 'unprotected.txt', b'control first line\ncontrol second line\n')
        self.git('add', '.')
        self.git('-c', 'user.name=Alpha fixture', '-c', 'user.email=alpha@example.invalid',
                 'commit', '--quiet', '-m', 'shipping byte policy')
        checkout = self.directory / 'windows-checkout'
        # A Git checkout with Windows conversion enabled must still give the
        # archive packers and NuGet LICENSE the exact bytes offered as source.
        self.git('-c', 'core.autocrlf=true', 'checkout-index', '--prefix=' + str(checkout) + '/', '-a')
        self.assertEqual(b'control first line\r\ncontrol second line\r\n', (checkout / 'unprotected.txt').read_bytes())
        archive_path = self.directory / 'windows-legal.zip'
        with zipfile.ZipFile(archive_path, 'w') as archive:
            for name, expected in self.legal.items():
                actual = (checkout / name).read_bytes()
                self.assertEqual(expected, actual, name)
                archive.writestr(name, actual)
        A.check_legal_zip(archive_path, '', self.legal)
        with zipfile.ZipFile(archive_path) as archive:
            self.assertEqual(self.legal['LICENSE'], archive.read('LICENSE'))

    def test_committed_pending_api_cannot_be_hidden_by_clean_working_copy(self):
        pending = self.repo / 'libmeowchan/PublicAPI.Unshipped.txt'
        pending.write_text('#nullable enable\nUnreviewed.Contract\n')
        self.git('add', '.')
        self.git('-c', 'user.name=Alpha fixture', '-c', 'user.email=alpha@example.invalid', 'commit', '--quiet', '-m', 'pending API')
        self.source = self.git('rev-parse', 'HEAD').strip()
        pending.write_text('#nullable enable\n')
        self.reject('Unshipped public API review is incomplete')

    def test_other_release_kinds_are_rejected(self):
        for version in ['0.9.0', '1.0.0', '1.0.0-alpha.02', '1.0.0-alpha.2+local', '../1.0.0-alpha.2']:
            with self.subTest(version=version), self.assertRaises(ValueError):
                A.validate_version(version)

    def test_nuget_old_source_is_rejected(self):
        path = self.root / 'library-package-candidate' / f'libmeowchan.{self.version}.nupkg'
        with zipfile.ZipFile(path, 'w') as archive:
            archive.writestr('libmeowchan.nuspec', f'<package><metadata><id>libmeowchan</id><version>{self.version}</version><repository commit="{"b" * 40}" /></metadata></package>')
        self.reject('NuGet package version/source mismatch')

    def test_stale_binary_notices_are_rejected_even_with_updated_archive_hash(self):
        path = self.root / 'native-media-candidate-win-x64/media-packages/MeowChan-win-x64.zip'
        with zipfile.ZipFile(path) as archive:
            contents = {name: archive.read(name) for name in archive.namelist()}
        contents['THIRD-PARTY-NOTICES.md'] = b'previous release notices'
        with zipfile.ZipFile(path, 'w') as archive:
            for name, data in contents.items():
                archive.writestr(name, data)
        workflow_path = path.parents[1] / 'media-evidence/workflow/workflow.json'
        workflow = json.loads(workflow_path.read_text())
        workflow['archiveBinding']['sha256'] = A.digest(path)
        record(workflow_path, workflow)
        self.reject('Packaged legal file differs')

    def test_missing_developer_package_fails_without_partial_output(self):
        (self.root / 'library-package-candidate' / f'MeowChan.PluginHost.{self.version}.nupkg').unlink()
        self.reject('Library/SDK/Host candidate inventory mismatch')

    def test_workflow_upload_glob_keeps_consumer_sidecar_out_of_strict_package_inventory(self):
        workflow = (ROOT / '.github/workflows/dotnet-desktop.yml').read_text()
        match = re.search(r'name: library-package-candidate\s+path: ([^\n]+)', workflow)
        self.assertIsNotNone(match)
        runner = self.directory / 'runner-workspace'
        feed = runner / 'artifacts/packages'
        feed.mkdir(parents=True)
        for path in (self.root / 'library-package-candidate').iterdir():
            shutil.copyfile(path, feed / path.name)
        # test-local-package.py intentionally writes this beside the nupkgs.
        sidecar = record(feed / 'consumer-evidence.json', {'exact_package_match': True})
        downloaded = self.directory / 'downloaded-artifacts'
        candidate = downloaded / 'library-package-candidate'
        candidate.mkdir(parents=True)
        for path in runner.glob(match.group(1).strip()):
            shutil.copyfile(path, candidate / path.name)
        self.assertEqual(3, len(A.packages(downloaded, self.source, self.version, self.legal)))
        self.assertFalse((candidate / sidecar.name).exists())
        evidence = re.search(r'name: library-package-consumer-evidence\s+path: ([^\n]+)', workflow)
        self.assertIsNotNone(evidence)
        core_evidence = record(runner / 'artifacts/plugin-package-consumers/core-consumer-evidence.json',
                               {'packages': {'libmeowchan': {'exact_package_match': True}}})
        self.assertEqual([core_evidence], list(runner.glob(evidence.group(1).strip())))

    def test_asset_hash_change_fails_before_output(self):
        path = self.root / 'native-media-candidate-win-x64/media-packages/MeowChan-win-x64.zip'
        with zipfile.ZipFile(path, 'a') as package:
            package.writestr('tampered.txt', b'changed archive')
        self.reject('SHA-256 mismatch')


class StableFixtures(PrereleaseFixtures):
    # Re-run the complete synthetic evidence suite on the same shared guards.
    version = '1.0.0'
    channel = 'stable'

    def test_stable_channel_accepts_only_stable_1x(self):
        for version in ('1.0.0', '1.12.34'):
            A.validate_version(version, 'stable')
        for version in ('0.9.0', '2.0.0', '1.0.0-alpha.2', '1.0.0+local', '1.00.0', '../1.0.0'):
            with self.subTest(version=version), self.assertRaises(ValueError):
                A.validate_version(version, 'stable')
        with self.assertRaises(ValueError):
            A.validate_version('1.0.0', 'unexpected')

    def test_stable_requires_explicit_channel_before_any_staging(self):
        with self.assertRaisesRegex(ValueError, 'Expected a 1.x prerelease'):
            A.assemble(self.root, self.source, self.version, self.base, self.output, self.repo, '123')
        self.assertFalse(self.output.exists())

    def test_stable_rejects_prerelease_identity_before_any_staging(self):
        with self.assertRaisesRegex(ValueError, 'Expected a 1.x stable'):
            A.assemble(self.root, self.source, VERSION, self.base, self.output, self.repo, '123', 'stable')
        self.assertFalse(self.output.exists())

    def test_stable_rejects_mismatching_committed_identity(self):
        with self.assertRaisesRegex(ValueError, 'Committed product version'):
            A.assemble(self.root, self.source, '1.0.1', self.base, self.output, self.repo, '123', 'stable')
        self.assertFalse(self.output.exists())

    def test_stable_rejects_unbound_run_and_abbreviated_source(self):
        for source, run_id in ((self.source, ''), (self.source, '0'), (self.source[:7], '123')):
            with self.subTest(source=source, run_id=run_id), self.assertRaises(ValueError):
                A.assemble(self.root, source, self.version, self.base, self.output, self.repo, run_id, 'stable')
        self.assertFalse(self.output.exists())

    def test_stable_rejects_changed_historical_source_base(self):
        self.base.write_bytes(b'different historical sources')
        self.reject('source base')


class CandidateWorkflowFixtures(unittest.TestCase):
    # Expected scope and dedicated smoke inventory are independent of the planner.
    PORTABLE = ('ubuntu-24.04', 'ubuntu-24.04-arm', 'windows-2022')
    NATIVE = ('macos-15', 'macos-15-intel')
    DEDICATED_OWNERS = {
        'first_run': (2, 2), 'preference_startup': (3, 1),
        'scoped_diagnostics': (4, 4), 'reader_media': (7, 4),
        'gallery_features': (8, 2), 'media_input': (2, 3), 'tray_lifecycle': (3, 1),
    }

    def matrix(self, scenario='all', event='workflow_dispatch', mode='validate'):
        # The shared matrix fixture imports the planner as tests.test_validation_gate.
        with patch.object(sys, 'path', [str(ROOT), *sys.path]):
            from tests.test_dotnet_desktop_workflow_contract import DotnetDesktopWorkflowContractTests
            rows = DotnetDesktopWorkflowContractTests().matrix(scenario=scenario, event=event, mode=mode)
        balanced = event != 'workflow_dispatch' or scenario in ('all', 'gui-only')
        for platform in (*self.PORTABLE, *self.NATIVE):
            platform_rows = [row for row in rows if row['os'] == platform]
            self.assertEqual(1 if not balanced else 5 if platform in self.PORTABLE else 9, len(platform_rows))
            self.assertEqual(1, sum(row['full'] for row in platform_rows))
        return rows

    @staticmethod
    def runner(matrix):
        os = ('macOS' if matrix['os'].startswith('macos-') else
              'Windows' if matrix['os'].startswith('windows-') else 'Linux')
        arch = 'ARM64' if matrix['os'] in ('ubuntu-24.04-arm', 'macos-15') else 'X64'
        return os, arch

    def scene_expected(self, identifier, matrix, scenario, event='workflow_dispatch', mode='validate'):
        os, arch = self.runner(matrix)
        full = matrix['full']
        if event != 'workflow_dispatch':
            scenario = 'all'
        focused = {'gallery-errors': 'gallery_errors', 'gallery-features': 'gallery_features',
                   'gif-playback': 'gif_playback', 'media-input': 'media_input', 'selection': 'smoke_normal',
                   'tray-lifecycle': 'tray_lifecycle'}
        if scenario in focused:
            return full and identifier == focused[scenario]
        self.assertIn(scenario, ('all', 'gui-only'))
        if identifier == 'smoke_normal':
            return bool(matrix['scenes'])
        return identifier in matrix['tasks']

    @classmethod
    def setUpClass(cls):
        cls.workflow = (ROOT / '.github/workflows/dotnet-desktop.yml').read_text()
        cls.jobs = dict(re.findall(r'^  ([a-z][a-z0-9-]+):\n(.*?)(?=^  [a-z][a-z0-9-]+:|\Z)',
                                   cls.workflow.split('\njobs:\n', 1)[1], re.M | re.S))

    def condition(self, job, mode, scenario='all', platform='all', event='workflow_dispatch'):
        expression = re.search(r'^    if: (.+)$', self.jobs[job], re.M).group(1)
        return self.evaluate(expression, mode, scenario, platform, event)

    def evaluate(self, expression, mode='validate', scenario='all', platform='all',
                 event='workflow_dispatch', matrix=None, *, macos_playback=False):
        symbols = {'github.event_name': event, 'inputs.mode': mode,
                   'inputs.scenario': scenario, 'inputs.platform': platform,
                   'inputs.macos_playback': macos_playback}
        if matrix is not None:
            symbols.update({'matrix.mac_shard': None})  # Missing Actions property is null, not an undefined symbol.
            symbols.update({f'matrix.{key}': value for key, value in matrix.items()})
        for key, value in symbols.items():
            expression = expression.replace(key, repr(value))
        expression = expression.strip()
        if expression.startswith('${{') and expression.endswith('}}'):
            expression = expression[3:-2].strip()
        # GitHub evaluates always() to true even when an upstream need failed.
        expression = expression.replace('always()', 'True')
        expression = expression.replace('&&', ' and ').replace('||', ' or ')
        expression = re.sub(r'!(?!=)', ' not ', expression)
        return eval(expression, {'__builtins__': {}}, {'contains': lambda values, item: item in values})

    def test_both_candidate_modes_reach_every_same_run_dependency(self):
        required = ('validate', 'macos-offline-gate', 'desktop-offline-gate',
                    'library-package', 'macos-package', 'package-media',
                    'linux-distribution', 'macos-source-candidate', 'current-source-inventory', 'ap04-upgrade')
        for mode in ('prerelease-candidate', 'stable-candidate'):
            for job in required:
                with self.subTest(mode=mode, job=job):
                    self.assertTrue(self.condition(job, mode))
        self.assertIn('needs: [validate, library-package, linux-distribution, macos-source-candidate]',
                      self.jobs['current-source-inventory'])
        self.assertIn('needs: [macos-package, package-media, linux-distribution]',
                      self.jobs['macos-source-candidate'])
        self.assertIn('needs: validate', self.jobs['library-package'])

    def test_manual_full_validate_opts_into_mac_debug_playback_without_binary_upload(self):
        self.assertRegex(self.workflow, r'(?m)^      macos_playback:\n        description: .+\n'
                                          r'        type: boolean\n        required: false\n        default: false$')
        job = self.jobs['macos-package']
        self.assertCountEqual(['osx-arm64', 'osx-x64'], re.findall(r'^          - runtime: (\S+)$', job, re.M))
        steps = dict(re.findall(r'^      - name: ([^\n]+)\n(.*?)(?=^      - |\Z)', job, re.M | re.S))
        playback = steps['Exercise native gallery playback from the non-shipping Debug DMG-installed apphost']
        upload = steps['Retain Release DMG candidate plus separate Debug acceptance evidence']
        evidence = steps['Retain native macOS evidence']
        self.assertIn('artifacts/acceptance-macos-extracted/MeowChan.app/Contents/MacOS/MeowChan', playback)
        self.assertIn('artifacts/acceptance-macos-evidence/playback', playback)
        self.assertIn('        if: always()\n', evidence)
        self.assertNotIn('macos-packages/', evidence)
        self.assertIn('artifacts/macos-packages/*.dmg', upload)
        playback_if, upload_if = (re.search(r'^        if: (.+)$', step, re.M)[1] for step in (playback, upload))
        packaging_modes = ('macos-package', 'package-media', 'prerelease-candidate', 'stable-candidate')
        for event, mode, scenario, platform, full_manual in (
            ('workflow_dispatch', 'validate', 'all', 'all', True),
            ('workflow_dispatch', 'validate', 'gui-only', 'all', False),
            ('workflow_dispatch', 'validate', 'all', 'macos-15-intel', False),
            ('workflow_dispatch', 'offline-retest', 'all', 'all', False),
            ('push', 'validate', 'all', 'all', False),
            ('pull_request', 'validate', 'all', 'all', False),
            *(('workflow_dispatch', mode, 'all', 'all', False) for mode in packaging_modes),
        ):
            runs = self.condition('macos-package', mode, scenario, platform, event)
            for enabled in (False, True):
                with self.subTest(event=event, mode=mode, scenario=scenario, platform=platform, enabled=enabled):
                    context = (mode, scenario, platform, event)
                    self.assertEqual(mode in packaging_modes or (full_manual and enabled),
                                     runs and self.evaluate(playback_if, *context, macos_playback=enabled))
                    self.assertEqual(mode in packaging_modes,
                                     runs and self.evaluate(upload_if, *context, macos_playback=enabled))

    def test_portable_coverage_gate_only_accepts_complete_nonmac_validation_scope(self):
        job = self.jobs['desktop-offline-gate']
        self.assertIn('    needs: [validate, validate-plan]\n', job)
        self.assertIn('always()', re.search(r'^    if: (.+)$', job, re.M)[1])
        platforms = ('', 'all', 'ubuntu-24.04', 'ubuntu-24.04-arm', 'windows-2022',
                     'macos-15', 'macos-15-intel')
        modes = ('validate', 'prerelease-candidate', 'stable-candidate', 'offline-retest',
                 'package-media', 'linux-distribution', 'macos-package', 'macos-diagnose', 'homebrew-macos')
        scenarios = ('all', 'gui-only', 'selection', 'gallery-errors', 'gallery-features', 'gif-playback', 'media-input', 'tray-lifecycle')
        for mode in modes:
            for scenario in scenarios:
                for platform in platforms:
                    expected = (mode in ('validate', 'prerelease-candidate', 'stable-candidate')
                                and scenario == 'all'
                                and platform in ('', 'all', 'ubuntu-24.04', 'ubuntu-24.04-arm', 'windows-2022'))
                    with self.subTest(mode=mode, scenario=scenario, platform=platform):
                        self.assertEqual(expected, self.condition('desktop-offline-gate', mode, scenario, platform))
        for event in ('push', 'pull_request'):
            self.assertTrue(self.condition('desktop-offline-gate', '', scenario='', platform='', event=event))
        self.assertIn('pattern: desktop-offline-*', job)
        self.assertIn('scripts/desktop-test-shards.py', job)
        self.assertIn('--input artifacts/desktop-offline-inputs --source "$(git rev-parse HEAD)"', job)
        self.assertIn('platforms=(--platform ubuntu-24.04 --platform ubuntu-24.04-arm --platform windows-2022)', job)
        self.assertIn('platforms=(--platform "${{ inputs.platform }}")', job)
        self.assertIn('if-no-files-found: error', job)

    def test_candidate_admission_requires_portable_coverage_success_not_just_matrix_success(self):
        job = self.jobs['release-candidate-gate']
        expected = ['validate', 'macos-offline-gate', 'desktop-offline-gate', 'library-package',
                    'macos-package', 'package-media', 'linux-distribution',
                    'macos-source-candidate', 'current-source-inventory', 'ap04-upgrade']
        dependencies = re.search(r'^    needs: \[(.+)\]$', job, re.M)[1].split(', ')
        required = re.search(r'--required ([a-z0-9,-]+)', job)[1].split(',')
        self.assertEqual(expected, dependencies)
        self.assertEqual(expected, required)
        self.assertIn('scripts/aggregate-release-gates.py needs', job)
        self.assertIn('RELEASE_NEEDS: ${{ toJSON(needs) }}', job)
        self.assertIn('--json-env RELEASE_NEEDS', job)
        self.assertIn('always()', re.search(r'^    if: (.+)$', job, re.M)[1])
        for mode in ('prerelease-candidate', 'stable-candidate'):
            self.assertTrue(self.condition('release-candidate-gate', mode))
            for event in ('push', 'pull_request'):
                self.assertFalse(self.condition('release-candidate-gate', mode, event=event))
        for mode in ('validate', 'offline-retest', 'package-media', 'macos-diagnose'):
            self.assertFalse(self.condition('release-candidate-gate', mode))

        spec = importlib.util.spec_from_file_location('candidate_gate', ROOT / 'scripts/aggregate-release-gates.py')
        gate = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(gate)
        success = {name: {'result': 'success'} for name in dependencies}
        self.assertTrue(gate.needs_gate(success, required)['passed'])
        # Exercise the real aggregator with the actual workflow's required list.
        # Existing validation/package successes cannot mask any missing or failed
        # coverage dependency, including a deliberately skipped partial retest.
        for dependency in dependencies:
            for status in ('missing', 'failure', 'cancelled', 'skipped', 'malformed'):
                needs = dict(success)
                if status == 'missing':
                    needs.pop(dependency)
                else:
                    needs[dependency] = None if status == 'malformed' else {'result': status}
                with self.subTest(dependency=dependency, status=status):
                    report = gate.needs_gate(needs, required)
                    self.assertFalse(report['passed'])
                    self.assertEqual([dependency], list(report['failures']))

    def test_diagnostic_and_partial_modes_cannot_stage_candidates(self):
        for mode in ('validate', 'package-media', 'linux-distribution', 'macos-package',
                     'macos-diagnose', 'homebrew-macos'):
            self.assertFalse(self.condition('current-source-inventory', mode), mode)
        for mode in ('prerelease-candidate', 'stable-candidate'):
            self.assertFalse(self.condition('library-package', mode, scenario='selection'))
            self.assertFalse(self.condition('current-source-inventory', mode, event='push'))
        guard = re.search(r'name: Require the complete current-source candidate matrix\n'
                          r'(?:        (?:id:|continue-on-error:|#)[^\n]*\n)*'
                          r'        if: [^\n]+\n        shell: bash\n        run: \|\n(.*?)'
                          r'(?=      -)', self.jobs['validate'], re.M | re.S).group(1)
        bash = workflow_bash()
        for platform, scenario, expected in (('all', 'all', 0), ('windows-2022', 'all', 1),
                                               ('all', 'selection', 1), ('all', 'gallery-errors', 1),
                                               ('windows-2022', 'gallery-errors', 1),
                                               ('all', 'gallery-features', 1),
                                               ('windows-2022', 'gallery-features', 1),
                                               ('all', 'gif-playback', 1),
                                               ('macos-15', 'gif-playback', 1),
                                               ('all', 'media-input', 1),
                                               ('windows-2022', 'media-input', 1),
                                               ('all', 'tray-lifecycle', 1),
                                               ('macos-15-intel', 'tray-lifecycle', 1)):
            command = guard.replace('${{ inputs.platform }}', platform).replace('${{ inputs.scenario }}', scenario)
            with self.subTest(platform=platform, scenario=scenario):
                result = subprocess.run([bash, '-e', '-c', command], capture_output=True, text=True)
                self.assertEqual(expected, result.returncode, result.stdout + result.stderr)

    def test_package_fixture_step_collects_all_failures_on_every_platform(self):
        body = re.search(r'^      - name: Check package layout fixtures\n(.*?)(?=^      - )',
                         self.jobs['validate'], re.M | re.S).group(1)
        self.assertIn('        shell: bash\n', body)
        condition = re.search(r'^        if: (.+)$', body, re.M).group(1)
        for scenario, expected in (('all', True), ('media-input', True), ('gui-only', False)):
            self.assertEqual(expected, self.evaluate(condition, scenario=scenario, matrix={'full': True}))
        command = body.split('        run: |\n', 1)[1]
        self.assertIn('set -euo pipefail', command)
        # Run the real extracted multi-command shape with a fake failing Python.
        # A late successful suite must not mask the first suite's nonzero status.
        script = 'python() { echo attempted; return 17; }\n' + command
        result = subprocess.run([workflow_bash(), '-c', script], capture_output=True, text=True)
        self.assertEqual(17, result.returncode, result.stdout + result.stderr)
        suite_count = command.count('python -m unittest discover')
        self.assertGreater(suite_count, 1)
        self.assertEqual(['attempted'] * suite_count, result.stdout.splitlines())

        # One early failure must survive all later successful suites.
        script = 'count=0; python() { count=$((count + 1)); echo attempted; if [[ $count == 2 ]]; then return 17; fi; return 0; }\n' + command
        result = subprocess.run([workflow_bash(), '-c', script], capture_output=True, text=True)
        self.assertEqual(17, result.returncode, result.stdout + result.stderr)
        self.assertEqual(['attempted'] * suite_count, result.stdout.splitlines())

        script = 'python() { echo attempted; return 0; }\n' + command
        result = subprocess.run([workflow_bash(), '-c', script], capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(['attempted'] * suite_count, result.stdout.splitlines())

    def test_required_media_input_runs_both_probes_and_preserves_a_failure(self):
        body = re.search(r'^        id: media_input\n(.*?)(?=^      - name:)', self.jobs['validate'], re.M | re.S)[1]
        command = textwrap.dedent(body.split('        run: |\n', 1)[1])
        derive_scenario = runpy.run_path(str(ROOT / 'scripts/run-desktop-smoke.py'))['derived_scenario']
        self.assertIn('--expect-scenario ' + derive_scenario('normal', {'MEOWCHAN_MEDIA_ORIGINAL_DROP_ONLY': '1'}), command)
        stub = '''
            set -eu
            python() {
                case "$*" in
                    *scripts/gui-ci-safety.py*) return 0 ;;
                    *scripts/test-media-interaction-smoke.py*) echo input; [[ "$FAIL" != input ]] ;;
                    *scripts/run-desktop-smoke.py*)
                        [[ "$MEOWCHAN_MEDIA_ORIGINAL_DROP_ONLY" == 1 ]] || return 2
                        if [[ "$RUNNER_OS" == Linux ]]; then
                            [[ " $* " != *" --allow-native-desktop "* && " $* " == *" --output artifacts/media-original-drop-xvfb "* ]] || return 2
                        else
                            [[ " $* " == *" --allow-native-desktop "* && " $* " == *" --output artifacts/media-original-drop-native "* ]] || return 2
                        fi
                        echo drop; [[ "$FAIL" != drop ]] ;;
                    *) return 2 ;;
                esac
            }
        '''
        for system in ('Linux', 'Windows', 'macOS'):
            for fail in ('neither', 'input', 'drop'):
                with self.subTest(system=system, fail=fail):
                    result = subprocess.run([workflow_bash(), '-c', textwrap.dedent(stub) + command],
                                            env=dict(os.environ, RUNNER_OS=system, FAIL=fail), text=True, capture_output=True)
                    self.assertEqual(['input', 'drop'], result.stdout.splitlines(), result.stderr)
                    self.assertEqual(0 if fail == 'neither' else 1, result.returncode, result.stderr)

    def test_gallery_selectors_isolate_existing_scenes_but_retain_preparation_and_evidence(self):
        steps = dict(re.findall(r'^      - name: ([^\n]+)\n(.*?)(?=^      - |\Z)',
                                self.jobs['validate'], re.M | re.S))
        selectors = {
            'gallery-errors': 'Exercise gallery error interaction on the actual platform',
            'gallery-features': 'Exercise changed gallery features on the actual platform',
            'gif-playback': 'Exercise GIF playback and ownership on the actual platform',
            'media-input': 'Exercise real OS media input (not synthetic routed keys)',
            'tray-lifecycle': 'Exercise tray lifecycle separately on the disposable runner',
        }
        gallery = selectors['gallery-errors']
        scenes = {name: body for name, body in steps.items()
                  if 'scripts/run-desktop-smoke.py' in body
                  or 'scripts/run-gui-ci-scenes.py' in body
                  or 'scripts/test-media-interaction-smoke.py' in body
                  or name.startswith('Replay genuine')}
        self.assertGreater(len(scenes), 10)
        self.assertIn('Exercise native graphical startup and fallback paths', scenes)
        scene_ids = {name: re.search(r'^        id: (\S+)', body, re.M)[1] for name, body in scenes.items()}
        self.assertEqual(set(scene_ids.values()), set(self.DEDICATED_OWNERS) | {
            'smoke_normal', 'smoke_plugins', 'smoke_1_1_registry', 'upgrade_replay',
            'gif_playback', 'gallery_errors', 'tray_host'})
        for event in ('workflow_dispatch', 'push', 'pull_request'):
            for scenario in ('all', 'gui-only', 'selection', *selectors):
                mode = 'prerelease-candidate' if scenario == 'all' and event == 'workflow_dispatch' else 'validate'
                for matrix in self.matrix(scenario, event, mode):
                    os, arch = self.runner(matrix)
                    for name, body in scenes.items():
                        condition = re.search(r'^        if: (.+)$', body, re.M)
                        expression = condition.group(1) if condition else 'True'
                        expression = expression.replace('runner.os', repr(os)).replace('runner.arch', repr(arch))
                        expected = self.scene_expected(scene_ids[name], matrix, scenario, event, mode)
                        with self.subTest(os=matrix['os'], lane=matrix['lane'], event=event,
                                          scenario=scenario, scene=name):
                            self.assertEqual(expected, self.evaluate(
                                expression, mode=mode, scenario=scenario, event=event, matrix=matrix))
        self.assertNotRegex(steps['Record SDK and source commit'], r'^        if:')
        for name in ('Restore graphical harness with reviewed dependencies',
                     'Retain exact graphical harness dependency graph',
                     'Build graphical harness',
                     'Verify plugin delivery in desktop and transitive harness outputs'):
            expression = re.search(r'^        if: (.+)$', steps[name], re.M)[1]
            for event in ('workflow_dispatch', 'push', 'pull_request'):
                for scenario in ('all', 'gui-only', 'selection', *selectors):
                    for row in self.matrix(scenario, event):
                        expected = row['full'] or event != 'workflow_dispatch' or scenario in ('all', 'gui-only')
                        with self.subTest(preparation=name, scenario=scenario, event=event, row=row):
                            self.assertEqual(expected, self.evaluate(expression, scenario=scenario,
                                                                     event=event, matrix=row))
        self.assertIn("MEOWCHAN_GALLERY_ERROR_ONLY: '1'", steps[gallery])
        self.assertIn('--mode normal --timeout 300 --output artifacts/closure-gallery-errors',
                      steps[gallery])
        self.assertIn('if [[ "$RUNNER_OS" == Linux ]]; then', steps[gallery])
        self.assertIn('scripts/with-private-null-audio.py --report artifacts/private-audio/gallery-errors.json --', steps[gallery])
        self.assertIn('env MEOWCHAN_GALLERY_ERROR_ONLY=1 MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO=1', steps[gallery])
        self.assertEqual(2, steps[gallery].count('--mode normal --timeout 300 --output artifacts/closure-gallery-errors'))
        self.assertIn('--allow-native-desktop --mode normal', steps[gallery])
        registry = (ROOT / 'tests/MeowChan.DesktopSmoke/SmokeScenarios.cs').read_text()
        self.assertRegex(registry, r'Root\("gallery-error"[^\n]+NightlyEnvironment = \[Video, FunctionalAudio\]')
        self.assertIn('artifacts/closure-gallery-errors/**', self.jobs['validate'])
        self.assertIn('artifacts/build-evidence/**', self.jobs['validate'])
        self.assertIn("if: always()", self.jobs['validate'])
        features = steps[selectors['gallery-features']]
        self.assertIn("MEOWCHAN_GALLERY_PLAYBACK_FEATURES_ONLY: '1'", features)
        self.assertIn('if [[ "$RUNNER_OS" == Linux ]]; then', features)
        self.assertIn('scripts/with-private-null-audio.py --report artifacts/private-audio/gallery-features.json --', features)
        self.assertIn('env MEOWCHAN_GALLERY_PLAYBACK_FEATURES_ONLY=1 MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO=1', features)
        self.assertEqual(2, features.count('--mode normal --timeout 300 --output artifacts/gallery-features'))
        self.assertIn('--allow-native-desktop --mode normal', features)
        self.assertIn('artifacts/gallery-features/**', self.jobs['validate'])
        self.assertIn('artifacts/private-audio/**', self.jobs['validate'])
        gif = steps[selectors['gif-playback']]
        self.assertIn("MEOWCHAN_GIF_PLAYBACK_ONLY: '1'", gif)
        self.assertIn('--mode normal --timeout 300 --output artifacts/closure-gif-playback', gif)
        self.assertIn('artifacts/closure-gif-playback/**', self.jobs['validate'])
        for scenario in selectors:
            self.assertIn(f'          - {scenario}\n', self.workflow)
        self.assertIn('default: all', self.workflow.split('      scenario:', 1)[1].split('permissions:', 1)[0])
        matrix = re.search(r'^      matrix: (.+)$', self.jobs['validate'], re.M).group(1)
        self.assertIn('fromJSON(', matrix)
        self.assertIn('needs.validate-plan.outputs.matrix', matrix)
        # Focused GUI selectors still use one primary per platform.
        from tests.test_dotnet_desktop_workflow_contract import DotnetDesktopWorkflowContractTests
        matrix_contract = DotnetDesktopWorkflowContractTests()
        for scenario in selectors:
            rows = matrix_contract.matrix(scenario=scenario)
            self.assertEqual(5, len(rows))
            native = [row for row in rows if row['os'].startswith('macos-')]
            self.assertEqual({'macos-15', 'macos-15-intel'}, {row['os'] for row in native})
            self.assertTrue(all(row['full'] and row['mac_shard'] == 1 for row in native))
        for scenario in selectors:
            for platform in ('all', 'ubuntu-24.04', 'windows-2022', 'macos-15'):
                self.assertTrue(self.condition('validate', 'validate', scenario, platform))
                for job in self.jobs:
                    if job not in ('validate', 'validate-plan'):
                        with self.subTest(scenario=scenario, platform=platform, job=job):
                            # The workflow-wide outcome gate intentionally also runs on
                            # focused retests; only unrelated workload jobs must skip.
                            self.assertEqual(job == 'full-sweep-aggregate',
                                             self.condition(job, 'validate', scenario, platform))
            for mode in ('prerelease-candidate', 'stable-candidate'):
                self.assertFalse(self.condition('library-package', mode, scenario=scenario))

    def test_distributed_gui_inventory_has_exact_once_coverage_and_matching_required_gates(self):
        def load(name):
            spec = importlib.util.spec_from_file_location(name.replace('-', '_'), ROOT / 'scripts' / (name + '.py'))
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)
            return module

        runner = load('run-gui-ci-scenes')
        plan = load('gui-ci-plan')
        # Independent, complete inventory: deletion/duplication in the runner or
        # planner must fail, even if its own self-reported coverage says PASS.
        families = {
            'NORMAL': ['normal-core', 'normal-grid', 'normal-settings-page', 'normal-diagnostics',
                       'sources-page', 'normal-board-admission', 'pause-controls', 'rules-page', 'settings-core',
                       'settings-fields-en-1', 'settings-fields-en-2', 'settings-fields-de-1', 'settings-fields-de-2'],
            'MODES': ['locked-profile', 'no-tray', 'tray-failure', 'download-session', 'selection'],
            'READER': ['reader-navigation', 'reader-owned-navigation', 'reader-gallery-roundtrip',
                       'reader-list-gallery-return', 'reader-returns', 'reader-stability',
                       'reader-groups', 'gallery-close', 'video-lifecycle', 'window-minimum'],
            'GIF': ['gif-playback-core', 'gif-successors', 'gif-verified-failures', 'gif-reader-association', 'gif-ownership'],
            'GALLERY_ERRORS': ['gallery-errors-retirement-clip', 'gallery-errors-layout-roots',
                               'gallery-errors-notifications', 'gallery-errors-failure-reader-return'],
        }
        for family, expected in families.items():
            self.assertEqual(expected, getattr(runner, family), family)
        inventory = sum(families.values(), [])
        self.assertEqual(37, len(inventory))
        self.assertEqual(len(inventory), len(set(inventory)))
        self.assertEqual(families['READER'], runner.reader_baseline([{'id': name} for name in inventory]))
        for missing in families['READER']:
            with self.subTest(missing=missing), self.assertRaises(ValueError):
                runner.reader_baseline([{'id': name} for name in inventory if name != missing])
        for workers, column in ((8, 0), (4, 1)):
            self.assertEqual({name: owners[column] for name, owners in self.DEDICATED_OWNERS.items()},
                             plan.owners(workers))
            shards = [plan.scenes_for(inventory, shard, workers) for shard in range(1, workers + 1)]
            self.assertTrue(all(shards), 'No distributed worker may silently lose its scene subset')
            self.assertCountEqual(inventory, sum(shards, []))  # multiplicity, not just set equality
            self.assertEqual(37, len(set(sum(shards, []))))

        bodies = dict(re.findall(r'^      - name: ([^\n]+)\n(.*?)(?=^      - |\Z)',
                                 self.jobs['validate'], re.M | re.S))
        scenes = {re.search(r'^        id: (\S+)', body, re.M)[1]: body
                  for name, body in bodies.items()
                  if any(script in body for script in ('scripts/run-gui-ci-scenes.py',
                         'scripts/run-desktop-smoke.py', 'scripts/test-media-interaction-smoke.py'))
                  or name.startswith('Replay genuine')}
        for event, scenario, mode in (
                ('push', 'all', 'validate'), ('pull_request', 'all', 'validate'),
                ('workflow_dispatch', 'all', 'validate'),
                ('workflow_dispatch', 'all', 'prerelease-candidate'),
                ('workflow_dispatch', 'all', 'stable-candidate'),
                ('workflow_dispatch', 'gui-only', 'validate')):
            rows = self.matrix(scenario, event, mode)
            for platform in {row['os'] for row in rows}:
                actual_coverage = []
                dedicated_coverage = []
                for row in (row for row in rows if row['os'] == platform):
                    os, arch = self.runner(row)
                    shard = row['lane']
                    selected = set()
                    for identifier, body in scenes.items():
                        expression = re.search(r'^        if: (.+)$', body, re.M)[1]
                        expression = expression.replace('runner.os', repr(os)).replace('runner.arch', repr(arch))
                        if self.evaluate(expression, event=event, scenario=scenario, mode=mode, matrix=row):
                            selected.add(identifier)
                    required = row['required'].split(',')
                    with self.subTest(platform=platform, shard=shard, event=event, scenario=scenario, mode=mode):
                        self.assertEqual(selected, set(required) & scenes.keys(),
                                         'Selected GUI steps and final required gates diverged')
                        self.assertTrue(set(plan.PREREQUISITES).issubset(required))
                        self.assertIn('linux_setup' if os == 'Linux' else 'prepare_desktop', required)
                        self.assertNotIn('gallery_errors', required)
                        self.assertNotIn('gif_playback', required)
                    if 'smoke_normal' in selected:
                        actual_coverage.extend(row['scenes'].split(','))
                    dedicated_coverage.extend(selected & self.DEDICATED_OWNERS.keys())
                with self.subTest(platform=platform, event=event, scenario=scenario, mode=mode):
                    self.assertCountEqual(inventory, actual_coverage)
                    self.assertCountEqual([name for name in self.DEDICATED_OWNERS
                                           if scenario == 'all' or name not in ('media_input', 'tray_lifecycle')],
                                          dedicated_coverage)
        # Keep real collector dispatch and final fail-closed aggregation connected.
        self.assertIn('scripts/run-gui-ci-scenes.py', scenes['smoke_normal'])
        self.assertIn('matrix.scenes', scenes['smoke_normal'])
        self.assertIn('--scenes', scenes['smoke_normal'])
        final_gate = bodies['Fail validation after collecting all evidence']
        self.assertIn('scripts/balance-validation.py verify-cell', final_gate)
        self.assertIn('scripts/aggregate-release-gates.py steps', final_gate)
        self.assertIn('--required "$REQUIRED_STEPS"', final_gate)

    def test_release_upload_uses_staged_names_and_exact_bytes_for_current_sources(self):
        workflow = (ROOT / '.github/workflows/upload-verified-release.yml').read_text()
        program = re.search(r"python3 - <<'PY'\n(.*?)^          PY$", workflow, re.M | re.S).group(1)
        version, source = '1.2.0', 'b' * 40
        name = 'MeowChan-1.2.0-current-video-sources.7z'
        expected_names = set(A.retained.video.public_names(version)) | {'SHA256SUMS'}
        uploads = []

        def receive(argv, check):
            self.assertTrue(check)
            asset = argv[4].split('#', 1)[0]
            uploads.append(Path(asset).name)

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for script in ('assemble-video-sources.py', 'package-linux.py', 'package-linux-sources.py'):
                write(root / 'scripts' / script, (ROOT / 'scripts' / script).read_bytes())
            for asset in expected_names:
                write(root / 'staged' / asset, asset)
            release = {'id': 5, 'tag_name': 'v' + version, 'draft': True, 'prerelease': False,
                       'target_commitish': source, 'assets': []}
            env = {'GITHUB_REPOSITORY': 'fixture/example', 'RELEASE_ID': '5', 'SOURCE_COMMIT': source,
                   'SOURCE_RUN': '123', 'RELEASE_VERSION': version}
            with contextlib.chdir(root), patch.dict(os.environ, env), patch.object(
                subprocess, 'check_output', return_value=data_json(release)
            ), patch.object(subprocess, 'run', side_effect=receive):
                exec(compile(textwrap.dedent(program), 'release upload fixture', 'exec'), {})
            self.assertCountEqual(expected_names, uploads)
            receipt = A.read_json(root / 'release-upload-record.json')
            asset, = [row for row in receipt['assets'] if row['name'].endswith('.7z')]
            self.assertEqual({'name': name, 'bytes': len(name), 'digest': 'sha256:' + sha(name.encode())}, asset)

    def test_downloads_stay_in_current_run_and_candidate_channel_is_explicit(self):
        job = self.jobs['current-source-inventory']
        download = re.search(r'uses: actions/download-artifact@[^\n]+\n(.*?)(?=      -)', job, re.S).group(1)
        self.assertIn("pattern: '*candidate*'", download)
        for cross_run_option in ('run-id:', 'github-token:', 'repository:'):
            self.assertNotIn(cross_run_option, download)
        # Candidate verification remains an evidence-producing dependent, even
        # when an earlier candidate job failed.
        self.assertIn('always()', job)
        self.assertIn('--run-id "$GITHUB_RUN_ID"', job)
        self.assertIn('--source-commit "$GITHUB_SHA"', job)
        self.assertIn('channel=prerelease', job)
        self.assertIn('== stable-candidate ]]; then channel=stable', job)
        self.assertIn('--channel "$channel"', job)
        self.assertIn('name: ${{ inputs.mode }}-${{ github.sha }}', job)
        api = re.search(r'name: Check declared public APIs.*?run: \|\n(.*?)(?=      -)',
                        self.jobs['validate'], re.S).group(1)
        self.assertIn('== prerelease-candidate || "${{ inputs.mode }}" == stable-candidate', api)
        self.assertIn('api_args+=(--release)', api)


if __name__ == '__main__':
    unittest.main()
