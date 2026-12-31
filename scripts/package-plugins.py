#!/usr/bin/env python3
"""Verify the external plugin payload produced by packaging/PluginDelivery.targets.

No build, code loading, network access, or package mutation occurs here. The MSBuild
restore graph owns all helper/plugin dependencies; verification never repairs a package.
"""
import argparse
import hashlib
import json
import os
import re
import stat
import struct
from pathlib import Path

RUNTIMES = ('win-x64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')
PLUGINS = ('MeowChan.Plugin.FourChan', 'MeowChan.Plugin.EightKun', 'MeowChan.Plugin.Danbooru', 'MeowChan.Plugin.VichanFamily',
           'MeowChan.Plugin.Kohlchan', 'MeowChan.ImageDimensionsFilter', 'MeowChan.Plugin.Endchan',
           'MeowChan.FileRulesFilter', 'MeowChan.HashBlocklistFilter', 'MeowChan.AnimationFormatFilter', 'MeowChan.PngMetadataFilter', 'MeowChan.Plugin.Dvach', 'MeowChan.Plugin.JschanFamily', 'MeowChan.Plugin.ExperimentalImageboards',
           'MeowChan.Plugin.SevenChan', 'MeowChan.Plugin.BbwChan',
           'MeowChan.Plugin.CapybaraChan', 'MeowChan.Plugin.EightchanMoe', 'MeowChan.Plugin.Fchan',
           'MeowChan.Plugin.Gelbooru02', 'MeowChan.Plugin.Moebooru', 'MeowChan.Plugin.E621', 'MeowChan.Plugin.Philomena')
SOURCES = ('VichanFamily.cs', 'Kohlchan.cs', 'ImageDimensionsFilter.cs', 'Endchan.cs',
           'FileRulesFilter.cs', 'HashBlocklistFilter.cs', 'AnimationFormatFilter.cs', 'PngMetadataFilter.cs', 'Dvach.cs', 'JschanFamily.cs', 'ExperimentalImageboards.cs',
           'SevenChan.cs', 'BbwChan.cs', 'CapybaraChan.cs', 'EightchanMoe.cs',
           'Fchan.cs', 'Szurubooru.cs')
OPTIONS = 'net10.0;csharp14;release;deterministic;nullable=enable;unsafe=false;generators=none;v1'
HASH = re.compile(r'[0-9a-f]{64}\Z')
FORBIDDEN_PAYLOAD_COMPONENTS = frozenset(('bin', 'obj', '.git', '.vs', 'profile', 'profiles'))
PLUGIN_MANIFEST_KEYS = frozenset(('SchemaVersion', 'AssemblyRelativePath', 'AssemblySha256',
                                  'SdkFingerprint', 'CompilerFingerprint', 'Resources'))
COMPILER_BINARIES = frozenset(('MeowChan.PluginCompiler.dll', 'Microsoft.CodeAnalysis.dll',
                               'Microsoft.CodeAnalysis.CSharp.dll'))
SDK_ASSEMBLY = 'MeowChan.PluginSdk.dll'
COMPILER_LICENSES = frozenset('licenses/' + path for path in (
    'framework/LICENSE.TXT', 'framework/THIRD-PARTY-NOTICES.TXT',
    'roslyn/LICENSE-Roslyn.txt', 'roslyn/ThirdPartyNotices.rtf', 'roslyn/provenance.json'))


def _reject_payload_component(relative, label='package'):
    parts = Path(relative).parts
    forbidden = next((part for part in parts if part.casefold() in FORBIDDEN_PAYLOAD_COMPONENTS), None)
    if forbidden is not None:
        raise ValueError(f'{label} contains a build or profile artifact: {relative}')


# macOS ships /tmp, /var and /etc as symlinks into /private. These three
# first-level aliases are the only parent-path links tolerated for the package
# root: the alias must match a listed absolute path (a direct child of the
# filesystem root), resolve to exactly its listed physical target and must not
# be the root directory itself. Every other link in the root path -
# including the root directory itself, any user-created parent alias, or a
# payload entry - is still rejected. The accepted alias is replaced by its
# physical target, so later checks and the reported root use the real path.
SYSTEM_PARENT_ALIASES = {'/tmp': '/private/tmp', '/var': '/private/var', '/etc': '/private/etc'}


def _system_alias_target(component):
    target = SYSTEM_PARENT_ALIASES.get(str(component))
    if target is not None and os.path.realpath(component) == target and not Path(target).is_symlink():
        return Path(target)
    return None


def _ordinary_directory(path, label='package root'):
    """Return the physical directory; only the named system aliases may be links."""
    absolute = Path(os.path.abspath(path))
    parts = absolute.parts[1:]
    # ``Path.root`` is only ``\`` for a Windows drive; preserve the full
    # anchor (for example ``D:\\``) so temporary package roots stay on
    # the drive where their fixture was created.
    current = Path(absolute.anchor)
    for index, part in enumerate(parts):
        current /= part
        if current.is_symlink():
            target = _system_alias_target(current) if index < len(parts) - 1 else None
            if target is None:
                raise ValueError(f'{label} path contains a symlink: {current}')
            current = target
    if not current.is_dir():
        raise ValueError(f'{label} must be a regular directory: {path}')
    return current


def _require_single_link_file(path, label):
    if not path.exists() and not path.is_symlink():
        raise ValueError(f'Missing package file: {path}')
    if path.is_symlink() or not path.is_file():
        raise ValueError(f'{label} is not a regular file: {path}')
    mode = path.stat().st_mode
    if not stat.S_ISREG(mode) or path.stat().st_nlink != 1:
        raise ValueError(f'{label} must be a single-link regular file: {path}')


def regular(root, relative, maximum=128 * 1024 * 1024):
    if not isinstance(relative, str) or not relative or '\\' in relative or ':' in relative or relative.startswith('/'):
        raise ValueError('Invalid relative package path: ' + repr(relative))
    parts = relative.split('/')
    if any(part in ('', '.', '..') for part in parts):
        raise ValueError('Package path escapes or is not normalized: ' + relative)
    _reject_payload_component(relative)
    current = Path(root)
    for part in parts:
        current = current / part
        if current.is_symlink():
            raise ValueError('Plugin package paths cannot traverse symlinks: ' + relative)
    _require_single_link_file(current, 'Package file')
    if not 0 < current.stat().st_size <= maximum:
        raise ValueError('Missing, empty, oversized or special package file: ' + relative)
    return current


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def json_file(root, relative):
    data = json.loads(regular(root, relative, 1024 * 1024).read_text(encoding='utf-8'))
    if not isinstance(data, dict):
        raise ValueError('Package JSON must be an object: ' + relative)
    return data


def hash_parts(parts):
    result = hashlib.sha256()
    for part in parts:
        encoded = part.encode('utf-8')
        result.update(struct.pack('!i', len(encoded)))
        result.update(encoded)
    return result.hexdigest()


def file_set_hash(files):
    return hash_parts(value for item in sorted(files, key=lambda row: row['Path'])
                      for value in (item['Role'], item['Path'], item['Sha256']))


def native_architecture(path, runtime):
    with path.open('rb') as stream:
        header = stream.read(4096)
    arch = runtime.split('-')[1]
    if runtime.startswith('win-'):
        if len(header) < 64 or header[:2] != b'MZ':
            raise ValueError('Expected a PE apphost: ' + str(path))
        offset = struct.unpack_from('<I', header, 0x3c)[0]
        if offset + 6 > len(header) or header[offset:offset + 4] != b'PE\0\0' or struct.unpack_from('<H', header, offset + 4)[0] != 0x8664:
            raise ValueError('PE helper architecture does not match ' + runtime)
    elif runtime.startswith('linux-'):
        expected = 62 if arch == 'x64' else 183
        if len(header) < 20 or header[:6] != b'\x7fELF\x02\x01' or struct.unpack_from('<H', header, 18)[0] != expected:
            raise ValueError('ELF helper architecture does not match ' + runtime)
    else:
        expected = 0x01000007 if arch == 'x64' else 0x0100000c
        if len(header) < 8 or header[:4] != b'\xcf\xfa\xed\xfe' or struct.unpack_from('<I', header, 4)[0] != expected:
            raise ValueError('Mach-O helper architecture does not match ' + runtime)
    if not runtime.startswith('win-') and not path.stat().st_mode & stat.S_IXUSR:
        raise ValueError('Unix helper is not executable: ' + str(path))


def verify_toolchain(root, development):
    compiler = root / 'plugin-compiler'
    manifest = json_file(compiler, 'toolchain.json')
    files = manifest.get('Files')
    if manifest.get('SchemaVersion') != 1 or manifest.get('TargetFramework') != 'net10.0' or manifest.get('Options') != OPTIONS:
        raise ValueError('Unsupported compiler toolchain contract')
    if not isinstance(files, list) or not 4 <= len(files) <= 512:
        raise ValueError('Compiler toolchain file inventory is incomplete')
    seen = set()
    for item in files:
        if not isinstance(item, dict) or item.get('Role') not in ('compiler', 'sdk', 'framework') or not HASH.fullmatch(str(item.get('Sha256', ''))):
            raise ValueError('Invalid compiler toolchain entry')
        key = str(item.get('Path')).casefold()
        if key in seen:
            raise ValueError('Duplicate compiler toolchain file')
        seen.add(key)
        if digest(regular(compiler, item['Path'], 64 * 1024 * 1024)) != item['Sha256']:
            raise ValueError('Compiler toolchain hash differs: ' + item['Path'])
    sdk = [item for item in files if item['Role'] == 'sdk']
    compilers = [item for item in files if item['Role'] == 'compiler']
    references = [item for item in files if item['Role'] != 'compiler']
    if len(sdk) != 1 or len(compilers) < 3 or not any(item['Role'] == 'framework' for item in files):
        raise ValueError('Compiler toolchain roles are incomplete')
    if (sdk[0]['Path'] != SDK_ASSEMBLY or {item['Path'] for item in compilers} != COMPILER_BINARIES
            or any(Path(item['Path']).parent != Path('references') or not item['Path'].endswith('.dll')
                   for item in references if item['Role'] == 'framework')):
        raise ValueError('Compiler toolchain paths differ from the required inventory')
    if (manifest.get('CompilerFingerprint') != file_set_hash(compilers)
            or manifest.get('ReferenceFingerprint') != file_set_hash(references)
            or manifest.get('SdkFingerprint') != sdk[0]['Sha256']):
        raise ValueError('Compiler toolchain fingerprints differ')
    for relative in sorted(COMPILER_LICENSES):
        regular(compiler, relative)
    if development:
        if digest(regular(root / 'plugin-worker', SDK_ASSEMBLY)) != manifest['SdkFingerprint']:
            raise ValueError('Worker SDK does not match compiler SDK')
    else:
        expected_files = {item['Path'] for item in files} | COMPILER_LICENSES | {'toolchain.json'}
        expected_dirs = {'references', 'licenses', 'licenses/framework', 'licenses/roslyn'}
        actual_files = {path.relative_to(compiler).as_posix() for path in compiler.rglob('*') if path.is_file()}
        actual_dirs = {path.relative_to(compiler).as_posix() for path in compiler.rglob('*') if path.is_dir()}
        if actual_files != expected_files or actual_dirs != expected_dirs:
            raise ValueError('Release compiler payload contains missing or unexpected files or directories')
        # Multifile macOS publishes expose the SDK; single-file SDK bytes are checked at staging.
        if (root / SDK_ASSEMBLY).exists() or (root / SDK_ASSEMBLY).is_symlink():
            if digest(regular(root, SDK_ASSEMBLY)) != manifest['SdkFingerprint']:
                raise ValueError('Application SDK does not match compiler SDK')
    return manifest


def verify(root, runtime, development=False):
    if runtime not in RUNTIMES:
        raise ValueError('Unsupported plugin package runtime')
    root = _ordinary_directory(root)
    worker = root / 'plugin-worker'
    if not development and (worker.exists() or worker.is_symlink()):
        raise ValueError('Release packages must omit plugin-worker and use the main apphost')
    subtrees = ('plugin-worker', 'plugin-compiler', 'plugins') if development else ('plugin-compiler', 'plugins')
    for subtree in subtrees:
        directory = root / subtree
        if directory.is_symlink() or not directory.is_dir():
            raise ValueError('Required regular plugin directory missing: ' + subtree)
        for path in directory.rglob('*'):
            relative = path.relative_to(root).as_posix()
            _reject_payload_component(relative)
            if path.is_symlink() or not (path.is_file() or path.is_dir()):
                raise ValueError('Plugin payload contains a link or special file: ' + relative)
            if path.is_file() and path.stat().st_nlink != 1:
                raise ValueError('Plugin payload contains a hardlink: ' + relative)
    if development:
        for directory, name in (('plugin-worker', 'MeowChan.PluginWorker'), ('plugin-compiler', 'MeowChan.PluginCompiler')):
            helper = root / directory
            native_architecture(regular(helper, name + ('.exe' if runtime.startswith('win-') else '')), runtime)
            regular(helper, name + '.dll')
            regular(helper, name + '.deps.json')
            json_file(helper, name + '.runtimeconfig.json')
    else:
        app_root = root
        if runtime.startswith('osx-') and root.parts[-3:] == ('Contents', 'Resources', 'application'):
            app_root = root.parent.parent / 'MacOS'
        native_architecture(regular(app_root, 'MeowChan.exe' if runtime.startswith('win-') else 'MeowChan',
                                    maximum=512 * 1024 * 1024), runtime)
    toolchain = verify_toolchain(root, development)
    plugin_root = root / 'plugins'
    expected_manifests = {name + '.plugin.json' for name in PLUGINS}
    expected_assemblies = {'assemblies/' + name + '.dll' for name in PLUGINS}
    expected_sources = {'sources/' + name for name in SOURCES}
    expected_files = expected_manifests | expected_assemblies | expected_sources
    actual_files = {path.relative_to(plugin_root).as_posix() for path in plugin_root.rglob('*') if path.is_file()}
    actual_dirs = {path.relative_to(plugin_root).as_posix() for path in plugin_root.rglob('*') if path.is_dir()}
    if actual_dirs != {'assemblies', 'sources'}:
        missing = sorted({'assemblies', 'sources'} - actual_dirs)
        extra = sorted(actual_dirs - {'assemblies', 'sources'})
        detail = f' missing={missing}' if missing else ''
        detail += f' extra={extra}' if extra else ''
        raise ValueError('Plugin directory inventory differs from the required inventory.' + detail)
    actual_manifests = {path.name for path in plugin_root.glob('*.plugin.json')}
    if actual_manifests != expected_manifests:
        raise ValueError('Shipped plugin manifests differ from the required plugin inventory')
    if actual_files != expected_files:
        missing = sorted(expected_files - actual_files)
        extra = sorted(actual_files - expected_files)
        detail = f' missing={missing}' if missing else ''
        detail += f' extra={extra}' if extra else ''
        raise ValueError('Missing or extra shipped plugin files differ from the required plugin inventory.' + detail)
    for name in PLUGINS:
        manifest_name = name + '.plugin.json'
        bundle = json_file(plugin_root, manifest_name)
        if set(bundle) != PLUGIN_MANIFEST_KEYS:
            raise ValueError('Unexpected shipped plugin manifest fields: ' + name)
        if bundle.get('SchemaVersion') != 1 or bundle.get('Resources') != []:
            raise ValueError('Unexpected shipped plugin manifest schema/resources: ' + name)
        if bundle.get('AssemblyRelativePath') != 'assemblies/' + name + '.dll':
            raise ValueError('Plugin assembly path differs from its declared package identity: ' + name)
        if not HASH.fullmatch(str(bundle.get('AssemblySha256', ''))) or not HASH.fullmatch(str(bundle.get('SdkFingerprint', ''))) or not HASH.fullmatch(str(bundle.get('CompilerFingerprint', ''))):
            raise ValueError('Plugin manifest contains an invalid checksum or fingerprint: ' + name)
        assembly = regular(plugin_root, bundle['AssemblyRelativePath'], 32 * 1024 * 1024)
        if digest(assembly) != bundle.get('AssemblySha256'):
            raise ValueError('Plugin assembly hash differs: ' + name)
        if bundle.get('SdkFingerprint') != toolchain['SdkFingerprint'] or bundle.get('CompilerFingerprint') != toolchain['CompilerFingerprint']:
            raise ValueError('Plugin build/SDK fingerprint differs: ' + name)
    for name in SOURCES:
        regular(plugin_root, 'sources/' + name, 4 * 1024 * 1024)
    for deps in root.glob('*.deps.json'):
        libraries = json_file(root, deps.name).get('libraries', {})
        if any(name.startswith(('Microsoft.CodeAnalysis', 'MeowChan.PluginCompiler/', 'MeowChan.PluginWorker/')) for name in libraries):
            raise ValueError('Helper/compiler dependency leaked into the main process: ' + deps.name)
    return {'runtime': runtime, 'self_contained_required': not development, 'plugins': len(PLUGINS),
            'editable_sources': len(SOURCES), 'compiler_files_verified': len(toolchain['Files']),
            'sdk_sha256': toolchain['SdkFingerprint'], 'root': str(root), 'passed': True}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--verify', type=Path, required=True, metavar='DIRECTORY')
    parser.add_argument('--runtime', choices=RUNTIMES, required=True)
    parser.add_argument('--development', action='store_true', help='Allow framework-dependent source-build helpers')
    parser.add_argument('--report', type=Path)
    args = parser.parse_args(argv)
    try:
        report = verify(args.verify, args.runtime, args.development)
    except (ValueError, OSError, KeyError, TypeError) as error:
        parser.exit(1, 'Plugin package verification failed: ' + str(error) + '\n')
    content = json.dumps(report, sort_keys=True, indent=2) + '\n'
    if args.report:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(content, encoding='utf-8')
    print(content, end='')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
