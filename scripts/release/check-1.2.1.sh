#!/usr/bin/env bash
# Offline pre-release verification script for MeowChan patch releases.
# Checks:
#   1. asset-names   - Release asset names against scripts/assemble-video-sources.py::public_names (+ allowed media assets)
#   2. readme-badges - README header video poster, ## Downloads table (5 primary packages + SHA256SUMS), project badges & local links/images
#   3. release-notes - Release notes structure ("Downloads" first, bilingual) and unresolved placeholders
#   4. binary-units  - KiB/MiB/GiB binary-unit rule (no decimal KB/kB/MB/GB/TB) across release docs & localization
#   5. versions      - Project/package/SDK/profile version numbers (plus optional .nupkg inspection)
#   6. changelog     - Topmost CHANGELOG entry for About -> What's new (exact AboutReleaseNotes semantics)
#
# Usage: scripts/release/check-1.2.1.sh [--version 1.2.2] [--staged-dir PATH]
# Assembly directories use unnumbered names. Public binary links use 01- through 09-.
# The SDK and profile format stay at the start of their minor series across patches.
# Exit codes: 0 = all selected checks passed, 1 = check failure(s), 2 = usage/environment error.
set -euo pipefail

SCRIPT_DIR="$(CDPATH="" cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
DEFAULT_ROOT="$(CDPATH="" cd -- "${SCRIPT_DIR}/../.." && pwd)"

if ! command -v python3 >/dev/null 2>&1; then
  printf 'ERROR: python3 (>= 3.11) is required.\n' >&2
  exit 2
fi

exec python3 - "$DEFAULT_ROOT" "$SCRIPT_DIR" "$@" <<'PY'
from __future__ import annotations

import argparse
from dataclasses import dataclass, field
import hashlib
from html.parser import HTMLParser
import importlib.util
import json
from pathlib import Path
import re
import sys
import unicodedata
from urllib.parse import unquote
import xml.etree.ElementTree as ET
import zipfile


REPO_OWNER_NAME = 'grassmann-it/MeowChan'
PACKAGE_IDS = ('libmeowchan', 'MeowChan.PluginSdk', 'MeowChan.PluginHost')
ALL_CHECKS = (
    'asset-names',
    'readme-badges',
    'release-notes',
    'binary-units',
    'versions',
    'changelog',
)

SEMVER_RE = re.compile(r'^([0-9]+)\.([0-9]+)\.([0-9]+)(?:-([0-9A-Za-z.]+))?$')
NUMBERED_RE = re.compile(r'^\d{2}-MeowChan-')
SHA256_LINE_RE = re.compile(r'^([0-9a-f]{64})  ([^/\n]+)$')
URL_RE = re.compile(r'https?://[^\s)>"]+')

DOWNLOAD_URL_RE = re.compile(
    r'(https?)://github\.com/([^/\s)"\'>]+/[^/\s)"\'>]+)/releases/download/([^/\s)"\'>]+)/([^\s)"\'>#?]+)'
)
MD_LINK_RE = re.compile(r'(?<!!)\[([^\]]+)\]\(([^)\s]+)(?:\s+"[^"]*")?\)')
MD_IMAGE_RE = re.compile(r'!\[([^\]]*)\]\(([^)\s]+)(?:\s+"[^"]*")?\)')
HTML_LINK_RE = re.compile(r'<a\s+[^>]*href="([^"]+)"[^>]*>(.*?)</a>', re.IGNORECASE)
MD_IMAGE_LINK_RE = re.compile(r'\[!\[([^\]]*)\]\(([^)\s]+)\)\]\(([^)\s]+)\)')
BLOB_URL_RE = re.compile(
    r'https?://github\.com/' + re.escape(REPO_OWNER_NAME) + r'/blob/v([^/\s)"\'>]+)/([^\s)"\'>#]+)'
)
TAG_URL_RE = re.compile(
    r'https?://github\.com/' + re.escape(REPO_OWNER_NAME) + r'/releases/tag/v([^/\s)"\'>#?]+)'
)
DOWNLOAD_HEADER_VER_RE = re.compile(r'\bDownload\s+\(?([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?)\)?')
MEDIA_ASSET_SUFFIXES = ('.mp4', '.webm', '.mov', '.mkv')

# Binary unit rule (IEC KiB/MiB/GiB/TiB only; reject decimal KB/kB/MB/GB/TB and spelled-out equivalents).
DECIMAL_UNIT_RE = re.compile(
    r'(?:(?<![A-Za-z0-9_])(?:KB|kB|MB|GB|TB)|(?<=\d)(?:KB|kB|MB|GB|TB|kb|mb|gb|tb))'
    r'(?:/(?:s|sec|min|h|hr))?(?![A-Za-z0-9_])'
)
SPELLED_DECIMAL_UNIT_RE = re.compile(r'\b(?:kilobytes?|megabytes?|gigabytes?|terabytes?)\b', re.IGNORECASE)

# Placeholder / draft / unpublished marker patterns for release notes and changelog.
PLACEHOLDER_PATTERNS: tuple[tuple[str, re.Pattern[str]], ...] = (
    ('mustache placeholder', re.compile(r'\{\{[^{}\n]+\}\}')),
    ('HTML comment / editor block', re.compile(r'<!--')),
    ('editor notes marker', re.compile(r'\bEDITOR\s+NOTES\b', re.IGNORECASE)),
    (
        'bracketed placeholder',
        re.compile(
            r'\[(?i:TODO|TBD|TBA|FIXME|WIP|PLACEHOLDER|PLATZHALTER|INSERT\b[^\]]*|FILL\b[^\]]*)\]|\[XXX\]'
        ),
    ),
    (
        'angle-bracket placeholder',
        re.compile(
            r'<(?:TODO|TBD|TBA|FIXME|WIP|XXX|PLACEHOLDER|PLATZHALTER|SHA|COMMIT|RUN(?:_ID)?|DATE|VERSION|'
            r'INSERT|FILL|vollständig|ID\s+des|hier)[^>\n]*>',
            re.IGNORECASE,
        ),
    ),
    (
        'unfinished marker word',
        re.compile(r'\b(?:TODO|TBD|TBA|FIXME|PLACEHOLDER|PLATZHALTER|UNCONFIRMED)\b', re.IGNORECASE),
    ),
    ('XXX marker', re.compile(r'\bXXX\b')),
    ('question-mark placeholder', re.compile(r'\?{3,}')),
    ('do-not-publish marker', re.compile(r'\b(?:DO\s+NOT\s+PUBLISH|NICHT\s+VERÖFFENTLICHEN)\b', re.IGNORECASE)),
    ('alpha status banner', re.compile(r'\b(?:Status|Stand)\s*:\s*Alpha\d*\b', re.IGNORECASE)),
    (
        'preliminary measurement notice',
        re.compile(
            r'\b(?:preliminary\s+(?:figures|numbers|measurements|values)|to\s+be\s+updated\s+after|'
            r'vorläufige\s+(?:Werte|Zahlen|Messwerte|Angaben)|noch\s+zu\s+messen|'
            r'nach\s+der\s+finalen\s+Release-Messung\s+aktualisiert)\b',
            re.IGNORECASE,
        ),
    ),
    (
        'draft/planned tag',
        re.compile(r'\((?:planned|geplant|draft|entwurf|preliminary|vorläufig|tbd|tba|todo|wip)\)', re.IGNORECASE),
    ),
)

CHANGELOG_HEADING_DRAFT_RE = re.compile(
    r'\b(?:planned|geplant|draft|entwurf|tbd|todo|wip|unreleased)\b', re.IGNORECASE
)


@dataclass
class CheckResult:
    name: str
    errors: list[str] = field(default_factory=list)
    notes: list[str] = field(default_factory=list)

    @property
    def passed(self) -> bool:
        return not self.errors

    def fail(self, message: str) -> None:
        self.errors.append(message)

    def note(self, message: str) -> None:
        self.notes.append(message)


class LinkedImageParser(HTMLParser):
    """Extract <a href="..."><img src="..." alt="..."></a> pairs plus HTML images, sources, and links."""

    def __init__(self) -> None:
        super().__init__(convert_charrefs=True)
        self._current_href: str | None = None
        self._href_line: int = 0
        self.items: list[dict[str, object]] = []
        self.html_images: list[tuple[int, str]] = []
        self.html_links: list[tuple[int, str]] = []

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        attr_map = {k.lower(): (v or '') for k, v in attrs}
        lower = tag.lower()
        line = self.getpos()[0]
        if lower == 'a':
            self._current_href = attr_map.get('href')
            self._href_line = line
            href = attr_map.get('href', '').strip()
            if href:
                self.html_links.append((line, href))
        elif lower == 'img':
            src = attr_map.get('src', '').strip()
            if src:
                self.html_images.append((line, src))
            if self._current_href is not None:
                self.items.append({
                    'line': self._href_line or line,
                    'href': self._current_href.strip(),
                    'src': src,
                    'alt': attr_map.get('alt', '').strip(),
                    'syntax': 'html',
                })
        elif lower == 'source':
            srcset = attr_map.get('srcset', '').strip()
            if srcset:
                for entry in srcset.split(','):
                    candidate = entry.strip().split()[0] if entry.strip() else ''
                    if candidate:
                        self.html_images.append((line, candidate))

    def handle_endtag(self, tag: str) -> None:
        if tag.lower() == 'a':
            self._current_href = None
            self._href_line = 0


def parse_semver_tuple(version: str) -> tuple[int, int, int]:
    match = SEMVER_RE.fullmatch(version.strip())
    if not match:
        raise ValueError(f'Invalid semantic version: {version!r}')
    return int(match.group(1)), int(match.group(2)), int(match.group(3))


def unique_json_object(pairs: list[tuple[str, object]]) -> dict[str, object]:
    result: dict[str, object] = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f'Duplicate JSON key: {key}')
        result[key] = value
    return result


def read_json_strict(path: Path) -> object:
    return json.loads(path.read_text(encoding='utf-8'), object_pairs_hook=unique_json_object)


def sha256_file(path: Path) -> str:
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


# The README embeds the existing demo videos. No new videos ship with the patch.
DEMO_VERSION = '1.2.0'
DEMO_ASSETS = {f'meowchan-{DEMO_VERSION}-{kind}.mp4' for kind in ('walkthrough', 'teaser')}


def download_names(staged: list[str]) -> list[str]:
    """The public ordering follows public_names(). The sources archive has no prefix."""
    return [name if name.endswith('-current-video-sources.7z') else f'{index:02d}-{name}'
            for index, name in enumerate(staged, 1)]


def load_public_names(root: Path, script_repo_root: Path, version: str) -> tuple[list[str], Path]:
    candidate = root / 'scripts' / 'assemble-video-sources.py'
    source_path = candidate if candidate.is_file() else (script_repo_root / 'scripts' / 'assemble-video-sources.py')
    if not source_path.is_file():
        raise FileNotFoundError(f'Missing scripts/assemble-video-sources.py (checked {candidate} and {source_path})')
    spec = importlib.util.spec_from_file_location('meowchan_release_video_sources', source_path)
    if spec is None or spec.loader is None:
        raise RuntimeError(f'Cannot create module spec for {source_path}')
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    if not hasattr(module, 'public_names'):
        raise AttributeError(f'{source_path} does not define public_names(version)')
    names = list(module.public_names(version))
    return names, source_path


def github_slug(text: str) -> str:
    text = re.sub(r'\[([^\]]+)\]\([^)]+\)', r'\1', text)
    text = re.sub(r'[*_`~]', '', text)
    text = text.strip().lower()
    out: list[str] = []
    for ch in text:
        if ch == ' ':
            out.append('-')
        elif ch in ('-', '_') or unicodedata.category(ch)[0] in ('L', 'N'):
            out.append(ch)
    return ''.join(out)


def markdown_heading_slugs(md_text: str) -> set[str]:
    slugs: set[str] = set()
    counts: dict[str, int] = {}
    in_fence = False
    for line in md_text.splitlines():
        if re.match(r'^\s*```', line):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        match = re.match(r'^#{1,6}\s+(.*?)\s*#*\s*$', line)
        if not match:
            continue
        base = github_slug(match.group(1))
        index = counts.get(base, 0)
        counts[base] = index + 1
        slugs.add(base if index == 0 else f'{base}-{index}')
    return slugs


def extract_h2_sections(md_text: str) -> list[tuple[str, int, list[tuple[int, str]]]]:
    """Return [(heading_text, heading_line, [(line_no, line), ...]), ...] skipping fenced code blocks."""
    sections: list[tuple[str, int, list[tuple[int, str]]]] = []
    in_fence = False
    for lineno, line in enumerate(md_text.splitlines(), 1):
        if re.match(r'^\s*```', line):
            in_fence = not in_fence
            if sections:
                sections[-1][2].append((lineno, line))
            continue
        if not in_fence and line.startswith('## '):
            sections.append((line[3:].strip(), lineno, []))
        elif sections:
            sections[-1][2].append((lineno, line))
    return sections


def parse_changelog_sections(changelog_text: str) -> list[dict[str, object]]:
    """Match Desktop/Views/About/AboutReleaseNotes.cs ReadSection token extraction exactly."""
    sections: list[dict[str, object]] = []
    for lineno, line in enumerate(changelog_text.splitlines(), 1):
        if line.startswith('## '):
            heading = line[3:].lstrip()
            token = heading.split(' ', 1)[0].strip('[]') if heading else ''
            sections.append({
                'line': lineno,
                'raw_heading': line,
                'heading': heading,
                'token': token,
                'body_lines': [],
            })
        elif sections:
            sections[-1]['body_lines'].append((lineno, line))
    return sections


def parse_sha256sums(path: Path) -> tuple[dict[str, str], list[str]]:
    entries: dict[str, str] = {}
    errors: list[str] = []
    if not path.is_file() or path.is_symlink():
        return entries, [f'Missing regular SHA256SUMS file: {path}']
    lines = path.read_text(encoding='utf-8').splitlines()
    if not lines:
        return entries, [f'SHA256SUMS is empty: {path}']
    for lineno, line in enumerate(lines, 1):
        match = SHA256_LINE_RE.fullmatch(line)
        if not match:
            errors.append(f'{path}:{lineno}: malformed SHA256SUMS line: {line!r}')
            continue
        digest, name = match.group(1), match.group(2)
        if '\\' in name or '..' in Path(name).parts:
            errors.append(f'{path}:{lineno}: unsafe SHA256SUMS filename: {name!r}')
            continue
        if name in entries:
            errors.append(f'{path}:{lineno}: duplicate SHA256SUMS entry: {name}')
            continue
        entries[name] = digest
    return entries, errors


def check_directory_assets(
    directory: Path,
    expected_files: set[str],
    expected_hashed: set[str],
    label: str,
    verify_hashes: bool,
    result: CheckResult,
) -> dict[str, str]:
    if not directory.exists() or directory.is_symlink() or not directory.is_dir():
        result.fail(f'{label}: directory does not exist or is a symlink: {directory}')
        return {}
    actual_files: set[str] = set()
    for entry in sorted(directory.iterdir()):
        if entry.is_symlink() or not entry.is_file():
            result.fail(f'{label}: non-regular or symlink entry: {entry.name}')
            continue
        actual_files.add(entry.name)
    missing = sorted(expected_files - actual_files)
    extra = sorted(actual_files - expected_files)
    if missing:
        result.fail(f'{label}: missing expected files: {", ".join(missing)}')
    if extra:
        result.fail(f'{label}: unexpected extra files: {", ".join(extra)}')
    sums, sum_errors = parse_sha256sums(directory / 'SHA256SUMS')
    for err in sum_errors:
        result.fail(f'{label}: {err}')
    if not sum_errors:
        missing_sums = sorted(expected_hashed - set(sums))
        extra_sums = sorted(set(sums) - expected_hashed)
        if missing_sums:
            result.fail(f'{label}: SHA256SUMS missing entries: {", ".join(missing_sums)}')
        if extra_sums:
            result.fail(f'{label}: SHA256SUMS has unexpected entries: {", ".join(extra_sums)}')
        if verify_hashes:
            for name in sorted(expected_hashed & actual_files & set(sums)):
                actual_digest = sha256_file(directory / name)
                if actual_digest != sums[name]:
                    result.fail(f'{label}: SHA-256 mismatch for {name}: expected {sums[name]}, got {actual_digest}')
    return sums


def check_asset_names(
    root: Path,
    version: str,
    expected_public: list[str],
    public_source: Path,
    release_notes_path: Path,
    staged_dir: Path | None,
    candidate_dir: Path | None,
    verify_hashes: bool,
) -> CheckResult:
    res = CheckResult('asset-names')
    expected_tag = f'v{version}'
    expected_public_set = set(expected_public)
    published = download_names(expected_public)
    expected_all = set(published) | {'SHA256SUMS'}

    if len(expected_public) != len(expected_public_set) or not expected_public:
        res.fail(f'public_names({version!r}) in {public_source} returned empty or duplicate entries')
        return res
    for name in expected_public:
        if NUMBERED_RE.match(name):
            res.fail(f'public_names({version!r}) contains legacy numeric prefix: {name}')
        if not name.startswith(f'MeowChan-{version}-'):
            res.fail(f'public_names({version!r}) entry does not start with MeowChan-{version}-: {name}')
    expected_sources_archive = f'MeowChan-{version}-current-video-sources.7z'
    if expected_sources_archive not in expected_public_set:
        res.fail(f'public_names({version!r}) is missing {expected_sources_archive}')
    if len(expected_public) < 5:
        res.fail(f'public_names({version!r}) has fewer than 5 primary desktop binaries')
        return res
    primary_five = published[:5]
    res.note(
        f'Loaded {len(expected_public)} public_names from {public_source.name} '
        '(+ SHA256SUMS, numbered public binaries)'
    )

    # 1. Release notes download links
    if not release_notes_path.is_file():
        res.fail(f'Release notes file not found: {release_notes_path}')
    else:
        rn_text = release_notes_path.read_text(encoding='utf-8-sig')
        rn_found: set[str] = set()
        for lineno, line in enumerate(rn_text.splitlines(), 1):
            for match in DOWNLOAD_URL_RE.finditer(line):
                scheme, repo_slug, tag, asset = match.group(1), match.group(2), match.group(3), match.group(4)
                if scheme != 'https':
                    res.fail(f'{release_notes_path}:{lineno}: non-HTTPS download URL for {asset}')
                if repo_slug != REPO_OWNER_NAME:
                    res.fail(f'{release_notes_path}:{lineno}: download URL targets repository {repo_slug!r}, expected {REPO_OWNER_NAME!r}')
                if tag != expected_tag:
                    res.fail(f'{release_notes_path}:{lineno}: download URL uses tag {tag!r}, expected {expected_tag!r} ({asset})')
                if asset not in expected_all:
                    res.fail(f'{release_notes_path}:{lineno}: unexpected public asset {asset!r}')
                elif scheme == 'https' and repo_slug == REPO_OWNER_NAME and tag == expected_tag:
                    rn_found.add(asset)
            for label, href in MD_LINK_RE.findall(line):
                dl = DOWNLOAD_URL_RE.fullmatch(href)
                if dl:
                    asset = dl.group(4)
                    clean_label = label.strip().strip('`')
                    if (
                        'MeowChan-' in clean_label
                        or clean_label == 'SHA256SUMS'
                        or clean_label.endswith(('.zip', '.dmg', '.AppImage', '.tar.gz', '.7z'))
                    ) and clean_label != asset:
                        res.fail(
                            f'{release_notes_path}:{lineno}: link label {clean_label!r} does not match download filename {asset!r}'
                        )
        missing_rn = sorted(expected_all - rn_found)
        if missing_rn:
            res.fail(f'{release_notes_path}: missing download links for: {", ".join(missing_rn)}')
        # Check backticked asset tokens inside ## Downloads section
        for heading, _hline, body_lines in extract_h2_sections(rn_text):
            if heading.lower() == 'downloads':
                for lineno, line in body_lines:
                    for token in re.findall(r'`([^`\n]+)`', line):
                        token = token.strip()
                        if (NUMBERED_RE.match(token) or token.startswith('MeowChan-')) and token not in expected_all:
                            res.fail(f'{release_notes_path}:{lineno}: non-contract filename in Downloads section: {token!r}')
                        elif 'video-sources.tar.gz' in token:
                            res.fail(f'{release_notes_path}:{lineno}: legacy video-sources.tar.gz reference in Downloads section: {token!r}')
                break

    # 2. Release runbook asset inventory (if present)
    runbook_path = root / 'docs' / 'releases' / f'release-runbook-{version}.md'
    if runbook_path.is_file():
        rb_text = runbook_path.read_text(encoding='utf-8')
        rb_found: set[str] = set()
        for lineno, line in enumerate(rb_text.splitlines(), 1):
            for token in re.findall(r'`([^`\n]+)`', line):
                token = token.strip()
                if NUMBERED_RE.match(token) or token.startswith('MeowChan-') or token == 'SHA256SUMS':
                    if token not in expected_all:
                        res.fail(f'{runbook_path}:{lineno}: non-contract asset name in runbook: {token!r}')
                    else:
                        rb_found.add(token)
        missing_rb = sorted(expected_all - rb_found)
        if missing_rb:
            res.fail(f'{runbook_path}: public asset table is missing: {", ".join(missing_rb)}')

    # 3. README download URLs (all occurrences + ## Downloads completeness)
    readme_path = root / 'README.md'
    if not readme_path.is_file():
        res.fail(f'README.md not found at {readme_path}')
    else:
        readme_text = readme_path.read_text(encoding='utf-8-sig')
        for lineno, line in enumerate(readme_text.splitlines(), 1):
            for match in DOWNLOAD_URL_RE.finditer(line):
                scheme, repo_slug, tag, asset = match.group(1), match.group(2), match.group(3), match.group(4)
                if scheme != 'https':
                    res.fail(f'README.md:{lineno}: non-HTTPS download URL for {asset}')
                if repo_slug != REPO_OWNER_NAME:
                    res.fail(f'README.md:{lineno}: download URL targets repository {repo_slug!r}, expected {REPO_OWNER_NAME!r}')
                required_tag = f'v{DEMO_VERSION}' if asset in DEMO_ASSETS else expected_tag
                if tag != required_tag:
                    res.fail(f'README.md:{lineno}: download URL uses tag {tag!r}, expected {required_tag!r} ({asset})')
                if asset not in expected_all and asset not in DEMO_ASSETS:
                    res.fail(f'README.md:{lineno}: unexpected public asset {asset!r}')
        downloads_sections = [s for s in extract_h2_sections(readme_text) if s[0].lower() == 'downloads']
        if not downloads_sections:
            res.fail('README.md: missing "## Downloads" section')
        else:
            dl_found: set[str] = set()
            for lineno, line in downloads_sections[0][2]:
                ver_col = DOWNLOAD_HEADER_VER_RE.search(line)
                if ver_col and ver_col.group(1) != version:
                    res.fail(f'README.md:{lineno}: Downloads table references version {ver_col.group(1)!r}, expected {version!r}')
                for match in DOWNLOAD_URL_RE.finditer(line):
                    if (
                        match.group(1) == 'https'
                        and match.group(2) == REPO_OWNER_NAME
                        and match.group(3) == expected_tag
                        and match.group(4) in expected_all
                    ):
                        dl_found.add(match.group(4))
            required_readme_dl = set(primary_five) | {'SHA256SUMS'}
            missing_readme_dl = sorted(required_readme_dl - dl_found)
            if missing_readme_dl:
                res.fail(f'README.md: ## Downloads section is missing links for: {", ".join(missing_readme_dl)}')

    # 4. Upload workflow contract alignment (if present)
    upload_wf = root / '.github' / 'workflows' / 'upload-verified-release.yml'
    if upload_wf.is_file():
        wf_text = upload_wf.read_text(encoding='utf-8')
        if 'public_names(' not in wf_text:
            res.fail(f'{upload_wf}: workflow does not derive assets from public_names(...)')
        labels_match = re.search(r'LABELS\s*=\s*\{(.*?)\}', wf_text, re.DOTALL)
        if not labels_match:
            res.fail(f'{upload_wf}: missing LABELS mapping for release asset suffixes')
        else:
            label_keys = set(re.findall(r"'([^']+)'\s*:", labels_match.group(1)))
            expected_suffixes = {name.removeprefix(f'MeowChan-{version}-') for name in expected_public}
            missing_labels = sorted(expected_suffixes - label_keys)
            if missing_labels:
                res.fail(f'{upload_wf}: LABELS missing suffixes from public_names: {", ".join(missing_labels)}')

    res.note('Public binary links require 01- through 09-. Staged files and candidates use unnumbered names.')

    # 5. Optional staged directory verification
    if staged_dir is not None:
        check_directory_assets(
            staged_dir,
            expected_files=expected_public_set | {'SHA256SUMS'},
            expected_hashed=expected_public_set,
            label=f'staged-dir ({staged_dir})',
            verify_hashes=verify_hashes,
            result=res,
        )
        res.note(f'Checked staged directory: {staged_dir}')

    # 6. Optional stable candidate directory verification
    if candidate_dir is not None:
        nupkg_names = {f'{pkg}.{version}.nupkg' for pkg in PACKAGE_IDS}
        expected_cand_assets = expected_public_set | nupkg_names
        expected_cand_files = expected_cand_assets | {'candidate-inventory.json', 'SHA256SUMS'}
        sums = check_directory_assets(
            candidate_dir,
            expected_files=expected_cand_files,
            expected_hashed=expected_cand_assets | {'candidate-inventory.json'},
            label=f'candidate-dir ({candidate_dir})',
            verify_hashes=verify_hashes,
            result=res,
        )
        inv_path = candidate_dir / 'candidate-inventory.json'
        if inv_path.is_file() and not inv_path.is_symlink():
            try:
                inv = read_json_strict(inv_path)
            except Exception as exc:
                res.fail(f'candidate-dir: invalid candidate-inventory.json: {exc}')
            else:
                if not isinstance(inv, dict):
                    res.fail('candidate-dir: candidate-inventory.json root must be a JSON object')
                else:
                    if inv.get('schema') != 'meowchan.stable-candidate.v1':
                        res.fail(f'candidate-dir: unexpected inventory schema: {inv.get("schema")!r}')
                    if inv.get('channel') != 'stable':
                        res.fail(f'candidate-dir: unexpected inventory channel: {inv.get("channel")!r}')
                    if inv.get('version') != version:
                        res.fail(f'candidate-dir: inventory version {inv.get("version")!r} != {version!r}')
                    rows = inv.get('assets')
                    if not isinstance(rows, list):
                        res.fail('candidate-dir: inventory assets must be a list')
                    else:
                        row_files = [r.get('file') for r in rows if isinstance(r, dict)]
                        if len(row_files) != len(expected_cand_assets) or set(row_files) != expected_cand_assets:
                            res.fail('candidate-dir: candidate-inventory.json asset list differs from public_names + NuGet packages')
                        for row in rows:
                            if not isinstance(row, dict):
                                continue
                            fname = row.get('file')
                            if isinstance(fname, str) and fname in sums:
                                if row.get('sha256') != sums[fname]:
                                    res.fail(f'candidate-dir: inventory sha256 differs from SHA256SUMS for {fname}')
                                fpath = candidate_dir / fname
                                if fpath.is_file() and row.get('bytes') != fpath.stat().st_size:
                                    res.fail(f'candidate-dir: inventory byte length differs for {fname}')
                    cvs = inv.get('current_video_sources')
                    if not isinstance(cvs, dict) or cvs.get('file') != expected_sources_archive:
                        res.fail(f'candidate-dir: current_video_sources must reference {expected_sources_archive}')
        res.note(f'Checked candidate directory: {candidate_dir}')

    return res


def platform_label_matches(asset_suffix: str, text: str) -> tuple[bool, str]:
    lower = text.lower()
    if asset_suffix == 'win-x64.zip':
        ok = 'windows' in lower and 'x64' in lower and 'macos' not in lower and 'linux' not in lower and 'arm64' not in lower
        return ok, 'Windows + x64'
    if asset_suffix == 'osx-arm64.dmg':
        ok = (
            'macos' in lower
            and ('apple silicon' in lower or 'arm64' in lower)
            and 'windows' not in lower
            and 'linux' not in lower
            and 'intel' not in lower
            and 'x64' not in lower
        )
        return ok, 'macOS + Apple Silicon/arm64'
    if asset_suffix == 'osx-x64.dmg':
        ok = (
            'macos' in lower
            and ('intel' in lower or 'x64' in lower)
            and 'windows' not in lower
            and 'linux' not in lower
            and 'apple silicon' not in lower
            and 'arm64' not in lower
        )
        return ok, 'macOS + Intel/x64'
    if asset_suffix == 'linux-x64.AppImage':
        ok = 'linux' in lower and 'x64' in lower and 'windows' not in lower and 'macos' not in lower and 'arm64' not in lower
        return ok, 'Linux + x64'
    if asset_suffix == 'linux-arm64.AppImage':
        ok = 'linux' in lower and 'arm64' in lower and 'windows' not in lower and 'macos' not in lower and 'x64' not in lower
        return ok, 'Linux + arm64'
    return True, asset_suffix


def check_readme_badges(
    root: Path,
    version: str,
    expected_public: list[str],
    release_notes_path: Path,
) -> CheckResult:
    res = CheckResult('readme-badges')
    readme_path = root / 'README.md'
    if not readme_path.is_file():
        res.fail(f'README.md not found at {readme_path}')
        return res

    readme_text = readme_path.read_text(encoding='utf-8-sig')
    expected_tag = f'v{version}'
    published = download_names(expected_public)
    expected_public_set = set(published)
    primary_five = published[:5]
    primary_set = set(primary_five)
    strict_dl_re = re.compile(
        r'^https://github\.com/' + re.escape(REPO_OWNER_NAME) + r'/releases/download/v([^/]+)/([^/?#]+)$'
    )

    # Collect HTML and Markdown linked images
    parser = LinkedImageParser()
    parser.feed(readme_text)
    linked_images = list(parser.items)
    for lineno, line in enumerate(readme_text.splitlines(), 1):
        for alt, src, href in MD_IMAGE_LINK_RE.findall(line):
            linked_images.append({
                'line': lineno,
                'href': href.strip(),
                'src': src.strip(),
                'alt': alt.strip(),
                'syntax': 'markdown',
            })

    platform_badges: list[dict[str, object]] = []
    project_badges: list[dict[str, object]] = []
    video_posters: list[dict[str, object]] = []
    for item in linked_images:
        href = str(item['href'])
        src = str(item['src'])
        src_lower = src.lower()
        is_shields = 'img.shields.io/' in src_lower or 'shields.io/' in src_lower
        if '/releases/download/' in href:
            dl_match = DOWNLOAD_URL_RE.fullmatch(href)
            dl_asset = dl_match.group(4) if dl_match else ''
            if dl_asset in DEMO_ASSETS or dl_asset.lower().endswith(MEDIA_ASSET_SUFFIXES):
                video_posters.append(item)
            else:
                platform_badges.append(item)
        elif is_shields:
            if '/badge/' in src_lower and any(tok in unquote(src_lower) for tok in ('windows', 'macos', 'linux')):
                platform_badges.append(item)
            else:
                project_badges.append(item)

    # 1. Validate ## Downloads section (first H2, Windows/macOS/Linux table, all 5 primary v<version> links, SHA256SUMS)
    h2_sections = extract_h2_sections(readme_text)
    downloads_sections = [s for s in h2_sections if s[0].lower() == 'downloads']
    video_sections = [s for s in h2_sections if 'video' in s[0].lower()]
    seen_primary_downloads: dict[str, int] = {}
    seen_sha256sums = False
    dl_heading_line: int | None = None
    dl_end_line: int | None = None

    if not downloads_sections:
        res.fail('README.md: missing "## Downloads" section')
    else:
        _dl_heading, dl_heading_line, dl_body_lines = downloads_sections[0]
        dl_end_line = dl_body_lines[-1][0] if dl_body_lines else dl_heading_line
        table_platforms: set[str] = set()
        for lineno, line in dl_body_lines:
            ver_col = DOWNLOAD_HEADER_VER_RE.search(line)
            if ver_col and ver_col.group(1) != version:
                res.fail(
                    f'README.md:{lineno}: Downloads table references version {ver_col.group(1)!r}, expected {version!r}'
                )
            for tag_match in TAG_URL_RE.finditer(line):
                if tag_match.group(1) != version:
                    res.fail(
                        f'README.md:{lineno}: Downloads tag link points to v{tag_match.group(1)}, expected {expected_tag}'
                    )
            stripped = line.strip()
            is_sep_row = bool(re.fullmatch(r'\|?[\s:\-|]+\|?', stripped)) and '-' in stripped
            is_table_row = stripped.startswith('|') and stripped.count('|') >= 2 and not is_sep_row
            row_platform = ''
            if is_table_row:
                cells = [c.strip() for c in stripped.strip('|').split('|')]
                if cells:
                    row_platform = cells[0]
                    rp_lower = row_platform.lower()
                    for plat in ('windows', 'macos', 'linux'):
                        if plat in rp_lower:
                            table_platforms.add(plat)
            line_links: list[tuple[str, str]] = list(MD_LINK_RE.findall(line))
            for href, raw_label in HTML_LINK_RE.findall(line):
                if '<img' in raw_label.lower():
                    continue
                clean_html_label = re.sub(r'<[^>]+>', '', raw_label).strip()
                line_links.append((clean_html_label, href.strip()))
            for label, href in line_links:
                if '/releases/download/' not in href:
                    continue
                match = strict_dl_re.fullmatch(href)
                if not match:
                    res.fail(
                        f'README.md:{lineno}: Downloads link {href!r} does not match '
                        f'https://github.com/{REPO_OWNER_NAME}/releases/download/{expected_tag}/<asset>'
                    )
                    continue
                link_ver, asset = match.group(1), match.group(2)
                if link_ver != version:
                    res.fail(
                        f'README.md:{lineno}: Downloads link points to v{link_ver}, expected {expected_tag} ({asset})'
                    )
                    continue
                if asset == 'SHA256SUMS':
                    seen_sha256sums = True
                    continue
                if asset in primary_set:
                    if asset in seen_primary_downloads:
                        res.fail(
                            f'README.md:{lineno}: duplicate primary package download link for {asset} '
                            f'(first seen at line {seen_primary_downloads[asset]})'
                        )
                    else:
                        seen_primary_downloads[asset] = lineno
                    suffix = asset.partition('-')[2].removeprefix(f'MeowChan-{version}-')
                    label_context = f'{row_platform} {label}'.strip()
                    ok, expected_desc = platform_label_matches(suffix, label_context)
                    if not ok:
                        res.fail(
                            f'README.md:{lineno}: Downloads link ({label_context!r}) does not match target asset '
                            f'{asset} (expected {expected_desc})'
                        )
                elif asset not in expected_public_set and asset not in DEMO_ASSETS:
                    res.fail(
                        f'README.md:{lineno}: Downloads link asset {asset!r} is not in public_names({version!r}) + SHA256SUMS'
                    )

        missing_primary = [name for name in primary_five if name not in seen_primary_downloads]
        if missing_primary:
            res.fail(
                f'README.md: ## Downloads section is missing v{version} package download links for: {", ".join(missing_primary)}'
            )
        if not seen_sha256sums:
            res.fail(
                f'README.md: ## Downloads section is missing v{version} SHA256SUMS download link'
            )
        missing_platforms = [plat for plat in ('windows', 'macos', 'linux') if plat not in table_platforms]
        if missing_platforms:
            res.fail(
                f'README.md: ## Downloads table is missing platform row(s): {", ".join(missing_platforms)}'
            )

    # 2. Validate video poster image (allowed in header before ## Downloads or after ## Downloads) and H2 section order
    if not video_posters:
        res.fail('README.md: missing video poster linked image targeting an allowed release video asset')
    resolved_root = root.resolve()
    video_poster_srcs: set[str] = set()
    for poster in video_posters:
        lineno = int(poster['line'])
        href = str(poster['href'])
        src = str(poster['src'])
        alt = str(poster['alt'])
        if src:
            video_poster_srcs.add(src)
        if not alt:
            res.fail(f'README.md:{lineno}: video poster image is missing alt text ({href})')
        match = strict_dl_re.fullmatch(href)
        if not match:
            res.fail(
                f'README.md:{lineno}: video poster href {href!r} does not match '
                f'https://github.com/{REPO_OWNER_NAME}/releases/download/v{DEMO_VERSION}/<media-asset>'
            )
        else:
            poster_ver, asset = match.group(1), match.group(2)
            if poster_ver != DEMO_VERSION:
                res.fail(f'README.md:{lineno}: video poster points to v{poster_ver}, expected v{DEMO_VERSION} ({asset})')
            if asset not in DEMO_ASSETS:
                res.fail(f'README.md:{lineno}: video poster asset {asset!r} is not in allowed media assets')
        if not src:
            res.fail(f'README.md:{lineno}: video poster image is missing src')
        elif src.startswith('http://'):
            res.fail(f'README.md:{lineno}: video poster image src uses insecure HTTP: {src!r}')
        elif src.startswith('https://'):
            raw_prefix = f'https://raw.githubusercontent.com/{REPO_OWNER_NAME}/{expected_tag}/'
            if not src.startswith(raw_prefix):
                res.fail(f'README.md:{lineno}: video poster image must point to a repository file, got {src!r}')
            else:
                rel_src = unquote(src.removeprefix(raw_prefix).split('#', 1)[0].split('?', 1)[0])
                raw_target = root / rel_src
                resolved_target = raw_target.resolve()
                if raw_target.is_symlink() or not resolved_target.is_relative_to(resolved_root) or not raw_target.is_file():
                    res.fail(f'README.md:{lineno}: video poster image does not exist in repo: {rel_src!r}')
        else:
            rel_src = unquote(src.split('#', 1)[0].split('?', 1)[0])
            raw_target = root / rel_src
            resolved_target = raw_target.resolve()
            if raw_target.is_symlink() or not resolved_target.is_relative_to(resolved_root) or not raw_target.is_file():
                res.fail(f'README.md:{lineno}: video poster image does not exist in repo: {src!r}')
        if dl_heading_line is not None and dl_end_line is not None and dl_heading_line < lineno <= dl_end_line:
            res.fail(
                f'README.md:{lineno}: video poster must appear in the README header (before "## Downloads") '
                f'or after "## Downloads"'
            )

    for lineno, line in enumerate(readme_text.splitlines(), 1):
        for match in DOWNLOAD_URL_RE.finditer(line):
            scheme, repo_slug, tag, asset = match.group(1), match.group(2), match.group(3), match.group(4)
            if asset in DEMO_ASSETS or asset.lower().endswith(MEDIA_ASSET_SUFFIXES):
                if scheme != 'https' or repo_slug != REPO_OWNER_NAME or tag != f'v{DEMO_VERSION}' or asset not in DEMO_ASSETS:
                    res.fail(
                        f'README.md:{lineno}: release video link targets {scheme}://github.com/{repo_slug}/releases/download/{tag}/{asset}, '
                        f'expected https://github.com/{REPO_OWNER_NAME}/releases/download/{expected_tag}/<allowed-media-asset>'
                    )

    if dl_heading_line is not None:
        if video_sections:
            vid_heading, vid_line, _ = video_sections[0]
            if dl_heading_line >= vid_line:
                res.fail(
                    f'README.md: "## Downloads" (line {dl_heading_line}) must appear before "## {vid_heading}" (line {vid_line})'
                )
        if h2_sections:
            first_h2_heading, first_h2_line, _ = h2_sections[0]
            if first_h2_heading.lower() != 'downloads' and not (
                video_sections and video_sections[0][1] == first_h2_line
            ):
                res.fail(
                    f'README.md:{first_h2_line}: first H2 section is "## {first_h2_heading}", '
                    f'but "## Downloads" (line {dl_heading_line}) must be the first H2 section'
                )

    # 3. Validate any optional platform download badges if present (not required in the new header)
    seen_badge_primary: dict[str, int] = {}
    for badge in platform_badges:
        lineno = int(badge['line'])
        href = str(badge['href'])
        src = str(badge['src'])
        alt = str(badge['alt'])
        if not alt:
            res.fail(f'README.md:{lineno}: platform badge is missing alt text ({href})')
        if not src.startswith('https://'):
            res.fail(f'README.md:{lineno}: platform badge image src must use HTTPS: {src!r}')
        match = strict_dl_re.fullmatch(href)
        if not match:
            res.fail(
                f'README.md:{lineno}: platform badge href {href!r} does not match '
                f'https://github.com/{REPO_OWNER_NAME}/releases/download/{expected_tag}/<asset>'
            )
            continue
        badge_ver, asset = match.group(1), match.group(2)
        if badge_ver != version:
            res.fail(f'README.md:{lineno}: platform badge points to v{badge_ver}, expected {expected_tag} ({asset})')
        if asset not in primary_set:
            res.fail(f'README.md:{lineno}: platform badge asset {asset!r} is not one of the 5 primary public_names')
            continue
        if asset in seen_badge_primary:
            res.fail(f'README.md:{lineno}: duplicate platform badge for {asset} (first seen at line {seen_badge_primary[asset]})')
        else:
            seen_badge_primary[asset] = lineno
        suffix = asset.partition('-')[2].removeprefix(f'MeowChan-{version}-')
        ok, expected_desc = platform_label_matches(suffix, f'{alt} {unquote(src)}')
        if not ok:
            res.fail(
                f'README.md:{lineno}: platform badge label/image ({alt!r}) does not match target asset {asset} (expected {expected_desc})'
            )

    # 4. Validate project/status badges (dynamic latest badges are allowed and verified)
    if not project_badges:
        res.fail('README.md: missing project shields.io badges (release, downloads)')
    for badge in project_badges:
        lineno = int(badge['line'])
        href = str(badge['href'])
        src = str(badge['src'])
        alt = str(badge['alt'])
        if not alt:
            res.fail(f'README.md:{lineno}: project badge is missing alt text ({href})')
        if not src.startswith('https://img.shields.io/'):
            res.fail(f'README.md:{lineno}: project badge image must use https://img.shields.io/: {src!r}')
        if '/github/' in src.lower() and REPO_OWNER_NAME.lower() not in src.lower():
            res.fail(f'README.md:{lineno}: GitHub shields.io badge does not target {REPO_OWNER_NAME}: {src!r}')
        if not href.startswith(f'https://github.com/{REPO_OWNER_NAME}'):
            res.fail(f'README.md:{lineno}: project badge href must target https://github.com/{REPO_OWNER_NAME}: {href!r}')
        for url_label, url_val in (('href', href), ('src', src)):
            for ver_hit in re.findall(r'/v?([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?)(?:[/#?]|$)', url_val):
                if ver_hit != version:
                    res.fail(f'README.md:{lineno}: project badge {url_label} hardcodes stale version {ver_hit!r}: {url_val!r}')

    # 5. Validate optional centered version banner (if present), CTA tag link, and Release notes link
    banner_matches = re.findall(r'<p\s+align="center">\s*<strong>([^<]+)</strong>\s*</p>', readme_text)
    if banner_matches:
        banner = banner_matches[0].strip()
        if version not in banner:
            res.fail(f'README.md: centered version banner {banner!r} does not mention {version!r}')
        for found_ver in re.findall(r'\b[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?\b', banner):
            if found_ver != version:
                res.fail(f'README.md: centered version banner contains stale version {found_ver!r}: {banner!r}')

    expected_tag_url = f'https://github.com/{REPO_OWNER_NAME}/releases/tag/{expected_tag}'
    if expected_tag_url not in readme_text:
        res.fail(f'README.md: missing release tag link {expected_tag_url}')
    for lineno, line in enumerate(readme_text.splitlines(), 1):
        for match in re.finditer(r'Get MeowChan ([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?)', line):
            if match.group(1) != version:
                res.fail(f'README.md:{lineno}: CTA text says "Get MeowChan {match.group(1)}", expected {version}')

    expected_rn_rel = f'docs/releases/v{version}.md'
    rn_links_in_readme = [
        (lineno, label, href)
        for lineno, line in enumerate(readme_text.splitlines(), 1)
        for label, href in MD_LINK_RE.findall(line)
        if label.strip().strip('*_').lower() == 'release notes'
    ]
    if not rn_links_in_readme:
        res.fail(f'README.md: missing "[Release notes]({expected_rn_rel})" link')
    else:
        for lineno, _label, href in rn_links_in_readme:
            if href != expected_rn_rel:
                res.fail(f'README.md:{lineno}: Release notes link points to {href!r}, expected {expected_rn_rel!r}')

    # 6. Validate local relative links, local image paths, and anchors in README.md
    slug_cache: dict[Path, set[str]] = {readme_path.resolve(): markdown_heading_slugs(readme_text)}
    relative_links: list[tuple[int, str]] = []
    local_images: list[tuple[int, str]] = list(parser.html_images)
    in_fence = False
    for lineno, line in enumerate(readme_text.splitlines(), 1):
        if re.match(r'^\s*```', line):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        for _label, href in MD_LINK_RE.findall(line):
            relative_links.append((lineno, href))
        for _alt, src in MD_IMAGE_RE.findall(line):
            local_images.append((lineno, src))
    for lineno, href in parser.html_links:
        relative_links.append((lineno, href))

    for lineno, src in local_images:
        if src.startswith(('http://', 'https://', 'mailto:', 'data:')):
            continue
        if src in video_poster_srcs:
            continue
        rel_src = unquote(src.split('#', 1)[0].split('?', 1)[0])
        raw_target = root / rel_src
        resolved_target = raw_target.resolve()
        if raw_target.is_symlink() or not resolved_target.is_relative_to(resolved_root) or not raw_target.is_file():
            res.fail(f'README.md:{lineno}: local image path does not exist in repo: {src!r}')

    seen_rel_links: set[tuple[int, str]] = set()
    for lineno, href in relative_links:
        if href.startswith(('http://', 'https://', 'mailto:')):
            continue
        if (lineno, href) in seen_rel_links:
            continue
        seen_rel_links.add((lineno, href))
        target_part, has_hash, anchor = href.partition('#')
        target_path = readme_path if not target_part else (root / unquote(target_part))
        if target_part == expected_rn_rel and release_notes_path.is_file():
            target_path = release_notes_path
        if not target_path.exists():
            res.fail(f'README.md:{lineno}: broken relative link {href!r} (target does not exist)')
            continue
        if has_hash and anchor and target_path.is_file() and target_path.suffix.lower() == '.md':
            resolved = target_path.resolve()
            if resolved not in slug_cache:
                slug_cache[resolved] = markdown_heading_slugs(target_path.read_text(encoding='utf-8'))
            if anchor not in slug_cache[resolved]:
                res.fail(f'README.md:{lineno}: broken markdown anchor {href!r} (heading #{anchor} not found in {target_part or "README.md"})')

    res.note(
        f'Verified {len(seen_primary_downloads)}/5 primary download links + SHA256SUMS in ## Downloads, '
        f'{len(video_posters)} video poster(s), and {len(project_badges)} project badge(s) in README.md'
    )
    return res


def scan_placeholders(label: str, lines: list[tuple[int, str]], result: CheckResult) -> None:
    for lineno, line in lines:
        cleaned = URL_RE.sub('', line)
        for desc, pattern in PLACEHOLDER_PATTERNS:
            match = pattern.search(cleaned)
            if match:
                result.fail(f'{label}:{lineno}: unresolved {desc}: {match.group(0)!r}')


def check_release_notes(root: Path, version: str, release_notes_path: Path) -> CheckResult:
    res = CheckResult('release-notes')
    if not release_notes_path.is_file() or release_notes_path.is_symlink():
        res.fail(f'Release notes file does not exist: {release_notes_path}')
        return res

    text = release_notes_path.read_text(encoding='utf-8-sig')
    if not text.strip():
        res.fail(f'{release_notes_path}: release notes file is empty')
        return res

    lines = list(enumerate(text.splitlines(), 1))

    # 1. H1 title check
    h1_lines = [(ln, line) for ln, line in lines if line.startswith('# ')]
    if not h1_lines:
        res.fail(f'{release_notes_path}: missing "# MeowChan {version}" H1 heading')
    else:
        ln, h1 = h1_lines[0]
        if not re.match(rf'^#\s+MeowChan\s+{re.escape(version)}(?:\s|$)', h1):
            res.fail(f'{release_notes_path}:{ln}: H1 heading {h1!r} does not start with "# MeowChan {version}"')

    # 2. Required H2 structure: Downloads first, bilingual English + Deutsch
    sections = extract_h2_sections(text)
    if not sections:
        res.fail(f'{release_notes_path}: missing H2 sections (expected ## Downloads, ## English, ## Deutsch)')
    else:
        first_heading, first_line, _ = sections[0]
        if first_heading.lower() != 'downloads':
            res.fail(
                f'{release_notes_path}:{first_line}: first H2 section is "## {first_heading}", '
                'but release policy requires "## Downloads" first'
            )
        by_name = {heading.lower(): (lineno, body) for heading, lineno, body in sections}
        for required in ('downloads', 'english', 'deutsch'):
            if required not in by_name:
                res.fail(f'{release_notes_path}: missing required "## {required.capitalize()}" section')
            else:
                body_text = '\n'.join(line for _, line in by_name[required][1]).strip()
                if not body_text:
                    res.fail(f'{release_notes_path}:{by_name[required][0]}: "## {required.capitalize()}" section is empty')

    # 3. Placeholder / HTML comment / preliminary Alpha banner scan
    scan_placeholders(str(release_notes_path), lines, res)

    # 4. Verify blob/v<tag>/<path> links target v<version> and point to existing repo paths
    for lineno, line in lines:
        for match in BLOB_URL_RE.finditer(line):
            tag_ver, rel_path = match.group(1), match.group(2)
            if tag_ver != version:
                res.fail(f'{release_notes_path}:{lineno}: blob link targets v{tag_ver} instead of v{version} ({rel_path})')
            if not (root / rel_path).exists():
                res.fail(f'{release_notes_path}:{lineno}: blob link target does not exist in repo: {rel_path}')

    res.note(f'Scanned {len(lines)} lines in {release_notes_path.name}')
    return res


def suggest_iec_unit(token: str) -> str:
    lower = token.lower()
    mapping = (
        ('kilobyte', 'KiB'),
        ('megabyte', 'MiB'),
        ('gigabyte', 'GiB'),
        ('terabyte', 'TiB'),
        ('kb', 'KiB'),
        ('mb', 'MiB'),
        ('gb', 'GiB'),
        ('tb', 'TiB'),
    )
    for prefix, replacement in mapping:
        if lower.startswith(prefix):
            suffix = token[len(prefix):] if len(prefix) == 2 else ''
            return replacement + suffix
    return 'KiB/MiB/GiB'


def scan_binary_units_lines(label: str, lines: list[tuple[int, str]], result: CheckResult) -> None:
    for lineno, raw in lines:
        cleaned = URL_RE.sub('', raw)
        for pattern in (DECIMAL_UNIT_RE, SPELLED_DECIMAL_UNIT_RE):
            for match in pattern.finditer(cleaned):
                tok = match.group(0)
                result.fail(
                    f'{label}:{lineno}: decimal unit {tok!r} violates KiB/MiB/GiB rule (use {suggest_iec_unit(tok)})'
                )


def check_binary_units(root: Path, version: str, release_notes_path: Path) -> CheckResult:
    res = CheckResult('binary-units')
    scanned_files = 0

    markdown_targets: list[Path] = [
        root / 'README.md',
        release_notes_path,
        root / 'docs' / 'releases' / f'release-runbook-{version}.md',
        root / 'docs' / 'Help.md',
        root / 'docs' / 'Downloader.md',
        root / 'docs' / 'marketplace' / 'README.md',
    ]
    for folder in (root / 'docs' / 'user-guide', root / 'docs' / 'help'):
        if folder.is_dir():
            markdown_targets.extend(sorted(folder.glob('*.md')))

    seen_paths: set[Path] = set()
    for path in markdown_targets:
        if not path.is_file():
            continue
        resolved = path.resolve()
        if resolved in seen_paths:
            continue
        seen_paths.add(resolved)
        scanned_files += 1
        rel = str(path.relative_to(root)) if path.is_relative_to(root) else str(path)
        text = path.read_text(encoding='utf-8')
        scan_binary_units_lines(rel, list(enumerate(text.splitlines(), 1)), res)

    # CHANGELOG.md: only scan the target release section (historical sections document the 1.0/1.1 MB->MiB migration)
    changelog_path = root / 'CHANGELOG.md'
    if changelog_path.is_file():
        scanned_files += 1
        cl_text = changelog_path.read_text(encoding='utf-8')
        for sec in parse_changelog_sections(cl_text):
            if sec['token'] in (version, f'v{version}'):
                scan_binary_units_lines('CHANGELOG.md', [(int(sec['line']), str(sec['raw_heading'])), *sec['body_lines']], res)

    # Localization packs (.json string values)
    packs_dir = root / 'Desktop' / 'Localization' / 'Packs'
    if packs_dir.is_dir():
        for pack in sorted(packs_dir.glob('*.json')):
            scanned_files += 1
            rel = str(pack.relative_to(root))
            try:
                doc = json.loads(pack.read_text(encoding='utf-8'))
            except Exception as exc:
                res.fail(f'{rel}: invalid JSON: {exc}')
                continue
            strings = doc.get('strings') if isinstance(doc, dict) else None
            if isinstance(strings, dict):
                for key, val in strings.items():
                    if not isinstance(val, str):
                        continue
                    cleaned = URL_RE.sub('', val)
                    for pattern in (DECIMAL_UNIT_RE, SPELLED_DECIMAL_UNIT_RE):
                        for match in pattern.finditer(cleaned):
                            tok = match.group(0)
                            res.fail(
                                f'{rel}[{key}]: decimal unit {tok!r} violates KiB/MiB/GiB rule (use {suggest_iec_unit(tok)})'
                            )

    # Built-in C# localization catalogs (display string literals, excluding comments and dotted resource keys)
    loc_dir = root / 'Desktop' / 'Localization'
    if loc_dir.is_dir():
        dotted_key_re = re.compile(r'^[A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)+$')
        for cs_path in sorted(loc_dir.glob('*.cs')):
            scanned_files += 1
            rel = str(cs_path.relative_to(root))
            for lineno, line in enumerate(cs_path.read_text(encoding='utf-8').splitlines(), 1):
                stripped = line.lstrip()
                if stripped.startswith('//'):
                    continue
                literals = re.findall(r'"((?:[^"\\]|\\.)*)"', line)
                # In ("key", "en", "de") catalog tuples, skip the first element (resource key)
                if stripped.startswith('("') and len(literals) >= 2:
                    literals = literals[1:]
                for lit in literals:
                    if dotted_key_re.fullmatch(lit):
                        continue
                    cleaned = URL_RE.sub('', lit)
                    for pattern in (DECIMAL_UNIT_RE, SPELLED_DECIMAL_UNIT_RE):
                        for match in pattern.finditer(cleaned):
                            tok = match.group(0)
                            res.fail(
                                f'{rel}:{lineno}: decimal unit {tok!r} in localization literal violates KiB/MiB/GiB rule '
                                f'(use {suggest_iec_unit(tok)})'
                            )

    res.note(f'Scanned {scanned_files} release documentation and localization files for KiB/MiB/GiB compliance')
    return res


def xml_local_name(tag: str) -> str:
    return tag.rsplit('}', 1)[-1]


def check_nupkg_directory(directory: Path, version: str, label: str, result: CheckResult) -> None:
    if not directory.is_dir() or directory.is_symlink():
        result.fail(f'{label}: package directory does not exist or is a symlink: {directory}')
        return
    for pkg_id in PACKAGE_IDS:
        nupkg = directory / f'{pkg_id}.{version}.nupkg'
        if not nupkg.is_file() or nupkg.is_symlink():
            result.fail(f'{label}: missing expected NuGet package {nupkg.name}')
            continue
        try:
            with zipfile.ZipFile(nupkg, 'r') as archive:
                nuspecs = [name for name in archive.namelist() if name.endswith('.nuspec') and '/' not in name]
                if len(nuspecs) != 1:
                    result.fail(f'{label}: {nupkg.name} expected 1 root .nuspec, found {len(nuspecs)}')
                    continue
                nuspec_root = ET.fromstring(archive.read(nuspecs[0]))
        except Exception as exc:
            result.fail(f'{label}: failed to inspect {nupkg.name}: {exc}')
            continue
        metadata = next((child for child in nuspec_root if xml_local_name(child.tag) == 'metadata'), None)
        if metadata is None:
            result.fail(f'{label}: {nupkg.name} .nuspec missing <metadata>')
            continue
        meta_id = next(((child.text or '').strip() for child in metadata if xml_local_name(child.tag) == 'id'), '')
        meta_ver = next(((child.text or '').strip() for child in metadata if xml_local_name(child.tag) == 'version'), '')
        if meta_id != pkg_id:
            result.fail(f'{label}: {nupkg.name} .nuspec <id> is {meta_id!r}, expected {pkg_id!r}')
        if meta_ver != version:
            result.fail(f'{label}: {nupkg.name} .nuspec <version> is {meta_ver!r}, expected {version!r}')
        for elem in metadata.iter():
            if xml_local_name(elem.tag) == 'dependency':
                dep_id = elem.attrib.get('id', '')
                dep_ver = elem.attrib.get('version', '').strip()
                if dep_id in PACKAGE_IDS:
                    lower_bound = dep_ver.lstrip('[(').split(',', 1)[0].rstrip('])').strip()
                    if lower_bound != version:
                        result.fail(
                            f'{label}: {nupkg.name} internal dependency {dep_id} has version {dep_ver!r}, expected {version!r}'
                        )


def check_versions(
    root: Path,
    version: str,
    sdk_version: str,
    packages_dir: Path | None,
    candidate_dir: Path | None,
) -> CheckResult:
    res = CheckResult('versions')
    base_version = version.split('-', 1)[0]
    prerelease_suffix = version.split('-', 1)[1] if '-' in version else ''
    base_tuple = parse_semver_tuple(base_version)
    sdk_tuple = parse_semver_tuple(sdk_version)

    # 1. Directory.Build.props (central MSBuild version source)
    props_path = root / 'Directory.Build.props'
    if not props_path.is_file():
        res.fail('Directory.Build.props not found')
    else:
        try:
            props_xml = ET.parse(props_path).getroot()
        except ET.ParseError as exc:
            res.fail(f'Directory.Build.props: XML parse error: {exc}')
        else:
            version_nodes = [
                (node.text or '').strip()
                for node in props_xml.iter()
                if xml_local_name(node.tag) == 'Version'
            ]
            if version_nodes != [version]:
                res.fail(f'Directory.Build.props: expected single <Version>{version}</Version>, found {version_nodes!r}')

    # Ensure no nested Directory.Build.props overrides product version outside intentional legacy fixtures/samples
    ignored_roots = {'.git', 'bin', 'obj', 'artifacts', 'samples'}
    for nested in sorted(root.rglob('Directory.Build.props')):
        if nested == props_path:
            continue
        rel_parts = nested.relative_to(root).parts
        if any(part in ignored_roots for part in rel_parts):
            continue
        if len(rel_parts) >= 2 and rel_parts[0] == 'tests' and rel_parts[1].lower() == 'fixtures':
            continue
        try:
            nested_xml = ET.parse(nested).getroot()
        except ET.ParseError as exc:
            res.fail(f'{nested.relative_to(root)}: XML parse error: {exc}')
            continue
        for node in nested_xml.iter():
            tag = xml_local_name(node.tag)
            val = (node.text or '').strip()
            if tag in ('Version', 'PackageVersion') and val != version:
                res.fail(f'{nested.relative_to(root)}: overrides <{tag}>{val}</{tag}> != {version}')
            elif tag == 'VersionPrefix' and val != base_version:
                res.fail(f'{nested.relative_to(root)}: overrides <VersionPrefix>{val}</VersionPrefix> != {base_version}')
            elif tag == 'VersionSuffix' and val != prerelease_suffix:
                res.fail(f'{nested.relative_to(root)}: overrides <VersionSuffix>{val}</VersionSuffix> != {prerelease_suffix!r}')

    # 2. Core product, NuGet package, host/compiler, and bundled plugin .csproj files
    required_projects: dict[str, str | None] = {
        'MeowChan.csproj': None,
        'libmeowchan/libmeowchan.csproj': 'libmeowchan',
        'MeowChan.PluginSdk/MeowChan.PluginSdk.csproj': 'MeowChan.PluginSdk',
        'MeowChan.PluginHost/MeowChan.PluginHost.csproj': 'MeowChan.PluginHost',
        'MeowChan.PluginWorker/MeowChan.PluginWorker.csproj': None,
        'MeowChan.PluginCompiler/MeowChan.PluginCompiler.csproj': None,
    }
    csproj_targets: list[tuple[Path, str | None]] = []
    for rel, expected_pkg_id in required_projects.items():
        path = root / rel
        if not path.is_file():
            res.fail(f'Missing required project file: {rel}')
        else:
            csproj_targets.append((path, expected_pkg_id))

    for plugin_group in ('Official', 'Examples'):
        group_dir = root / 'plugins' / plugin_group
        if group_dir.is_dir():
            for csproj in sorted(group_dir.glob('*/*.csproj')):
                csproj_targets.append((csproj, None))

    checked_projects = 0
    for csproj_path, expected_pkg_id in csproj_targets:
        rel = str(csproj_path.relative_to(root))
        try:
            proj_xml = ET.parse(csproj_path).getroot()
        except ET.ParseError as exc:
            res.fail(f'{rel}: XML parse error: {exc}')
            continue
        checked_projects += 1
        pkg_ids: list[str] = []
        for node in proj_xml.iter():
            tag = xml_local_name(node.tag)
            val = (node.text or '').strip()
            if tag == 'PackageId':
                pkg_ids.append(val)
            elif tag in ('Version', 'PackageVersion', 'InformationalVersion') and val != version:
                res.fail(f'{rel}: <{tag}>{val}</{tag}> does not match target version {version}')
            elif tag == 'VersionPrefix' and val != base_version:
                res.fail(f'{rel}: <VersionPrefix>{val}</VersionPrefix> does not match {base_version}')
            elif tag == 'VersionSuffix' and val != prerelease_suffix:
                res.fail(f'{rel}: <VersionSuffix>{val}</VersionSuffix> does not match {prerelease_suffix!r}')
            elif tag in ('AssemblyVersion', 'FileVersion') and val not in (base_version, f'{base_version}.0'):
                res.fail(f'{rel}: <{tag}>{val}</{tag}> does not match {base_version}(.0)')
        if expected_pkg_id is not None and pkg_ids != [expected_pkg_id]:
            res.fail(f'{rel}: expected <PackageId>{expected_pkg_id}</PackageId>, found {pkg_ids!r}')

    # Project dependencies in NuGet lock files use the package version, independent of the SDK contract.
    project_refs = 0
    for pattern in ('packages*.lock.json', 'tests/*/packages*.lock.json'):
        for lock in sorted(root.glob(pattern)):
            try:
                for target in read_json_strict(lock)['dependencies'].values():
                    for entry in target.values():
                        if entry.get('type') != 'Project':
                            continue
                        for package, constraint in entry.get('dependencies', {}).items():
                            if package in PACKAGE_IDS:
                                project_refs += 1
                                if constraint != f'[{version}, )':
                                    res.fail(f'{lock.relative_to(root)}: {package} requires {constraint}, expected [{version}, )')
            except (OSError, ValueError, KeyError, TypeError, AttributeError) as exc:
                res.fail(f'Cannot verify {lock.relative_to(root)}: {exc}')
    res.note(f'Checked {project_refs} locked project dependencies')

    # 3. SDK contract and profile upgrade constants
    sdk_contract = root / 'MeowChan.PluginSdk' / 'SdkContract.cs'
    if sdk_contract.is_file():
        sdk_text = sdk_contract.read_text(encoding='utf-8')
        matches = re.findall(r'public\s+const\s+string\s+Version\s*=\s*"([^"]+)"\s*;', sdk_text)
        if matches != [sdk_version]:
            res.fail(
                f'MeowChan.PluginSdk/SdkContract.cs: expected Version = "{sdk_version}", found {matches!r}'
            )

    sdk_shipped = root / 'MeowChan.PluginSdk' / 'PublicAPI.Shipped.txt'
    if sdk_shipped.is_file():
        shipped_matches = re.findall(
            r'const MeowChan\.PluginSdk\.SdkContract\.Version = "([^"]+)" -> string!',
            sdk_shipped.read_text(encoding='utf-8'),
        )
        if shipped_matches and shipped_matches != [sdk_version]:
            res.fail(
                f'MeowChan.PluginSdk/PublicAPI.Shipped.txt: SdkContract.Version is {shipped_matches!r}, expected {sdk_version!r}'
            )

    profile_version = f'{base_tuple[0]}.{base_tuple[1]}.0'
    profile_manifest = root / 'libmeowchan' / 'Persistence' / 'ProfileManifest.cs'
    if profile_manifest.is_file():
        cur_matches = re.findall(
            r'private\s+const\s+string\s+Current\s*=\s*"([^"]+)"\s*;',
            profile_manifest.read_text(encoding='utf-8'),
        )
        if cur_matches != [profile_version]:
            res.fail(
                f'libmeowchan/Persistence/ProfileManifest.cs: expected Current = "{profile_version}", found {cur_matches!r}'
            )

    profile_upgrade = root / 'libmeowchan' / 'Persistence' / 'ProfileUpgrade.cs'
    if profile_upgrade.is_file():
        suf_matches = re.findall(
            r'private\s+const\s+string\s+GenerationSuffix\s*=\s*"([^"]+)"\s*;',
            profile_upgrade.read_text(encoding='utf-8'),
        )
        expected_suffix = f'.{profile_version}'
        if suf_matches != [expected_suffix]:
            res.fail(
                f'libmeowchan/Persistence/ProfileUpgrade.cs: expected GenerationSuffix = "{expected_suffix}", found {suf_matches!r}'
            )

    metainfo = root / 'packaging/linux/org.meowchan.desktop.metainfo.xml'
    try:
        latest = ET.parse(metainfo).find('releases/release')
        if latest is None or latest.get('version') != base_version:
            res.fail(f'{metainfo}: expected first release {base_version}')
        elif latest.findtext('url') != f'https://github.com/{REPO_OWNER_NAME}/releases/tag/v{base_version}':
            res.fail(f'{metainfo}: wrong release URL for {base_version}')
        else:
            changelog = (root / 'CHANGELOG.md').read_text(encoding='utf-8-sig')
            date = latest.get('date', '')
            if not re.fullmatch(r'\d{4}-\d{2}-\d{2}', date) or f'## {version} – {date}' not in changelog.splitlines():
                res.fail(f'{metainfo}: release date {date!r} does not match CHANGELOG.md for {version}')
    except (OSError, ET.ParseError) as exc:
        res.fail(f'Cannot verify AppStream release: {exc}')

    # 4. Marketplace index & public plugin inventory metadata
    marketplace_index = root / 'docs' / 'marketplace' / 'index.json'
    if marketplace_index.is_file():
        try:
            mp = read_json_strict(marketplace_index)
        except Exception as exc:
            res.fail(f'docs/marketplace/index.json: invalid JSON: {exc}')
        else:
            entries = mp.get('entries') if isinstance(mp, dict) else None
            if not isinstance(entries, list):
                res.fail('docs/marketplace/index.json: missing "entries" list')
            else:
                for idx, entry in enumerate(entries):
                    if not isinstance(entry, dict):
                        continue
                    entry_id = entry.get('id', f'#{idx}')
                    min_app = entry.get('minAppVersion')
                    if isinstance(min_app, str):
                        try:
                            if parse_semver_tuple(min_app) > base_tuple:
                                res.fail(
                                    f'docs/marketplace/index.json[{entry_id}]: minAppVersion {min_app!r} exceeds release {base_version!r}'
                                )
                        except ValueError as exc:
                            res.fail(f'docs/marketplace/index.json[{entry_id}]: invalid minAppVersion: {exc}')
                    min_sdk = entry.get('minSdkVersion')
                    if isinstance(min_sdk, str):
                        try:
                            if parse_semver_tuple(min_sdk) > sdk_tuple:
                                res.fail(
                                    f'docs/marketplace/index.json[{entry_id}]: minSdkVersion {min_sdk!r} exceeds SDK {sdk_version!r}'
                                )
                        except ValueError as exc:
                            res.fail(f'docs/marketplace/index.json[{entry_id}]: invalid minSdkVersion: {exc}')

    plugin_inv = root / 'docs' / 'releases' / 'public-plugin-inventory.md'
    if plugin_inv.is_file():
        inv_text = plugin_inv.read_text(encoding='utf-8')
        build_ver = re.search(r'The MeowChan ([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?) build', inv_text)
        if not build_ver:
            res.fail('docs/releases/public-plugin-inventory.md: missing "The MeowChan <version> build" statement')
        elif build_ver.group(1) not in (version, base_version):
            res.fail(
                f'docs/releases/public-plugin-inventory.md: references MeowChan {build_ver.group(1)!r}, expected {version!r}'
            )

    # 5. Optional .nupkg inspection (--packages-dir and/or --candidate-dir)
    if packages_dir is not None:
        check_nupkg_directory(packages_dir, version, f'packages-dir ({packages_dir})', res)
    if candidate_dir is not None:
        check_nupkg_directory(candidate_dir, version, f'candidate-dir ({candidate_dir})', res)

    res.note(f'Verified central Directory.Build.props and {checked_projects} product/package/plugin .csproj files')
    return res


def check_changelog(root: Path, version: str, release_notes_path: Path) -> CheckResult:
    res = CheckResult('changelog')
    changelog_path = root / 'CHANGELOG.md'
    if not changelog_path.is_file():
        res.fail(f'CHANGELOG.md not found at {changelog_path}')
        return res

    # Verify MeowChan.csproj embeds CHANGELOG.md for About -> What's new
    app_csproj = root / 'MeowChan.csproj'
    if app_csproj.is_file():
        try:
            app_xml = ET.parse(app_csproj).getroot()
        except ET.ParseError as exc:
            res.fail(f'MeowChan.csproj: XML parse error while checking EmbeddedResource: {exc}')
        else:
            embedded = any(
                xml_local_name(node.tag) == 'EmbeddedResource'
                and node.attrib.get('Include') == 'CHANGELOG.md'
                and node.attrib.get('LogicalName') == 'MeowChan.CHANGELOG.md'
                for node in app_xml.iter()
            )
            if not embedded:
                res.fail(
                    'MeowChan.csproj: missing <EmbeddedResource Include="CHANGELOG.md" LogicalName="MeowChan.CHANGELOG.md" /> '
                    '(required for About -> What\'s new)'
                )

    text = changelog_path.read_text(encoding='utf-8-sig')
    sections = parse_changelog_sections(text)
    if not sections:
        res.fail('CHANGELOG.md: no "## <version>" release sections found')
        return res

    matching = [sec for sec in sections if sec['token'] in (version, f'v{version}')]
    if not matching:
        res.fail(f'CHANGELOG.md: missing "## {version}" section (AboutReleaseNotes will show fallback text)')
        return res
    if len(matching) > 1:
        lines_str = ', '.join(str(sec['line']) for sec in matching)
        res.fail(f'CHANGELOG.md: duplicate "## {version}" sections at lines {lines_str}')

    top = sections[0]
    target = matching[0]
    if top['line'] != target['line']:
        res.fail(
            f'CHANGELOG.md:{target["line"]}: "## {version}" must be the first release section '
            f'(found {top["raw_heading"]!r} first at line {top["line"]})'
        )

    heading_text = str(target['heading'])
    heading_line = int(target['line'])
    draft_hit = CHANGELOG_HEADING_DRAFT_RE.search(heading_text)
    if draft_hit:
        res.fail(f'CHANGELOG.md:{heading_line}: release heading contains draft/planned marker {draft_hit.group(0)!r}')

    body_lines: list[tuple[int, str]] = list(target['body_lines'])
    body_text = '\n'.join(line for _, line in body_lines).strip()
    if not body_text:
        res.fail(f'CHANGELOG.md:{heading_line}: "## {version}" section body is empty')
        return res

    bullets = [line for _, line in body_lines if line.startswith('- ')]
    if not bullets:
        res.fail(f'CHANGELOG.md:{heading_line}: "## {version}" section must contain at least one "- " bullet item')

    # Scan heading and body for unresolved placeholders / HTML comments / Alpha banners
    scan_placeholders('CHANGELOG.md', [(heading_line, str(target['raw_heading'])), *body_lines], res)

    # Validate any local markdown links inside the target changelog section
    for lineno, line in body_lines:
        for _label, href in MD_LINK_RE.findall(line):
            if href.startswith(('http://', 'https://', 'mailto:', '#')):
                continue
            target_part, has_hash, anchor = href.partition('#')
            target_file = root / target_part
            if target_part == f'docs/releases/v{version}.md' and release_notes_path.is_file():
                target_file = release_notes_path
            if not target_file.exists():
                res.fail(f'CHANGELOG.md:{lineno}: broken local link {href!r}')
            elif has_hash and anchor and target_file.is_file() and target_file.suffix.lower() == '.md':
                if anchor not in markdown_heading_slugs(target_file.read_text(encoding='utf-8')):
                    res.fail(f'CHANGELOG.md:{lineno}: broken local anchor {href!r}')

    res.note(f'Verified topmost CHANGELOG.md section "## {heading_text}" ({len(bullets)} bullet items)')
    return res


def build_arg_parser(default_root: Path) -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog='scripts/release/check-1.2.1.sh',
        description='Offline pre-release verification for MeowChan patch releases.',
    )
    parser.add_argument('--root', type=Path, default=default_root, help='Repository root to inspect')
    parser.add_argument('--version', default='1.2.1', help='Target release version (default: %(default)s)')
    parser.add_argument('--sdk-version', default=None, help='Expected PluginSdk contract version (default: <major>.<minor>.0)')
    parser.add_argument('--release-notes', type=Path, default=None, help='Path to release notes file (default: <root>/docs/releases/v<VERSION>.md)')
    parser.add_argument('--staged-dir', type=Path, default=None, help='Optional staged release directory (e.g. $W/staged)')
    parser.add_argument('--candidate-dir', type=Path, default=None, help='Optional stable candidate directory (e.g. $W/candidate)')
    parser.add_argument('--packages-dir', type=Path, default=None, help='Optional directory containing release .nupkg files')
    parser.add_argument('--no-verify-hashes', action='store_true', help='Skip SHA-256 file hashing for --staged-dir/--candidate-dir')
    parser.add_argument(
        '--check',
        action='append',
        choices=ALL_CHECKS,
        dest='checks',
        help='Run only selected check(s); may be repeated',
    )
    parser.add_argument('--json', action='store_true', dest='json_output', help='Print structured JSON report to stdout')
    return parser


def main(argv: list[str]) -> int:
    default_root = Path(argv[0]).resolve()
    script_repo_root = Path(argv[1]).resolve().parents[1]
    parser = build_arg_parser(default_root)
    args = parser.parse_args(argv[2:])

    if not SEMVER_RE.fullmatch(args.version):
        parser.error(f'Invalid --version value: {args.version!r}')
    major, minor, _patch = parse_semver_tuple(args.version.split('-', 1)[0])
    sdk_version = args.sdk_version or f'{major}.{minor}.0'
    if not SEMVER_RE.fullmatch(sdk_version):
        parser.error(f'Invalid --sdk-version value: {sdk_version!r}')

    root = args.root.resolve()
    if not root.is_dir():
        print(f'ERROR: Repository root does not exist: {root}', file=sys.stderr)
        return 2

    release_notes_path = (
        args.release_notes.resolve()
        if args.release_notes is not None
        else (root / 'docs' / 'releases' / f'v{args.version}.md')
    )
    selected_checks = list(dict.fromkeys(args.checks)) if args.checks else list(ALL_CHECKS)

    expected_public: list[str] = []
    public_source = root / 'scripts' / 'assemble-video-sources.py'
    public_load_error: str | None = None
    if any(c in selected_checks for c in ('asset-names', 'readme-badges')):
        try:
            expected_public, public_source = load_public_names(root, script_repo_root, args.version)
        except Exception as exc:
            public_load_error = str(exc)

    results: list[CheckResult] = []
    for name in selected_checks:
        if name in ('asset-names', 'readme-badges') and public_load_error is not None:
            r = CheckResult(name)
            r.fail(f'Failed to load public_names({args.version!r}): {public_load_error}')
            results.append(r)
            continue
        if name == 'asset-names':
            results.append(
                check_asset_names(
                    root=root,
                    version=args.version,
                    expected_public=expected_public,
                    public_source=public_source,
                    release_notes_path=release_notes_path,
                    staged_dir=args.staged_dir.resolve() if args.staged_dir else None,
                    candidate_dir=args.candidate_dir.resolve() if args.candidate_dir else None,
                    verify_hashes=not args.no_verify_hashes,
                )
            )
        elif name == 'readme-badges':
            results.append(check_readme_badges(root, args.version, expected_public, release_notes_path))
        elif name == 'release-notes':
            results.append(check_release_notes(root, args.version, release_notes_path))
        elif name == 'binary-units':
            results.append(check_binary_units(root, args.version, release_notes_path))
        elif name == 'versions':
            results.append(
                check_versions(
                    root=root,
                    version=args.version,
                    sdk_version=sdk_version,
                    packages_dir=args.packages_dir.resolve() if args.packages_dir else None,
                    candidate_dir=args.candidate_dir.resolve() if args.candidate_dir else None,
                )
            )
        elif name == 'changelog':
            results.append(check_changelog(root, args.version, release_notes_path))

    passed_all = all(r.passed for r in results)
    if args.json_output:
        payload = {
            'schema': 'meowchan.release-check.v1',
            'version': args.version,
            'sdk_version': sdk_version,
            'root': str(root),
            'release_notes': str(release_notes_path),
            'passed': passed_all,
            'checks': [
                {
                    'name': r.name,
                    'passed': r.passed,
                    'errors': r.errors,
                    'notes': r.notes,
                }
                for r in results
            ],
        }
        print(json.dumps(payload, indent=2, ensure_ascii=False))
    else:
        print(f'MeowChan {args.version} release check ({root})')
        for r in results:
            status = 'PASS' if r.passed else 'FAIL'
            print(f'[{status}] {r.name}')
            for note in r.notes:
                print(f'  info: {note}')
            for err in r.errors:
                print(f'  error: {err}')
        passed_count = sum(1 for r in results if r.passed)
        total_errors = sum(len(r.errors) for r in results)
        summary = 'PASSED' if passed_all else 'FAILED'
        print(f'Summary: {summary} ({passed_count}/{len(results)} checks passed, {total_errors} error(s))')

    return 0 if passed_all else 1


if __name__ == '__main__':
    raise SystemExit(main(sys.argv[1:]))
PY
