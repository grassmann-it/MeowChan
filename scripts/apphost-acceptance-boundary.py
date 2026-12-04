#!/usr/bin/env python3
"""Fail-closed routing guard for NON-SHIPPING Debug apphost acceptance.

This capability/configuration preflight inspects the product assembly in thin
and single-file packages. ReleaseAssemblyBoundaryTests checks PE metadata.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import mmap
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import zipfile
import zlib

SWITCHES = {
    'macos-apphost-smoke.py': '--smoke-startup-seconds',
    'apphost-playback-smoke.py': '--smoke-playback-webm',
    'apphost-workflow-smoke.py': '--smoke-workflow',
    'apphost-plugin-workflow-smoke.py': '--smoke-plugin-workflow',
    'apphost-source-activation-smoke.py': '--smoke-source-activation',
    'apphost-integrity-process-smoke.py': '--smoke-source-policy-process',
    'apphost-video-error-smoke.py': '--smoke-video-error',
}

BUNDLE_SIGNATURE = bytes.fromhex('8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae')
MAX_BUNDLE_ENTRY_BYTES = 512 * 1024 ** 2
MAX_BUNDLE_BYTES = 4 * 1024 ** 3


def bundle_manifest(data):
    """Read the .NET v6 bundle manifest. A zero or absent offset denotes a thin host."""
    marker = data.find(BUNDLE_SIGNATURE)
    if marker < 0:
        return None
    if marker < 8 or data.find(BUNDLE_SIGNATURE, marker + 1) >= 0:
        raise ValueError('Ambiguous apphost bundle marker')
    header, = struct.unpack_from('<q', data, marker - 8)
    if header == 0:
        return None
    first_payload = marker + len(BUNDLE_SIGNATURE)
    if not first_payload <= header < len(data):
        raise ValueError('Bundle header does not follow apphost marker')
    cursor = header

    def read(fmt):
        nonlocal cursor
        size = struct.calcsize(fmt)
        if cursor + size > len(data):
            raise ValueError('Bundle header outside apphost')
        value = struct.unpack_from(fmt, data, cursor)
        cursor += size
        return value

    def read_string():
        nonlocal cursor
        length = 0
        for shift in range(0, 35, 7):
            byte, = read('<B')
            length |= (byte & 127) << shift
            if not byte & 128:
                break
        else:
            raise ValueError('Bundle string length invalid')
        if not 0 < length <= 4096 or cursor + length > len(data):
            raise ValueError('Bundle string outside header')
        value = data[cursor:cursor + length].decode('utf-8')
        cursor += length
        return value

    major, minor, count = read('<IIi')
    if (major, minor) != (6, 0) or not 0 < count <= 20000:
        raise ValueError('Unsupported .NET bundle header')
    bundle_id = read_string()
    deps_offset, deps_size, config_offset, config_size, flags = read('<qqqqQ')
    if flags & ~1:
        raise ValueError('Unsupported .NET bundle flags')
    entries, spans, total_bytes = {}, [], 0
    for _ in range(count):
        offset, size, compressed, kind = read('<qqqB')
        name = read_string()
        length = compressed or size
        if (name in entries or not 0 <= kind <= 5 or offset < first_payload
                or not 0 <= size <= MAX_BUNDLE_ENTRY_BYTES
                or not 0 <= compressed <= MAX_BUNDLE_ENTRY_BYTES or offset + length > header):
            raise ValueError('Invalid or duplicate .NET bundle entry')
        total_bytes += size
        if total_bytes > MAX_BUNDLE_BYTES:
            raise ValueError('Bundle payload exceeds bounds')
        if length:
            spans.append((offset, offset + length))
        entries[name] = {'path': name, 'type': kind, 'offset': offset, 'bytes': size,
                         'compressedBytes': compressed}
    spans.sort()
    if any(left[1] > right[0] for left, right in zip(spans, spans[1:])):
        raise ValueError('Overlapping .NET bundle entries')
    for name, offset, size, kind in (('MeowChan.deps.json', deps_offset, deps_size, 3),
                                     ('MeowChan.runtimeconfig.json', config_offset, config_size, 4)):
        entry = entries.get(name, {})
        if (entry.get('offset') != offset or entry.get('bytes') != size
                or entry.get('type') != kind or entry.get('compressedBytes') != 0):
            raise ValueError('Bundle runtime metadata header/entry mismatch')
    return {'majorVersion': major, 'minorVersion': minor, 'bundleId': bundle_id, 'entries': entries}


def bundle_entry_payload(data, entry):
    offset, size, compressed = entry['offset'], entry['bytes'], entry['compressedBytes']
    raw = data[offset:offset + (compressed or size)]
    if compressed:
        # .NET DeflateStream writes raw DEFLATE without a zlib wrapper.
        inflater = zlib.decompressobj(-zlib.MAX_WBITS)
        try:
            raw = inflater.decompress(raw, size + 1)
        except zlib.error as error:
            raise ValueError('Invalid compressed bundle entry') from error
        if not inflater.eof or inflater.unused_data or inflater.unconsumed_tail:
            raise ValueError('Invalid/oversized compressed bundle entry')
    if len(raw) != size:
        raise ValueError('Bundle entry size mismatch')
    return raw


def sha256(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def managed_payload(apphost):
    """Read the product assembly selected by a thin or single-file host."""
    apphost = Path(apphost).resolve(strict=True)
    if apphost.name == 'AppRun':
        return managed_payload(apphost.parent / 'usr/lib/meowchan/MeowChan')
    if apphost.suffix == '.AppImage':
        # No FUSE/desktop/network; extract only the product for capability inspection.
        with tempfile.TemporaryDirectory(prefix='meowchan-debug-preflight-') as temporary:
            subprocess.run([str(apphost), '--appimage-extract', 'usr/lib/meowchan/MeowChan'],
                           cwd=temporary, check=True, stdout=subprocess.DEVNULL, timeout=120)
            return managed_payload(Path(temporary) / 'squashfs-root/usr/lib/meowchan/MeowChan')
    with apphost.open('rb') as stream:
        if not stream.read(1):
            raise ValueError('Empty apphost')
        with mmap.mmap(stream.fileno(), 0, access=mmap.ACCESS_READ) as data:
            bundle = bundle_manifest(data)
            if bundle is not None:
                entry = bundle['entries'].get('MeowChan.dll')
                if entry is None or entry['type'] != 1:
                    raise ValueError('MeowChan.dll assembly missing from apphost bundle')
                return bundle_entry_payload(data, entry)

    candidates = [apphost.with_name('MeowChan.dll')]
    if apphost.parent.name == 'MacOS':
        candidates.insert(0, apphost.parent.parent / 'Resources/application/MeowChan.dll')
    for path in candidates:
        if path.is_file():
            return path.read_bytes()
    raise ValueError('MeowChan.dll missing from thin apphost layout')


def require_debug_payload(payload, switch):
    if (b'RunDevelopmentHost' not in payload
            or b'\x01\x00\x05Debug\x00\x00' not in payload
            or switch.encode('utf-16-le') not in payload):
        raise ValueError('In-app acceptance requires a separate Debug apphost containing '
                         + switch + '; never pass a shipping Release archive. See docs/smoke-release-boundary.md')


def require_debug(apphost, runner):
    switch = SWITCHES[Path(runner).name]
    require_debug_payload(managed_payload(apphost), switch)
    return {'acceptanceConfiguration': 'Debug', 'shippingArtifactExecuted': False,
            'switch': switch, 'apphostSha256': sha256(apphost)}


def require_release_payload(payload):
    if (b'\x01\x00\x07Release\x00\x00' not in payload or b'RunDevelopmentHost' in payload
            or '--smoke-'.encode('utf-16-le') in payload):
        raise ValueError('Shipping artifacts must be Release without in-app acceptance switches')


def require_release(apphost):
    require_release_payload(managed_payload(apphost))


def dry_run(argv, runner):
    """--dry-run APPHOST validates routing without starting a UI or running scenes.

    It intentionally needs no archive, provenance, fixture or desktop arguments;
    real runs still validate all of those with the original parsers/assertions.
    """
    argv = list(sys.argv[1:] if argv is None else argv)
    if '--dry-run' not in argv:
        return False
    parser = argparse.ArgumentParser(description='Debug acceptance routing preflight only; not an acceptance pass')
    parser.add_argument('apphost', type=Path)
    parser.add_argument('--dry-run', action='store_true')
    args = parser.parse_args(argv)
    proof = require_debug(args.apphost, runner)
    print(json.dumps(dict(proof, dryRun=True, acceptanceExecuted=False,
                          command=[str(args.apphost.resolve()), proof['switch'], '<scene arguments>']), indent=2))
    return True


def validate_macos_release(packages, evidence, version, runtime, commit):
    """Retain every Release DMG/ZIP/signature assertion separately from Debug UI proof."""
    packages, evidence = Path(packages), Path(evidence)
    if (evidence / 'source.txt').read_text().strip() != commit:
        raise ValueError('Release package source mismatch')
    if (evidence / 'version.txt').read_text().strip() != version:
        raise ValueError('Release package version mismatch')
    dmg = packages / f'MeowChan-{version}-{runtime}.dmg'
    archive = packages / f'MeowChan-{version}-{runtime}.zip'
    digest = sha256(dmg)
    report = json.loads((evidence / 'dmg.json').read_text())
    signatures = json.loads((evidence / 'signatures.json').read_text())
    if (report['runtime'] != runtime or report['dmg'] != dmg.name or report['dmgSha256'] != digest
            or (evidence / 'archive.sha256').read_text().split()[0] != digest
            or report['mountedAndCopied'] is not True or report['applicationsShortcut'] != '/Applications'
            or report['sourceSignatures']['files'] != report['copiedSignatures']['files']
            or signatures['runtime'] != runtime or signatures['files'] != report['copiedSignatures']['files']
            or not all(signatures[key] is True for key in ('signatures_verified', 'dependency_closure', 'coreclr_entitlements_verified'))):
        raise ValueError('Release DMG/signature/closure evidence mismatch')
    with zipfile.ZipFile(archive) as package:
        for name, expected in signatures['files'].items():
            if hashlib.sha256(package.read('MeowChan.app/' + name)).hexdigest() != expected:
                raise ValueError('Release ZIP/signature evidence mismatch: ' + name)
        host_hash = hashlib.sha256(package.read('MeowChan.app/Contents/MacOS/MeowChan')).hexdigest()
        if host_hash != report['apphostSha256']:
            raise ValueError('Release DMG apphost differs from inventory ZIP')
        product = package.read('MeowChan.app/Contents/Resources/application/MeowChan.dll')
        require_release_payload(product)
    return dmg, {'configuration': 'Release', 'executionClaim': False, 'dmgSha256': digest,
                 'inventoryZipSha256': sha256(archive), 'dmg': report, 'signatures': signatures}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('apphost', type=Path)
    parser.add_argument('--configuration', choices=('Debug', 'Release'), required=True)
    args = parser.parse_args()
    if args.configuration == 'Release':
        require_release(args.apphost)
    else:
        payload = managed_payload(args.apphost)
        for switch in SWITCHES.values():
            require_debug_payload(payload, switch)
    print(json.dumps({'configuration': args.configuration, 'apphostSha256': sha256(args.apphost),
                      'boundaryVerified': True, 'acceptanceExecuted': False}))
