"""Offline contract tests for the original 1.2.0 script and the patch release checks."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
import zipfile


REPO_ROOT = Path(__file__).resolve().parents[1]
CHECK_SCRIPT = REPO_ROOT / 'scripts' / 'release' / 'check-1.2.0.sh'
PATCH_CHECK_SCRIPT = CHECK_SCRIPT.with_name('check-1.2.1.sh')
VERSION = '1.2.0'
PACKAGE_IDS = ('libmeowchan', 'MeowChan.PluginSdk', 'MeowChan.PluginHost')
ASSET_SUFFIXES = (
    'win-x64.zip',
    'osx-arm64.dmg',
    'osx-x64.dmg',
    'linux-x64.AppImage',
    'linux-arm64.AppImage',
    'linux-x64-bundled-vlc.tar.gz',
    'linux-x64-system-vlc.tar.gz',
    'linux-arm64-bundled-vlc.tar.gz',
    'linux-arm64-system-vlc.tar.gz',
    'current-video-sources.7z',
)


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def write_text(path: Path, text: str) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding='utf-8')
    return path


def make_nupkg(directory: Path, pkg_id: str, version: str, *, nuspec_version: str | None = None, deps: dict[str, str] | None = None) -> Path:
    directory.mkdir(parents=True, exist_ok=True)
    nupkg = directory / f'{pkg_id}.{version}.nupkg'
    dep_xml = ''
    if deps:
        items = ''.join(f'<dependency id="{dep_id}" version="{dep_ver}" />' for dep_id, dep_ver in deps.items())
        dep_xml = f'<dependencies><group targetFramework="net10.0">{items}</group></dependencies>'
    nuspec = (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        '<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">\n'
        '  <metadata>\n'
        f'    <id>{pkg_id}</id>\n'
        f'    <version>{nuspec_version or version}</version>\n'
        f'    {dep_xml}\n'
        '  </metadata>\n'
        '</package>\n'
    )
    with zipfile.ZipFile(nupkg, 'w') as zf:
        zf.writestr(f'{pkg_id}.nuspec', nuspec)
    return nupkg


def build_valid_repo(root: Path, version: str = VERSION) -> None:
    """Populate a minimal, complete synthetic repository that passes all 6 checks."""
    public_names = [f'MeowChan-{version}-{suffix}' for suffix in ASSET_SUFFIXES]
    tag = f'v{version}'
    base_dl = f'https://github.com/grassmann-it/MeowChan/releases/download/{tag}'

    # scripts/assemble-video-sources.py (self-contained public_names provider for isolation)
    write_text(
        root / 'scripts' / 'assemble-video-sources.py',
        'def public_names(version):\n'
        '    prefix = f"MeowChan-{version}-"\n'
        '    return [prefix + s for s in (\n'
        + ''.join(f'        "{s}",\n' for s in ASSET_SUFFIXES)
        + '    )]\n',
    )

    # .github/workflows/upload-verified-release.yml
    labels_entries = ', '.join(f"'{s}': 'Label {s}'" for s in ASSET_SUFFIXES)
    write_text(
        root / '.github' / 'workflows' / 'upload-verified-release.yml',
        'name: Upload verified release assets\n'
        'jobs:\n'
        '  upload:\n'
        '    steps:\n'
        '      - run: |\n'
        '          names = sources.public_names(version) + ["SHA256SUMS"]\n'
        f'          LABELS = {{{labels_entries}}}\n',
    )

    # Directory.Build.props & shipped project files
    write_text(
        root / 'Directory.Build.props',
        f'<Project>\n  <PropertyGroup>\n    <Version>{version}</Version>\n  </PropertyGroup>\n</Project>\n',
    )
    write_text(
        root / 'MeowChan.csproj',
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        '  <ItemGroup>\n'
        '    <EmbeddedResource Include="CHANGELOG.md" LogicalName="MeowChan.CHANGELOG.md" />\n'
        '  </ItemGroup>\n'
        '</Project>\n',
    )
    for rel, pkg_id in (
        ('libmeowchan/libmeowchan.csproj', 'libmeowchan'),
        ('MeowChan.PluginSdk/MeowChan.PluginSdk.csproj', 'MeowChan.PluginSdk'),
        ('MeowChan.PluginHost/MeowChan.PluginHost.csproj', 'MeowChan.PluginHost'),
        ('MeowChan.PluginWorker/MeowChan.PluginWorker.csproj', None),
        ('MeowChan.PluginCompiler/MeowChan.PluginCompiler.csproj', None),
        ('plugins/Official/FourChan/MeowChan.Plugin.FourChan.csproj', None),
        ('plugins/Examples/Endchan/MeowChan.Plugin.Endchan.csproj', None),
    ):
        pkg_tag = f'    <PackageId>{pkg_id}</PackageId>\n' if pkg_id else ''
        write_text(
            root / rel,
            f'<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n{pkg_tag}  </PropertyGroup>\n</Project>\n',
        )

    # Intentional non-release exceptions (must NOT trigger failures)
    write_text(
        root / 'app.manifest',
        '<assembly manifestVersion="1.0"><assemblyIdentity version="1.0.0.0" name="MeowChan.Desktop"/></assembly>\n',
    )
    write_text(
        root / 'packaging' / 'homebrew' / 'Formula' / 'meowchan.rb',
        'class Meowchan < Formula\n  version "0.9.0-preview.3"\nend\n',
    )
    write_text(
        root / 'samples' / 'MeowChan.PluginSdk.Legacy102Probe' / 'LegacyPlugin' / 'LegacyPlugin.csproj',
        '<Project><PropertyGroup><Version>1.0.2</Version></PropertyGroup></Project>\n',
    )

    # In-code version contracts
    write_text(
        root / 'MeowChan.PluginSdk' / 'SdkContract.cs',
        f'namespace MeowChan.PluginSdk;\npublic static class SdkContract {{ public const string Version = "{version}"; }}\n',
    )
    write_text(
        root / 'MeowChan.PluginSdk' / 'PublicAPI.Shipped.txt',
        f'const MeowChan.PluginSdk.SdkContract.Version = "{version}" -> string!\n',
    )
    write_text(
        root / 'libmeowchan' / 'Persistence' / 'ProfileManifest.cs',
        f'internal sealed record ProfileManifest {{ private const string Current = "{version}"; }}\n',
    )
    write_text(
        root / 'libmeowchan' / 'Persistence' / 'ProfileUpgrade.cs',
        f'internal static class ProfileUpgrade {{ private const string GenerationSuffix = ".{version}"; }}\n',
    )

    # Marketplace index & public plugin inventory & supporting docs
    write_text(
        root / 'docs' / 'marketplace' / 'index.json',
        json.dumps(
            {
                'schemaVersion': 1,
                'entries': [
                    {'id': 'meowchan.tagger.joytag', 'minAppVersion': version, 'minSdkVersion': '1.1.0'},
                ],
            },
            indent=2,
        )
        + '\n',
    )
    write_text(
        root / 'docs' / 'releases' / 'public-plugin-inventory.md',
        f'# Public desktop plugin inventory\n\nThe MeowChan {version} build uses an explicit allowlist.\n',
    )
    write_text(root / 'docs' / 'native-video-archive.md', '# Video sources archive\n\nAll sizes are in MiB and GiB.\n')
    write_text(root / 'docs' / 'Help.md', '# Help\n\n## Upgrading and backups\n\nLimit: 256 MiB and 64 KiB.\n')
    write_text(root / 'docs' / 'Downloader.md', '# Downloader\n\nDefault speed limit: 1 MiB/s.\n')

    # Localization catalogs (with dotted resource key 'rules.megabytes' to test no false positive)
    write_text(
        root / 'Desktop' / 'Localization' / 'RulesCatalog.cs',
        'namespace MeowChan.Desktop.Localization;\n'
        'internal static class RulesCatalog {\n'
        '    // Historical note: 10 MB became 10 MiB\n'
        '    internal static readonly (string, string, string)[] Entries = [\n'
        '        ("rules.megabytes", "Limit in MiB", "Grenze in MiB"),\n'
        '        ("rules.size", "{0} KiB / {1} GiB", "{0} KiB / {1} GiB"),\n'
        '    ];\n'
        '}\n',
    )
    write_text(
        root / 'Desktop' / 'Localization' / 'Packs' / 'fr.json',
        json.dumps({'code': 'fr', 'strings': {'rules.megabytes': 'Limite en Mio', 'rules.size': '{0} MiB'}}, indent=2) + '\n',
    )

    # Release runbook
    runbook_rows = '\n'.join(f'| Asset | `{name}` |' for name in public_names + ['SHA256SUMS'])
    write_text(
        root / 'docs' / 'releases' / f'release-runbook-{version}.md',
        f'# MeowChan {version} veröffentlichen\n\n| Plattform | Assets |\n| --- | --- |\n{runbook_rows}\n',
    )

    # Public bilingual release notes (Downloads first, all 11 assets, IEC units only, no placeholders)
    rn_rows = '\n'.join(f'| Package {i} | [{name}]({base_dl}/{name}) |' for i, name in enumerate(public_names + ['SHA256SUMS'], 1))
    write_text(
        root / 'docs' / 'releases' / f'v{version}.md',
        f'# MeowChan {version}\n\n'
        '## Downloads\n\n'
        '| Platform / package | Download |\n'
        '| --- | --- |\n'
        f'{rn_rows}\n\n'
        f'See [video sources guide](https://github.com/grassmann-it/MeowChan/blob/{tag}/docs/native-video-archive.md).\n\n'
        '## English\n\n'
        '### Performance\n\n'
        'Compared against `1.2.0-alpha1` / P52: idle memory is 947 MiB RSS (+ 220 MiB plugin worker) and 188 MiB/min disk reads.\n'
        'Preview limit defaults to 80 MP and peak memory reached 2.1 GiB under burst load.\n\n'
        '## Deutsch\n\n'
        '### Performance\n\n'
        'Verglichen mit `1.2.0-alpha1` / P52: Leerlauf 947 MiB RSS (+ 220 MiB Plugin-Worker) und 188 MiB/min Lesezugriffe.\n',
    )

    # CHANGELOG.md (topmost 1.2.0 section + historical 1.1.0 section with legacy "10 MB" prose)
    write_text(
        root / 'CHANGELOG.md',
        '# Changelog\n\n'
        f'## {version}\n\n'
        '- Save verification receipts in the work journal (default 72 hours).\n'
        '- Limit disk caches in KiB, MiB and GiB.\n'
        f'- See the [{version} release notes](docs/releases/v{version}.md).\n\n'
        '## 1.1.0\n\n'
        '- Historical migration: a legacy "10 MB" rule displays as 9.537 MiB.\n',
    )

    # Local README image assets (logo light/dark, video poster, feature GIF)
    for rel_img, payload in (
        ('Assets/meowchan.png', b'\x89PNG\r\n\x1a\nfake-logo-light'),
        ('Assets/meowchan-dark.png', b'\x89PNG\r\n\x1a\nfake-logo-dark'),
        (f'Assets/screenshots/{version}/video-poster.png', b'\x89PNG\r\n\x1a\nfake-poster'),
        (f'Assets/screenshots/{version}/gifs/meowchan-sidebar-autohide.gif', b'GIF89afake-gif'),
    ):
        img_path = root / rel_img
        img_path.parent.mkdir(parents=True, exist_ok=True)
        img_path.write_bytes(payload)

    # README.md with 2-column hero header (logo + 2 badges + video poster), ## Downloads (5 primary packages + SHA256SUMS), and GIF grid
    write_text(
        root / 'README.md',
        '<table>\n'
        '  <tr>\n'
        '    <td width="44%" valign="middle">\n'
        '      <picture>\n'
        '        <source media="(prefers-color-scheme: dark)" srcset="Assets/meowchan-dark.png">\n'
        '        <img src="Assets/meowchan.png" alt="MeowChan cat logo" width="88">\n'
        '      </picture>\n'
        '      <h1>MeowChan</h1>\n'
        '      <p>Desktop app for watching imageboard threads, boards, and Booru searches.</p>\n'
        f'      <p><strong>{version}</strong> · Windows · macOS · Linux</p>\n'
        '      <p><a href="https://github.com/grassmann-it/MeowChan/releases/latest"><strong>⬇ Download latest release →</strong></a></p>\n'
        '      <p>\n'
        '        <a href="https://github.com/grassmann-it/MeowChan/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/grassmann-it/MeowChan?style=flat&amp;label=release&amp;color=0a7bbb" height="18"></a>\n'
        '        <a href="https://github.com/grassmann-it/MeowChan/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/grassmann-it/MeowChan/total?style=flat&amp;label=downloads&amp;color=238636" height="18"></a>\n'
        '      </p>\n'
        '    </td>\n'
        '    <td width="56%" align="center" valign="middle">\n'
        f'      <a href="{base_dl}/meowchan-{version}-walkthrough.mp4">\n'
        f'        <img src="Assets/screenshots/{version}/video-poster.png" alt="Watch the MeowChan {version} walkthrough video" width="460">\n'
        '      </a>\n'
        '      <br>\n'
        f'      <a href="{base_dl}/meowchan-{version}-walkthrough.mp4"><strong>▶ Walkthrough (1:49)</strong></a>\n'
        '      ·\n'
        f'      <a href="{base_dl}/meowchan-{version}-teaser.mp4">Teaser (1:15)</a>\n'
        '    </td>\n'
        '  </tr>\n'
        '</table>\n\n'
        '## Downloads\n\n'
        f'[**Latest release →**](https://github.com/grassmann-it/MeowChan/releases/latest) · '
        f'[v{version} packages & Linux archives](https://github.com/grassmann-it/MeowChan/releases/tag/{tag}) · '
        f'[SHA256SUMS]({base_dl}/SHA256SUMS) · [Release notes](docs/releases/v{version}.md) · '
        f'[User guide](docs/Help.md) · [Performance](docs/releases/v{version}.md#performance) · '
        '[Changes](CHANGELOG.md#120) · [Upgrading](docs/Help.md#upgrading-and-backups)\n\n'
        f'| Platform | Download ({version}) |\n'
        '| --- | --- |\n'
        f'| Windows | [x64 ZIP]({base_dl}/MeowChan-{version}-win-x64.zip) |\n'
        f'| macOS | [Apple Silicon DMG]({base_dl}/MeowChan-{version}-osx-arm64.dmg) · [Intel DMG]({base_dl}/MeowChan-{version}-osx-x64.dmg) |\n'
        f'| Linux | [x64 AppImage]({base_dl}/MeowChan-{version}-linux-x64.AppImage) · [ARM64 AppImage]({base_dl}/MeowChan-{version}-linux-arm64.AppImage) · [All archives](https://github.com/grassmann-it/MeowChan/releases/tag/{tag}) |\n\n'
        '## Features at a glance\n\n'
        '<table>\n'
        '  <tr>\n'
        '    <td align="center" width="33%">\n'
        f'      <a href="Assets/screenshots/{version}/gifs/meowchan-sidebar-autohide.gif"><img src="Assets/screenshots/{version}/gifs/meowchan-sidebar-autohide.gif" alt="Animated: Media sidebar overlay." width="280"></a><br>\n'
        '      <sub><strong>Auto-hide media stage</strong><br>Translucent controls fade out when idle</sub>\n'
        '    </td>\n'
        '  </tr>\n'
        '</table>\n',
    )


def run_check(root: Path, *extra_args: str, json_output: bool = True, script: Path = CHECK_SCRIPT) -> tuple[subprocess.CompletedProcess[str], dict | None]:
    cmd = ['bash', str(script), '--root', str(root), *extra_args]
    if json_output:
        cmd.append('--json')
    proc = subprocess.run(cmd, capture_output=True, text=True, check=False)
    data = json.loads(proc.stdout) if json_output and proc.stdout.strip() else None
    return proc, data


def check_by_name(payload: dict, name: str) -> dict:
    return next(c for c in payload['checks'] if c['name'] == name)


class ReleaseCheckTests(unittest.TestCase):
    def test_valid_synthetic_repo_passes_all_six_checks_json_and_text(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)

            proc, data = run_check(root)
            self.assertEqual(0, proc.returncode, proc.stdout + proc.stderr)
            self.assertEqual('meowchan.release-check.v1', data['schema'])
            self.assertTrue(data['passed'])
            self.assertEqual(
                ['asset-names', 'readme-badges', 'release-notes', 'binary-units', 'versions', 'changelog'],
                [c['name'] for c in data['checks']],
            )
            for check in data['checks']:
                self.assertTrue(check['passed'], f'{check["name"]}: {check["errors"]}')

            text_proc, _ = run_check(root, json_output=False)
            self.assertEqual(0, text_proc.returncode, text_proc.stdout + text_proc.stderr)
            self.assertIn('Summary: PASSED (6/6 checks passed, 0 error(s))', text_proc.stdout)

    # ---- 1. asset-names ----

    def test_asset_names_rejects_legacy_numeric_prefix_and_missing_assets(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            rn = root / 'docs' / 'releases' / 'v1.2.0.md'
            text = rn.read_text(encoding='utf-8')
            text = text.replace('MeowChan-1.2.0-win-x64.zip', '01-MeowChan-1.2.0-win-x64.zip')
            text = text.replace('MeowChan-1.2.0-current-video-sources.7z', 'MeowChan-1.2.0-video-sources.tar.gz')
            rn.write_text(text, encoding='utf-8')

            proc, data = run_check(root, '--check', 'asset-names')
            self.assertEqual(1, proc.returncode)
            c = check_by_name(data, 'asset-names')
            self.assertFalse(c['passed'])
            joined = '\n'.join(c['errors'])
            self.assertIn('legacy numeric prefix', joined)
            self.assertIn('MeowChan-1.2.0-current-video-sources.7z', joined)
            self.assertIn('MeowChan-1.2.0-win-x64.zip', joined)

    def test_asset_names_reads_public_names_dynamically(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            # Mutate the fixture's public_names() to add a hypothetical 11th archive
            sources = root / 'scripts' / 'assemble-video-sources.py'
            sources.write_text(
                sources.read_text(encoding='utf-8').replace(
                    '"current-video-sources.7z",',
                    '"current-video-sources.7z",\n        "freebsd-x64.tar.gz",',
                ),
                encoding='utf-8',
            )
            proc, data = run_check(root, '--check', 'asset-names')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'asset-names')['errors'])
            self.assertIn('MeowChan-1.2.0-freebsd-x64.tar.gz', joined)

    def test_asset_names_detects_mismatched_label_and_fork_url_and_workflow_labels(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            rn = root / 'docs' / 'releases' / 'v1.2.0.md'
            rn.write_text(
                rn.read_text(encoding='utf-8').replace(
                    '[MeowChan-1.2.0-osx-x64.dmg](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg)',
                    '[03-MeowChan-1.2.0-osx-x64.dmg](https://github.com/some-fork/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg)',
                ),
                encoding='utf-8',
            )
            wf = root / '.github' / 'workflows' / 'upload-verified-release.yml'
            wf.write_text(wf.read_text(encoding='utf-8').replace("'win-x64.zip': 'Label win-x64.zip', ", ''), encoding='utf-8')

            proc, data = run_check(root, '--check', 'asset-names')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'asset-names')['errors'])
            self.assertIn('some-fork/MeowChan', joined)
            self.assertIn('does not match download filename', joined)
            self.assertIn('LABELS missing suffixes', joined)

    def test_asset_names_staged_and_candidate_dirs(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            staged = root / 'staged'
            staged.mkdir()
            sums_lines = []
            for suffix in ASSET_SUFFIXES:
                name = f'MeowChan-{VERSION}-{suffix}'
                payload = f'payload-{name}\n'.encode('utf-8')
                (staged / name).write_bytes(payload)
                sums_lines.append(f'{sha256_bytes(payload)}  {name}\n')
            (staged / 'SHA256SUMS').write_text(''.join(sorted(sums_lines, key=lambda l: l.split('  ')[1])), encoding='utf-8')

            proc, data = run_check(root, '--check', 'asset-names', '--staged-dir', str(staged))
            self.assertEqual(0, proc.returncode, proc.stdout)
            self.assertTrue(check_by_name(data, 'asset-names')['passed'])

            # Corrupt one staged file: fails with hash verification, passes with --no-verify-hashes
            (staged / f'MeowChan-{VERSION}-win-x64.zip').write_bytes(b'tampered')
            proc_bad, data_bad = run_check(root, '--check', 'asset-names', '--staged-dir', str(staged))
            self.assertEqual(1, proc_bad.returncode)
            self.assertIn('SHA-256 mismatch', '\n'.join(check_by_name(data_bad, 'asset-names')['errors']))

            proc_skip, _ = run_check(root, '--check', 'asset-names', '--staged-dir', str(staged), '--no-verify-hashes')
            self.assertEqual(0, proc_skip.returncode)

            # Extra unexpected file in staged-dir must fail even with --no-verify-hashes
            (staged / '01-MeowChan-1.2.0-win-x64.zip').write_bytes(b'extra')
            proc_extra, data_extra = run_check(root, '--check', 'asset-names', '--staged-dir', str(staged), '--no-verify-hashes')
            self.assertEqual(1, proc_extra.returncode)
            self.assertIn('unexpected extra files', '\n'.join(check_by_name(data_extra, 'asset-names')['errors']))

            # Build valid candidate directory with desktop assets + 3 NuGet packages + inventory + SHA256SUMS
            cand = root / 'candidate'
            cand.mkdir()
            rows = []
            cand_sums = {}
            for suffix in ASSET_SUFFIXES:
                name = f'MeowChan-{VERSION}-{suffix}'
                payload = f'cand-{name}\n'.encode('utf-8')
                (cand / name).write_bytes(payload)
                digest = sha256_bytes(payload)
                cand_sums[name] = digest
                rows.append({'file': name, 'bytes': len(payload), 'sha256': digest})
            for pkg_id in PACKAGE_IDS:
                deps = {'libmeowchan': VERSION, 'MeowChan.PluginSdk': VERSION} if pkg_id == 'MeowChan.PluginHost' else None
                pkg_path = make_nupkg(cand, pkg_id, VERSION, deps=deps)
                payload = pkg_path.read_bytes()
                digest = sha256_bytes(payload)
                cand_sums[pkg_path.name] = digest
                rows.append({'file': pkg_path.name, 'bytes': len(payload), 'sha256': digest})
            cvs = next(r for r in rows if r['file'] == f'MeowChan-{VERSION}-current-video-sources.7z')
            inv_bytes = (
                json.dumps(
                    {
                        'schema': 'meowchan.stable-candidate.v1',
                        'channel': 'stable',
                        'version': VERSION,
                        'assets': rows,
                        'current_video_sources': cvs,
                    },
                    indent=2,
                )
                + '\n'
            ).encode('utf-8')
            (cand / 'candidate-inventory.json').write_bytes(inv_bytes)
            cand_sums['candidate-inventory.json'] = sha256_bytes(inv_bytes)
            (cand / 'SHA256SUMS').write_text(
                ''.join(f'{cand_sums[k]}  {k}\n' for k in sorted(cand_sums)),
                encoding='utf-8',
            )

            proc_cand, data_cand = run_check(root, '--check', 'asset-names', '--check', 'versions', '--candidate-dir', str(cand))
            self.assertEqual(0, proc_cand.returncode, proc_cand.stdout)
            self.assertTrue(data_cand['passed'])

    def test_asset_names_rejects_runbook_drift_and_staged_symlink(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            rb = root / 'docs' / 'releases' / 'release-runbook-1.2.0.md'
            rb.write_text(
                rb.read_text(encoding='utf-8').replace('`MeowChan-1.2.0-win-x64.zip`', '`01-MeowChan-1.2.0-win-x64.zip`'),
                encoding='utf-8',
            )
            staged = root / 'staged'
            staged.mkdir()
            target = root / 'outside.bin'
            target.write_bytes(b'data')
            (staged / f'MeowChan-{VERSION}-win-x64.zip').symlink_to(target)

            proc, data = run_check(root, '--check', 'asset-names', '--staged-dir', str(staged))
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'asset-names')['errors'])
            self.assertIn('legacy numeric prefix in runbook', joined)
            self.assertIn('public asset table is missing', joined)
            self.assertIn('non-regular or symlink entry', joined)

    def test_asset_names_allows_release_media_assets_without_weakening_packages_or_sha256sums(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            readme = root / 'README.md'
            original = readme.read_text(encoding='utf-8')

            # Allowed media assets pass without appearing in SHA256SUMS
            proc_ok, data_ok = run_check(root, '--check', 'asset-names')
            self.assertEqual(0, proc_ok.returncode, proc_ok.stdout)
            self.assertTrue(check_by_name(data_ok, 'asset-names')['passed'])

            # Unknown media asset or stale version media asset must fail
            readme.write_text(
                original.replace('meowchan-1.2.0-teaser.mp4', 'meowchan-1.2.0-unlisted.mp4'),
                encoding='utf-8',
            )
            proc_unknown, data_unknown = run_check(root, '--check', 'asset-names')
            self.assertEqual(1, proc_unknown.returncode)
            self.assertIn(
                "asset 'meowchan-1.2.0-unlisted.mp4' is not in public_names('1.2.0') + SHA256SUMS or allowed media assets",
                '\n'.join(check_by_name(data_unknown, 'asset-names')['errors']),
            )

            # Dropping one of the 5 primary packages in README must fail in both asset-names and readme-badges
            readme.write_text(
                original.replace(
                    ' · [ARM64 AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage)',
                    '',
                ),
                encoding='utf-8',
            )
            proc_missing, data_missing = run_check(root, '--check', 'asset-names', '--check', 'readme-badges')
            self.assertEqual(1, proc_missing.returncode)
            self.assertIn(
                'MeowChan-1.2.0-linux-arm64.AppImage',
                '\n'.join(check_by_name(data_missing, 'asset-names')['errors']),
            )
            self.assertIn(
                'MeowChan-1.2.0-linux-arm64.AppImage',
                '\n'.join(check_by_name(data_missing, 'readme-badges')['errors']),
            )

            # Media assets are NOT part of staged-dir / SHA256SUMS contract
            readme.write_text(original, encoding='utf-8')
            staged = root / 'staged'
            staged.mkdir()
            sums_lines = []
            for suffix in ASSET_SUFFIXES:
                name = f'MeowChan-{VERSION}-{suffix}'
                payload = f'payload-{name}\n'.encode('utf-8')
                (staged / name).write_bytes(payload)
                sums_lines.append(f'{sha256_bytes(payload)}  {name}\n')
            (staged / 'SHA256SUMS').write_text(''.join(sorted(sums_lines, key=lambda l: l.split('  ')[1])), encoding='utf-8')
            (staged / f'meowchan-{VERSION}-walkthrough.mp4').write_bytes(b'video')
            proc_staged, data_staged = run_check(root, '--check', 'asset-names', '--staged-dir', str(staged))
            self.assertEqual(1, proc_staged.returncode)
            self.assertIn('unexpected extra files: meowchan-1.2.0-walkthrough.mp4', '\n'.join(check_by_name(data_staged, 'asset-names')['errors']))

    # ---- 2. readme-badges ----

    def test_readme_badges_rejects_wrong_repo_stale_version_missing_alt_and_missing_platform(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            readme = root / 'README.md'
            text = readme.read_text(encoding='utf-8')
            text = text.replace(
                'alt="Latest release" src="https://img.shields.io/github/v/release/grassmann-it/MeowChan?style=flat&amp;label=release&amp;color=0a7bbb"',
                'alt="" src="https://img.shields.io/github/v/release/other-org/MeowChan/v1.1.3?style=flat"',
            )
            text = text.replace(
                ' · [ARM64 AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage)',
                '',
            )
            readme.write_text(text, encoding='utf-8')

            proc, data = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'readme-badges')['errors'])
            self.assertIn('project badge is missing alt text', joined)
            self.assertIn('does not target grassmann-it/MeowChan', joined)
            self.assertIn("hardcodes stale version '1.1.3'", joined)
            self.assertIn('missing v1.2.0 package download links for: MeowChan-1.2.0-linux-arm64.AppImage', joined)

    def test_readme_badges_catches_b2_numeric_prefix_and_swapped_platform(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            readme = root / 'README.md'
            text = readme.read_text(encoding='utf-8')
            # Reproduce B2 (01- prefix on Windows link) and swap Apple Silicon -> osx-x64.dmg in Downloads table
            text = text.replace(
                'releases/download/v1.2.0/MeowChan-1.2.0-win-x64.zip)',
                'releases/download/v1.2.0/01-MeowChan-1.2.0-win-x64.zip)',
            )
            text = text.replace(
                '[Apple Silicon DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-arm64.dmg)',
                '[Apple Silicon DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg)',
            )
            readme.write_text(text, encoding='utf-8')

            proc, data = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'readme-badges')['errors'])
            self.assertIn('legacy numeric prefix', joined)
            self.assertIn('does not match target asset', joined)
            self.assertIn('duplicate primary package download link', joined)

    def test_readme_badges_supports_markdown_syntax_and_catches_broken_anchor_and_stale_release_notes(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            readme = root / 'README.md'
            # Convert HTML video poster to Markdown linked-image syntax -> should still pass without HTTPS on poster src
            text = readme.read_text(encoding='utf-8').replace(
                '      <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/meowchan-1.2.0-walkthrough.mp4">\n'
                '        <img src="Assets/screenshots/1.2.0/video-poster.png" alt="Watch the MeowChan 1.2.0 walkthrough video" width="460">\n'
                '      </a>',
                '[![Watch the MeowChan 1.2.0 walkthrough video](Assets/screenshots/1.2.0/video-poster.png)]'
                '(https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/meowchan-1.2.0-walkthrough.mp4)',
            )
            readme.write_text(text, encoding='utf-8')
            proc_ok, _ = run_check(root, '--check', 'readme-badges')
            self.assertEqual(0, proc_ok.returncode, proc_ok.stdout)

            # Now break Release notes target and CHANGELOG heading anchor
            readme.write_text(
                text.replace('[Release notes](docs/releases/v1.2.0.md)', '[Release notes](CHANGELOG.md#120)'),
                encoding='utf-8',
            )
            cl = root / 'CHANGELOG.md'
            cl.write_text(cl.read_text(encoding='utf-8').replace('## 1.2.0', '## 1.2.0 — 2026-12-05'), encoding='utf-8')

            proc_bad, data_bad = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc_bad.returncode)
            joined = '\n'.join(check_by_name(data_bad, 'readme-badges')['errors'])
            self.assertIn("Release notes link points to 'CHANGELOG.md#120'", joined)
            self.assertIn('broken markdown anchor', joined)

    def test_readme_badges_checks_header_video_sha256sums_poster_existence_and_section_order(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            readme = root / 'README.md'
            original = readme.read_text(encoding='utf-8')

            # 1. Header video poster before ## Downloads is valid
            proc_ok, data_ok = run_check(root, '--check', 'readme-badges')
            self.assertEqual(0, proc_ok.returncode, proc_ok.stdout)
            self.assertTrue(check_by_name(data_ok, 'readme-badges')['passed'])

            # 2. Missing poster image file on disk must fail
            poster_file = root / 'Assets' / 'screenshots' / VERSION / 'video-poster.png'
            poster_file.unlink()
            proc_no_poster, data_no_poster = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc_no_poster.returncode)
            self.assertIn(
                "video poster image does not exist in repo: 'Assets/screenshots/1.2.0/video-poster.png'",
                '\n'.join(check_by_name(data_no_poster, 'readme-badges')['errors']),
            )
            poster_file.write_bytes(b'\x89PNG\r\n\x1a\nfake-poster')

            # 3. Missing SHA256SUMS link in ## Downloads must fail in both asset-names and readme-badges
            readme.write_text(
                original.replace(
                    '[SHA256SUMS](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/SHA256SUMS) · ',
                    '',
                ),
                encoding='utf-8',
            )
            proc_no_sha, data_no_sha = run_check(root, '--check', 'asset-names', '--check', 'readme-badges')
            self.assertEqual(1, proc_no_sha.returncode)
            self.assertIn('SHA256SUMS', '\n'.join(check_by_name(data_no_sha, 'asset-names')['errors']))
            self.assertIn(
                'missing v1.2.0 SHA256SUMS download link',
                '\n'.join(check_by_name(data_no_sha, 'readme-badges')['errors']),
            )

            # 4. Placing ## Video walkthrough (or any other H2) before ## Downloads must fail
            head, sep_dl, rest = original.partition('## Downloads\n')
            with_video_h2_first = head + '## Video walkthrough\n\nWatch above.\n\n' + sep_dl + rest
            readme.write_text(with_video_h2_first, encoding='utf-8')
            proc_vid_order, data_vid_order = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc_vid_order.returncode)
            self.assertIn(
                'must appear before "## Video walkthrough"',
                '\n'.join(check_by_name(data_vid_order, 'readme-badges')['errors']),
            )

            dl_body, sep_feat, feat_body = rest.partition('## Features at a glance\n')
            with_feat_first = head + sep_feat + feat_body + '\n' + sep_dl + dl_body
            readme.write_text(with_feat_first, encoding='utf-8')
            proc_feat_order, data_feat_order = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc_feat_order.returncode)
            self.assertIn(
                'must be the first H2 section',
                '\n'.join(check_by_name(data_feat_order, 'readme-badges')['errors']),
            )

            # 5. Missing local image (<source srcset> or GIF <img>) must fail
            readme.write_text(original, encoding='utf-8')
            (root / 'Assets' / 'meowchan-dark.png').unlink()
            (root / 'Assets' / 'screenshots' / VERSION / 'gifs' / 'meowchan-sidebar-autohide.gif').unlink()
            proc_missing_img, data_missing_img = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc_missing_img.returncode)
            joined_img = '\n'.join(check_by_name(data_missing_img, 'readme-badges')['errors'])
            self.assertIn("local image path does not exist in repo: 'Assets/meowchan-dark.png'", joined_img)
            self.assertIn(
                "local image path does not exist in repo: 'Assets/screenshots/1.2.0/gifs/meowchan-sidebar-autohide.gif'",
                joined_img,
            )
            (root / 'Assets' / 'meowchan-dark.png').write_bytes(b'\x89PNG\r\n\x1a\nfake-logo-dark')
            (root / 'Assets' / 'screenshots' / VERSION / 'gifs' / 'meowchan-sidebar-autohide.gif').write_bytes(b'GIF89afake-gif')

            # 7. Placing video poster inside ## Downloads must fail
            poster_block = (
                '<a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/meowchan-1.2.0-walkthrough.mp4">\n'
                '  <img src="Assets/screenshots/1.2.0/video-poster.png" alt="Watch video" width="460">\n'
                '</a>\n'
            )
            in_downloads = head + sep_dl + poster_block + rest
            readme.write_text(in_downloads, encoding='utf-8')
            proc_in_dl, data_in_dl = run_check(root, '--check', 'readme-badges')
            self.assertEqual(1, proc_in_dl.returncode)
            self.assertIn(
                'video poster must appear in the README header',
                '\n'.join(check_by_name(data_in_dl, 'readme-badges')['errors']),
            )

            # 8. Stale Download (1.1.3) header and insecure HTTP poster src must fail
            readme.write_text(
                original.replace('Download (1.2.0)', 'Download (1.1.3)').replace(
                    'src="Assets/screenshots/1.2.0/video-poster.png"',
                    'src="http://example.invalid/poster.png"',
                ),
                encoding='utf-8',
            )
            proc_stale, data_stale = run_check(root, '--check', 'asset-names', '--check', 'readme-badges')
            self.assertEqual(1, proc_stale.returncode)
            self.assertIn("references version '1.1.3'", '\n'.join(check_by_name(data_stale, 'asset-names')['errors']))
            joined_rb = '\n'.join(check_by_name(data_stale, 'readme-badges')['errors'])
            self.assertIn("references version '1.1.3'", joined_rb)
            self.assertIn('uses insecure HTTP', joined_rb)

    # ---- 3. release-notes ----

    def test_release_notes_catches_placeholders_comments_alpha_banners_and_section_order(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            rn = root / 'docs' / 'releases' / 'v1.2.0.md'
            rn.write_text(
                '# MeowChan 1.2.0\n\n'
                '## English\n\n'
                '*Status: Alpha2 measurement — preliminary figures to be updated after the final release measurement.*\n'
                '- CPU: {{CPU_TRAY}} % (TODO fill final value, <SHA>)\n\n'
                '## Downloads\n\n'
                'See [missing](https://github.com/grassmann-it/MeowChan/blob/v1.1.3/docs/missing.md).\n\n'
                '## Deutsch\n\n'
                '*Stand: Alpha2-Messung — vorläufige Werte, die nach der finalen Release-Messung aktualisiert werden.*\n'
                '<!-- EDITOR NOTES: delete this block before publishing. -->\n',
                encoding='utf-8',
            )

            proc, data = run_check(root, '--check', 'release-notes')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'release-notes')['errors'])
            self.assertIn('requires "## Downloads" first', joined)
            self.assertIn('alpha status banner', joined)
            self.assertIn('preliminary measurement notice', joined)
            self.assertIn('mustache placeholder', joined)
            self.assertIn('unfinished marker word', joined)
            self.assertIn('angle-bracket placeholder', joined)
            self.assertIn('HTML comment / editor block', joined)
            self.assertIn('editor notes marker', joined)
            self.assertIn('blob link targets v1.1.3', joined)
            self.assertIn('blob link target does not exist', joined)

    def test_release_notes_override_path_option(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            external = root / 'external-body.md'
            external.write_text((root / 'docs' / 'releases' / 'v1.2.0.md').read_text(encoding='utf-8'), encoding='utf-8')
            (root / 'docs' / 'releases' / 'v1.2.0.md').unlink()

            proc, data = run_check(root, '--release-notes', str(external))
            self.assertEqual(0, proc.returncode, proc.stdout)
            self.assertTrue(data['passed'])

    def test_release_notes_rejects_wrong_h1_missing_deutsch_and_german_placeholders(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            rn = root / 'docs' / 'releases' / 'v1.2.0.md'
            rn.write_text(
                '# MeowChan 1.1.3\n\n'
                '## Downloads\n\n'
                'Table.\n\n'
                '## English\n\n'
                '- Value: ??? MiB [PLATZHALTER] (planned) DO NOT PUBLISH\n',
                encoding='utf-8',
            )
            proc, data = run_check(root, '--check', 'release-notes')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'release-notes')['errors'])
            self.assertIn('does not start with "# MeowChan 1.2.0"', joined)
            self.assertIn('missing required "## Deutsch" section', joined)
            self.assertIn('question-mark placeholder', joined)
            self.assertIn('bracketed placeholder', joined)
            self.assertIn('draft/planned tag', joined)
            self.assertIn('do-not-publish marker', joined)

    # ---- 4. binary-units ----

    def test_binary_units_rejects_decimal_units_across_docs_changelog_and_localization(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)

            # Inject decimal units in release notes, 1.2.0 changelog, JSON pack, and C# display text
            rn = root / 'docs' / 'releases' / 'v1.2.0.md'
            rn.write_text(rn.read_text(encoding='utf-8') + '\nMemory: 1.5 GB, speed 12 MB/s, cache 512kB, extra 20MB.\n', encoding='utf-8')

            cl = root / 'CHANGELOG.md'
            cl.write_text(cl.read_text(encoding='utf-8').replace('KiB, MiB and GiB', 'KB and megabytes'), encoding='utf-8')

            pack = root / 'Desktop' / 'Localization' / 'Packs' / 'fr.json'
            pack.write_text(json.dumps({'code': 'fr', 'strings': {'limit': 'Limite 100 MB'}}), encoding='utf-8')

            loc_cs = root / 'Desktop' / 'Localization' / 'RulesCatalog.cs'
            loc_cs.write_text(
                loc_cs.read_text(encoding='utf-8').replace('"Limit in MiB"', '"Limit in MB"'),
                encoding='utf-8',
            )

            proc, data = run_check(root, '--check', 'binary-units')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'binary-units')['errors'])
            self.assertIn("decimal unit 'GB'", joined)
            self.assertIn("decimal unit 'MB/s'", joined)
            self.assertIn("decimal unit 'kB'", joined)
            self.assertIn("decimal unit 'MB'", joined)
            self.assertIn("decimal unit 'KB'", joined)
            self.assertIn("decimal unit 'megabytes'", joined)
            self.assertIn('Desktop/Localization/Packs/fr.json[limit]', joined)
            self.assertIn('Desktop/Localization/RulesCatalog.cs', joined)
            # Historical 1.1.0 changelog section ("10 MB") must NOT be flagged
            self.assertNotIn('9.537', joined)

    def test_binary_units_ignores_urls_containing_mb_or_gb(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            rn = root / 'docs' / 'releases' / 'v1.2.0.md'
            rn.write_text(
                rn.read_text(encoding='utf-8') + '\nReference: https://example.invalid/files/10MB/test-GB.png\n',
                encoding='utf-8',
            )
            proc, data = run_check(root, '--check', 'binary-units')
            self.assertEqual(0, proc.returncode, proc.stdout)
            self.assertTrue(check_by_name(data, 'binary-units')['passed'])

    # ---- 5. versions ----

    def test_versions_detects_mismatches_in_props_csproj_sdk_profile_marketplace_and_nupkgs(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)

            # Mutate multiple version locations
            (root / 'Directory.Build.props').write_text(
                '<Project><PropertyGroup><Version>1.1.3</Version></PropertyGroup></Project>\n',
                encoding='utf-8',
            )
            (root / 'plugins' / 'Official' / 'FourChan' / 'MeowChan.Plugin.FourChan.csproj').write_text(
                '<Project><PropertyGroup><Version>1.1.3</Version><VersionSuffix>beta.1</VersionSuffix></PropertyGroup></Project>\n',
                encoding='utf-8',
            )
            write_text(
                root / 'plugins' / 'Directory.Build.props',
                '<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>\n',
            )
            (root / 'MeowChan.PluginSdk' / 'SdkContract.cs').write_text(
                'public static class SdkContract { public const string Version = "1.1.0"; }\n',
                encoding='utf-8',
            )
            (root / 'libmeowchan' / 'Persistence' / 'ProfileManifest.cs').write_text(
                'internal sealed record ProfileManifest { private const string Current = "1.1.3"; }\n',
                encoding='utf-8',
            )
            (root / 'docs' / 'marketplace' / 'index.json').write_text(
                json.dumps({'schemaVersion': 1, 'entries': [{'id': 'future', 'minAppVersion': '2.0.0'}]}),
                encoding='utf-8',
            )
            (root / 'docs' / 'releases' / 'public-plugin-inventory.md').write_text(
                'The MeowChan 1.1.3 build uses an explicit allowlist.\n',
                encoding='utf-8',
            )

            pkgs = root / 'packages'
            make_nupkg(pkgs, 'libmeowchan', VERSION, nuspec_version='1.1.3')
            make_nupkg(pkgs, 'MeowChan.PluginSdk', VERSION)
            make_nupkg(pkgs, 'MeowChan.PluginHost', VERSION, deps={'libmeowchan': '1.1.3', 'MeowChan.PluginSdk': VERSION})

            proc, data = run_check(root, '--check', 'versions', '--packages-dir', str(pkgs))
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'versions')['errors'])
            self.assertIn('Directory.Build.props', joined)
            self.assertIn('MeowChan.Plugin.FourChan.csproj', joined)
            self.assertIn('plugins/Directory.Build.props', joined)
            self.assertIn('SdkContract.cs', joined)
            self.assertIn('ProfileManifest.cs', joined)
            self.assertIn('minAppVersion', joined)
            self.assertIn('public-plugin-inventory.md', joined)
            self.assertIn(".nuspec <version> is '1.1.3'", joined)
            self.assertIn('internal dependency libmeowchan', joined)

    def test_versions_rejects_missing_package_id_and_shipped_api_and_upgrade_suffix(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            (root / 'libmeowchan' / 'libmeowchan.csproj').write_text('<Project><PropertyGroup /></Project>\n', encoding='utf-8')
            (root / 'MeowChan.PluginSdk' / 'PublicAPI.Shipped.txt').write_text(
                'const MeowChan.PluginSdk.SdkContract.Version = "1.1.0" -> string!\n',
                encoding='utf-8',
            )
            (root / 'libmeowchan' / 'Persistence' / 'ProfileUpgrade.cs').write_text(
                'internal static class ProfileUpgrade { private const string GenerationSuffix = ".1.1.3"; }\n',
                encoding='utf-8',
            )

            proc, data = run_check(root, '--check', 'versions')
            self.assertEqual(1, proc.returncode)
            joined = '\n'.join(check_by_name(data, 'versions')['errors'])
            self.assertIn('expected <PackageId>libmeowchan</PackageId>', joined)
            self.assertIn('PublicAPI.Shipped.txt', joined)
            self.assertIn('ProfileUpgrade.cs', joined)

    # ---- 6. changelog ----

    def test_changelog_supports_bracketed_v_heading_and_rejects_misordered_draft_empty_or_unembedded(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)

            # Valid AboutReleaseNotes format: ## [v1.2.0] — 2026-12-05
            cl = root / 'CHANGELOG.md'
            cl.write_text('# Changelog\n\n## [v1.2.0] — 2026-12-05\n\n- Offline notes ready.\n', encoding='utf-8')
            proc_ok, _ = run_check(root, '--check', 'changelog')
            self.assertEqual(0, proc_ok.returncode, proc_ok.stdout)

            # Now introduce Unreleased above 1.2.0, planned marker, duplicate section, placeholder, broken link, missing embed
            cl.write_text(
                '# Changelog\n\n'
                '## Unreleased\n\n- Pending.\n\n'
                '## 1.2.0 (planned)\n\n'
                '- TODO finish entry with {{CPU_TRAY}} and [dead](docs/does-not-exist.md).\n\n'
                '## v1.2.0\n\n- Duplicate.\n',
                encoding='utf-8',
            )
            (root / 'MeowChan.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"></Project>\n', encoding='utf-8')

            proc_bad, data_bad = run_check(root, '--check', 'changelog')
            self.assertEqual(1, proc_bad.returncode)
            joined = '\n'.join(check_by_name(data_bad, 'changelog')['errors'])
            self.assertIn('EmbeddedResource Include="CHANGELOG.md"', joined)
            self.assertIn('duplicate "## 1.2.0" sections', joined)
            self.assertIn('must be the first release section', joined)
            self.assertIn('draft/planned marker', joined)
            self.assertIn('mustache placeholder', joined)
            self.assertIn('broken local link', joined)

    def test_changelog_rejects_empty_and_bulletless_sections(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            cl = root / 'CHANGELOG.md'
            cl.write_text('# Changelog\n\n## 1.2.0\n\n## 1.1.3\n\n- Old.\n', encoding='utf-8')
            proc_empty, data_empty = run_check(root, '--check', 'changelog')
            self.assertEqual(1, proc_empty.returncode)
            self.assertIn('section body is empty', '\n'.join(check_by_name(data_empty, 'changelog')['errors']))

            cl.write_text('# Changelog\n\n## 1.2.0\n\nOnly prose without bullets.\n', encoding='utf-8')
            proc_prose, data_prose = run_check(root, '--check', 'changelog')
            self.assertEqual(1, proc_prose.returncode)
            self.assertIn('at least one "- " bullet item', '\n'.join(check_by_name(data_prose, 'changelog')['errors']))

    # ---- CLI & live repo smoke tests ----

    def test_cli_validation_errors_return_exit_2(self) -> None:
        for argv in (
            ['--version', 'not-a-semver'],
            ['--check', 'unknown-check'],
            ['--root', '/nonexistent/path/meowchan-releasecheck'],
        ):
            proc = subprocess.run(['bash', str(CHECK_SCRIPT), *argv], capture_output=True, text=True, check=False)
            self.assertEqual(2, proc.returncode, f'argv={argv} stderr={proc.stderr}')

    def test_patch_check_keeps_sdk_and_profile_generation_but_binds_appstream(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            build_valid_repo(root)
            for name in ('Directory.Build.props', 'docs/releases/public-plugin-inventory.md'):
                path = root / name
                write_text(path, path.read_text().replace('1.2.0', '1.2.2'))
            write_text(root / 'CHANGELOG.md', '# Changelog\n\n## 1.2.2 – 2026-12-20\n\n- Patch.\n')
            meta = write_text(root / 'packaging/linux/org.meowchan.desktop.metainfo.xml',
                              '<component><releases><release version="1.2.2" date="2026-12-20">'
                              '<url>https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.2</url>'
                              '</release></releases></component>')
            args = ('--version', '1.2.2', '--check', 'versions')
            proc, data = run_check(root, *args, script=PATCH_CHECK_SCRIPT)
            self.assertEqual(0, proc.returncode, proc.stdout + proc.stderr)
            self.assertEqual('1.2.0', data['sdk_version'])
            write_text(root / 'packages.release.lock.json', json.dumps({'dependencies': {'net10.0': {
                'meowchan.pluginhost': {'type': 'Project', 'dependencies': {'MeowChan.PluginSdk': '[1.2.0, )'}}
            }}}))
            write_text(meta, meta.read_text().replace('12-20', '12-19'))
            profile = root / 'libmeowchan/Persistence/ProfileManifest.cs'
            write_text(profile, profile.read_text().replace('1.2.0', '1.2.2'))
            proc, data = run_check(root, *args, script=PATCH_CHECK_SCRIPT)
            self.assertEqual(1, proc.returncode)
            errors = '\n'.join(check_by_name(data, 'versions')['errors'])
            self.assertIn('MeowChan.PluginSdk requires [1.2.0, ), expected [1.2.2, )', errors)
            self.assertIn('release date', errors)
            self.assertIn('expected Current = "1.2.0"', errors)

    def test_public_downloads_require_the_correct_number_and_unprefixed_sources(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            notes = Path(tmp) / 'v1.2.1.md'
            original = (REPO_ROOT / 'docs/releases/v1.2.1.md').read_text(encoding='utf-8')
            for before, after in [('01-MeowChan-', '02-MeowChan-'), ('05-MeowChan-', 'MeowChan-'),
                                  ('MeowChan-1.2.1-current', '10-MeowChan-1.2.1-current')]:
                write_text(notes, original.replace(before, after))
                proc, data = run_check(REPO_ROOT, '--check', 'asset-names', '--release-notes', str(notes),
                                       script=PATCH_CHECK_SCRIPT)
                self.assertEqual(1, proc.returncode)
                self.assertIn('unexpected public asset', '\n'.join(check_by_name(data, 'asset-names')['errors']))

    def test_live_repo_versions_changelog_and_binary_units_pass(self) -> None:
        proc, data = run_check(REPO_ROOT, '--check', 'versions', '--check', 'changelog', '--check', 'binary-units',
                               script=PATCH_CHECK_SCRIPT)
        self.assertEqual(0, proc.returncode, proc.stdout + proc.stderr)
        self.assertTrue(data['passed'])
        self.assertEqual(['versions', 'changelog', 'binary-units'], [c['name'] for c in data['checks']])

    def test_live_repo_all_six_checks_pass(self) -> None:
        proc, data = run_check(REPO_ROOT, script=PATCH_CHECK_SCRIPT)
        self.assertEqual(0, proc.returncode, proc.stdout + proc.stderr)
        self.assertTrue(data['passed'])
        self.assertEqual(
            ['asset-names', 'readme-badges', 'release-notes', 'binary-units', 'versions', 'changelog'],
            [c['name'] for c in data['checks']],
        )


if __name__ == '__main__':
    unittest.main()
