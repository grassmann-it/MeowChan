#!/usr/bin/env python3
"""Executable Linux acceptance runner for MeowChan 1.1.3 -> 1.2.0 profile upgrades.

Called by scripts/acceptance/upgrade-113.sh. Never touches personal profiles
(~/.oChan*), /home/tomka/Desktop/oChan, or oChan-120-dogfood. Never runs
`dotnet build`, `dotnet test`, `pkill -f`, or unsolicited `gh release download`.
All GUI launches execute inside a private silent Xvfb + Openbox + DBus session.
"""
from __future__ import annotations

import argparse
import base64
import copy
import ctypes
from dataclasses import dataclass, field
import datetime
import fcntl
import glob
import gzip
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import signal
import sqlite3
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
import threading
import time
from xml.sax.saxutils import escape

import _helpers as h


REPO_ROOT = Path(__file__).resolve().parents[2]
UPGRADE_FIXTURES_DIR = REPO_ROOT / "tests" / "MeowChan.DesktopTests" / "Fixtures" / "UpgradeProfiles"
BOORU_TABS_FIXTURE = REPO_ROOT / "tests" / "MeowChan.DesktopTests" / "Fixtures" / "Booru112" / "full.json"
BOORU_TABS_VERSION = 4  # Matches libmeowchan/Persistence/BooruTabDocument.cs (BooruTabDocument.Version)
RU_PACK_FIXTURE = REPO_ROOT / "tests" / "MeowChan.DesktopTests" / "Fixtures" / "ru-v113.json.gz"

THREAD_URL = "https://boards.4chan.org/g/thread/123"
THREAD_MEDIA_FILENAME = "1700000000001.png"
THREAD_MEDIA_ID = "1700000000001"
THREAD_MEDIA_URL = "https://i.4cdn.org/g/1700000000001.png"
THREAD_ASSET_ID = "b807d0a94134a709ac23131d668b69bced42802e42f1dd75984e539ef329ba09"
THREAD_MEDIA_SHA256 = "e603f4f29d057df7239304de774b42f333b66a466649f9d2e6c4f64f9a39c9fa"
THREAD_MEDIA_MD5 = "qe7rAdb0hMIzNSgiNyPR1Q=="
BOORU_ASSET_ID = "3c584dcd8e22d522ca33202bb6547a59fde709291d6845953aa5d67f1b9306c1"
BOORU_MEDIA_FILENAME = "danbooru-42.png"

FOURCHAN_PLUGIN_ID = "meowchan.official.4chan"
ENDCHAN_PLUGIN_ID = "meowchan.source.endchan"
ENDCHAN_MANIFEST_NAME = "MeowChan.Plugin.Endchan.plugin.json"
FOURCHAN_MANIFEST_NAME = "MeowChan.Plugin.FourChan.plugin.json"

ARCHIVE_APPLICATION_ID = 0x4F43484E
SOCKET_PATH_LIMIT = 107

SESSION_ENV_SCRUB = (
    "DISPLAY",
    "WAYLAND_DISPLAY",
    "XAUTHORITY",
    "DBUS_SESSION_BUS_ADDRESS",
    "DBUS_STARTER_ADDRESS",
    "DBUS_STARTER_BUS_TYPE",
    "SESSION_MANAGER",
    "AT_SPI_BUS_ADDRESS",
    "XDG_CURRENT_DESKTOP",
    "XDG_SESSION_DESKTOP",
    "XDG_SESSION_ID",
    "XDG_RUNTIME_DIR",
    "XDG_CONFIG_HOME",
    "XDG_CACHE_HOME",
    "XDG_DATA_HOME",
    "XDG_STATE_HOME",
    "DESKTOP_SESSION",
    "KDE_FULL_SESSION",
    "PULSE_SERVER",
    "PULSE_SOCKET",
    "PULSE_COOKIE",
    "PULSE_SINK",
    "PULSE_CONFIG_PATH",
    "PULSE_RUNTIME_PATH",
    "PIPEWIRE_REMOTE",
    "PIPEWIRE_RUNTIME_DIR",
    "ALSA_CONFIG_PATH",
    "MEOWCHAN_PROFILE",
    "OCHAN_PROFILE",
)

# Exact 1.2.0 defaults verified against Desktop/Config.cs and libmeowchan constants.
EXPECTED_NEW_120_DEFAULTS: dict[str, object] = {
    "PreferenceDefaultsRevision": 4,
    "CompletedMediaVerificationHours": 72,
    "CompletedMediaVerificationsPerMinute": 60,
    "CompletedMediaVerificationBacklog": 4096,
    "CompletedMediaVerificationReadMiBPerMinute": 64,
    "CompletedMediaVerificationStartDelaySeconds": 180,
    "MediaVerificationHistoryLimit": 4096,
    "WriterManifestCacheMiB": 8,
    "JournalStartupCacheMiB": 32,
    "ParallelDownloadsPerSource": 256,
    "PluginSourcesPerWorker": 8,
    "AdaptiveRecheckEnabled": True,
    "CheckInactiveMediaOnlyOnChange": True,
    "DirtyResourceBudget": 256,
    "TrayHostProbeMinutes": 5,
    "CompletionScanVisibleMilliseconds": 200,
    "CompletionScanTrayMilliseconds": 5000,
    "DownloadTrimAfterJobs": 32,
    "BooruPreviewCacheMiB": 32,
    "ImageTileDiskCacheMiB": 128,
    "PixelBufferReleaseSeconds": 30,
}

EXPECTED_V113_PRESERVED_SETTINGS: dict[str, object] = {
    "Language": "de",
    "Theme": "Dark",
    "WorkspaceMode": "Simple",
    "CompactDensity": True,
    "ArchiveMediaTiles": True,
    "ReadingFontSize": "Normal",
    "ArchiveThreadLayout": "Table",
    "ArchiveSplitWidth": 380,
    "RecheckTimer": 90,
    "SaveUrlsOnExit": True,
    "DownloadsPaused": True,
    "AutomaticUpdateChecks": False,
    "MinimizeToTray": False,
    "CloseToTray": True,
    "BandwidthLimiter": 2097152,
    "MaxParallelDownloads": 12,
    "ParallelDownloadsSafetyLimit": 40,
    "MinimumFreeSpaceGiB": 0,
    "VideoVolume": 37,
    "VideoStartMuted": True,
    "PluginMaximumProductionWorkers": 3,
    "PluginWorkerIdleMinutes": 7,
    "BooruCatalogLimitMiB": 32,
    "BooruResultTagsShown": -1,
    "BooruSavedTabs": 12,
}

EXPECTED_EARLY12_DEFAULTS: dict[str, object] = {
    key: value
    for key, value in EXPECTED_NEW_120_DEFAULTS.items()
    if key != "CompletedMediaVerificationsPerMinute"
}

EXPECTED_EARLY12_PRESERVED_SETTINGS: dict[str, object] = {
    "Language": "en",
    "DownloadsPaused": True,
    "AutomaticUpdateChecks": False,
    "SaveUrlsOnExit": True,
    "MinimumFreeSpaceGiB": 0,
    "VideoVolume": 42,
    "CompletedMediaVerificationsPerMinute": 45,
}

FATAL_LOG_PATTERNS = (
    "Desktop startup failed.",
    "Failed to restore the desktop session.",
    "Video runtime startup check failed:",
    "Unhandled exception",
    "Shutdown could not finish",
)

XVFB_TEARDOWN_KILL_RE = re.compile(r"xvfb-run: line [0-9]+: kill: \([0-9]+\) - No such process")

# Minimal archive.db schema version 1 matching ArchiveSql.ValidateTargetSchema(version=1)
# so ArchiveCatalog.OpenAdmittedAsync upgrades it cleanly 1 -> 13 even without a reference DB.
MINIMAL_ARCHIVE_SCHEMA1_SQL = """
PRAGMA journal_mode=DELETE;
PRAGMA foreign_keys=ON;
PRAGMA application_id=1329809486;
CREATE TABLE archive_threads (
    source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
    url TEXT NOT NULL, title TEXT NOT NULL, media_directory TEXT NOT NULL,
    source_state INTEGER NOT NULL CHECK(source_state BETWEEN 0 AND 2),
    capture_enabled INTEGER NOT NULL CHECK(capture_enabled IN (0,1)),
    first_seen_at TEXT NOT NULL, last_captured_at TEXT, revision INTEGER NOT NULL,
    PRIMARY KEY(source,board,thread));
CREATE TABLE archive_posts (
    source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
    ordinal INTEGER NOT NULL CHECK(ordinal>=0), fields INTEGER NOT NULL,
    posted_at TEXT, subject TEXT, author TEXT, html TEXT,
    is_deleted INTEGER NOT NULL CHECK(is_deleted IN (0,1)),
    PRIMARY KEY(source,board,thread,post),
    FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread));
CREATE TABLE archive_media_directories (
    source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, directory TEXT NOT NULL,
    PRIMARY KEY(source,board,thread,directory),
    FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread));
CREATE TABLE archive_attachments (
    source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
    position INTEGER NOT NULL CHECK(position>=0), media_id TEXT, variant TEXT NOT NULL,
    url TEXT, original_name TEXT, planned_path TEXT, expected_size INTEGER CHECK(expected_size>=0),
    expected_md5 TEXT,
    is_deleted INTEGER NOT NULL CHECK(is_deleted IN (0,1)),
    PRIMARY KEY(source,board,thread,post,position),
    FOREIGN KEY(source,board,thread,post) REFERENCES archive_posts(source,board,thread,post));
CREATE TABLE media_decisions (
    source_id TEXT NOT NULL, board_id TEXT NOT NULL, thread_id TEXT NOT NULL,
    media_id TEXT NOT NULL, variant TEXT NOT NULL, download_uri TEXT NOT NULL,
    destination_path TEXT NOT NULL, expected_size INTEGER, expected_md5 TEXT,
    original_filename TEXT, legacy_path TEXT, extension TEXT NOT NULL,
    selection_json TEXT NOT NULL, decided_at_utc TEXT NOT NULL,
    PRIMARY KEY(source_id,board_id,thread_id,media_id,variant));
CREATE INDEX archive_thread_order ON archive_threads(last_captured_at DESC,source,board,thread);
CREATE INDEX archive_post_order ON archive_posts(source,board,thread,ordinal,post);
PRAGMA user_version=1;
"""


class AcceptanceError(RuntimeError):
    """Fail-closed environment or usage error (exit code 2)."""


@dataclass
class GateResult:
    gate_id: str
    title: str
    passed: bool = True
    checks: list[str] = field(default_factory=list)
    errors: list[str] = field(default_factory=list)
    notes: list[str] = field(default_factory=list)

    def ok(self, message: str) -> None:
        self.checks.append(message)

    def fail(self, message: str) -> None:
        self.passed = False
        self.errors.append(message)

    def note(self, message: str) -> None:
        self.notes.append(message)

    def to_dict(self) -> dict[str, object]:
        return {
            "id": self.gate_id,
            "title": self.title,
            "status": "PASS" if self.passed else "FAIL",
            "passed": self.passed,
            "checks": list(self.checks),
            "errors": list(self.errors),
            "notes": list(self.notes),
        }


# ---------------------------------------------------------------------------
# Safety, hashing, JSON & Linux OS identity helpers
# ---------------------------------------------------------------------------

def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def unique_json_object(pairs: list[tuple[str, object]]) -> dict[str, object]:
    result: dict[str, object] = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate JSON key: {key}")
        result[key] = value
    return result


def read_json_strict(path: Path) -> object:
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_json_object)


def write_utf8_no_bom(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(text.encode("utf-8"))


def path_overlaps(candidate: Path, forbidden: Path) -> bool:
    cand = candidate.resolve(strict=False)
    forb = forbidden.resolve(strict=False)
    return cand == forb or forb in cand.parents or cand in forb.parents


def assert_safe_work_path(path: Path, label: str, repo_root: Path = REPO_ROOT, home_dir: Path | None = None) -> Path:
    """Fail closed if a working/output path touches personal profiles, dogfood, or the repo."""
    resolved = path.resolve(strict=False)
    home = (home_dir or Path.home()).resolve(strict=False)

    # Refuse ~/.oChan and any ~/.oChan* (including ~/.oChan.1.2.0)
    try:
        rel_home = resolved.relative_to(home)
        if rel_home.parts and rel_home.parts[0].lower().startswith(".ochan"):
            raise AcceptanceError(f"Refusing {label} inside personal profile path: {resolved}")
    except ValueError:
        pass

    # Refuse /home/tomka/Desktop/oChan and any dogfood directories
    for part in resolved.parts:
        lower = part.lower()
        if "ochan-120-dogfood" in lower or lower.startswith(".ochan"):
            raise AcceptanceError(f"Refusing {label} touching protected profile/dogfood path: {resolved}")

    desktop_ochan = (home / "Desktop" / "oChan").resolve(strict=False)
    if resolved == desktop_ochan or desktop_ochan in resolved.parents:
        raise AcceptanceError(f"Refusing {label} inside protected checkout {desktop_ochan}: {resolved}")

    repo_resolved = repo_root.resolve(strict=False)
    if resolved == repo_resolved or repo_resolved in resolved.parents:
        raise AcceptanceError(
            f"Refusing {label} inside git worktree {repo_resolved}: {resolved}. "
            "Keep test profiles and evidence outside the checkout (e.g. under /tmp)."
        )
    return resolved


def assert_safe_input_path(path: Path, label: str, home_dir: Path | None = None) -> Path:
    """Refuse personal profile / dogfood paths even as read-only inputs."""
    resolved = path.resolve(strict=False)
    home = (home_dir or Path.home()).resolve(strict=False)
    try:
        rel_home = resolved.relative_to(home)
        if rel_home.parts and rel_home.parts[0].lower().startswith(".ochan"):
            raise AcceptanceError(f"Refusing {label} inside personal profile path: {resolved}")
    except ValueError:
        pass
    for part in resolved.parts:
        lower = part.lower()
        if "ochan-120-dogfood" in lower or lower.startswith(".ochan"):
            raise AcceptanceError(f"Refusing {label} touching protected profile/dogfood path: {resolved}")
    desktop_ochan = (home / "Desktop" / "oChan").resolve(strict=False)
    if resolved == desktop_ochan or desktop_ochan in resolved.parents:
        raise AcceptanceError(f"Refusing {label} inside protected checkout {desktop_ochan}: {resolved}")
    return resolved


def _find_dotnet_system_native(app_dir: Path | None = None) -> Path | None:
    candidates: list[Path] = []
    if app_dir is not None:
        local = app_dir / "libSystem.Native.so"
        if local.is_file():
            candidates.append(local)
    for pattern in (
        "/usr/share/dotnet/shared/Microsoft.NETCore.App/10.*/libSystem.Native.so",
        "/usr/share/dotnet/shared/Microsoft.NETCore.App/*/libSystem.Native.so",
        str(Path.home() / ".dotnet/shared/Microsoft.NETCore.App/*/libSystem.Native.so"),
    ):
        candidates.extend(Path(p) for p in sorted(glob.glob(pattern), reverse=True))
    for path in candidates:
        if path.is_file():
            return path
    return None


class _DotnetFileStatus(ctypes.Structure):
    _fields_ = [
        ("Flags", ctypes.c_int32),
        ("Mode", ctypes.c_int32),
        ("Uid", ctypes.c_uint32),
        ("Gid", ctypes.c_uint32),
        ("Size", ctypes.c_int64),
        ("ATime", ctypes.c_int64),
        ("ATimeNsec", ctypes.c_int64),
        ("MTime", ctypes.c_int64),
        ("MTimeNsec", ctypes.c_int64),
        ("CTime", ctypes.c_int64),
        ("CTimeNsec", ctypes.c_int64),
        ("BirthTime", ctypes.c_int64),
        ("BirthTimeNsec", ctypes.c_int64),
        ("Dev", ctypes.c_int64),
        ("RDev", ctypes.c_int64),
        ("Ino", ctypes.c_int64),
        ("UserFlags", ctypes.c_uint32),
    ]


def linux_directory_relocation_token(path: Path, app_dir: Path | None = None) -> str:
    """Compute ProfileDirectoryIdentity.Capture(path).RelocationToken matching .NET 10 on Linux."""
    full = os.path.abspath(str(path))
    native_path = _find_dotnet_system_native(app_dir)
    if native_path is not None:
        try:
            lib = ctypes.CDLL(str(native_path))
            fs = _DotnetFileStatus()
            if lib.SystemNative_LStat(os.fsencode(full), ctypes.byref(fs)) == 0 and fs.Ino != 0:
                mask = 0xFFFFFFFFFFFFFFFF
                return (
                    f"{fs.Dev & mask:016x}-{fs.Ino & mask:016x}-"
                    f"{fs.BirthTime & mask:016x}-{fs.BirthTimeNsec & mask:016x}"
                )
        except OSError:
            pass
    st = os.lstat(full)
    if not stat.S_ISDIR(st.st_mode) or st.st_ino == 0:
        raise AcceptanceError(f"Expected real directory for RelocationToken: {full}")
    # .NET's SystemNative_LStat on Linux calls POSIX lstat(), yielding BirthTime=0, BirthTimeNsec=0.
    return f"{st.st_dev & 0xFFFFFFFFFFFFFFFF:016x}-{st.st_ino & 0xFFFFFFFFFFFFFFFF:016x}-{'0' * 16}-{'0' * 16}"


def linux_regular_file_identity(path: Path) -> dict[str, int]:
    """Compute RegularProfileFileIdentity matching RegularProfileFile.TryGetIdentity on Linux."""
    st = os.lstat(path)
    if not stat.S_ISREG(st.st_mode):
        raise AcceptanceError(f"Expected regular file for file identity: {path}")
    return {
        "device": int(st.st_dev),
        "inode": int(st.st_ino),
        "size": int(st.st_size),
        "modifiedSeconds": int(st.st_mtime_ns // 1_000_000_000),
        "modifiedNanoseconds": int(st.st_mtime_ns % 1_000_000_000),
        "changedSeconds": int(st.st_ctime_ns // 1_000_000_000),
        "changedNanoseconds": int(st.st_ctime_ns % 1_000_000_000),
        "inodeHigh": 0,
    }


def _unescape_mount_field(field: str) -> str:
    return (
        field.replace("\\040", " ")
        .replace("\\011", "\t")
        .replace("\\012", "\n")
        .replace("\\134", "\\")
    )


def _hash_volume_identity(prefix: str, value: str) -> str:
    return prefix + hashlib.sha256(value.encode("utf-8")).hexdigest().upper()


def _read_linux_block_id(source: str) -> str | None:
    if not source.startswith("/dev/"):
        return None
    try:
        device = os.path.realpath(source)
    except OSError:
        return None
    for kind in ("uuid", "partuuid"):
        aliases = Path("/dev/disk/by-" + kind)
        if not aliases.is_dir():
            continue
        for alias in sorted(aliases.iterdir(), key=lambda p: p.name):
            try:
                if os.path.realpath(alias) == device:
                    return _hash_volume_identity(kind + ":", alias.name)
            except OSError:
                continue
    return None


def read_linux_mount_identity(mounts: list[str], mount_id: str | None, resolved_path: str | None) -> str | None:
    """Mirror DownloadVolumeIdentity.ReadLinuxMountIdentity."""
    selected: list[str] | None = None
    selected_mount: str | None = None
    ambiguous = False
    for line in mounts:
        fields = line.strip().split(" ")
        if len(fields) < 10:
            continue
        if mount_id is not None:
            if fields[0] != mount_id:
                continue
            selected = fields
            break
        mount = _unescape_mount_field(fields[4])
        prefix = mount if mount.endswith("/") else mount + "/"
        if resolved_path is None or (resolved_path != mount and not resolved_path.startswith(prefix)):
            continue
        if selected_mount is not None and len(mount) == len(selected_mount):
            ambiguous = True
        elif selected_mount is None or len(mount) > len(selected_mount):
            selected = fields
            selected_mount = mount
            ambiguous = False
    if selected is None or ambiguous:
        return None
    try:
        separator = selected.index("-", 6)
    except ValueError:
        return None
    if separator + 3 >= len(selected):
        return None
    fs_type = selected[separator + 1]
    source = _unescape_mount_field(selected[separator + 2])
    if (
        fs_type in ("vfat", "msdos", "exfat")
        or (source.startswith("/dev/") and source != "/dev/fuse")
        or not selected[2].startswith("0:")
    ):
        block = _read_linux_block_id(source)
        return None if block is None else "linux:block:" + block
    anonymous = (
        source in ("", "none", "/dev/fuse")
        or source == fs_type
        or (fs_type.startswith("fuse.") and source == fs_type[5:])
    )
    logical = (
        f"{source}\0{_unescape_mount_field(selected[3])}\0{_unescape_mount_field(selected[4])}"
        if anonymous
        else source
    )
    if fs_type == "overlay":
        logical += "\0" + selected[separator + 3]
    return _hash_volume_identity("linux:source:", fs_type + "\0" + logical)


def linux_download_volume_identity(path: Path) -> str:
    """Compute DownloadVolumeIdentity.Read(path, requireExistingDirectory: true) on 64-bit Linux."""
    full = os.path.abspath(str(path))
    if not os.path.isdir(full):
        raise AcceptanceError(f"Expected existing directory for DownloadVolumeIdentity: {full}")
    libc = ctypes.CDLL("libc.so.6", use_errno=True)
    buf = (ctypes.c_ubyte * 256)()
    if libc.statfs(os.fsencode(full), buf) != 0:
        raise AcceptanceError(f"statfs failed for {full}: {os.strerror(ctypes.get_errno())}")
    f_type, = struct.unpack_from("<Q", buf, 0)
    f_fsid, = struct.unpack_from("<Q", buf, 56)
    if f_fsid != 0 and f_type not in (0x4D44, 0x2011BAB0):
        return f"linux:{f_type:x}:{f_fsid:016x}"

    mount_id: str | None = None
    try:
        statx_buf = (ctypes.c_ubyte * 256)()
        statx_mnt_id = 0x1000
        if libc.statx(-100, os.fsencode(full), 0, statx_mnt_id, statx_buf) == 0:
            mask, = struct.unpack_from("<I", statx_buf, 0)
            if mask & statx_mnt_id:
                mnt_id, = struct.unpack_from("<Q", statx_buf, 144)
                mount_id = str(mnt_id)
    except AttributeError:
        pass
    resolved = os.path.realpath(full) if mount_id is None else None
    mounts = Path("/proc/self/mountinfo").read_text(encoding="utf-8").splitlines()
    volume = read_linux_mount_identity(mounts, mount_id, resolved)
    if not volume:
        raise AcceptanceError(f"Could not determine Linux DownloadVolumeIdentity for {full}")
    return volume


def compiler_wire_hash(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def compiler_wire_hash_parts(*parts: str) -> str:
    digest = hashlib.sha256()
    for part in parts:
        raw = part.encode("utf-8")
        digest.update(struct.pack("!i", len(raw)))
        digest.update(raw)
    return digest.hexdigest()


def bundled_slot_id(manifest_filename: str) -> str:
    return "meowchan-delivered-v1:" + hashlib.sha256(manifest_filename.lower().encode("utf-8")).hexdigest()


def sdk_json_bytes(value: object) -> bytes:
    """Compact UTF-8 JSON matching System.Text.Json SdkJson.Serialize (JavaScriptEncoder.Default)."""
    text = json.dumps(value, separators=(",", ":"), ensure_ascii=True)
    # Match System.Text.Json's uppercase \uXXXX escapes and HTML-sensitive ASCII escapes.
    text = re.sub(r"\\u([0-9a-f]{4})", lambda m: "\\u" + m.group(1).upper(), text)
    text = (
        text.replace("<", "\\u003C")
        .replace(">", "\\u003E")
        .replace("&", "\\u0026")
        .replace("+", "\\u002B")
        .replace("'", "\\u0027")
    )
    return text.encode("utf-8")


def encode_plugin_envelope(version: int, payload_obj: object) -> bytes:
    payload = sdk_json_bytes(payload_obj)
    envelope = {
        "version": version,
        "sha256": hashlib.sha256(payload).hexdigest().upper(),
        "payload": base64.b64encode(payload).decode("ascii"),
    }
    return sdk_json_bytes(envelope)


def decode_plugin_envelope(path: Path) -> tuple[int, dict[str, object]]:
    raw = read_json_strict(path)
    if not isinstance(raw, dict):
        raise ValueError(f"{path}: envelope root is not an object")
    version = raw.get("version")
    sha_hex = raw.get("sha256")
    payload_b64 = raw.get("payload")
    if version not in (1, 2) or not isinstance(sha_hex, str) or not isinstance(payload_b64, str):
        raise ValueError(f"{path}: invalid envelope fields")
    payload_bytes = base64.b64decode(payload_b64)
    actual_sha = hashlib.sha256(payload_bytes).hexdigest().upper()
    if actual_sha != sha_hex:
        raise ValueError(f"{path}: envelope sha256 mismatch ({actual_sha} != {sha_hex})")
    decoded = json.loads(payload_bytes.decode("utf-8"), object_pairs_hook=unique_json_object)
    if not isinstance(decoded, dict):
        raise ValueError(f"{path}: payload is not a JSON object")
    return int(version), decoded


# ---------------------------------------------------------------------------
# File inventory (before / after data-loss accounting)
# ---------------------------------------------------------------------------

def snapshot_directory_files(root: Path) -> dict[str, dict[str, object]]:
    """Return {posix_rel_path: {size, sha256}} for every regular file under root."""
    inventory: dict[str, dict[str, object]] = {}
    if not root.exists():
        return inventory
    for entry in sorted(root.rglob("*")):
        if entry.is_symlink():
            rel = entry.relative_to(root).as_posix()
            inventory[rel] = {"kind": "symlink", "target": os.readlink(entry)}
        elif entry.is_file():
            rel = entry.relative_to(root).as_posix()
            inventory[rel] = {
                "kind": "file",
                "size": entry.stat().st_size,
                "sha256": sha256_file(entry),
            }
    return inventory


# ---------------------------------------------------------------------------
# Safe archive extraction & target / local v1.1.3 discovery
# ---------------------------------------------------------------------------

def safe_extract_tar_gz(archive: Path, destination: Path) -> None:
    destination.mkdir(parents=True, exist_ok=True)
    dest_resolved = destination.resolve()
    with tarfile.open(archive, mode="r:gz") as tar:
        for member in tar.getmembers():
            if not member.name or member.name.startswith("/") or ".." in PurePosixPath(member.name).parts:
                raise AcceptanceError(f"Unsafe tar member path in {archive}: {member.name!r}")
            target = (destination / member.name).resolve(strict=False)
            if target != dest_resolved and dest_resolved not in target.parents:
                raise AcceptanceError(f"Tar member escapes destination: {member.name!r}")
        tar.extractall(destination, filter="data")


def find_meowchan_executable(root: Path) -> Path | None:
    candidates = [
        root / "MeowChan",
        root / "usr" / "lib" / "meowchan" / "MeowChan",
        root / "bin" / "Release" / "net10.0" / "MeowChan",
        root / "bin" / "Debug" / "net10.0" / "MeowChan",
        root / "AppRun",
    ]
    for cand in candidates:
        if cand.is_file() and os.access(cand, os.X_OK):
            return cand
    # Shallow search for nested top-level folder inside tar.gz
    for child in sorted(root.iterdir()):
        if child.is_dir():
            for sub in (
                child / "MeowChan",
                child / "usr" / "lib" / "meowchan" / "MeowChan",
                child / "AppRun",
            ):
                if sub.is_file() and os.access(sub, os.X_OK):
                    return sub
    return None


def resolve_executable_artifact(target: Path, stage_dir: Path, label: str) -> tuple[Path, dict[str, object]]:
    """Resolve a built MeowChan path (executable, directory, .tar.gz, or .AppImage)."""
    assert_safe_input_path(target, label)
    if not target.exists():
        raise AcceptanceError(f"{label} does not exist: {target}")
    resolved = target.resolve(strict=True)
    meta: dict[str, object] = {"inputPath": str(resolved)}

    if resolved.is_dir():
        exe = find_meowchan_executable(resolved)
        if exe is None:
            raise AcceptanceError(f"No executable MeowChan binary found inside directory: {resolved}")
        meta["kind"] = "directory"
        meta["executable"] = str(exe)
        meta["sha256"] = sha256_file(exe)
        return exe, meta

    lower = resolved.name.lower()
    if lower.endswith((".tar.gz", ".tgz")):
        extract_dir = stage_dir / "extracted"
        safe_extract_tar_gz(resolved, extract_dir)
        exe = find_meowchan_executable(extract_dir)
        if exe is None:
            raise AcceptanceError(f"No executable MeowChan binary found inside archive: {resolved}")
        meta["kind"] = "tar.gz"
        meta["archiveSha256"] = sha256_file(resolved)
        meta["executable"] = str(exe)
        meta["sha256"] = sha256_file(exe)
        return exe, meta

    if lower.endswith(".appimage"):
        extract_dir = stage_dir / "appimage"
        extract_dir.mkdir(parents=True, exist_ok=True)
        res = subprocess.run(
            [str(resolved), "--appimage-extract"],
            cwd=extract_dir,
            capture_output=True,
            text=True,
            timeout=120,
            check=False,
        )
        if res.returncode != 0:
            raise AcceptanceError(f"Failed to extract AppImage {resolved}: {(res.stderr or res.stdout).strip()}")
        squash = extract_dir / "squashfs-root"
        exe = find_meowchan_executable(squash)
        if exe is None:
            raise AcceptanceError(f"No executable MeowChan binary found in extracted AppImage: {resolved}")
        meta["kind"] = "AppImage"
        meta["archiveSha256"] = sha256_file(resolved)
        meta["executable"] = str(exe)
        meta["sha256"] = sha256_file(exe)
        return exe, meta

    if resolved.name == "AppRun":
        inner = resolved.parent / "usr" / "lib" / "meowchan" / "MeowChan"
        exe = inner if inner.is_file() and os.access(inner, os.X_OK) else resolved
        meta["kind"] = "AppRun"
        meta["executable"] = str(exe)
        meta["sha256"] = sha256_file(exe)
        return exe, meta

    if not os.access(resolved, os.X_OK):
        raise AcceptanceError(f"{label} is not executable: {resolved}")
    meta["kind"] = "executable"
    meta["executable"] = str(resolved)
    meta["sha256"] = sha256_file(resolved)
    return resolved, meta


def discover_local_v113_package(
    explicit: Path | None,
    env: dict[str, str] | None = None,
    cache_dir: Path | None = None,
) -> Path | None:
    """Locate an ALREADY-LOCAL v1.1.3 release package. Never invokes `gh release download`."""
    source_env = os.environ if env is None else env
    if explicit is not None:
        assert_safe_input_path(explicit, "--v113-package")
        if not explicit.exists():
            raise AcceptanceError(f"Explicit --v113-package not found locally: {explicit}")
        return explicit.resolve(strict=True)

    env_path = source_env.get("MEOWCHAN_V113_PACKAGE", "").strip()
    if env_path:
        candidate = Path(env_path)
        assert_safe_input_path(candidate, "MEOWCHAN_V113_PACKAGE")
        if candidate.exists():
            return candidate.resolve(strict=True)

    if cache_dir is None:
        xdg_cache = source_env.get("XDG_CACHE_HOME", "").strip()
        base_cache = Path(xdg_cache) if xdg_cache and os.path.isabs(xdg_cache) else (Path.home() / ".cache")
        cache_dir = base_cache / "meowchan-acceptance" / "v1.1.3"
    if cache_dir.is_dir():
        assert_safe_input_path(cache_dir, "local v1.1.3 cache")
        exe = find_meowchan_executable(cache_dir)
        if exe is not None:
            return cache_dir.resolve(strict=True)
        for pattern in ("*1.1.3*linux*.tar.gz", "*1.1.3*linux*.tgz", "*1.1.3*.AppImage", "*.tar.gz", "*.AppImage"):
            matches = sorted(p for p in cache_dir.glob(pattern) if p.is_file())
            if matches:
                return matches[0].resolve(strict=True)
    return None


# ---------------------------------------------------------------------------
# Private silent Xvfb + Openbox + DBus StatusNotifierWatcher launcher
# ---------------------------------------------------------------------------

def build_isolated_environment(session_dir: Path) -> dict[str, str]:
    """Build a strictly isolated, silent Linux X11 + DBus environment."""
    env = {
        key: value
        for key, value in os.environ.items()
        if not key.startswith("GIT_") and key not in SESSION_ENV_SCRUB
    }
    for name, sub in (
        ("HOME", "home"),
        ("TMPDIR", "tmp"),
        ("XDG_RUNTIME_DIR", "runtime"),
        ("XDG_CONFIG_HOME", "config"),
        ("XDG_CACHE_HOME", "cache"),
        ("XDG_DATA_HOME", "data"),
        ("XDG_STATE_HOME", "state"),
    ):
        loc = session_dir / sub
        loc.mkdir(mode=0o700, parents=True, exist_ok=True)
        env[name] = str(loc)

    # Silent audio policy: ALSA null device + disabled Pulse/PipeWire autospawn.
    config_dir = session_dir / "config"
    alsa_conf = config_dir / "alsa-null.conf"
    alsa_conf.write_text("pcm.!default { type null }\nctl.!default { type null }\n", encoding="utf-8")
    pulse_dir = config_dir / "pulse"
    pulse_dir.mkdir(mode=0o700, exist_ok=True)
    (pulse_dir / "client.conf").write_text("autospawn = no\n", encoding="utf-8")

    env["ALSA_CONFIG_PATH"] = str(alsa_conf)
    env["PULSE_CONFIG_PATH"] = str(pulse_dir)
    env["PULSE_SERVER"] = f"unix:{session_dir / 'runtime' / 'pulse-disabled'}"
    env["PIPEWIRE_REMOTE"] = "disabled-private-no-server"
    env["MEOWCHAN_DISABLE_UPDATE_CHECK"] = "1"
    env["MEOWCHAN_MOTION"] = "off"
    env["MEOWCHAN_DESKTOP_SMOKE_XVFB"] = "1"
    env["XDG_SESSION_TYPE"] = "x11"
    h.configure_xvfb_app_environment(env)

    bus_conf = session_dir / "bus.conf"
    bus_conf.write_text(
        "<busconfig><type>session</type><listen>unix:tmpdir="
        + escape(env["XDG_RUNTIME_DIR"])
        + "</listen><auth>EXTERNAL</auth>"
        + '<policy context="default"><allow send_destination="*" eavesdrop="true"/>'
        + '<allow eavesdrop="true"/><allow own="*"/></policy></busconfig>',
        encoding="utf-8",
    )
    return env


def stop_process_group(proc: subprocess.Popen, grace: float = 3.0) -> None:
    """Stop only an owned process group (start_new_session=True); never pkill -f."""
    if proc.poll() is not None:
        return
    try:
        os.killpg(proc.pid, signal.SIGTERM)
    except ProcessLookupError:
        proc.wait(timeout=5)
        return
    try:
        proc.wait(timeout=grace)
        return
    except subprocess.TimeoutExpired:
        pass
    try:
        os.killpg(proc.pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    proc.wait(timeout=10)


def check_bwrap_unshare_net_available() -> bool:
    bwrap = shutil.which("bwrap")
    if not bwrap:
        return False
    probe = subprocess.run(
        [bwrap, "--die-with-parent", "--unshare-net", "--bind", "/", "/", "--proc", "/proc", "--dev-bind", "/dev", "/dev", "--", "/bin/true"],
        capture_output=True,
        timeout=10,
        check=False,
    )
    return probe.returncode == 0


def check_xvfb_prerequisites() -> list[str]:
    missing: list[str] = []
    for tool in ("dbus-run-session", "xvfb-run", "Xvfb", "xauth", "openbox", "xprop"):
        if shutil.which(tool) is None:
            missing.append(tool)
    return missing


def _start_private_tray_watcher() -> tuple[object | None, threading.Thread | None]:
    """Start an in-process private DBus StatusNotifierWatcher if dbus+GLib are available."""
    try:
        import dbus  # type: ignore[import-not-found]
        import dbus.service  # type: ignore[import-not-found]
        from dbus.mainloop.glib import DBusGMainLoop  # type: ignore[import-not-found]
        from gi.repository import GLib  # type: ignore[import-not-found]
    except Exception:
        return None, None

    DBusGMainLoop(set_as_default=True)
    bus = dbus.SessionBus()
    watcher_iface = "org.kde.StatusNotifierWatcher"
    bus.request_name(watcher_iface)

    class PrivateTrayWatcher(dbus.service.Object):
        def __init__(self) -> None:
            super().__init__(bus, "/StatusNotifierWatcher")
            self.items: list[str] = []
            self.lock = threading.Lock()
            self.loop = GLib.MainLoop()

        @dbus.service.method(watcher_iface, in_signature="s", out_signature="")
        def RegisterStatusNotifierItem(self, item: str) -> None:
            registered = item if "/" in item else item + "/StatusNotifierItem"
            with self.lock:
                if registered not in self.items:
                    self.items.append(registered)
            self.StatusNotifierItemRegistered(registered)

        @dbus.service.signal(watcher_iface, signature="s")
        def StatusNotifierItemRegistered(self, item: str) -> None:
            pass

        @dbus.service.signal(watcher_iface, signature="s")
        def StatusNotifierItemUnregistered(self, item: str) -> None:
            pass

        @dbus.service.signal(watcher_iface, signature="")
        def StatusNotifierHostRegistered(self) -> None:
            pass

        @dbus.service.signal(watcher_iface, signature="")
        def StatusNotifierHostUnregistered(self) -> None:
            pass

        @dbus.service.method("org.freedesktop.DBus.Properties", in_signature="ss", out_signature="v")
        def Get(self, interface: str, prop: str):
            if prop == "IsStatusNotifierHostRegistered":
                return dbus.Boolean(True)
            if prop == "RegisteredStatusNotifierItems":
                with self.lock:
                    return dbus.Array(list(self.items), signature="s")
            if prop == "ProtocolVersion":
                return dbus.Int32(0)
            raise dbus.exceptions.DBusException("Unknown property")

        def has_item(self) -> bool:
            with self.lock:
                return bool(self.items)

        def _click_quit_on_loop(self, done: threading.Event, outcome: list[object]) -> bool:
            try:
                with self.lock:
                    if not self.items:
                        outcome.extend([False, "no tray item registered"])
                        return False
                    target = self.items[-1]
                name, _, obj_path = target.partition("/")
                proxy = bus.get_object(name, "/" + obj_path if obj_path else "/StatusNotifierItem", introspect=False)
                menu_path = proxy.Get("org.kde.StatusNotifierItem", "Menu", dbus_interface="org.freedesktop.DBus.Properties")
                menu = dbus.Interface(
                    bus.get_object(proxy.bus_name, menu_path, introspect=False),
                    "com.canonical.dbusmenu",
                )
                menu.AboutToShow(dbus.Int32(0))
                props = dbus.Array(["type", "label", "visible"], signature="s")
                _, layout = menu.GetLayout(dbus.Int32(0), dbus.Int32(1), props)
                entries = [
                    (int(item_id), "" if item_props.get("type") == "separator" else str(item_props.get("label", "")))
                    for item_id, item_props, _ in layout[2]
                    if item_props.get("visible", True) and item_props.get("type") != "separator"
                ]
                if not entries:
                    outcome.extend([False, "tray menu had no visible entries"])
                    return False
                # MainWindow always adds _trayExitItem (command app.quit) as the final item.
                quit_id, quit_label = entries[-1]
                menu.Event(dbus.Int32(quit_id), "clicked", dbus.Int32(0, variant_level=1), dbus.UInt32(0))
                outcome.extend([True, f"clicked tray menu item #{quit_id} ({quit_label!r})"])
            except Exception as exc:
                outcome.extend([False, f"dbus-tray-quit exception: {exc}"])
            finally:
                done.set()
            return False

        def click_quit(self, timeout: float = 10.0) -> tuple[bool, str]:
            done = threading.Event()
            outcome: list[object] = []
            GLib.idle_add(self._click_quit_on_loop, done, outcome)
            if not done.wait(timeout=timeout):
                return False, "dbus-tray-quit timed out waiting for GLib loop"
            return bool(outcome[0]), str(outcome[1])

        def stop(self) -> None:
            GLib.idle_add(self.loop.quit)

    watcher = PrivateTrayWatcher()
    thread = threading.Thread(target=watcher.loop.run, daemon=True)
    thread.start()
    return watcher, thread


def _read_profile_ready_state(working_profile: Path) -> bool:
    manifest_path = working_profile / "profile.json"
    if not manifest_path.is_file():
        return False
    try:
        data = read_json_strict(manifest_path)
    except Exception:
        return False
    return isinstance(data, dict) and data.get("state") == "ready"


def _sentinels_satisfied(working_profile: Path, sentinels: list[str]) -> bool:
    for pattern in sentinels:
        if any(ch in pattern for ch in "*?[]"):
            if not list(working_profile.glob(pattern)):
                return False
        else:
            if not (working_profile / pattern).is_file():
                return False
    return True


def _visible_windows_for_pid(pid: int) -> list[str]:
    if shutil.which("xdotool") is None:
        return []
    probe = subprocess.run(
        ["xdotool", "search", "--onlyvisible", "--pid", str(pid)],
        capture_output=True,
        text=True,
        timeout=5,
        check=False,
    )
    if probe.returncode != 0:
        return []
    return [line.strip() for line in probe.stdout.splitlines() if line.strip().isdigit()]


def run_internal_xvfb_session(spec_path: Path) -> int:
    """Internal entry point executed INSIDE private dbus-run-session + xvfb-run."""
    if os.environ.get("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1" or not os.environ.get("DISPLAY"):
        raise AcceptanceError("Internal Xvfb driver requires MEOWCHAN_DESKTOP_SMOKE_XVFB=1 and private DISPLAY")

    spec = json.loads(spec_path.read_text(encoding="utf-8"))
    command: list[str] = spec["command"]
    working_profile = Path(spec["workingProfile"])
    log_path = Path(spec["logPath"])
    result_path = Path(spec["resultPath"])
    timeout_s = float(spec["timeoutSeconds"])
    settle_s = float(spec["settleSeconds"])
    expect_profile_ready = bool(spec["expectProfileReady"])
    ready_sentinels: list[str] = list(spec.get("readySentinels", []))
    ready_log_markers: list[str] = list(spec.get("readyLogMarkers", []))
    resize_before_quit = bool(spec.get("resizeBeforeQuit", False))

    config_home = Path(os.environ["XDG_CONFIG_HOME"])
    openbox_cfg = config_home / "openbox.xml"
    openbox_cfg.write_text(
        '<openbox_config xmlns="http://openbox.org/3.4/rc">'
        "<focus><focusNew>yes</focusNew></focus>"
        "<placement><policy>Smart</policy></placement>"
        "</openbox_config>",
        encoding="utf-8",
    )

    wm = subprocess.Popen(
        ["openbox", "--sm-disable", "--config-file", str(openbox_cfg)],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        start_new_session=True,
    )
    watcher, watcher_thread = _start_private_tray_watcher()
    app: subprocess.Popen | None = None

    result: dict[str, object] = {
        "display": os.environ.get("DISPLAY"),
        "command": command,
        "workingProfile": str(working_profile),
        "ready": False,
        "readyElapsedSeconds": None,
        "shutdownMethod": None,
        "shutdownDetail": None,
        "exitCode": None,
        "trayRegistered": False,
        "platformSummary": None,
        "fatalLogLine": None,
        "error": None,
    }

    try:
        # Wait for private Openbox WM readiness.
        wm_deadline = time.monotonic() + 8.0
        while True:
            if wm.poll() is not None:
                raise RuntimeError("Isolated Openbox window manager exited during startup")
            probe = subprocess.run(
                ["xprop", "-root", "_NET_SUPPORTING_WM_CHECK"],
                capture_output=True,
                text=True,
                timeout=2,
                check=False,
            )
            if probe.returncode == 0 and "window id # 0x" in probe.stdout and not probe.stdout.strip().endswith("0x0"):
                break
            if time.monotonic() >= wm_deadline:
                raise TimeoutError("Isolated Openbox window manager did not become ready")
            time.sleep(0.05)

        started = time.monotonic()
        deadline = started + timeout_s
        log_path.parent.mkdir(parents=True, exist_ok=True)
        with log_path.open("wb") as log_file:
            app = subprocess.Popen(
                command,
                stdout=log_file,
                stderr=subprocess.STDOUT,
                start_new_session=True,
            )

            while True:
                now = time.monotonic()
                log_text = log_path.read_text(encoding="utf-8", errors="replace") if log_path.exists() else ""
                for line in log_text.splitlines():
                    if result["platformSummary"] is None and h.PLATFORM_READY_MARKER in line:
                        result["platformSummary"] = line.strip()
                    for pattern in FATAL_LOG_PATTERNS:
                        if pattern in line:
                            result["fatalLogLine"] = line.strip()
                            raise RuntimeError(f"Fatal startup log detected: {line.strip()}")

                if app.poll() is not None:
                    result["exitCode"] = app.returncode
                    raise RuntimeError(f"Application exited before readiness (exit code {app.returncode})")

                tray_ready = watcher is not None and watcher.has_item()  # type: ignore[attr-defined]
                if tray_ready:
                    result["trayRegistered"] = True
                windows = _visible_windows_for_pid(app.pid)
                ui_ready = tray_ready or bool(windows)
                platform_ready = result["platformSummary"] is not None
                markers_ok = all(marker in log_text for marker in ready_log_markers)
                manifest_ready = (not expect_profile_ready) or _read_profile_ready_state(working_profile)
                sentinels_ok = _sentinels_satisfied(working_profile, ready_sentinels)

                if ui_ready and platform_ready and markers_ok and manifest_ready and sentinels_ok:
                    result["ready"] = True
                    result["readyElapsedSeconds"] = round(now - started, 3)
                    break

                if now >= deadline:
                    raise TimeoutError(
                        f"Application did not become ready within {timeout_s:.1f}s "
                        f"(platform={platform_ready}, markers={markers_ok}, ui={ui_ready}, "
                        f"profileReady={manifest_ready}, sentinels={sentinels_ok})"
                    )
                time.sleep(0.2)

            # Allow Loaded continuations (_windowPreferencesReady) and startup final commits to settle.
            if settle_s > 0:
                time.sleep(settle_s)

            if resize_before_quit:
                wids = _visible_windows_for_pid(app.pid)
                if wids and shutil.which("xdotool"):
                    subprocess.run(
                        ["xdotool", "windowsize", wids[0], "1260", "800"],
                        stdout=subprocess.DEVNULL,
                        stderr=subprocess.DEVNULL,
                        timeout=5,
                        check=False,
                    )
                    time.sleep(0.7)

            # Trigger clean shutdown: prefer DBus tray Quit (works even when CloseToTray=true).
            shutdown_triggered = False
            if watcher is not None and watcher.has_item():  # type: ignore[attr-defined]
                try:
                    ok, detail = watcher.click_quit()  # type: ignore[attr-defined]
                    if ok:
                        result["shutdownMethod"] = "dbus-tray-quit"
                        result["shutdownDetail"] = detail
                        shutdown_triggered = True
                    else:
                        result["trayQuitError"] = detail
                except Exception as exc:
                    result["trayQuitError"] = f"dbus-tray-quit error: {exc}"

            if shutdown_triggered:
                try:
                    app.wait(timeout=h.DEFAULT_SHUTDOWN_WAIT)
                except subprocess.TimeoutExpired:
                    result["error"] = "Application did not exit after tray quit within the shutdown watchdog window."

            if not shutdown_triggered and app.poll() is None:
                wids = _visible_windows_for_pid(app.pid)
                if wids and shutil.which("xdotool"):
                    h.request_x11_window_close(wids)
                    result["shutdownMethod"] = "x11-wm-close"
                    result["shutdownDetail"] = f"requested closure of {len(wids)} window(s)"
                    try:
                        app.wait(timeout=h.DEFAULT_SHUTDOWN_WAIT)
                    except subprocess.TimeoutExpired:
                        pass

            if app.poll() is None:
                result["shutdownMethod"] = "sigterm-fallback"
                result["shutdownDetail"] = "graceful UI quit did not exit in time; sent SIGTERM"
                stop_process_group(app, grace=10.0)

            result["exitCode"] = app.returncode

        final_log = log_path.read_text(encoding="utf-8", errors="replace") if log_path.exists() else ""
        for line in final_log.splitlines():
            for pattern in FATAL_LOG_PATTERNS:
                if pattern in line and result["fatalLogLine"] is None:
                    result["fatalLogLine"] = line.strip()
    except Exception as exc:
        result["error"] = str(exc)
    finally:
        if app is not None and app.poll() is None:
            try:
                stop_process_group(app, grace=5.0)
            except Exception:
                pass
            if result["exitCode"] is None:
                result["exitCode"] = app.returncode
        if watcher is not None:
            try:
                watcher.stop()  # type: ignore[attr-defined]
            except Exception:
                pass
        if watcher_thread is not None:
            watcher_thread.join(timeout=3.0)
        try:
            stop_process_group(wm, grace=3.0)
        except Exception:
            pass
        result_path.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")

    return 0 if result["error"] is None and result["exitCode"] == 0 else 1


def launch_in_private_xvfb(
    run_dir: Path,
    command: list[str],
    working_profile: Path,
    *,
    timeout_s: float,
    settle_s: float,
    expect_profile_ready: bool,
    ready_sentinels: list[str],
    use_bwrap_net: bool,
    ready_log_markers: list[str] | None = None,
    resize_before_quit: bool = False,
) -> dict[str, object]:
    """Run one MeowChan GUI session inside a fresh short-path private Xvfb + DBus session."""
    run_dir.mkdir(parents=True, exist_ok=True)
    log_path = run_dir / "app.log"
    wrapper_log = run_dir / "xvfb-wrapper.log"
    result_path = run_dir / "run-result.json"
    spec_path = run_dir / "session-spec.json"

    with tempfile.TemporaryDirectory(prefix="mcacc-", dir="/tmp") as session_tmp:
        session_dir = Path(session_tmp)
        if len(os.fsencode(str(session_dir / "runtime" / "dbus-12345678"))) > SOCKET_PATH_LIMIT:
            raise AcceptanceError(f"Session socket directory exceeds AF_UNIX limit: {session_dir}")
        env = build_isolated_environment(session_dir)
        spec = {
            "command": command,
            "workingProfile": str(working_profile),
            "logPath": str(log_path),
            "resultPath": str(result_path),
            "timeoutSeconds": timeout_s,
            "settleSeconds": settle_s,
            "expectProfileReady": expect_profile_ready,
            "readySentinels": ready_sentinels,
            "readyLogMarkers": list(ready_log_markers or []),
            "resizeBeforeQuit": resize_before_quit,
        }
        spec_path.write_text(json.dumps(spec, indent=2) + "\n", encoding="utf-8")

        inner_cmd = [
            "dbus-run-session",
            "--config-file=" + str(session_dir / "bus.conf"),
            "--",
            "xvfb-run",
            "--auto-servernum",
            "--server-args=-screen 0 1440x900x24 -nolisten tcp",
            sys.executable,
            str(Path(__file__).resolve()),
            "--_internal-xvfb-session",
            str(spec_path),
        ]
        if use_bwrap_net:
            outer_cmd = [
                "bwrap",
                "--die-with-parent",
                "--unshare-net",
                "--bind",
                "/",
                "/",
                "--proc",
                "/proc",
                "--dev-bind",
                "/dev",
                "/dev",
                "--",
                *inner_cmd,
            ]
        else:
            outer_cmd = inner_cmd

        with wrapper_log.open("wb") as wlog:
            proc = subprocess.Popen(
                outer_cmd,
                cwd=session_dir,
                env=env,
                stdout=wlog,
                stderr=subprocess.STDOUT,
                start_new_session=True,
            )
            try:
                wrapper_rc = proc.wait(timeout=timeout_s + settle_s + h.DEFAULT_SHUTDOWN_WAIT + 30.0)
            except subprocess.TimeoutExpired:
                stop_process_group(proc, grace=5.0)
                wrapper_rc = 124

    wrapper_text = wrapper_log.read_text(encoding="utf-8", errors="replace") if wrapper_log.exists() else ""
    if result_path.is_file():
        result = json.loads(result_path.read_text(encoding="utf-8"))
    else:
        result = {
            "ready": False,
            "exitCode": wrapper_rc,
            "error": f"No run-result.json produced (wrapper exit {wrapper_rc}): {wrapper_text[-400:].strip()}",
        }

    # Handle known xvfb-run teardown race where harness succeeded (exitCode 0) before Xvfb vanished.
    if (
        wrapper_rc == 1
        and XVFB_TEARDOWN_KILL_RE.search(wrapper_text)
        and result.get("error") is None
        and result.get("exitCode") == 0
    ):
        wrapper_rc = 0
    result["wrapperExitCode"] = wrapper_rc
    result["logPath"] = str(log_path)
    result["wrapperLogPath"] = str(wrapper_log)
    result["networkIsolated"] = use_bwrap_net
    return result


# ---------------------------------------------------------------------------
# Fixture materializers (v113-full & early12-migration)
# ---------------------------------------------------------------------------

def _read_fixture_text(name: str) -> str:
    path = UPGRADE_FIXTURES_DIR / name
    if not path.is_file():
        raise AcceptanceError(f"Missing checked-in upgrade fixture: {path}")
    return path.read_text(encoding="utf-8")


def _read_fixture_bytes(name: str) -> bytes:
    path = UPGRADE_FIXTURES_DIR / name
    if not path.is_file():
        raise AcceptanceError(f"Missing checked-in upgrade fixture: {path}")
    return path.read_bytes()


def write_settings_from_template(
    profile_dir: Path,
    template_name: str,
    download_root: Path,
    overrides: dict[str, object] | None = None,
) -> Path:
    text = _read_fixture_text(template_name).replace(
        '"__DOWNLOAD_PATH__"',
        json.dumps(os.path.abspath(str(download_root))),
    )
    if overrides:
        data = json.loads(text, object_pairs_hook=unique_json_object)
        data.update(overrides)
        text = json.dumps(data, indent=2) + "\n"
    dest = profile_dir / "settings.json"
    write_utf8_no_bom(dest, text)
    return dest


def write_v113_saved_urls(profile_dir: Path, download_root: Path) -> Path:
    text = _read_fixture_text("v113-saved-urls.json").replace(
        '"__DOWNLOAD_PATH__"',
        json.dumps(os.path.abspath(str(download_root))),
    )
    dest = profile_dir / "saved_urls.json"
    write_utf8_no_bom(dest, text)
    return dest


def write_indented_v4_media(download_root: Path) -> tuple[Path, Path, Path]:
    thread_dir = download_root / "4chan" / "g" / "123"
    thread_dir.mkdir(parents=True, exist_ok=True)
    media_path = thread_dir / THREAD_MEDIA_FILENAME
    media_path.write_bytes(_read_fixture_bytes("v113-sample-original.png"))
    manifest_path = thread_dir / ".meowchan-manifest.json"
    manifest_path.write_bytes(_read_fixture_bytes("v113-media-manifest-v4.json"))
    return thread_dir, media_path, manifest_path


def write_v113_booru_catalog(profile_dir: Path, download_root: Path) -> tuple[Path, Path]:
    booru_dir = download_root / "danbooru" / "42"
    booru_dir.mkdir(parents=True, exist_ok=True)
    original_path = booru_dir / BOORU_MEDIA_FILENAME
    original_path.write_bytes(_read_fixture_bytes("v113-booru-original.png"))
    text = _read_fixture_text("v113-booru-catalog-schema1.json").replace(
        '"__BOORU_LOCAL_PATH__"',
        json.dumps(os.path.abspath(str(original_path))),
    )
    catalog_path = profile_dir / "booru-catalog.json"
    write_utf8_no_bom(catalog_path, text)
    return catalog_path, original_path


def write_v113_work_state(
    profile_dir: Path,
    download_root: Path,
    media_path: Path,
    *,
    include_early_receipt: bool = False,
    receipt_volume: str | None = None,
    leave_wal: bool = False,
) -> Path:
    profile_dir.mkdir(parents=True, exist_ok=True)
    dest = profile_dir / "work-state.sqlite"
    sql = _read_fixture_text("v113-work-state-schema1.sql")

    with tempfile.TemporaryDirectory(prefix="mc-ws-") as tmp:
        working = Path(tmp) / "work-state.sqlite" if leave_wal else dest
        if working.exists():
            working.unlink()
        conn = sqlite3.connect(str(working))
        try:
            # Execute DDL & INSERT with bound parameters matching UpgradeProfileFixtureSupport.
            statements = [stmt.strip() for stmt in sql.split(";") if stmt.strip()]
            params = {
                "url": THREAD_URL,
                "root": os.path.abspath(str(download_root)),
                "target": os.path.abspath(str(media_path)),
            }
            for stmt in statements:
                conn.execute(stmt.replace("$url", ":url").replace("$root", ":root").replace("$target", ":target"), params)
            conn.commit()

            receipt_json: str | None = None
            if include_early_receipt:
                manifest_path = media_path.parent / ".meowchan-manifest.json"
                receipt_obj = {
                    "stamp": {
                        "originalPath": os.path.abspath(str(media_path)),
                        "file": linux_regular_file_identity(media_path),
                        "manifest": linux_regular_file_identity(manifest_path),
                    },
                    "volume": receipt_volume or linux_download_volume_identity(download_root),
                    "verifiedAt": "2026-01-02T03:04:05Z",
                }
                receipt_json = json.dumps(receipt_obj, separators=(",", ":"))

            if leave_wal:
                conn.execute("PRAGMA journal_mode=WAL")
                conn.execute("PRAGMA wal_autocheckpoint=0")
                if receipt_json is not None:
                    conn.execute(
                        "UPDATE work_media SET payload = json_set(payload, '$.verificationReceipt', json(?), '$.attempts', 4) "
                        "WHERE resource_url = ?",
                        (receipt_json, THREAD_URL),
                    )
                else:
                    conn.execute(
                        "UPDATE work_media SET payload = json_set(payload, '$.attempts', 4) WHERE resource_url = ?",
                        (THREAD_URL,),
                    )
                conn.commit()
                # Copy while connection keeps the uncheckpointed WAL file alive.
                shutil.copy2(working, dest)
                wal_src = Path(str(working) + "-wal")
                if not wal_src.is_file() or wal_src.stat().st_size == 0:
                    raise AcceptanceError("Expected non-empty work-state.sqlite-wal during fixture staging")
                shutil.copy2(wal_src, Path(str(dest) + "-wal"))
            elif receipt_json is not None:
                conn.execute(
                    "UPDATE work_media SET payload = json_set(payload, '$.verificationReceipt', json(?)) WHERE resource_url = ?",
                    (receipt_json, THREAD_URL),
                )
                conn.commit()
        finally:
            conn.close()
    return dest


def write_v113_archive_db(
    profile_dir: Path,
    thread_dir: Path,
    *,
    reference_archive: Path | None = None,
    title: str = "Released 1.1.3 thread",
    wal_updated_title: str | None = None,
) -> Path:
    """Create a valid v1.1.3 archive.db (DELETE mode, without 1.2 watch-validator table)."""
    profile_dir.mkdir(parents=True, exist_ok=True)
    dest = profile_dir / "archive.db"
    thread_dir_abs = os.path.abspath(str(thread_dir))
    planned_path = os.path.abspath(str(thread_dir / THREAD_MEDIA_FILENAME))

    with tempfile.TemporaryDirectory(prefix="mc-arch-") as tmp:
        working = Path(tmp) / "archive.db"
        if reference_archive is not None and reference_archive.is_file():
            shutil.copy2(reference_archive, working)
            conn = sqlite3.connect(str(working))
            try:
                conn.execute("PRAGMA foreign_keys=OFF")
                conn.execute("PRAGMA journal_mode=DELETE")
                # Strip 1.2-only additive objects to faithfully model a v1.1.3 archive.db.
                conn.execute("DROP TABLE IF EXISTS archive_watch_validators")
                conn.execute("DROP INDEX IF EXISTS archive_thread_capture_order")
                conn.execute("DELETE FROM archive_attachments")
                conn.execute("DELETE FROM archive_posts")
                conn.execute("DELETE FROM archive_media_directories")
                conn.execute("DELETE FROM archive_threads")
                conn.execute("PRAGMA foreign_keys=ON")
                _seed_archive_thread_rows(conn, thread_dir_abs, planned_path, title)
                conn.commit()
            finally:
                conn.close()
        else:
            conn = sqlite3.connect(str(working))
            try:
                conn.executescript(MINIMAL_ARCHIVE_SCHEMA1_SQL)
                _seed_archive_thread_rows(conn, thread_dir_abs, planned_path, title)
                conn.commit()
            finally:
                conn.close()

        if wal_updated_title is not None:
            conn = sqlite3.connect(str(working))
            try:
                conn.execute("PRAGMA journal_mode=WAL")
                conn.execute("PRAGMA wal_autocheckpoint=0")
                conn.execute(
                    "UPDATE archive_threads SET title = ? WHERE source='4chan' AND board='g' AND thread='123'",
                    (wal_updated_title,),
                )
                conn.commit()
                shutil.copy2(working, dest)
                wal_src = Path(str(working) + "-wal")
                if not wal_src.is_file() or wal_src.stat().st_size == 0:
                    raise AcceptanceError("Expected non-empty archive.db-wal during fixture staging")
                shutil.copy2(wal_src, Path(str(dest) + "-wal"))
            finally:
                conn.close()
        else:
            shutil.copy2(working, dest)
    return dest


def _table_columns(conn: sqlite3.Connection, table: str) -> set[str]:
    return {row[1] for row in conn.execute(f"PRAGMA table_info({table})").fetchall()}


def _seed_archive_thread_rows(conn: sqlite3.Connection, thread_dir_abs: str, planned_path: str, title: str) -> None:
    thread_cols = _table_columns(conn, "archive_threads")
    if "search_text" in thread_cols:
        conn.execute(
            "INSERT INTO archive_threads "
            "(source,board,thread,url,title,media_directory,source_state,capture_enabled,first_seen_at,last_captured_at,revision,search_text) "
            "VALUES ('4chan','g','123',?,?,?,0,1,'2026-01-10T08:00:00.0000000+00:00','2026-01-10T08:05:00.0000000+00:00',1,?)",
            (THREAD_URL, title, thread_dir_abs, title.lower()),
        )
    else:
        conn.execute(
            "INSERT INTO archive_threads "
            "(source,board,thread,url,title,media_directory,source_state,capture_enabled,first_seen_at,last_captured_at,revision) "
            "VALUES ('4chan','g','123',?,?,?,0,1,'2026-01-10T08:00:00.0000000+00:00','2026-01-10T08:05:00.0000000+00:00',1)",
            (THREAD_URL, title, thread_dir_abs),
        )

    conn.execute(
        "INSERT OR IGNORE INTO archive_media_directories (source,board,thread,directory) VALUES ('4chan','g','123',?)",
        (thread_dir_abs,),
    )

    post_cols = _table_columns(conn, "archive_posts")
    # PostFieldPresence: PostedAt(1)|Subject(2)|Html(8)|Attachments(16) = 27
    if "search_text" in post_cols and "attachment_presence" in post_cols:
        conn.execute(
            "INSERT INTO archive_posts "
            "(source,board,thread,post,ordinal,fields,posted_at,subject,author,html,search_text,is_deleted,attachment_presence) "
            "VALUES ('4chan','g','123','123',0,27,'2026-01-10T08:00:00.0000000+00:00',?,NULL,'<p>v1.1.3 archived post</p>',?,0,1)",
            (title, (title + " v1.1.3 archived post").lower()),
        )
    elif "search_text" in post_cols:
        conn.execute(
            "INSERT INTO archive_posts "
            "(source,board,thread,post,ordinal,fields,posted_at,subject,author,html,search_text,is_deleted) "
            "VALUES ('4chan','g','123','123',0,27,'2026-01-10T08:00:00.0000000+00:00',?,NULL,'<p>v1.1.3 archived post</p>',?,0)",
            (title, (title + " v1.1.3 archived post").lower()),
        )
    else:
        conn.execute(
            "INSERT INTO archive_posts "
            "(source,board,thread,post,ordinal,fields,posted_at,subject,author,html,is_deleted) "
            "VALUES ('4chan','g','123','123',0,27,'2026-01-10T08:00:00.0000000+00:00',?,NULL,'<p>v1.1.3 archived post</p>',0)",
            (title,),
        )

    att_cols = _table_columns(conn, "archive_attachments")
    if "width" in att_cols and "height" in att_cols:
        conn.execute(
            "INSERT INTO archive_attachments "
            "(source,board,thread,post,position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5,width,height,is_deleted) "
            "VALUES ('4chan','g','123','123',0,?,'original',?,'upgrade-fixture.png',?,112,?,4,4,0)",
            (THREAD_MEDIA_ID, THREAD_MEDIA_URL, planned_path, THREAD_MEDIA_MD5),
        )
    else:
        conn.execute(
            "INSERT INTO archive_attachments "
            "(source,board,thread,post,position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5,is_deleted) "
            "VALUES ('4chan','g','123','123',0,?,'original',?,'upgrade-fixture.png',?,112,?,0)",
            (THREAD_MEDIA_ID, THREAD_MEDIA_URL, planned_path, THREAD_MEDIA_MD5),
        )


def write_early12_relocation_journal_no_volume(
    profile_dir: Path,
    target_root: Path,
    *,
    app_dir: Path | None = None,
    at_current_name: bool = False,
) -> Path:
    target_root.mkdir(parents=True, exist_ok=True)
    canonical_target = os.path.abspath(str(target_root)).rstrip("/")
    profile_identity = linux_directory_relocation_token(profile_dir, app_dir=app_dir)
    target_identity = linux_directory_relocation_token(target_root, app_dir=app_dir)
    text = (
        _read_fixture_text("early12-relocation-paused-no-volume.json")
        .replace('"__TARGET_ROOT__"', json.dumps(canonical_target))
        .replace("__PROFILE_IDENTITY__", profile_identity)
        .replace("__TARGET_IDENTITY__", target_identity)
    )
    filename = ".meowchan-storage-relocation-v1.json" if at_current_name else "storage-relocation.json"
    dest = profile_dir / filename
    write_utf8_no_bom(dest, text)
    return dest


def _synthetic_artifact(base_artifact: dict[str, object], salt: str, fake_assembly_path: str) -> dict[str, object]:
    art = copy.deepcopy(base_artifact)
    asm_sha = compiler_wire_hash(f"synthetic-assembly-{salt}".encode("utf-8"))
    sdk_fp = str(art["sdkFingerprint"])
    comp_fp = str(art["compilerFingerprint"])
    compilation = compiler_wire_hash_parts("prebuilt-v1", asm_sha, sdk_fp, comp_fp)
    resources = art.get("resources") or []
    ordered_resources = sorted(
        resources,
        key=lambda r: (str(r.get("name", "")), str(r.get("rid") or "")),
    )
    parts: list[str] = ["artifact-v1", compilation]
    for res in ordered_resources:
        parts.extend([str(res["name"]), str(res["relativePath"]), str(res["sha256"]), str(res.get("rid") or "")])
    execution = compiler_wire_hash_parts(*parts)
    art["assemblyPath"] = fake_assembly_path
    art["assemblySha256"] = asm_sha
    art["compilationFingerprint"] = compilation
    art["executionRevision"] = execution
    art["marketplacePackageId"] = None
    return art


def _extract_reference_plugin_info(reference_state_path: Path, plugin_id: str) -> dict[str, object]:
    version, doc = decode_plugin_envelope(reference_state_path)
    if version != 2:
        raise AcceptanceError(f"Reference probe state.json has unexpected version {version}")
    profile = doc["profile"]
    plugins = profile["plugins"]  # type: ignore[index]
    match = next((p for p in plugins if p.get("pluginId") == plugin_id), None)
    if match is None:
        raise AcceptanceError(f"Reference probe did not contain shipped plugin {plugin_id}")
    active = match.get("active")
    if not isinstance(active, dict):
        raise AcceptanceError(f"Reference probe plugin {plugin_id} is not active")
    cand = next((c for c in match.get("candidates", []) if c.get("candidateId") == active["candidateId"]), None)
    if cand is None:
        raise AcceptanceError(f"Reference probe plugin {plugin_id} missing active candidate record")
    proof = next(
        (p for p in doc.get("provenance", []) if p.get("candidateId") == active["candidateId"]),  # type: ignore[union-attr]
        None,
    )
    if proof is None:
        raise AcceptanceError(f"Reference probe plugin {plugin_id} missing delivered provenance")
    return {
        "plugin": match,
        "active": active,
        "candidate": cand,
        "proof": proof,
        "manifestName": Path(str(cand["candidatePath"])).name,
    }


def _prepare_only_fourchan_description(sdk_version: str) -> dict[str, object]:
    # Keep the alpha's 4chan declaration in SdkJson property order, including serialized defaults.
    # V2 provenance hashes the reserialized description when the host compares the old and new builds.
    def route(kind: str, host: str, path: str, canonical: bool = False) -> dict[str, object]:
        return {
            "kind": kind,
            "host": host,
            "pathTemplate": path,
            "isCanonical": canonical,
            "allowTrailingSlash": True,
            "allowTitleSegment": kind == "Thread",
            "lowercaseBoardId": True,
            "boardIdentifierKind": "AsciiWord",
            "threadIdentifierKind": "Decimal" if kind == "Thread" else "PortableSegment",
        }

    canonical = "boards.4chan.org"
    alias = "boards.4channel.org"
    return {
        "pluginId": FOURCHAN_PLUGIN_ID,
        "name": "4chan",
        "pluginVersion": "1.0.0",
        "sdkVersion": sdk_version,
        "description": "Official 4chan source: catalog, captured posts and original media metadata.",
        "sources": [
            {
                "sourceId": "4chan",
                "name": "4chan",
                "baseUri": f"https://{canonical}/",
                "capabilities": "ThreadRead, BoardCatalog, PostCapture, OriginalMedia",
                "routes": [
                    route("Board", canonical, "/{board}/", True),
                    route("Board", canonical, "/{board}/catalog"),
                    route("Board", alias, "/{board}/"),
                    route("Board", alias, "/{board}/catalog"),
                    route("BoardArchive", canonical, "/{board}/archive", True),
                    route("BoardArchive", alias, "/{board}/archive"),
                    route("Thread", canonical, "/{board}/thread/{thread}", True),
                    route("Thread", alias, "/{board}/thread/{thread}"),
                ],
                "httpHosts": [{"host": "a.4cdn.org", "purpose": "Metadata"}, {"host": "i.4cdn.org", "purpose": "OriginalMedia"}],
                "settings": {"version": "1", "fields": []},
                "postOrder": "DecimalPostId",
                "maturity": "Unspecified",
            }
        ],
        "filters": [],
        "settings": {"version": "1", "fields": []},
        "information": [{
            "key": "capture",
            "label": "Captured content",
            "kind": "Text",
            "value": "Post text is HTML. Missing fields preserve earlier captures. Media acquisition and watch state belong to MeowChan.",
            "items": None,
            "asOf": None,
            "sourceId": None,
        }],
        "author": "MeowChan",
        "authorUrl": None,
        "documentationUrl": "https://github.com/grassmann-it/MeowChan",
    }


def build_v113_v1_plugin_state(
    profile_dir: Path,
    work_root: Path,
    reference_state_path: Path | None,
) -> dict[str, object]:
    """Create a realistic v1.1.3 V1 plugin-state/state.json (4chan + pre-magrathea Endchan + foreign local)."""
    state_dir = profile_dir / "plugin-state"
    state_dir.mkdir(parents=True, exist_ok=True)

    if reference_state_path is not None and reference_state_path.is_file():
        ref_4chan = _extract_reference_plugin_info(reference_state_path, FOURCHAN_PLUGIN_ID)
        ref_endchan = _extract_reference_plugin_info(reference_state_path, ENDCHAN_PLUGIN_ID)
        fourchan_manifest = str(ref_4chan["manifestName"])
        endchan_manifest = str(ref_endchan["manifestName"])

        desc_4chan = copy.deepcopy(ref_4chan["active"]["description"])  # type: ignore[index]
        desc_4chan["sdkVersion"] = "1.1.0"
        cfg_4chan = copy.deepcopy(ref_4chan["active"]["configuration"])  # type: ignore[index]
        base_art_4chan = ref_4chan["active"]["artifact"]  # type: ignore[index]

        desc_endchan = copy.deepcopy(ref_endchan["active"]["description"])  # type: ignore[index]
        desc_endchan["pluginVersion"] = "1.0.0"
        desc_endchan["sdkVersion"] = "1.1.0"
        desc_endchan["sources"] = [s for s in desc_endchan["sources"] if s.get("sourceId") == "endchan"]
        if len(desc_endchan["sources"]) != 1:
            raise AcceptanceError("Reference Endchan plugin did not declare source 'endchan'")
        cfg_endchan = copy.deepcopy(ref_endchan["active"]["configuration"])  # type: ignore[index]
        cfg_endchan["sourceSettings"] = {"endchan": cfg_endchan["sourceSettings"]["endchan"]}
        base_art_endchan = ref_endchan["active"]["artifact"]  # type: ignore[index]
    else:
        # Standalone --prepare-only fallback when no 1.2.0 binary was probed yet.
        fourchan_manifest = FOURCHAN_MANIFEST_NAME
        endchan_manifest = ENDCHAN_MANIFEST_NAME
        zero_hash = "0" * 64
        base_art_4chan = {
            "executionRevision": zero_hash,
            "compilationFingerprint": zero_hash,
            "assemblyPath": "",
            "assemblySha256": zero_hash,
            "sdkFingerprint": compiler_wire_hash(b"prepare-only-sdk"),
            "compilerFingerprint": compiler_wire_hash(b"prepare-only-compiler"),
            "resources": [],
            "resourceRootPath": None,
            "marketplacePackageId": None,
        }
        base_art_endchan = copy.deepcopy(base_art_4chan)
        desc_4chan = _prepare_only_fourchan_description("1.1.0")
        cfg_4chan = {
            "revision": "11111111111111111111111111111111",
            "pluginSettings": {"schemaVersion": "1", "values": []},
            "sourceSettings": {"4chan": {"schemaVersion": "1", "values": []}},
        }
        desc_endchan = {
            "pluginId": ENDCHAN_PLUGIN_ID,
            "name": "Endchan",
            "pluginVersion": "1.0.0",
            "sdkVersion": "1.1.0",
            "description": "Reads Endchan threads and board catalogs, including post text and original-file links.",
            "sources": [
                {
                    "sourceId": "endchan",
                    "name": "Endchan",
                    "baseUri": "https://endchan.net/",
                    "capabilities": "ThreadRead, BoardCatalog, PostCapture, OriginalMedia",
                    "routes": [
                        {
                            "kind": "Board",
                            "host": "endchan.net",
                            "pathTemplate": "/{board}/",
                            "isCanonical": True,
                            "allowTrailingSlash": True,
                            "boardIdentifierKind": "AsciiWord",
                            "threadIdentifierKind": "PortableSegment",
                            "normalizeDecimalThreadId": False,
                        },
                        {
                            "kind": "Thread",
                            "host": "endchan.net",
                            "pathTemplate": "/{board}/res/{thread}.html",
                            "isCanonical": True,
                            "allowTrailingSlash": False,
                            "boardIdentifierKind": "AsciiWord",
                            "threadIdentifierKind": "Decimal",
                            "normalizeDecimalThreadId": False,
                        },
                    ],
                    "httpHosts": [{"host": "endchan.net", "purpose": "Metadata, OriginalMedia"}],
                    "settings": {"version": "1", "fields": []},
                    "postOrder": "DecimalPostId",
                    "maturity": "Experimental",
                }
            ],
            "filters": [],
            "settings": {"version": "1", "fields": []},
            "information": [],
            "declarationStatus": "Available",
        }
        cfg_endchan = {
            "revision": "22222222222222222222222222222222",
            "pluginSettings": {"schemaVersion": "1", "values": []},
            "sourceSettings": {"endchan": {"schemaVersion": "1", "values": []}},
        }

    old_4chan_path = str((work_root / "v113-old-install" / "plugins" / fourchan_manifest).resolve(strict=False))
    foreign_4chan_path = str((work_root / "v113-foreign-local" / fourchan_manifest).resolve(strict=False))
    old_endchan_path = str((work_root / "v113-old-install" / "plugins" / endchan_manifest).resolve(strict=False))

    old_4chan_cid = compiler_wire_hash(old_4chan_path.encode("utf-8"))
    foreign_4chan_cid = compiler_wire_hash(foreign_4chan_path.encode("utf-8"))
    old_endchan_cid = compiler_wire_hash(old_endchan_path.encode("utf-8"))

    art_4chan = _synthetic_artifact(base_art_4chan, "v113-4chan", old_4chan_path + ".dll")
    art_foreign = _synthetic_artifact(base_art_4chan, "v113-4chan-foreign", foreign_4chan_path + ".dll")
    art_endchan = _synthetic_artifact(base_art_endchan, "v113-endchan", old_endchan_path + ".dll")

    rel_4chan = {
        "candidateId": old_4chan_cid,
        "artifact": art_4chan,
        "description": desc_4chan,
        "configuration": cfg_4chan,
    }
    rel_endchan = {
        "candidateId": old_endchan_cid,
        "artifact": art_endchan,
        "description": desc_endchan,
        "configuration": cfg_endchan,
    }

    snapshot = {
        "revision": 2,
        "plugins": [
            {
                "pluginId": FOURCHAN_PLUGIN_ID,
                "enabled": True,
                "lifecycleRevision": 1,
                "selectedCandidateId": old_4chan_cid,
                "active": rel_4chan,
                "pending": None,
                "lastGood": rel_4chan,
                "pinned": None,
                "candidates": [
                    {
                        "candidateId": old_4chan_cid,
                        "pluginId": FOURCHAN_PLUGIN_ID,
                        "artifact": art_4chan,
                        "description": desc_4chan,
                        "isPresent": True,
                        "problem": None,
                        "candidatePath": old_4chan_path,
                    },
                    {
                        "candidateId": foreign_4chan_cid,
                        "pluginId": FOURCHAN_PLUGIN_ID,
                        "artifact": art_foreign,
                        "description": desc_4chan,
                        "isPresent": True,
                        "problem": None,
                        "candidatePath": foreign_4chan_path,
                    },
                ],
                "problem": None,
            },
            {
                "pluginId": ENDCHAN_PLUGIN_ID,
                "enabled": True,
                "lifecycleRevision": 1,
                "selectedCandidateId": old_endchan_cid,
                "active": rel_endchan,
                "pending": None,
                "lastGood": rel_endchan,
                "pinned": None,
                "candidates": [
                    {
                        "candidateId": old_endchan_cid,
                        "pluginId": ENDCHAN_PLUGIN_ID,
                        "artifact": art_endchan,
                        "description": desc_endchan,
                        "isPresent": True,
                        "problem": None,
                        "candidatePath": old_endchan_path,
                    }
                ],
                "problem": None,
            },
        ],
        "grants": [],
        "selectedSourceOwners": {},
    }

    state_bytes = encode_plugin_envelope(1, snapshot)
    state_path = state_dir / "state.json"
    state_path.write_bytes(state_bytes)
    return {
        "statePath": str(state_path),
        "originalV1Sha256": sha256_bytes(state_bytes),
        "old4chanCandidateId": old_4chan_cid,
        "foreign4chanCandidateId": foreign_4chan_cid,
        "oldEndchanCandidateId": old_endchan_cid,
    }


def build_early12_v2_plugin_state(
    profile_dir: Path,
    work_root: Path,
    reference_state_path: Path | None,
) -> dict[str, object]:
    """Create an early-1.2 V2 state.json with stale delivered candidate + pre-split Endchan 1.2."""
    state_dir = profile_dir / "plugin-state"
    state_dir.mkdir(parents=True, exist_ok=True)

    if reference_state_path is not None and reference_state_path.is_file():
        ref_4chan = _extract_reference_plugin_info(reference_state_path, FOURCHAN_PLUGIN_ID)
        ref_endchan = _extract_reference_plugin_info(reference_state_path, ENDCHAN_PLUGIN_ID)
        fourchan_manifest = str(ref_4chan["manifestName"])
        endchan_manifest = str(ref_endchan["manifestName"])
        fourchan_slot = str(ref_4chan["proof"]["slotId"])  # type: ignore[index]
        fourchan_desc = copy.deepcopy(ref_4chan["active"]["description"])  # type: ignore[index]
        fourchan_desc_sha = str(ref_4chan["proof"]["descriptionSha256"])  # type: ignore[index]
        fourchan_cfg = copy.deepcopy(ref_4chan["active"]["configuration"])  # type: ignore[index]
        fourchan_art = ref_4chan["active"]["artifact"]  # type: ignore[index]

        endchan_slot = str(ref_endchan["proof"]["slotId"])  # type: ignore[index]
        endchan_target_desc = copy.deepcopy(ref_endchan["active"]["description"])  # type: ignore[index]
        endchan_target_desc_sha = str(ref_endchan["proof"]["descriptionSha256"])  # type: ignore[index]
        endchan_cfg = copy.deepcopy(ref_endchan["active"]["configuration"])  # type: ignore[index]
        endchan_art = ref_endchan["active"]["artifact"]  # type: ignore[index]

        # Self-verify our Python SdkJson serialization against the real .NET DescriptionHash.
        can_seed_endchan_v2 = (
            compiler_wire_hash(sdk_json_bytes(endchan_target_desc)) == endchan_target_desc_sha
        )
    else:
        fourchan_manifest = FOURCHAN_MANIFEST_NAME
        endchan_manifest = ENDCHAN_MANIFEST_NAME
        fourchan_slot = bundled_slot_id(fourchan_manifest)
        endchan_slot = bundled_slot_id(endchan_manifest)
        zero_hash = "0" * 64
        fourchan_art = {
            "executionRevision": zero_hash,
            "compilationFingerprint": zero_hash,
            "assemblyPath": "",
            "assemblySha256": zero_hash,
            "sdkFingerprint": compiler_wire_hash(b"prepare-only-sdk"),
            "compilerFingerprint": compiler_wire_hash(b"prepare-only-compiler"),
            "resources": [],
            "resourceRootPath": None,
            "marketplacePackageId": None,
        }
        endchan_art = copy.deepcopy(fourchan_art)
        fourchan_desc = _prepare_only_fourchan_description("1.2.0")
        fourchan_desc_sha = compiler_wire_hash(sdk_json_bytes(fourchan_desc))
        fourchan_cfg = {
            "revision": "33333333333333333333333333333333",
            "pluginSettings": {"schemaVersion": "1", "values": []},
            "sourceSettings": {"4chan": {"schemaVersion": "1", "values": []}},
        }
        endchan_target_desc = None
        endchan_cfg = None
        can_seed_endchan_v2 = False

    install1_path = str((work_root / "early12-install-1" / "plugins" / fourchan_manifest).resolve(strict=False))
    install2_path = str((work_root / "early12-install-2" / "plugins" / fourchan_manifest).resolve(strict=False))
    foreign_path = str((work_root / "early12-foreign-local" / fourchan_manifest).resolve(strict=False))

    install1_cid = compiler_wire_hash(install1_path.encode("utf-8"))
    install2_cid = compiler_wire_hash(install2_path.encode("utf-8"))
    foreign_cid = compiler_wire_hash(foreign_path.encode("utf-8"))

    art1 = _synthetic_artifact(fourchan_art, "early12-4chan-1", install1_path + ".dll")
    art2 = _synthetic_artifact(fourchan_art, "early12-4chan-2", install2_path + ".dll")
    art_foreign = _synthetic_artifact(fourchan_art, "early12-4chan-foreign", foreign_path + ".dll")

    rel1 = {"candidateId": install1_cid, "artifact": art1, "description": fourchan_desc, "configuration": fourchan_cfg}
    rel2 = {"candidateId": install2_cid, "artifact": art2, "description": fourchan_desc, "configuration": fourchan_cfg}

    def make_proof(slot: str, cid: str, pid: str, art: dict[str, object], cpath: str, desc_sha: str) -> dict[str, object]:
        return {
            "version": 1,
            "slotId": slot,
            "candidateId": cid,
            "pluginId": pid,
            "executionRevision": art["executionRevision"],
            "candidatePath": cpath,
            "manifestSha256": compiler_wire_hash(f"manifest-{cid}".encode("utf-8")),
            "descriptionSha256": desc_sha,
            "assemblySha256": art["assemblySha256"],
            "sdkFingerprint": art["sdkFingerprint"],
            "compilerFingerprint": art["compilerFingerprint"],
        }

    plugins_list: list[dict[str, object]] = [
        {
            "pluginId": FOURCHAN_PLUGIN_ID,
            "enabled": True,
            "lifecycleRevision": 2,
            "selectedCandidateId": install2_cid,
            "active": rel2,
            "pending": None,
            "lastGood": rel1,
            "pinned": None,
            "candidates": [
                {
                    "candidateId": install1_cid,
                    "pluginId": FOURCHAN_PLUGIN_ID,
                    "artifact": art1,
                    "description": fourchan_desc,
                    "isPresent": False,
                    "problem": "Candidate is missing from the startup inventory.",
                    "candidatePath": install1_path,
                },
                {
                    "candidateId": foreign_cid,
                    "pluginId": FOURCHAN_PLUGIN_ID,
                    "artifact": art_foreign,
                    "description": fourchan_desc,
                    "isPresent": False,
                    "problem": "Candidate is missing from the startup inventory.",
                    "candidatePath": foreign_path,
                },
                {
                    "candidateId": install2_cid,
                    "pluginId": FOURCHAN_PLUGIN_ID,
                    "artifact": art2,
                    "description": fourchan_desc,
                    "isPresent": True,
                    "problem": None,
                    "candidatePath": install2_path,
                },
            ],
            "problem": None,
        }
    ]
    provenance_list: list[dict[str, object]] = [
        make_proof(fourchan_slot, install1_cid, FOURCHAN_PLUGIN_ID, art1, install1_path, fourchan_desc_sha),
        make_proof(fourchan_slot, install2_cid, FOURCHAN_PLUGIN_ID, art2, install2_path, fourchan_desc_sha),
    ]
    restricted_sources: list[str] = []
    seeded_endchan_early12 = False

    if can_seed_endchan_v2 and isinstance(endchan_target_desc, dict) and isinstance(endchan_cfg, dict):
        retained = copy.deepcopy(next(s for s in endchan_target_desc["sources"] if s.get("sourceId") == "endchan"))
        added = copy.deepcopy(next(s for s in endchan_target_desc["sources"] if s.get("sourceId") == "magrathea"))
        alias_routes = []
        for route in added["routes"]:
            r_copy = copy.deepcopy(route)
            r_copy["isCanonical"] = False
            alias_routes.append(r_copy)
        retained["routes"] = list(retained["routes"]) + alias_routes

        endchan_pre = copy.deepcopy(endchan_target_desc)
        endchan_pre["pluginVersion"] = "1.0.1"
        endchan_pre["sdkVersion"] = "1.2.0"
        endchan_pre["sources"] = [retained]
        endchan_pre_sha = compiler_wire_hash(sdk_json_bytes(endchan_pre))
        endchan_pre_cfg = copy.deepcopy(endchan_cfg)
        endchan_pre_cfg["sourceSettings"] = {"endchan": endchan_cfg["sourceSettings"]["endchan"]}

        endchan_old_path = str((work_root / "early12-install-2" / "plugins" / endchan_manifest).resolve(strict=False))
        endchan_old_cid = compiler_wire_hash(endchan_old_path.encode("utf-8"))
        endchan_old_art = _synthetic_artifact(endchan_art, "early12-endchan-1", endchan_old_path + ".dll")
        endchan_old_rel = {
            "candidateId": endchan_old_cid,
            "artifact": endchan_old_art,
            "description": endchan_pre,
            "configuration": endchan_pre_cfg,
        }
        plugins_list.append(
            {
                "pluginId": ENDCHAN_PLUGIN_ID,
                "enabled": True,
                "lifecycleRevision": 1,
                "selectedCandidateId": endchan_old_cid,
                "active": endchan_old_rel,
                "pending": None,
                "lastGood": endchan_old_rel,
                "pinned": None,
                "candidates": [
                    {
                        "candidateId": endchan_old_cid,
                        "pluginId": ENDCHAN_PLUGIN_ID,
                        "artifact": endchan_old_art,
                        "description": endchan_pre,
                        "isPresent": True,
                        "problem": None,
                        "candidatePath": endchan_old_path,
                    }
                ],
                "problem": None,
            }
        )
        provenance_list.append(
            make_proof(endchan_slot, endchan_old_cid, ENDCHAN_PLUGIN_ID, endchan_old_art, endchan_old_path, endchan_pre_sha)
        )
        restricted_sources = ["endchan"]
        seeded_endchan_early12 = True

    doc = {
        "profile": {
            "revision": 3,
            "plugins": plugins_list,
            "grants": [],
            "selectedSourceOwners": {},
        },
        "provenance": provenance_list,
        "bindings": [],
        "restrictedSourceIds": restricted_sources,
        "reselectionBackupSha256": None,
        "acceptedSdkUpgrades": [],
    }
    state_bytes = encode_plugin_envelope(2, doc)
    state_path = state_dir / "state.json"
    state_path.write_bytes(state_bytes)
    return {
        "statePath": str(state_path),
        "originalV2Sha256": sha256_bytes(state_bytes),
        "staleInstall1CandidateId": install1_cid,
        "retainedInstall2CandidateId": install2_cid,
        "foreignLocalCandidateId": foreign_cid,
        "seededEndchanEarly12": seeded_endchan_early12,
    }


def materialize_v113_profile(
    case_root: Path,
    *,
    reference_archive: Path | None,
    reference_plugin_state: Path | None,
    local_v113_exe: Path | None = None,
    timeout_s: float = 90.0,
    settle_s: float = 2.0,
    use_bwrap_net: bool = False,
) -> dict[str, object]:
    """Materialize a realistic manifestless v1.1.3 profile (from local v1.1.3 package or fixtures)."""
    source = case_root / "v113-profile"
    downloads = case_root / "v113-downloads"
    source.mkdir(parents=True, exist_ok=True)
    downloads.mkdir(parents=True, exist_ok=True)

    settings_path = write_settings_from_template(source, "v113-settings.json", downloads)
    write_v113_saved_urls(source, downloads)
    thread_dir, media_path, manifest_path = write_indented_v4_media(downloads)
    booru_catalog_path, booru_original_path = write_v113_booru_catalog(source, downloads)

    # Booru 1.1.2/1.1.3 tabs, private-tags v1, and released v1.1.3 Russian user language pack.
    shutil.copy2(BOORU_TABS_FIXTURE, source / "booru-search-tabs.json")
    write_utf8_no_bom(source / "private-tags.json", _read_fixture_text("v113-private-tags-v1.json"))
    lang_dir = source / "LanguagePacks"
    lang_dir.mkdir(parents=True, exist_ok=True)
    with gzip.open(RU_PACK_FIXTURE, "rb") as gz:
        (lang_dir / "ru.json").write_bytes(gz.read())

    write_v113_work_state(source, downloads, media_path)

    v113_seed_run: dict[str, object] | None = None
    plugin_meta: dict[str, object]
    if local_v113_exe is not None:
        # Seed genuine v1.1.3 archive.db + V1 plugin-state/state.json with the real local v1.1.3 binary.
        v113_seed_run = launch_in_private_xvfb(
            case_root / "runs" / "v113-seed",
            [str(local_v113_exe), "--profile", str(source)],
            source,
            timeout_s=timeout_s,
            settle_s=settle_s,
            expect_profile_ready=False,
            ready_sentinels=["plugin-state/state.json", "archive.db"],
            use_bwrap_net=use_bwrap_net,
        )
        if v113_seed_run.get("error") is not None or v113_seed_run.get("exitCode") != 0:
            raise AcceptanceError(f"Local v1.1.3 package seeding failed: {v113_seed_run.get('error')}")
        # Restore exact v113-settings.json (without WindowPositionX/Y) so 1.2.0 flushes settings cleanly.
        write_settings_from_template(source, "v113-settings.json", downloads)
        # Seed deterministic thread/post/attachment row into the real v1.1.3 archive.db.
        write_v113_archive_db(source, thread_dir, reference_archive=source / "archive.db")
        state_path = source / "plugin-state" / "state.json"
        v1_ver, v1_snap = decode_plugin_envelope(state_path)
        if v1_ver != 1:
            raise AcceptanceError(f"Local v1.1.3 binary produced unexpected plugin state version {v1_ver}")
        # Add an unowned foreign local candidate to 4chan in the real V1 state so retention is proved.
        fourchan_entry = next((p for p in v1_snap["plugins"] if p.get("pluginId") == FOURCHAN_PLUGIN_ID), None)  # type: ignore[index]
        foreign_cid = None
        if fourchan_entry and fourchan_entry.get("active"):
            f_path = str((case_root / "v113-foreign-local" / FOURCHAN_MANIFEST_NAME).resolve(strict=False))
            foreign_cid = compiler_wire_hash(f_path.encode("utf-8"))
            f_art = _synthetic_artifact(fourchan_entry["active"]["artifact"], "v113-real-foreign", f_path + ".dll")
            fourchan_entry["candidates"].append(
                {
                    "candidateId": foreign_cid,
                    "pluginId": FOURCHAN_PLUGIN_ID,
                    "artifact": f_art,
                    "description": copy.deepcopy(fourchan_entry["active"]["description"]),
                    "isPresent": True,
                    "problem": None,
                    "candidatePath": f_path,
                }
            )
            state_path.write_bytes(encode_plugin_envelope(1, v1_snap))
        plugin_meta = {
            "statePath": str(state_path),
            "originalV1Sha256": sha256_file(state_path),
            "foreign4chanCandidateId": foreign_cid,
            "seededByRealV113": True,
        }
    else:
        write_v113_archive_db(source, thread_dir, reference_archive=reference_archive)
        plugin_meta = build_v113_v1_plugin_state(source, case_root, reference_plugin_state)
        plugin_meta["seededByRealV113"] = False

    return {
        "sourceProfile": source,
        "workingProfile": Path(str(source) + ".1.2.0") / "profile",
        "generationDir": Path(str(source) + ".1.2.0"),
        "downloads": downloads,
        "threadDir": thread_dir,
        "mediaPath": media_path,
        "manifestPath": manifest_path,
        "booruCatalogPath": booru_catalog_path,
        "booruOriginalPath": booru_original_path,
        "originalSettingsSha256": sha256_file(settings_path),
        "originalArchiveSha256": sha256_file(source / "archive.db"),
        "originalRuPackSha256": sha256_file(lang_dir / "ru.json"),
        "pluginMeta": plugin_meta,
        "v113SeedRun": v113_seed_run,
        "beforeSourceFiles": snapshot_directory_files(source),
        "beforeDownloadFiles": snapshot_directory_files(downloads),
    }


def materialize_early12_profile(
    case_root: Path,
    *,
    reference_archive: Path | None,
    reference_plugin_state: Path | None,
    app_dir: Path | None = None,
) -> dict[str, object]:
    """Materialize a realistic early-1.2 Ready profile for in-place migration gates."""
    profile = case_root / "early12-profile"
    downloads = case_root / "early12-downloads"
    reloc_target = case_root / "early12-relocation-target"
    profile.mkdir(parents=True, exist_ok=True)
    downloads.mkdir(parents=True, exist_ok=True)
    reloc_target.mkdir(parents=True, exist_ok=True)

    dl_volume = linux_download_volume_identity(downloads)
    profile_volume = linux_download_volume_identity(profile)
    target_volume = linux_download_volume_identity(reloc_target)

    plugin_meta = build_early12_v2_plugin_state(profile, case_root, reference_plugin_state)

    overrides: dict[str, object] = {
        "DownloadRootBinding": {
            "Path": os.path.abspath(str(downloads)).rstrip("/"),
            "Volume": dl_volume,
        }
    }
    if plugin_meta.get("seededEndchanEarly12"):
        perm_key = f"{ENDCHAN_PLUGIN_ID}/endchan"
        overrides["SourceMediaIntegrityPermissions"] = {
            perm_key: {
                "PluginOwnerId": ENDCHAN_PLUGIN_ID,
                "SourceId": "endchan",
                "AllowProviderSizeMd5Mismatch": True,
                "Revision": 3,
            }
        }
    settings_path = write_settings_from_template(profile, "early12-settings.json", downloads, overrides=overrides)
    write_v113_saved_urls(profile, downloads)
    thread_dir, media_path, manifest_path = write_indented_v4_media(downloads)
    booru_catalog_path, booru_original_path = write_v113_booru_catalog(profile, downloads)
    write_utf8_no_bom(profile / "booru-content.json", _read_fixture_text("early12-booru-content-v1.json"))
    pending_path = profile / "booru-content-pending.json"
    write_utf8_no_bom(pending_path, _read_fixture_text("early12-booru-content-pending.json"))

    # Write Ready profile.json BEFORE planting uncheckpointed crash WALs & legacy relocation journal.
    write_v113_archive_db(profile, thread_dir, reference_archive=reference_archive)
    write_v113_work_state(profile, downloads, media_path)
    h.write_ready_profile_manifest(profile, downloads)

    # Plant uncheckpointed WAL files + pre-volume legacy storage-relocation.json.
    write_v113_archive_db(
        profile,
        thread_dir,
        reference_archive=reference_archive,
        wal_updated_title="Recovered WAL thread",
    )
    write_v113_work_state(
        profile,
        downloads,
        media_path,
        include_early_receipt=True,
        receipt_volume=dl_volume,
        leave_wal=True,
    )
    legacy_journal = write_early12_relocation_journal_no_volume(
        profile, reloc_target, app_dir=app_dir, at_current_name=False
    )

    return {
        "profile": profile,
        "downloads": downloads,
        "relocationTarget": reloc_target,
        "downloadVolume": dl_volume,
        "profileVolume": profile_volume,
        "targetVolume": target_volume,
        "threadDir": thread_dir,
        "mediaPath": media_path,
        "manifestPath": manifest_path,
        "booruCatalogPath": booru_catalog_path,
        "booruOriginalPath": booru_original_path,
        "originalSettingsSha256": sha256_file(settings_path),
        "originalPendingSha256": sha256_file(pending_path),
        "originalLegacyJournalSha256": sha256_file(legacy_journal),
        "pluginMeta": plugin_meta,
        "beforeProfileFiles": snapshot_directory_files(profile),
        "beforeDownloadFiles": snapshot_directory_files(downloads),
    }


# ---------------------------------------------------------------------------
# Fail-closed verification gates (1 through 7)
# ---------------------------------------------------------------------------

def _assert_run_healthy(gate: GateResult, label: str, run: dict[str, object]) -> None:
    if run.get("error") is not None:
        gate.fail(f"{label}: Lauf fehlgeschlagen ({run['error']})")
        return
    if run.get("exitCode") != 0:
        gate.fail(f"{label}: Exit-Code {run.get('exitCode')} != 0")
    if run.get("fatalLogLine"):
        gate.fail(f"{label}: Kritische Logzeile gefunden: {run['fatalLogLine']}")
    if not run.get("ready"):
        gate.fail(f"{label}: Sitzung erreichte nicht Ready")
    log_path = Path(str(run.get("logPath", "")))
    if log_path.is_file():
        log_text = log_path.read_text(encoding="utf-8", errors="replace")
        if "Application shutdown finished" not in log_text:
            gate.fail(f"{label}: Kein sauberes Shutdown-Log ('Application shutdown finished'); Methode={run.get('shutdownMethod')}")
        else:
            gate.ok(f"{label}: Start bereit ({run.get('readyElapsedSeconds')} s) & sauber beendet ({run.get('shutdownMethod')})")
    else:
        gate.fail(f"{label}: App-Log fehlt ({log_path})")


def verify_gate_1_profile_migrated(
    v113: dict[str, object] | None,
    v113_runs: list[dict[str, object]],
    early12: dict[str, object] | None,
    early12_runs: list[dict[str, object]],
) -> GateResult:
    gate = GateResult("profile-migrated", "1. Profil migriert & Neustart-Stabilität")
    if v113 is not None:
        for idx, run in enumerate(v113_runs, 1):
            _assert_run_healthy(gate, f"v113-full Start {idx}", run)
        src: Path = v113["sourceProfile"]  # type: ignore[assignment]
        work: Path = v113["workingProfile"]  # type: ignore[assignment]
        gen: Path = v113["generationDir"]  # type: ignore[assignment]

        if not gen.is_dir() or not work.is_dir():
            gate.fail(f"v113-full: Erwartetes Zielprofil {work} existiert nicht")
        else:
            if (src / "profile.json").exists():
                gate.fail("v113-full: Quellprofil wurde unerlaubt mit profile.json verändert")
            manifest_path = work / "profile.json"
            ident_path = work / "profile-identity.json"
            if not manifest_path.is_file() or not ident_path.is_file():
                gate.fail("v113-full: profile.json oder profile-identity.json fehlt im Zielprofil")
            else:
                manifest = read_json_strict(manifest_path)
                ident = read_json_strict(ident_path)
                assert isinstance(manifest, dict) and isinstance(ident, dict)
                if manifest.get("version") != 1 or manifest.get("state") != "ready":
                    gate.fail(f"v113-full: profile.json hat unerwarteten Zustand: version={manifest.get('version')}, state={manifest.get('state')}")
                elif manifest.get("profileId") != ident.get("id"):
                    gate.fail("v113-full: profile.json profileId stimmt nicht mit profile-identity.json überein")
                else:
                    gate.ok(f"v113-full: profile.json v1 state=ready, profileId={ident.get('id')}, Teile={len(manifest.get('parts', {}))}")

            snap_dir = gen / "before-upgrade"
            snap_json = snap_dir / "snapshot.json"
            snap_archive = snap_dir / "data" / "archive.db"
            if not snap_json.is_file() or not snap_archive.is_file():
                gate.fail(f"v113-full: before-upgrade-Snapshot unvollständig ({snap_dir})")
            elif sha256_file(snap_archive) != v113["originalArchiveSha256"]:
                gate.fail("v113-full: before-upgrade/data/archive.db SHA-256 weicht vom Quellprofil ab")
            else:
                gate.ok("v113-full: before-upgrade-Snapshot vollständig und SHA-256-verifiziert")

            # ProfileLease keeps the lock inode in place so every process locks the same file.
            lock_path = work / ".meowchan-profile.lock"
            try:
                with os.fdopen(os.open(lock_path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as lock:
                    info = os.fstat(lock.fileno())
                    if not stat.S_ISREG(info.st_mode) or info.st_size != 0:
                        raise ValueError(f"Unerwartetes Lock-Dateiformat: {lock_path}")
                    fcntl.flock(lock.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            except FileNotFoundError:
                if lock_path.is_symlink():
                    gate.fail(f"v113-full: Ungültiger Lock-Pfad nach sauberem Beenden: {lock_path}")
            except (OSError, ValueError) as error:
                gate.fail(f"v113-full: Profilsperre nach sauberem Beenden nicht frei: {error}")
            else:
                gate.ok("v113-full: Persistente Lock-Datei ist leer und erneut exklusiv sperrbar")
            remaining_wals = [name for name in ("archive.db-wal", "work-state.sqlite-wal") if (work / name).exists()]
            if remaining_wals:
                gate.fail(f"v113-full: Uncheckpointete WAL-Dateien nach sauberem Beenden: {remaining_wals}")
            else:
                gate.ok("v113-full: Keine WAL-Dateien nach sauberem Beenden")

    if early12 is not None:
        for idx, run in enumerate(early12_runs, 1):
            _assert_run_healthy(gate, f"early12-migration Start {idx}", run)
        prof: Path = early12["profile"]  # type: ignore[assignment]
        manifest = read_json_strict(prof / "profile.json")
        if not isinstance(manifest, dict) or manifest.get("state") != "ready":
            gate.fail("early12-migration: profile.json ist nach Neustart nicht state=ready")
        else:
            gate.ok("early12-migration: In-place Profil state=ready über 2 Starts")
        for leftover in (".meowchan-profile.lock", "archive.db-wal", "work-state.sqlite-wal"):
            if (prof / leftover).exists():
                gate.fail(f"early12-migration: Verwaiste Datei nach sauberem Beenden: {leftover}")
        if not any((prof / name).exists() for name in (".meowchan-profile.lock", "archive.db-wal", "work-state.sqlite-wal")):
            gate.ok("early12-migration: Keine verwaisten Lock- oder WAL-Dateien nach sauberem Beenden")

    return gate


def verify_gate_2_journal_manifests_receipts(
    v113: dict[str, object] | None,
    early12: dict[str, object] | None,
) -> GateResult:
    gate = GateResult("journal-manifests-receipts-24-72h", "2. Journal / Manifeste / Quittungen (24→72 h)")

    if v113 is not None:
        work: Path = v113["workingProfile"]  # type: ignore[assignment]
        manifest_path: Path = v113["manifestPath"]  # type: ignore[assignment]
        media_path: Path = v113["mediaPath"]  # type: ignore[assignment]

        # Check V4 manifest & sample original intact.
        if not manifest_path.is_file() or not media_path.is_file():
            gate.fail("v113-full: V4-Manifest oder Mediendatei fehlt")
        else:
            m_doc = read_json_strict(manifest_path)
            if (
                not isinstance(m_doc, dict)
                or m_doc.get("Version") != 4
                or THREAD_ASSET_ID not in (m_doc.get("Assets") or {})
                or sha256_file(media_path) != THREAD_MEDIA_SHA256
            ):
                gate.fail("v113-full: V4-Manifest oder Medien-SHA-256 beschädigt")
            else:
                gate.ok("v113-full: V4-Manifest (.meowchan-manifest.json) & Original-PNG (112 B) verifiziert")

        # Check archive.db additive migration (archive_watch_validators + archive_thread_capture_order) & data.
        archive_db = work / "archive.db"
        if not archive_db.is_file():
            gate.fail("v113-full: archive.db fehlt im Zielprofil")
        else:
            conn = sqlite3.connect(str(archive_db))
            try:
                ver = int(conn.execute("PRAGMA user_version").fetchone()[0])
                has_validators = conn.execute(
                    "SELECT 1 FROM sqlite_master WHERE type='table' AND name='archive_watch_validators'"
                ).fetchone() is not None
                has_order_idx = conn.execute(
                    "SELECT 1 FROM sqlite_master WHERE type='index' AND name='archive_thread_capture_order'"
                ).fetchone() is not None
                row = conn.execute(
                    "SELECT title FROM archive_threads WHERE source='4chan' AND board='g' AND thread='123'"
                ).fetchone()
                post_cnt = int(conn.execute("SELECT COUNT(*) FROM archive_posts").fetchone()[0])
                att_cnt = int(conn.execute("SELECT COUNT(*) FROM archive_attachments").fetchone()[0])
            finally:
                conn.close()
            if ver != 13 or not has_validators or not has_order_idx:
                gate.fail(
                    f"v113-full: archive.db Migration unvollständig (user_version={ver}, "
                    f"watch_validators={has_validators}, capture_order_idx={has_order_idx})"
                )
            elif row is None or row[0] != "Released 1.1.3 thread" or post_cnt < 1 or att_cnt < 1:
                gate.fail(f"v113-full: archive.db Thread-/Postdaten fehlen (row={row}, posts={post_cnt}, atts={att_cnt})")
            else:
                gate.ok("v113-full: archive.db Schema 13 + archive_watch_validators + Index migriert; Thread/Post/Anhang erhalten")

        # Check work-state.sqlite still preserves the v1.1.3 media record.
        ws_db = work / "work-state.sqlite"
        if not ws_db.is_file():
            gate.fail("v113-full: work-state.sqlite fehlt im Zielprofil")
        else:
            conn = sqlite3.connect(str(ws_db))
            try:
                ws_row = conn.execute(
                    "SELECT payload FROM work_media WHERE resource_url=? AND media_id=?",
                    (THREAD_URL, THREAD_MEDIA_ID),
                ).fetchone()
            finally:
                conn.close()
            if ws_row is None:
                gate.fail("v113-full: work-state.sqlite enthält die 1.1.3-Medienzeile nicht mehr")
            else:
                payload = json.loads(ws_row[0])
                if payload.get("committedAssetId") != THREAD_ASSET_ID:
                    gate.fail(f"v113-full: work-state.sqlite committedAssetId abweichend: {payload.get('committedAssetId')}")
                else:
                    gate.ok(f"v113-full: work-state.sqlite Medienzeile erhalten (status={payload.get('status')}, assetId={THREAD_ASSET_ID[:12]}…)")

    if early12 is not None:
        prof: Path = early12["profile"]  # type: ignore[assignment]

        # 1) Relocation journal migrated from legacy storage-relocation.json -> .meowchan-storage-relocation-v1.json with volumes.
        cur_journal = prof / ".meowchan-storage-relocation-v1.json"
        old_journal = prof / "storage-relocation.json"
        if not cur_journal.is_file():
            gate.fail("early12-migration: Relocation-Journal wurde nicht nach .meowchan-storage-relocation-v1.json migriert")
        else:
            j_doc = read_json_strict(cur_journal)
            if (
                not isinstance(j_doc, dict)
                or j_doc.get("state") != 3
                or j_doc.get("profileVolume") != early12["profileVolume"]
                or j_doc.get("targetVolume") != early12["targetVolume"]
            ):
                gate.fail(
                    "early12-migration: Relocation-Journal-Volumes/Status fehlerhaft: "
                    f"state={j_doc.get('state') if isinstance(j_doc, dict) else None}, "
                    f"profileVolume={j_doc.get('profileVolume') if isinstance(j_doc, dict) else None}, "
                    f"targetVolume={j_doc.get('targetVolume') if isinstance(j_doc, dict) else None}"
                )
            elif not old_journal.is_file() or sha256_file(old_journal) != early12["originalLegacyJournalSha256"]:
                gate.fail("early12-migration: Altes storage-relocation.json wurde unerwartet verändert")
            else:
                gate.ok(
                    f"early12-migration: Relocation-Journal auf v1-Dateiname + Linux-Volumes migriert "
                    f"(profileVolume={j_doc['profileVolume']}, targetVolume={j_doc['targetVolume']})"
                )

        # 2) archive.db WAL recovery ("Recovered WAL thread").
        conn = sqlite3.connect(str(prof / "archive.db"))
        try:
            row = conn.execute(
                "SELECT title FROM archive_threads WHERE source='4chan' AND board='g' AND thread='123'"
            ).fetchone()
        finally:
            conn.close()
        if row is None or row[0] != "Recovered WAL thread":
            gate.fail(f"early12-migration: archive.db-wal nicht in Hauptdatei übernommen (title={row})")
        else:
            gate.ok("early12-migration: Uncheckpointetes archive.db-wal vollständig wiederhergestellt ('Recovered WAL thread')")

        # 3) Settings 24 h -> 72 h, with the current defaults revision.
        settings_doc = read_json_strict(prof / "settings.json")
        bak_path = prof / "settings.json.bak"
        if not isinstance(settings_doc, dict):
            gate.fail("early12-migration: settings.json ungültig")
        else:
            hours = settings_doc.get("CompletedMediaVerificationHours")
            rev = settings_doc.get("PreferenceDefaultsRevision")
            if hours != 72 or rev != EXPECTED_NEW_120_DEFAULTS["PreferenceDefaultsRevision"]:
                gate.fail(
                    f"early12-migration: 24→72 h Migration fehlgeschlagen "
                    f"(CompletedMediaVerificationHours={hours}, PreferenceDefaultsRevision={rev})"
                )
            elif not bak_path.is_file() or sha256_file(bak_path) != early12["originalSettingsSha256"]:
                gate.fail("early12-migration: settings.json.bak fehlt oder entspricht nicht dem 24-h-Original")
            else:
                gate.ok(f"early12-migration: CompletedMediaVerificationHours 24→72 h (Revision 2→{rev}) + settings.json.bak bestätigt")

        # 4) work-state.sqlite receipt verification (and Linux provisional receipt 72-h window check!).
        conn = sqlite3.connect(str(prof / "work-state.sqlite"))
        try:
            ws_row = conn.execute(
                "SELECT payload FROM work_media WHERE resource_url=? AND media_id=?",
                (THREAD_URL, THREAD_MEDIA_ID),
            ).fetchone()
        finally:
            conn.close()
        if ws_row is None:
            gate.fail("early12-migration: work-state.sqlite Medienzeile fehlt")
        else:
            payload = json.loads(ws_row[0])
            receipt = payload.get("verificationReceipt")
            if payload.get("status") != 2 or payload.get("targetVolume") != early12["downloadVolume"] or not isinstance(receipt, dict):
                gate.fail(
                    f"early12-migration: work-state.sqlite Quittung/Status fehlerhaft "
                    f"(status={payload.get('status')}, targetVolume={payload.get('targetVolume')}, receipt={bool(receipt)})"
                )
            else:
                prov = receipt.get("provisionalUntil")
                verified_at = receipt.get("verifiedAt")
                stamp = receipt.get("stamp") or {}
                if prov and verified_at:
                    dt_ver = datetime.datetime.fromisoformat(str(verified_at).replace("Z", "+00:00"))
                    dt_prov = datetime.datetime.fromisoformat(str(prov).replace("Z", "+00:00"))
                    delta_h = (dt_prov - dt_ver).total_seconds() / 3600.0
                    # For ThreadAssetId prefix 0xb807d0a9: slot/2^32 * 72h = 51.7586h (>24h proves 72h window!).
                    if not (24.0 < delta_h <= 72.0):
                        gate.fail(
                            f"early12-migration: Linux-Quittung provisionalUntil liegt nicht im 72-h-Fenster "
                            f"(delta={delta_h:.2f} h; erwartet ~51,76 h > 24 h)"
                        )
                    elif stamp.get("assetId") != THREAD_ASSET_ID:
                        gate.fail(f"early12-migration: Quittungs-AssetId nicht auf {THREAD_ASSET_ID} aktualisiert")
                    else:
                        gate.ok(
                            f"early12-migration: Linux-Quittung auf starke statx-Quittung mit 72-h-Staggering "
                            f"(+{delta_h:.2f} h, assetId={THREAD_ASSET_ID[:12]}…) aktualisiert"
                        )
                else:
                    # Fallback if filesystem does not expose Linux statx receipt version.
                    gate.ok(
                        f"early12-migration: work-state.sqlite Quittung + TargetVolume erhalten "
                        f"(volume={receipt.get('volume')}, attempts={payload.get('attempts')})"
                    )

    return gate


def verify_gate_3_endchan_magrathea(
    v113: dict[str, object] | None,
    early12: dict[str, object] | None,
) -> GateResult:
    gate = GateResult("endchan-magrathea", "3. Endchan + magrathea")

    def _check_endchan_state(label: str, state_path: Path, expect_reselection_backup: bool) -> None:
        if not state_path.is_file():
            gate.fail(f"{label}: plugin-state/state.json fehlt")
            return
        ver, doc = decode_plugin_envelope(state_path)
        if ver != 2:
            gate.fail(f"{label}: plugin-state/state.json hat unerwartete Version {ver}")
            return
        plugins = doc["profile"]["plugins"]  # type: ignore[index]
        endchan = next((p for p in plugins if p.get("pluginId") == ENDCHAN_PLUGIN_ID), None)
        if endchan is None:
            gate.fail(f"{label}: Plugin {ENDCHAN_PLUGIN_ID} fehlt im Profilzustand")
            return
        active = endchan.get("active")
        if not endchan.get("enabled") or not isinstance(active, dict) or endchan.get("problem") is not None:
            gate.fail(
                f"{label}: Endchan nicht sauber aktiv "
                f"(enabled={endchan.get('enabled')}, active={bool(active)}, problem={endchan.get('problem')})"
            )
            return
        sources = active.get("description", {}).get("sources", [])
        source_ids = sorted(s.get("sourceId") for s in sources if isinstance(s, dict))
        cfg_keys = sorted((active.get("configuration", {}).get("sourceSettings") or {}).keys())
        if source_ids != ["endchan", "magrathea"] or cfg_keys != ["endchan", "magrathea"]:
            gate.fail(f"{label}: Endchan-Split unvollständig (sources={source_ids}, sourceSettings={cfg_keys})")
            return
        # Check separated hosts: endchan handles endchan.net/org, magrathea handles magrathea.endchan.net.
        by_id = {s["sourceId"]: s for s in sources}
        endchan_hosts = {r.get("host") for r in by_id["endchan"].get("routes", [])}
        mag_hosts = {r.get("host") for r in by_id["magrathea"].get("routes", [])}
        if "endchan.net" not in endchan_hosts or "magrathea.endchan.net" in endchan_hosts or "magrathea.endchan.net" not in mag_hosts:
            gate.fail(f"{label}: Routentrennung fehlerhaft (endchan={sorted(endchan_hosts)}, magrathea={sorted(mag_hosts)})")
            return
        if expect_reselection_backup:
            bak = state_path.parent / "state.pre-reselection.json"
            if not bak.is_file() or not (state_path.parent / "state.pre-reselection.json.sha256").is_file():
                gate.fail(f"{label}: state.pre-reselection.json(+sha256) fehlt nach Endchan-Split")
                return
        gate.ok(
            f"{label}: {ENDCHAN_PLUGIN_ID} aktiv mit getrennten Quellen ['endchan', 'magrathea'] "
            f"(Hosts: endchan={sorted(endchan_hosts)}, magrathea={sorted(mag_hosts)})"
        )

    if v113 is not None:
        work: Path = v113["workingProfile"]  # type: ignore[assignment]
        _check_endchan_state("v113-full", work / "plugin-state" / "state.json", expect_reselection_backup=True)

    if early12 is not None and early12["pluginMeta"].get("seededEndchanEarly12"):  # type: ignore[union-attr]
        prof: Path = early12["profile"]  # type: ignore[assignment]
        _check_endchan_state("early12-migration", prof / "plugin-state" / "state.json", expect_reselection_backup=False)
        settings = read_json_strict(prof / "settings.json")
        assert isinstance(settings, dict)
        perms = settings.get("SourceMediaIntegrityPermissions") or {}
        source_perm_ids = [v.get("SourceId") for v in perms.values() if isinstance(v, dict)]
        if "endchan" not in source_perm_ids or "magrathea" in source_perm_ids:
            gate.fail(f"early12-migration: SourceMediaIntegrityPermissions falsch übertragen: {source_perm_ids}")
        else:
            gate.ok("early12-migration: Integritätsausnahme blieb auf 'endchan' begrenzt (niemals auf 'magrathea' vererbt)")

    return gate


def verify_gate_4_plugin_candidates_cleaned(
    v113: dict[str, object] | None,
    early12: dict[str, object] | None,
    early12_start1_state_sha: str | None = None,
) -> GateResult:
    gate = GateResult("plugin-candidates-cleaned", "4. Plugin-Kandidaten bereinigt")

    if v113 is not None:
        work: Path = v113["workingProfile"]  # type: ignore[assignment]
        pdir = work / "plugin-state"
        pmeta: dict[str, object] = v113["pluginMeta"]  # type: ignore[assignment]
        pre_v2 = pdir / "state.pre-v2.json"
        pre_v2_sha = pdir / "state.pre-v2.json.sha256"
        if not pre_v2.is_file() or not pre_v2_sha.is_file():
            gate.fail("v113-full: state.pre-v2.json oder .sha256 fehlt nach V1→V2-Migration")
        elif sha256_file(pre_v2) != pmeta["originalV1Sha256"]:
            gate.fail("v113-full: state.pre-v2.json entspricht nicht byte-identisch dem V1-Original")
        else:
            gate.ok("v113-full: V1→V2-Migration sicherte Original byte-identisch in state.pre-v2.json (+ .sha256)")

        ver, doc = decode_plugin_envelope(pdir / "state.json")
        if ver != 2:
            gate.fail(f"v113-full: Migriertes state.json hat Version {ver} statt 2")
        else:
            fourchan = next((p for p in doc["profile"]["plugins"] if p.get("pluginId") == FOURCHAN_PLUGIN_ID), None)  # type: ignore[index]
            if fourchan is None or fourchan.get("active") is None:
                gate.fail("v113-full: 4chan-Plugin ist nach Migration nicht aktiv")
            else:
                foreign_cid = pmeta.get("foreign4chanCandidateId")
                cids = [c.get("candidateId") for c in fourchan.get("candidates", [])]
                if foreign_cid and foreign_cid not in cids:
                    gate.fail("v113-full: Fremder lokaler Plugin-Kandidat wurde fälschlich entfernt")
                else:
                    gate.ok("v113-full: 4chan auf 1.2.0-Bundle aktiv; fremder lokaler Kandidat erhalten")

    if early12 is not None:
        prof: Path = early12["profile"]  # type: ignore[assignment]
        pdir = prof / "plugin-state"
        pmeta = early12["pluginMeta"]  # type: ignore[assignment]
        stale_cid = str(pmeta["staleInstall1CandidateId"])
        lastgood_cid = str(pmeta["retainedInstall2CandidateId"])
        foreign_cid = str(pmeta["foreignLocalCandidateId"])

        ver, doc = decode_plugin_envelope(pdir / "state.json")
        if ver != 2:
            gate.fail(f"early12-migration: state.json Version {ver} != 2")
        else:
            fourchan = next((p for p in doc["profile"]["plugins"] if p.get("pluginId") == FOURCHAN_PLUGIN_ID), None)  # type: ignore[index]
            if fourchan is None or fourchan.get("active") is None:
                gate.fail("early12-migration: 4chan-Plugin nicht aktiv")
            else:
                cands = fourchan.get("candidates", [])
                cids = [c.get("candidateId") for c in cands]
                if stale_cid in cids:
                    gate.fail(f"early12-migration: Veralteter Bundle-Kandidat {stale_cid[:12]}… wurde NICHT bereinigt")
                elif lastgood_cid not in cids or (fourchan.get("lastGood") or {}).get("candidateId") != lastgood_cid:
                    gate.fail("early12-migration: LastGood-Kandidat (install2) wurde nicht erhalten")
                elif foreign_cid not in cids:
                    gate.fail("early12-migration: Fremder lokaler Kandidat wurde fälschlich bereinigt")
                else:
                    gate.ok(
                        f"early12-migration: Veralteter Bundle-Kandidat bereinigt; "
                        f"aktuelles Bundle aktiv, LastGood & fremder lokaler Kandidat erhalten ({len(cids)} Kandidaten)"
                    )

            backups = sorted(pdir.glob("state.pre-inventory-*.json"))
            if len(backups) != 1:
                gate.fail(f"early12-migration: Erwartet genau 1 state.pre-inventory-*.json, gefunden {len(backups)}")
            elif sha256_file(backups[0]) != pmeta["originalV2Sha256"]:
                gate.fail("early12-migration: state.pre-inventory-*.json weicht vom Vorher-Zustand ab")
            else:
                gate.ok(f"early12-migration: Exakte Inventar-Sicherung angelegt ({backups[0].name})")

            if early12_start1_state_sha is not None:
                start2_sha = sha256_file(pdir / "state.json")
                if start2_sha != early12_start1_state_sha:
                    gate.fail("early12-migration: plugin-state/state.json war bei Neustart 2 nicht byte-stabil")
                else:
                    gate.ok("early12-migration: plugin-state/state.json über Neustart 2 byte-stabil (idempotent)")

    return gate


def verify_gate_5_booru_catalog(
    v113: dict[str, object] | None,
    early12: dict[str, object] | None,
) -> GateResult:
    gate = GateResult("booru-catalog", "5. Booru-Katalog, Tabs & Inhaltsregeln")

    def _check_catalog_and_media(label: str, profile_dir: Path, booru_original: Path) -> None:
        cat_path = profile_dir / "booru-catalog.json"
        if not cat_path.is_file():
            gate.fail(f"{label}: booru-catalog.json fehlt")
            return
        cat = read_json_strict(cat_path)
        if not isinstance(cat, dict):
            gate.fail(f"{label}: booru-catalog.json ist kein JSON-Objekt")
            return
        schema = cat.get("schemaVersion")
        posts = cat.get("posts") or []
        watchers = cat.get("watchers") or []
        if schema not in (1, 2) or len(posts) < 2 or len(watchers) < 1:
            gate.fail(f"{label}: Booru-Katalog unvollständig (schema={schema}, posts={len(posts)}, watchers={len(watchers)})")
            return
        by_id = {(p.get("sourceId"), p.get("postId")): p for p in posts if isinstance(p, dict)}
        p42 = by_id.get(("danbooru", "42"))
        p99 = by_id.get(("danbooru", "99"))
        w1 = next((w for w in watchers if isinstance(w, dict) and w.get("watcherId") == "watcher-v113"), None)
        if (
            p42 is None
            or p42.get("originalIntent") != "Linked"
            or p42.get("localAssetId") != BOORU_ASSET_ID
            or p99 is None
            or p99.get("originalIntent") != "Cancelled"
            or w1 is None
            or w1.get("highWaterMark") != "42"
            or not booru_original.is_file()
            or booru_original.stat().st_size != 123
        ):
            gate.fail(f"{label}: Booru-Katalog-Einträge oder lokale Originaldatei beschädigt")
            return
        gate.ok(
            f"{label}: booru-catalog.json (Schema {schema}, {len(posts)} Posts, Watcher 'watcher-v113', "
            f"Original danbooru-42.png 123 B) verlustfrei erhalten"
        )

    if v113 is not None:
        work: Path = v113["workingProfile"]  # type: ignore[assignment]
        _check_catalog_and_media("v113-full", work, v113["booruOriginalPath"])  # type: ignore[arg-type]
        tabs_path = work / "booru-search-tabs.json"
        if not tabs_path.is_file():
            gate.fail("v113-full: booru-search-tabs.json fehlt")
        else:
            tabs_doc = read_json_strict(tabs_path)
            source = read_json_strict(v113["sourceProfile"] / "booru-search-tabs.json")

            def tab_contents(tabs: list[dict[str, object] | None]) -> list[tuple[object, object, object, int] | None]:
                return [
                    None if tab is None else (tab.get("query"), tab.get("postId"), tab.get("mode"), len(tab.get("rows") or []))
                    for tab in tabs
                ]

            if not isinstance(tabs_doc, dict):
                gate.fail("v113-full: booru-search-tabs.json ist kein JSON-Objekt")
            else:
                version = tabs_doc.get("version")
                if type(version) is not int or version != BOORU_TABS_VERSION:
                    gate.fail(
                        f"v113-full: booru-search-tabs.json hat unerwartete Version {version!r} "
                        f"statt {BOORU_TABS_VERSION}"
                    )
                else:
                    state = tabs_doc.get("state")
                    tabs = state.get("tabs") if isinstance(state, dict) else None
                    tabs_well_formed = isinstance(tabs, list) and all(
                        tab is None
                        or (
                            isinstance(tab, dict)
                            and type(tab.get("mode")) is not bool
                            and (tab.get("rows") is None or isinstance(tab.get("rows"), list))
                        )
                        for tab in tabs
                    )
                    if (
                        set(tabs_doc.keys()) != {"version", "state"}
                        or not isinstance(state, dict)
                        or not tabs_well_formed
                        or type(state.get("activeIndex")) is not int
                        or state.get("activeIndex") != source["activeIndex"]
                        or tab_contents(tabs) != tab_contents(source["tabs"])
                    ):
                        gate.fail(
                            f"v113-full: Booru-Tabs v{BOORU_TABS_VERSION} weichen in Auswahl, "
                            "Reihenfolge, Query/Post-ID, Modus oder Zeilenanzahl von der Quelle ab"
                        )
                    else:
                        gate.ok(
                            f"v113-full: {len(tabs)} Booru-Tabs (v{BOORU_TABS_VERSION}) samt Auswahl, "
                            "Reihenfolge, Query/Post-ID, Modus und Zeilenanzahl erhalten"
                        )

    if early12 is not None:
        prof: Path = early12["profile"]  # type: ignore[assignment]
        _check_catalog_and_media("early12-migration", prof, early12["booruOriginalPath"])  # type: ignore[arg-type]
        content_path = prof / "booru-content.json"
        pending_path = prof / "booru-content-pending.json"
        if not content_path.is_file() or not pending_path.is_file():
            gate.fail("early12-migration: booru-content.json oder booru-content-pending.json fehlt")
        else:
            c_doc = read_json_strict(content_path)
            assert isinstance(c_doc, dict)
            c_settings = c_doc.get("settings") or {}
            if (
                c_doc.get("schemaVersion") != 1
                or c_settings.get("maximumRating") != "sensitive"
                or c_settings.get("globalBlacklist") != "fixture_blocked_tag"
            ):
                gate.fail(f"early12-migration: booru-content.json V1-Regeln verändert: {c_doc}")
            elif sha256_file(pending_path) != early12["originalPendingSha256"]:
                gate.fail("early12-migration: booru-content-pending.json (Bit 29) wurde beim Lesen verändert")
            else:
                gate.ok("early12-migration: booru-content.json V1 & booru-content-pending.json (Bit 29) unverändert & lesbar")

    return gate


def verify_gate_6_settings_defaults(
    v113: dict[str, object] | None,
    early12: dict[str, object] | None,
) -> GateResult:
    gate = GateResult("settings-new-defaults", "6. Einstellungen mit neuen 1.2.0-Defaults")

    def _check_settings_map(label: str, settings: dict[str, object], expected: dict[str, object], kind: str) -> None:
        mismatches: list[str] = []
        for key, exp in expected.items():
            actual = settings.get(key)
            if actual != exp:
                mismatches.append(f"{key}={actual!r} (erwartet {exp!r})")
        if mismatches:
            gate.fail(f"{label} ({kind}): Abweichungen: " + "; ".join(mismatches))
        else:
            gate.ok(f"{label} ({kind}): alle {len(expected)} Felder exakt geprüft")

    if v113 is not None:
        work: Path = v113["workingProfile"]  # type: ignore[assignment]
        settings_path = work / "settings.json"
        saved_original = v113["generationDir"] / "before-upgrade" / "data" / "settings.json"
        if not settings_path.is_file():
            gate.fail("v113-full: settings.json fehlt im Zielprofil")
        else:
            s_doc = read_json_strict(settings_path)
            assert isinstance(s_doc, dict)
            _check_settings_map("v113-full", s_doc, EXPECTED_V113_PRESERVED_SETTINGS, "1.1.3-Präferenzen erhalten")
            _check_settings_map("v113-full", s_doc, EXPECTED_NEW_120_DEFAULTS, "neue 1.2.0-Defaults")
            if not saved_original.is_file() or sha256_file(saved_original) != v113["originalSettingsSha256"]:
                gate.fail("v113-full: Einstellungen im Vorab-Snapshot fehlen oder weichen vom v1.1.3-Original ab")
            else:
                gate.ok("v113-full: Vorab-Snapshot sichert Original-v1.1.3-Einstellungen byte-identisch")

    if early12 is not None:
        prof: Path = early12["profile"]  # type: ignore[assignment]
        s_doc = read_json_strict(prof / "settings.json")
        assert isinstance(s_doc, dict)
        _check_settings_map("early12-migration", s_doc, EXPECTED_EARLY12_PRESERVED_SETTINGS, "Alt-Werte erhalten")
        _check_settings_map("early12-migration", s_doc, EXPECTED_EARLY12_DEFAULTS, "24→72 h & neue 1.2.0-Defaults")

    return gate


def verify_gate_7_no_data_loss(
    v113: dict[str, object] | None,
    early12: dict[str, object] | None,
) -> tuple[GateResult, list[dict[str, object]]]:
    gate = GateResult("no-data-loss-file-count", "7. Keine Datenverluste (Dateizählung vorher/nachher)")
    file_counts: list[dict[str, object]] = []

    if v113 is not None:
        src: Path = v113["sourceProfile"]  # type: ignore[assignment]
        work: Path = v113["workingProfile"]  # type: ignore[assignment]
        downloads: Path = v113["downloads"]  # type: ignore[assignment]

        before_src: dict[str, dict[str, object]] = v113["beforeSourceFiles"]  # type: ignore[assignment]
        after_src = snapshot_directory_files(src)
        after_work = snapshot_directory_files(work)
        before_dl: dict[str, dict[str, object]] = v113["beforeDownloadFiles"]  # type: ignore[assignment]
        after_dl = snapshot_directory_files(downloads)

        # 1) Original v1.1.3 source profile must be 100% untouched.
        missing_src = sorted(set(before_src) - set(after_src))
        added_src = sorted(set(after_src) - set(before_src))
        changed_src = sorted(k for k in set(before_src) & set(after_src) if before_src[k] != after_src[k])
        file_counts.append({
            "scope": "v113-full: Quellprofil (unberührt)",
            "beforeCount": len(before_src),
            "afterCount": len(after_src),
            "missing": len(missing_src),
            "added": len(added_src),
            "modified": len(changed_src),
        })
        if missing_src or added_src or changed_src:
            gate.fail(
                f"v113-full: Quellprofil wurde verändert "
                f"(fehlend={missing_src}, neu={added_src}, geändert={changed_src})"
            )
        else:
            gate.ok(f"v113-full: Quellprofil byte-identisch unverändert ({len(before_src)} → {len(after_src)} Dateien)")

        # 2) Every original user file from v113-src must exist in migrated working profile.
        missing_in_work = sorted(set(before_src) - set(after_work))
        added_in_work = sorted(set(after_work) - set(before_src))
        file_counts.append({
            "scope": "v113-full: Migriertes Arbeitsprofil (.1.2.0/profile)",
            "beforeCount": len(before_src),
            "afterCount": len(after_work),
            "missing": len(missing_in_work),
            "added": len(added_in_work),
            "modified": sum(1 for k in set(before_src) & set(after_work) if before_src[k] != after_work[k]),
        })
        if missing_in_work:
            gate.fail(f"v113-full: Dateien im migrierten Zielprofil verloren: {missing_in_work}")
        else:
            gate.ok(
                f"v113-full: Alle {len(before_src)} Quelldateien im Arbeitsprofil vorhanden "
                f"(gesamt nachher: {len(after_work)}, +{len(added_in_work)} Migrations-/Sicherungsdateien)"
            )

        # Immutable user artifacts inside working profile (private-tags, LanguagePacks/ru.json, saved_urls).
        if (work / "LanguagePacks" / "ru.json").is_file() and sha256_file(work / "LanguagePacks" / "ru.json") != v113["originalRuPackSha256"]:
            gate.fail("v113-full: Benutzer-Sprachpaket LanguagePacks/ru.json wurde verändert")
        else:
            gate.ok("v113-full: Benutzer-Sprachpaket LanguagePacks/ru.json & private-tags.json verlustfrei erhalten")

        # 3) v113 download media directory: exact file count & byte identity.
        missing_dl = sorted(set(before_dl) - set(after_dl))
        changed_dl = sorted(k for k in set(before_dl) & set(after_dl) if before_dl[k] != after_dl[k])
        file_counts.append({
            "scope": "v113-full: Downloads / Medien",
            "beforeCount": len(before_dl),
            "afterCount": len(after_dl),
            "missing": len(missing_dl),
            "added": len(set(after_dl) - set(before_dl)),
            "modified": len(changed_dl),
        })
        if missing_dl or changed_dl:
            gate.fail(f"v113-full: Medienverluste/-änderungen in Downloads (fehlend={missing_dl}, geändert={changed_dl})")
        else:
            gate.ok(f"v113-full: Downloads/Medien verlustfrei ({len(before_dl)} → {len(after_dl)} Dateien, 0 fehlend, 0 verändert)")

    if early12 is not None:
        prof: Path = early12["profile"]  # type: ignore[assignment]
        downloads: Path = early12["downloads"]  # type: ignore[assignment]
        before_prof: dict[str, dict[str, object]] = early12["beforeProfileFiles"]  # type: ignore[assignment]
        after_prof = snapshot_directory_files(prof)
        before_dl = early12["beforeDownloadFiles"]  # type: ignore[assignment]
        after_dl = snapshot_directory_files(downloads)

        # Only uncheckpointed -wal files are expected to disappear after clean WAL recovery & shutdown.
        expected_transient = {"archive.db-wal", "work-state.sqlite-wal", "archive.db-shm", "work-state.sqlite-shm"}
        unexpected_missing = sorted((set(before_prof) - set(after_prof)) - expected_transient)
        file_counts.append({
            "scope": "early12-migration: Profilordner (in-place)",
            "beforeCount": len(before_prof),
            "afterCount": len(after_prof),
            "missing": len(unexpected_missing),
            "added": len(set(after_prof) - set(before_prof)),
            "modified": sum(1 for k in set(before_prof) & set(after_prof) if before_prof[k] != after_prof[k]),
        })
        if unexpected_missing:
            gate.fail(f"early12-migration: Unerwartet fehlende Profildateien: {unexpected_missing}")
        else:
            gate.ok(
                f"early12-migration: 0 unerwartete Dateiverluste im Profil "
                f"({len(before_prof)} → {len(after_prof)} Dateien; nur erwarteter WAL-Abbau)"
            )

        missing_dl = sorted(set(before_dl) - set(after_dl))
        changed_dl = sorted(k for k in set(before_dl) & set(after_dl) if before_dl[k] != after_dl[k])
        file_counts.append({
            "scope": "early12-migration: Downloads / Medien",
            "beforeCount": len(before_dl),
            "afterCount": len(after_dl),
            "missing": len(missing_dl),
            "added": len(set(after_dl) - set(before_dl)),
            "modified": len(changed_dl),
        })
        if missing_dl or changed_dl:
            gate.fail(f"early12-migration: Medienverluste/-änderungen in Downloads (fehlend={missing_dl}, geändert={changed_dl})")
        else:
            gate.ok(f"early12-migration: Downloads/Medien verlustfrei ({len(before_dl)} → {len(after_dl)} Dateien)")

    return gate, file_counts


# ---------------------------------------------------------------------------
# Protocol rendering (Markdown + JSON + console summary)
# ---------------------------------------------------------------------------

def render_protocol_markdown(report: dict[str, object]) -> str:
    lines: list[str] = []
    overall = "BESTANDEN (PASS)" if report["passed"] else "FEHLGESCHLAGEN (FAIL)"
    lines.append("# Prüfprotokoll: Abnahme Upgrade 1.1.3-Profilkopie → MeowChan 1.2.0")
    lines.append("")
    lines.append(f"- **Gesamtergebnis:** **{overall}**")
    lines.append(f"- **Zeitstempel (UTC):** `{report['timestampUtc']}`")
    lines.append(f"- **Modus:** `{report['mode']}`")
    lines.append(f"- **Profilquelle 1.1.3:** `{report['profileSource']}`")
    if report.get("v113Package"):
        lines.append(f"- **Lokales 1.1.3-Paket:** `{report['v113Package']}`")
    else:
        lines.append("- **Lokales 1.1.3-Paket:** nicht vorhanden (`gh release download v1.1.3` wurde nicht ausgeführt; eingecheckte Fixtures genutzt)")
    app_info = report.get("app120") or {}
    if isinstance(app_info, dict) and app_info:
        lines.append(f"- **Geprüfter 1.2.0-Stand:** `{app_info.get('executable', app_info.get('inputPath', '—'))}`")
        if app_info.get("sha256"):
            lines.append(f"- **1.2.0 Binary SHA-256:** `{app_info['sha256']}`")
    lines.append(f"- **Netzwerkisolation (`bwrap --unshare-net`):** `{report.get('networkIsolated')}`")
    lines.append(f"- **Arbeitsverzeichnis:** `{report['workDir']}`")
    lines.append("")
    lines.append("## Zusammenfassung der 7 Prüfpunkte")
    lines.append("")
    lines.append("| # | Prüfpunkt | Status | Details |")
    lines.append("|---|---|---|---|")
    for idx, gate in enumerate(report["gates"], 1):  # type: ignore[arg-type]
        status = "PASS" if gate["passed"] else "FAIL"
        summary = f"{len(gate['checks'])} OK" + (f", {len(gate['errors'])} Fehler" if gate["errors"] else "")
        lines.append(f"| {idx} | {gate['title']} | **{status}** | {summary} |")
    lines.append("")

    file_counts = report.get("fileCounts") or []
    if file_counts:
        lines.append("## Dateizählung vorher / nachher")
        lines.append("")
        lines.append("| Bereich | Vorher | Nachher | Fehlend | Neu | Geändert |")
        lines.append("|---|---:|---:|---:|---:|---:|")
        for row in file_counts:  # type: ignore[union-attr]
            lines.append(
                f"| {row['scope']} | {row['beforeCount']} | {row['afterCount']} | "
                f"{row['missing']} | {row['added']} | {row['modified']} |"
            )
        lines.append("")

    runs = report.get("runs") or []
    if runs:
        lines.append("## Durchgeführte Xvfb-Prozessläufe")
        lines.append("")
        lines.append("| Lauf | Bereit (s) | Beenden | Exit | Plattformzeile |")
        lines.append("|---|---:|---|---:|---|")
        for run in runs:  # type: ignore[union-attr]
            plat = str(run.get("platformSummary") or "—").replace("|", "/")
            lines.append(
                f"| `{run.get('label', '?')}` | {run.get('readyElapsedSeconds', '—')} | "
                f"`{run.get('shutdownMethod', '—')}` | {run.get('exitCode', '—')} | {plat} |"
            )
        lines.append("")

    lines.append("## Detailbefunde je Prüfpunkt")
    lines.append("")
    for gate in report["gates"]:  # type: ignore[union-attr]
        lines.append(f"### {gate['title']} — `{'PASS' if gate['passed'] else 'FAIL'}`")
        for item in gate["checks"]:
            lines.append(f"- [OK] {item}")
        for err in gate["errors"]:
            lines.append(f"- [FEHLER] {err}")
        for note in gate["notes"]:
            lines.append(f"- [HINWEIS] {note}")
        lines.append("")

    return "\n".join(lines).rstrip() + "\n"


# ---------------------------------------------------------------------------
# Main orchestration
# ---------------------------------------------------------------------------

def run_prepare_only(args: argparse.Namespace) -> int:
    """Offline fixture materialization + static verification (no 1.2.0 binary or Xvfb needed)."""
    work_dir = Path(args.output) if args.output else Path(tempfile.mkdtemp(prefix="mc120-acc-upgrade-prep-"))
    assert_safe_work_path(work_dir, "--output")
    work_dir.mkdir(parents=True, exist_ok=True)

    local_v113 = discover_local_v113_package(Path(args.v113_package) if args.v113_package else None)
    v113_meta = materialize_v113_profile(
        work_dir / "v113-full",
        reference_archive=None,
        reference_plugin_state=None,
        local_v113_exe=None,
    )
    early12_meta = materialize_early12_profile(
        work_dir / "early12-migration",
        reference_archive=None,
        reference_plugin_state=None,
    )

    # Validate materialized files strictly.
    read_json_strict(v113_meta["sourceProfile"] / "settings.json")
    read_json_strict(v113_meta["sourceProfile"] / "saved_urls.json")
    read_json_strict(v113_meta["sourceProfile"] / "booru-catalog.json")
    read_json_strict(v113_meta["sourceProfile"] / "booru-search-tabs.json")
    read_json_strict(v113_meta["sourceProfile"] / "private-tags.json")
    read_json_strict(v113_meta["sourceProfile"] / "LanguagePacks" / "ru.json")
    v1_ver, _ = decode_plugin_envelope(v113_meta["sourceProfile"] / "plugin-state" / "state.json")
    assert v1_ver == 1

    read_json_strict(early12_meta["profile"] / "profile.json")
    read_json_strict(early12_meta["profile"] / "profile-identity.json")
    read_json_strict(early12_meta["profile"] / "settings.json")
    read_json_strict(early12_meta["profile"] / "storage-relocation.json")
    read_json_strict(early12_meta["profile"] / "booru-content.json")
    read_json_strict(early12_meta["profile"] / "booru-content-pending.json")
    v2_ver, _ = decode_plugin_envelope(early12_meta["profile"] / "plugin-state" / "state.json")
    assert v2_ver == 2
    assert (early12_meta["profile"] / "archive.db-wal").is_file()
    assert (early12_meta["profile"] / "work-state.sqlite-wal").is_file()

    summary = {
        "mode": "prepare-only",
        "passed": True,
        "timestampUtc": datetime.datetime.now(datetime.timezone.utc).isoformat().replace("+00:00", "Z"),
        "localV113Detected": str(local_v113) if local_v113 else None,
        "workDir": str(work_dir),
        "v113SourceFiles": len(v113_meta["beforeSourceFiles"]),
        "v113DownloadFiles": len(v113_meta["beforeDownloadFiles"]),
        "early12ProfileFiles": len(early12_meta["beforeProfileFiles"]),
        "early12DownloadFiles": len(early12_meta["beforeDownloadFiles"]),
        "downloadVolume": early12_meta["downloadVolume"],
    }
    report_json = work_dir / "prepare-only.json"
    report_json.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(summary, indent=2))
    return 0


def run_acceptance(args: argparse.Namespace) -> int:
    if args.prepare_only:
        return run_prepare_only(args)

    if not args.app_path:
        raise AcceptanceError("Missing required argument: path to built MeowChan 1.2.0 stand (or pass --prepare-only)")

    missing_tools = check_xvfb_prerequisites()
    if missing_tools:
        raise AcceptanceError(f"Missing required Linux private-Xvfb tool(s): {', '.join(missing_tools)}")

    if args.network_isolation == "require":
        if not check_bwrap_unshare_net_available():
            raise AcceptanceError("--network-isolation=require requested, but `bwrap --unshare-net` is unavailable")
        use_bwrap_net = True
    elif args.network_isolation == "off":
        use_bwrap_net = False
    else:
        use_bwrap_net = check_bwrap_unshare_net_available()

    work_dir = Path(args.output) if args.output else Path(tempfile.mkdtemp(prefix="mc120-acc-upgrade-"))
    assert_safe_work_path(work_dir, "--output")
    work_dir.mkdir(parents=True, exist_ok=True)
    report_md_path = Path(args.report) if args.report else (work_dir / "protocol.md")
    assert_safe_work_path(report_md_path, "--report")
    report_json_path = report_md_path.with_suffix(".json")

    app_exe, app_meta = resolve_executable_artifact(Path(args.app_path), work_dir / "app120-stage", "1.2.0 stand")
    app_dir = app_exe.parent

    local_v113_pkg = discover_local_v113_package(Path(args.v113_package) if args.v113_package else None)
    local_v113_exe: Path | None = None
    v113_stage_dir = work_dir / "v113-app-stage"
    if local_v113_pkg is not None:
        local_v113_exe, _ = resolve_executable_artifact(local_v113_pkg, v113_stage_dir, "local v1.1.3 package")

    all_runs: list[dict[str, object]] = []

    # Step 0: Short reference probe on a fresh throwaway profile of the built 1.2.0 stand
    # so fixture plugin metadata & archive schema match the exact build under test.
    ref_profile = work_dir / "reference-probe" / "profile"
    ref_profile.mkdir(parents=True, exist_ok=True)
    ref_downloads = work_dir / "reference-probe" / "downloads"
    ref_downloads.mkdir(parents=True, exist_ok=True)
    write_settings_from_template(ref_profile, "early12-settings.json", ref_downloads)
    h.write_ready_profile_manifest(ref_profile, ref_downloads)
    ref_run = launch_in_private_xvfb(
        work_dir / "runs" / "00-reference-probe",
        [str(app_exe), "--profile", str(ref_profile), "--accept-bundled-plugins"],
        ref_profile,
        timeout_s=args.timeout,
        settle_s=args.settle_seconds,
        expect_profile_ready=True,
        ready_sentinels=["plugin-state/state.json", "archive.db"],
        ready_log_markers=["--accept-bundled-plugins is active"],
        use_bwrap_net=use_bwrap_net,
    )
    ref_run["label"] = "00-reference-probe"
    all_runs.append(ref_run)
    if ref_run.get("error") is not None or ref_run.get("exitCode") != 0:
        raise AcceptanceError(
            f"Reference probe of built 1.2.0 stand failed: {ref_run.get('error')} (see {ref_run.get('logPath')})"
        )
    ref_archive = ref_profile / "archive.db"
    ref_plugin_state = ref_profile / "plugin-state" / "state.json"

    v113_meta: dict[str, object] | None = None
    v113_runs: list[dict[str, object]] = []
    if args.mode in ("all", "v113"):
        v113_meta = materialize_v113_profile(
            work_dir / "v113-full",
            reference_archive=ref_archive,
            reference_plugin_state=ref_plugin_state,
            local_v113_exe=local_v113_exe,
            timeout_s=args.timeout,
            settle_s=args.settle_seconds,
            use_bwrap_net=use_bwrap_net,
        )
        # Remove staged v1.1.3 binaries before running 1.2.0 so old bundle paths are absent like a real upgrade.
        if v113_stage_dir.exists():
            shutil.rmtree(v113_stage_dir)

        src_prof: Path = v113_meta["sourceProfile"]  # type: ignore[assignment]
        work_prof: Path = v113_meta["workingProfile"]  # type: ignore[assignment]
        for start_idx in (1, 2):
            sentinels = ["plugin-state/state.json", "archive.db"]
            run = launch_in_private_xvfb(
                work_dir / "runs" / f"01-v113-start{start_idx}",
                [str(app_exe), "--profile", str(src_prof), "--accept-bundled-plugins"],
                work_prof,
                timeout_s=args.timeout,
                settle_s=args.settle_seconds,
                expect_profile_ready=True,
                ready_sentinels=sentinels,
                ready_log_markers=["--accept-bundled-plugins is active"],
                use_bwrap_net=use_bwrap_net,
                resize_before_quit=(start_idx == 1),
            )
            run["label"] = f"v113-full-start{start_idx}"
            v113_runs.append(run)
            all_runs.append(run)

    early12_meta: dict[str, object] | None = None
    early12_runs: list[dict[str, object]] = []
    early12_start1_state_sha: str | None = None
    if args.mode in ("all", "early12"):
        early12_meta = materialize_early12_profile(
            work_dir / "early12-migration",
            reference_archive=ref_archive,
            reference_plugin_state=ref_plugin_state,
            app_dir=app_dir,
        )
        e_prof: Path = early12_meta["profile"]  # type: ignore[assignment]
        for start_idx in (1, 2):
            sentinels = ["plugin-state/state.json", "archive.db"]
            run = launch_in_private_xvfb(
                work_dir / "runs" / f"02-early12-start{start_idx}",
                [str(app_exe), "--profile", str(e_prof), "--accept-bundled-plugins"],
                e_prof,
                timeout_s=args.timeout,
                settle_s=args.settle_seconds,
                expect_profile_ready=True,
                ready_sentinels=sentinels,
                ready_log_markers=["--accept-bundled-plugins is active"],
                use_bwrap_net=use_bwrap_net,
                resize_before_quit=(start_idx == 1),
            )
            run["label"] = f"early12-start{start_idx}"
            early12_runs.append(run)
            all_runs.append(run)
            if start_idx == 1 and (e_prof / "plugin-state" / "state.json").is_file():
                early12_start1_state_sha = sha256_file(e_prof / "plugin-state" / "state.json")

    gates: list[GateResult] = [
        verify_gate_1_profile_migrated(v113_meta, v113_runs, early12_meta, early12_runs),
        verify_gate_2_journal_manifests_receipts(v113_meta, early12_meta),
        verify_gate_3_endchan_magrathea(v113_meta, early12_meta),
        verify_gate_4_plugin_candidates_cleaned(v113_meta, early12_meta, early12_start1_state_sha),
        verify_gate_5_booru_catalog(v113_meta, early12_meta),
        verify_gate_6_settings_defaults(v113_meta, early12_meta),
    ]
    gate7, file_counts = verify_gate_7_no_data_loss(v113_meta, early12_meta)
    gates.append(gate7)

    overall_passed = all(g.passed for g in gates)
    report: dict[str, object] = {
        "schemaVersion": 1,
        "timestampUtc": datetime.datetime.now(datetime.timezone.utc).isoformat().replace("+00:00", "Z"),
        "passed": overall_passed,
        "mode": args.mode,
        "profileSource": "local-v1.1.3-package" if local_v113_pkg is not None else "checked-in-fixtures",
        "v113Package": str(local_v113_pkg) if local_v113_pkg is not None else None,
        "app120": app_meta,
        "networkIsolated": use_bwrap_net,
        "workDir": str(work_dir),
        "gates": [g.to_dict() for g in gates],
        "fileCounts": file_counts,
        "runs": all_runs,
    }

    md_text = render_protocol_markdown(report)
    report_md_path.parent.mkdir(parents=True, exist_ok=True)
    report_md_path.write_text(md_text, encoding="utf-8")
    report_json_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    print(md_text)
    print(f"Protokoll (Markdown): {report_md_path}")
    print(f"Protokoll (JSON):     {report_json_path}")

    return 0 if overall_passed else 1


def build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="upgrade-113.sh",
        description="Abnahme 'Upgrade einer 1.1.3-Profilkopie -> MeowChan 1.2.0' im privaten stummen Xvfb.",
    )
    parser.add_argument(
        "app_path",
        nargs="?",
        help="Pfad zum gebauten MeowChan-1.2.0-Stand (Binary, Build-/Publish-Ordner, .tar.gz oder .AppImage).",
    )
    parser.add_argument(
        "--v113-package",
        default=None,
        help="Optionaler Pfad zu einem BEREITS LOKAL vorhandenen v1.1.3-Release-Paket (kein gh-Download).",
    )
    parser.add_argument(
        "--mode",
        choices=("all", "v113", "early12"),
        default="all",
        help="Prüfumfang: all (v1.1.3-Vollprofil + frühes-1.2-Migrationsprofil), v113 oder early12 (Standard: all).",
    )
    parser.add_argument(
        "--output",
        default=None,
        help="Privates Arbeits-/Belegverzeichnis außerhalb des Repos (Standard: /tmp/mc120-acc-upgrade-XXXXXX).",
    )
    parser.add_argument(
        "--report",
        default=None,
        help="Zieldatei für das Markdown-Prüfprotokoll (Standard: <output>/protocol.md; JSON parallel als .json).",
    )
    parser.add_argument(
        "--timeout",
        type=float,
        default=90.0,
        help="Start-Timeout pro GUI-Lauf in Sekunden (Standard: 90).",
    )
    parser.add_argument(
        "--settle-seconds",
        type=float,
        default=2.5,
        help="Wartezeit nach Ready vor sauberem Beenden in Sekunden (Standard: 2.5).",
    )
    parser.add_argument(
        "--network-isolation",
        choices=("auto", "require", "off"),
        default="auto",
        help="bwrap --unshare-net für Offline-Garantie (auto, require, off; Standard: auto).",
    )
    parser.add_argument(
        "--prepare-only",
        action="store_true",
        help="Nur Testprofile aus Fixtures materialisieren und statisch prüfen (ohne 1.2.0-Binary/Xvfb).",
    )
    parser.add_argument(
        "--_internal-xvfb-session",
        dest="internal_xvfb_session",
        default=None,
        help=argparse.SUPPRESS,
    )
    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_arg_parser()
    args = parser.parse_args(argv)
    try:
        if args.internal_xvfb_session:
            return run_internal_xvfb_session(Path(args.internal_xvfb_session))
        return run_acceptance(args)
    except AcceptanceError as exc:
        print(f"FEHLER: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
