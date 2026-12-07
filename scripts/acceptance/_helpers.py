#!/usr/bin/env python3
"""Shared Python helpers for MeowChan 1.2.0 acceptance scripts.

Provides:
- Safety path fencing (refuses Tom's profile, dogfood, Desktop/oChan, repo root)
- Built-stand resolution & SHA-256 fingerprinting
- Exact Linux DownloadVolumeIdentity (statfs + /proc/self/mountinfo fallback)
- Exact Linux ProfileDirectoryIdentity RelocationToken (.NET PAL lstat semantics)
- Exact MediaStore.GetAssetId + V4 manifest writer
- SQLite seed/inspection helpers for archive.db and work-state.sqlite
- PluginProfileStore V1/V2 envelope read/write helpers
- Booru catalog / content / search-tabs / favorites fixtures & verification
- Private silent Xvfb + Openbox + DBus runner with owned-PGID teardown (never pkill -f)
- X11 GUI driver (window wait, shortcut navigation, root screenshot via import, clean WM_DELETE_WINDOW close)
- Structured Prüfprotokoll renderer (JSON + German Markdown)
"""
from __future__ import annotations

import argparse
import base64
import ctypes
import datetime as dt
import gzip
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import sqlite3
import stat
import struct
import subprocess
import sys
import tempfile
import time
import uuid
from xml.sax.saxutils import escape
import zlib


REPO_ROOT = Path(__file__).resolve().parents[2]
FORBIDDEN_DIR_NAMES = ("oChan-120-dogfood",)
SESSION_VARIABLES = (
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
    "DESKTOP_SESSION",
    "KDE_FULL_SESSION",
    "PULSE_SERVER",
    "PULSE_COOKIE",
    "PULSE_SINK",
    "PULSE_SOURCE",
    "PIPEWIRE_REMOTE",
    "PIPEWIRE_RUNTIME_DIR",
    "ALSA_CARD",
    "ALSA_PCM_CARD",
    "ALSA_CONFIG_PATH",
)
SOCKET_PATH_LIMIT = 107
LONGEST_SOCKET_SUFFIX = "/runtime/dbus-acceptance-sock"
PLATFORM_READY_MARKER = "Platform MeowChan"
# Config.ShutdownTimeLimitSecondsDefault + ShutdownExit.WatchdogGrace + KillBackstop + observation margin.
DEFAULT_SHUTDOWN_WAIT = 47.0


# ---------------------------------------------------------------------------
# Safety fencing & built-stand resolution
# ---------------------------------------------------------------------------

def assert_safe_path(candidate: str | Path, repo_root: Path = REPO_ROOT) -> Path:
    """Refuse writable workdirs/profiles in Tom's profile, dogfood, Desktop/oChan, or repo checkout."""
    raw = os.path.expanduser(str(candidate))
    resolved = Path(os.path.abspath(raw))
    real = Path(os.path.realpath(raw))
    home = Path(os.path.realpath(os.path.expanduser("~")))
    repo_real = Path(os.path.realpath(str(repo_root)))

    for p in (resolved, real):
        s = str(p)
        # Never touch Tom's personal ~/.oChan* profiles
        if p == home or any(part.startswith(".oChan") for part in p.parts):
            raise ValueError(f"Verbotener Profilpfad (persönliches Profil): {p}")
        # Never touch /home/*/Desktop/oChan or oChan-120-dogfood
        if "/Desktop/oChan" in s or any(name in p.parts for name in FORBIDDEN_DIR_NAMES):
            raise ValueError(f"Verbotener Pfad (oChan/dogfood): {p}")
        # Never write profiles/workdirs inside the git checkout
        if p == repo_real or repo_real in p.parents:
            raise ValueError(f"Verbotener Schreibpfad innerhalb des Checkouts: {p}")
    return resolved


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def resolve_stand(stand: str) -> dict[str, object]:
    """Resolve a built MeowChan 1.2.0 stand (directory or executable path)."""
    p = Path(os.path.expanduser(stand)).resolve()
    if not p.exists():
        raise FileNotFoundError(f"Gebauter Stand nicht gefunden: {stand}")
    if p.is_dir():
        app_dir = p
        app_bin = app_dir / "MeowChan"
        if not app_bin.is_file():
            raise FileNotFoundError(f"Ausführbare Datei 'MeowChan' fehlt im Verzeichnis: {app_dir}")
    else:
        app_bin = p
        app_dir = p.parent
    if not os.access(app_bin, os.X_OK):
        raise PermissionError(f"MeowChan-Binary ist nicht ausführbar: {app_bin}")
    plugins_dir = app_dir / "plugins"
    worker_bin = app_dir / "plugin-worker" / "MeowChan.PluginWorker"
    return {
        "app_bin": str(app_bin),
        "app_dir": str(app_dir),
        "app_sha256": sha256_file(app_bin),
        "plugins_dir": str(plugins_dir) if plugins_dir.is_dir() else None,
        "worker_bin": str(worker_bin) if worker_bin.is_file() else None,
    }


# ---------------------------------------------------------------------------
# Exact Linux DownloadVolumeIdentity & ProfileDirectoryIdentity
# ---------------------------------------------------------------------------

def _unescape_mount_field(field: str) -> str:
    return (
        field.replace("\\040", " ")
        .replace("\\011", "\t")
        .replace("\\012", "\n")
        .replace("\\134", "\\")
    )


def _hash_identity(prefix: str, value: str) -> str:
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
        for entry in sorted(aliases.iterdir(), key=lambda x: x.name):
            try:
                if os.path.realpath(entry) == device:
                    return _hash_identity(kind + ":", entry.name)
            except OSError:
                continue
    return None


def read_linux_volume_identity(path: str | Path, require_existing_directory: bool = True) -> str | None:
    """Exact Python mirror of MeowChan.Downloader.DownloadVolumeIdentity.ReadLinux."""
    target = Path(os.path.abspath(str(path)))
    if require_existing_directory:
        if not target.is_dir():
            return None
        existing = str(target)
    else:
        cur: Path | None = target
        existing = None
        while cur is not None:
            if cur.is_dir():
                existing = str(cur)
                break
            parent = cur.parent
            cur = None if parent == cur else parent
        if existing is None:
            return None

    libc = ctypes.CDLL("libc.so.6", use_errno=True)
    # Match DownloadVolumeIdentity.cs: f_type at offset 0 (ulong), f_fsid at offset 56 (ulong)
    if sys.maxsize > 2**32:
        buf = ctypes.create_string_buffer(256)
        if libc.statfs(os.fsencode(existing), buf) != 0:
            return None
        f_type, = struct.unpack_from("<Q", buf.raw, 0)
        f_fsid, = struct.unpack_from("<Q", buf.raw, 56)
        if f_fsid != 0 and f_type not in (0x4D44, 0x2011BAB0):
            return f"linux:{f_type:x}:{f_fsid:016x}"

    # Fallback via statx STATX_MNT_ID + /proc/self/mountinfo
    mount_id: str | None = None
    statx_buf = ctypes.create_string_buffer(256)
    if libc.statx(-100, os.fsencode(existing), 0, 0x1000, statx_buf) == 0:
        mask, = struct.unpack_from("<I", statx_buf.raw, 0)
        if mask & 0x1000:
            mnt_id, = struct.unpack_from("<Q", statx_buf.raw, 144)
            mount_id = str(mnt_id)

    resolved = os.path.realpath(existing) if mount_id is None else None
    selected: list[str] | None = None
    selected_mount: str | None = None
    ambiguous = False
    for line in Path("/proc/self/mountinfo").read_text(encoding="utf-8").splitlines():
        fields = line.split(" ")
        if len(fields) < 10:
            continue
        if mount_id is not None:
            if fields[0] != mount_id:
                continue
            selected = fields
            break
        mount = _unescape_mount_field(fields[4])
        prefix = mount if mount.endswith("/") else mount + "/"
        if resolved is None or (resolved != mount and not resolved.startswith(prefix)):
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
        sep = selected.index("-", 6)
    except ValueError:
        return None
    if sep + 3 >= len(selected):
        return None
    fs_type = selected[sep + 1]
    source = _unescape_mount_field(selected[sep + 2])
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
        logical += "\0" + selected[sep + 3]
    return _hash_identity("linux:source:", fs_type + "\0" + logical)


def capture_relocation_token(path: str | Path) -> str:
    """Mirror ProfileDirectoryIdentity's Linux .NET 10 PAL token."""
    status = os.lstat(path)
    if not stat.S_ISDIR(status.st_mode) or not status.st_ino:
        raise ValueError(f"Kein reguläres Verzeichnis für RelocationToken: {path}")
    # SystemNative_LStat uses lstat and zeroes both birth-time fields on Linux.
    # statx exposes an extra creation time that the product does not put in the token.
    mask = (1 << 64) - 1
    return f"{status.st_dev & mask:016x}-{status.st_ino & mask:016x}-{0:016x}-{0:016x}"


# ---------------------------------------------------------------------------
# MediaStore, PNG, Manifest, SQLite, Profile, Plugin & Booru fixture builders
# ---------------------------------------------------------------------------

def make_solid_png(width: int, height: int, rgb: tuple[int, int, int]) -> bytes:
    """Create a valid minimal RGB PNG with deterministic bytes (no Pillow required)."""
    r, g, b = rgb
    raw = bytearray()
    row = bytes([0] + [r, g, b] * width)
    for _ in range(height):
        raw.extend(row)

    def chunk(tag: bytes, payload: bytes) -> bytes:
        crc = zlib.crc32(tag + payload) & 0xFFFFFFFF
        return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    idat = zlib.compress(bytes(raw), level=6)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def compute_asset_id(requested_name: str, media_identifier: str, file_name: str, sha256_hex: str,
                     variant: str = "original") -> str:
    """Exact mirror of MeowChan.Storage.MediaStore.GetAssetId."""
    parts = [requested_name, media_identifier, file_name, sha256_hex.lower()]
    if variant != "original":
        parts.append(variant)
    payload = json.dumps(parts, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    return hashlib.sha256(payload).hexdigest()


def write_v4_media_entry(
    directory: Path,
    file_name: str,
    media_identifier: str,
    source_url: str,
    data: bytes,
    original_file_name: str | None = None,
    compact: bool = True,
) -> dict[str, object]:
    """Write a media file and a valid v4 .meowchan-manifest.json; return digest/asset metadata."""
    directory.mkdir(parents=True, exist_ok=True)
    media_path = directory / file_name
    media_path.write_bytes(data)
    sha256_hex = hashlib.sha256(data).hexdigest()
    md5_b64 = base64.b64encode(hashlib.md5(data).digest()).decode("ascii")
    sha1_b64 = base64.b64encode(hashlib.sha1(data).digest()).decode("ascii")
    asset_id = compute_asset_id(file_name, media_identifier, file_name, sha256_hex, "original")
    entry = {
        "MediaIdentifier": media_identifier,
        "Variant": "original",
        "SourceUrl": source_url,
        "FileName": file_name,
        "Length": len(data),
        "Sha256": sha256_hex,
        "Md5": md5_b64,
        "Sha1": sha1_b64,
        "ExpectedMd5": md5_b64,
        "OriginalFileName": original_file_name or file_name,
    }
    manifest = {
        "Version": 4,
        "Entries": {file_name: entry},
        "Assets": {asset_id: {"RequestedFileName": file_name, "Entry": entry}},
        "AttachmentBindings": {},
    }
    manifest_path = directory / ".meowchan-manifest.json"
    if compact:
        manifest_bytes = json.dumps(manifest, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    else:
        manifest_bytes = (json.dumps(manifest, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    manifest_path.write_bytes(manifest_bytes)
    return {
        "directory": str(directory),
        "media_path": str(media_path),
        "manifest_path": str(manifest_path),
        "file_name": file_name,
        "media_identifier": media_identifier,
        "length": len(data),
        "sha256": sha256_hex,
        "md5": md5_b64,
        "sha1": sha1_b64,
        "asset_id": asset_id,
        "manifest_length": len(manifest_bytes),
        "manifest_sha256": hashlib.sha256(manifest_bytes).hexdigest(),
    }


def write_settings_json(profile: Path, download_path: Path, **overrides: object) -> Path:
    profile.mkdir(parents=True, exist_ok=True)
    doc: dict[str, object] = {
        "SchemaVersion": 1,
        "PreferenceDefaultsRevision": 20,
        "FirstRunSetupPending": False,
        "FirstRunSetupVersion": 1,
        "DownloadPath": str(download_path),
        "Language": "de",
        "Theme": "Dark",
        "WorkspaceMode": "Advanced",
        "WindowWidth": 1360,
        "WindowHeight": 860,
        "DownloadsPaused": True,
        "AutomaticUpdateChecks": False,
        "SaveUrlsOnExit": False,
        "CloseToTray": False,
        "MinimizeToTray": False,
        "MinimumFreeSpaceGiB": 0,
        "WorkViewNoticePending": False,
        "ShowBooruTools": True,
        "RestoreBooruSearchTabs": True,
    }
    doc.update(overrides)
    out = profile / "settings.json"
    out.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return out


def write_ready_profile_manifest(profile_dir: Path, download_root: Path) -> tuple[Path, Path]:
    """Seed the identity and Ready manifest for an in-place 1.2 profile fixture."""
    profile_id = str(uuid.uuid4())
    generation_id = str(uuid.uuid4())
    identity_path = profile_dir / "profile-identity.json"
    identity_doc = {
        "schemaVersion": 1,
        "id": profile_id,
        "createdUtc": "2026-01-10T08:00:00.0000000+00:00",
    }
    identity_path.write_text(json.dumps(identity_doc, indent=2) + "\n", encoding="utf-8")

    archive_ver = 13
    archive_path = profile_dir / "archive.db"
    if archive_path.is_file():
        conn = sqlite3.connect(str(archive_path))
        try:
            archive_ver = int(conn.execute("PRAGMA user_version").fetchone()[0])
        finally:
            conn.close()

    manifest_path = profile_dir / "profile.json"
    manifest_doc = {
        "version": 1,
        "profileId": profile_id,
        "generation": generation_id,
        "state": "ready",
        "parts": {
            "settings.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
            "profile-identity.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
            "saved_urls.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
            "archive.db": {"version": archive_ver, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
            "work-state.sqlite": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
            "booru-catalog.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
            "booru-content.json": {"version": 1, "minimumReader": "1.2.0", "minimumWriter": "1.2.0"},
        },
        "externalMediaRoots": [os.path.abspath(str(download_root))],
    }
    manifest_path.write_text(json.dumps(manifest_doc, indent=2) + "\n", encoding="utf-8")
    return identity_path, manifest_path


def seed_archive_thread_in_db(
    archive_db: Path,
    *,
    source: str,
    board: str,
    thread: str,
    url: str,
    title: str,
    media_directory: str,
    media_id: str,
    media_url: str,
    planned_path: str,
    original_name: str,
    expected_size: int,
    expected_md5: str,
    width: int = 4,
    height: int = 4,
) -> None:
    """Insert a valid thread + post + attachment + media directory into a bootstrapped archive.db."""
    con = sqlite3.connect(str(archive_db))
    try:
        con.execute("PRAGMA foreign_keys = ON;")
        now = "2026-12-05T10:00:00.0000000+00:00"
        con.execute(
            """
            INSERT OR REPLACE INTO archive_threads
                (source, board, thread, url, title, media_directory, source_state,
                 capture_enabled, first_seen_at, last_captured_at, revision, search_text)
            VALUES (?, ?, ?, ?, ?, ?, 0, 1, ?, ?, 1, ?)
            """,
            (source, board, thread, url, title, media_directory, now, now, title),
        )
        con.execute(
            """
            INSERT OR REPLACE INTO archive_media_directories (source, board, thread, directory)
            VALUES (?, ?, ?, ?)
            """,
            (source, board, thread, media_directory),
        )
        # Fields bitmask: PostedAt|Subject|Html|Attachments = 1|2|8|16 = 27
        con.execute(
            """
            INSERT OR REPLACE INTO archive_posts
                (source, board, thread, post, ordinal, fields, posted_at, subject, author, html, search_text, is_deleted)
            VALUES (?, ?, ?, ?, 0, 27, ?, ?, 'Anonymous', '<p>Acceptance fixture post</p>', ?, 0)
            """,
            (source, board, thread, thread, now, title, title),
        )
        con.execute(
            """
            INSERT OR REPLACE INTO archive_attachments
                (source, board, thread, post, position, media_id, variant, url, original_name,
                 planned_path, expected_size, expected_md5, width, height, is_deleted)
            VALUES (?, ?, ?, ?, 0, ?, 'original', ?, ?, ?, ?, ?, ?, ?, 0)
            """,
            (source, board, thread, thread, media_id, media_url, original_name, planned_path,
             expected_size, expected_md5, width, height),
        )
        con.commit()
    finally:
        con.close()


def seed_work_state_row(
    work_db: Path,
    *,
    url: str,
    output_root: str,
    destination_path: str,
    media_id: str,
    download_url: str,
    expected_md5: str,
    expected_size: int,
    original_file_name: str,
    committed_asset_id: str | None,
    status: int,
    target_volume: str | None,
    due_at: str | None = None,
) -> None:
    """Create/update work_resources + work_media in work-state.sqlite."""
    con = sqlite3.connect(str(work_db))
    try:
        con.execute("PRAGMA user_version=1;")
        con.execute("CREATE TABLE IF NOT EXISTS work_resources(url TEXT PRIMARY KEY, payload TEXT NOT NULL);")
        con.execute(
            """
            CREATE TABLE IF NOT EXISTS work_media(
                resource_url TEXT NOT NULL, generation INTEGER NOT NULL, media_id TEXT NOT NULL,
                variant TEXT NOT NULL DEFAULT 'original', target TEXT NOT NULL, payload TEXT NOT NULL,
                PRIMARY KEY(resource_url, generation, media_id, variant, target)
            );
            """
        )
        res_payload = {
            "url": url,
            "outputRoot": output_root,
            "generation": 1,
            "intent": 0,
            "isThread": True,
            "discovered": False,
            "source": 0,
            "endObservedAt": None,
            "capturePending": False,
            "finalSnapshotJson": None,
        }
        media_payload = {
            "resourceUrl": url,
            "generation": 1,
            "mediaIdentifier": media_id,
            "variant": "original",
            "destinationPath": destination_path,
            "downloadUrl": download_url,
            "expectedMd5": expected_md5,
            "expectedSha256": None,
            "expectedSha1": None,
            "providerSizeHint": None,
            "acquisitionRevisionKey": None,
            "attachmentReferences": [],
            "committedAssetId": committed_asset_id,
            "expectedSize": expected_size,
            "originalFileName": original_file_name,
            "legacyPath": None,
            "status": status,
            "attempts": 1,
            "consecutiveNotFound": 0,
            "lastAttemptAt": None,
            "dueAt": due_at,
            "failure": None,
            "httpStatus": 200 if committed_asset_id else None,
            "manualAttempt": False,
            "targetVolume": target_volume,
        }
        con.execute(
            "INSERT OR REPLACE INTO work_resources(url, payload) VALUES (?, ?)",
            (url, json.dumps(res_payload, separators=(",", ":"), ensure_ascii=False)),
        )
        con.execute(
            "INSERT OR REPLACE INTO work_media(resource_url, generation, media_id, variant, target, payload) VALUES (?, 1, ?, 'original', ?, ?)",
            (url, media_id, destination_path, json.dumps(media_payload, separators=(",", ":"), ensure_ascii=False)),
        )
        con.commit()
    finally:
        con.close()


# ---------------------------------------------------------------------------
# PluginProfileStore V1 / V2 Envelope codec
# ---------------------------------------------------------------------------

def read_plugin_state_envelope(state_path: Path) -> tuple[int, dict[str, object]]:
    """Decode PluginProfileStore state.json (Envelope -> version + JSON payload)."""
    raw = json.loads(state_path.read_text(encoding="utf-8"))
    version = int(raw["version"])
    payload_bytes = base64.b64decode(raw["payload"])
    expected_sha = hashlib.sha256(payload_bytes).hexdigest().upper()
    if raw["sha256"] != expected_sha:
        raise ValueError(f"Plugin state.json SHA-256 stimmt nicht: {raw['sha256']} != {expected_sha}")
    return version, json.loads(payload_bytes.decode("utf-8"))


def write_plugin_state_envelope(state_path: Path, version: int, payload_obj: dict[str, object]) -> bytes:
    """Encode a valid PluginProfileStore state.json envelope (version 1 or 2)."""
    state_path.parent.mkdir(parents=True, exist_ok=True)
    payload_bytes = json.dumps(payload_obj, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    envelope = {
        "version": version,
        "sha256": hashlib.sha256(payload_bytes).hexdigest().upper(),
        "payload": base64.b64encode(payload_bytes).decode("ascii"),
    }
    raw = json.dumps(envelope, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    state_path.write_bytes(raw)
    return raw


def plugin_candidate_id(full_path: str) -> str:
    """Exact mirror of PluginInstallationInventory candidateId: lowercase SHA-256 of UTF-8 fullPath."""
    return hashlib.sha256(os.path.abspath(full_path).encode("utf-8")).hexdigest()


# ---------------------------------------------------------------------------
# Private silent Xvfb + Openbox + DBus runner & X11 App Driver
# ---------------------------------------------------------------------------

def _owned_process_group_is_empty(pgid: int) -> bool:
    try:
        probe = subprocess.run(
            ["ps", "-A", "-o", "pid=,pgid="],
            capture_output=True,
            text=True,
            check=False,
            timeout=5,
        )
        if probe.returncode != 0 or not probe.stdout.strip():
            return False
        for line in probe.stdout.splitlines():
            parts = line.split()
            if len(parts) != 2:
                return False
            if int(parts[1]) == pgid:
                return False
        return True
    except (OSError, subprocess.SubprocessError, ValueError):
        return False


def stop_owned_process_group(proc: subprocess.Popen[bytes] | subprocess.Popen[str]) -> bool:
    """Terminate only the process group owned by proc (start_new_session=True). Never pkill -f."""
    pgid = proc.pid
    for sig, grace in ((signal.SIGTERM, 8.0), (signal.SIGKILL, 4.0)):
        try:
            os.killpg(pgid, sig)
        except ProcessLookupError:
            break
        except PermissionError:
            if _owned_process_group_is_empty(pgid):
                break
        deadline = time.monotonic() + grace
        while time.monotonic() < deadline:
            if proc.poll() is not None and _owned_process_group_is_empty(pgid):
                return True
            time.sleep(0.1)
    try:
        proc.wait(timeout=3)
    except subprocess.TimeoutExpired:
        pass
    return _owned_process_group_is_empty(pgid)


def build_isolated_env(workdir: Path, profile: Path | None = None, extra: dict[str, str] | None = None) -> dict[str, str]:
    """Prepare a clean, silent, isolated Linux Xvfb/DBus/XDG environment."""
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    for name in SESSION_VARIABLES:
        env.pop(name, None)
    env.pop("MEOWCHAN_PROFILE", None)
    env.pop("OCHAN_PROFILE", None)

    for sub in ("home", "runtime", "config", "cache", "data", "state", "tmp", "pulse"):
        d = workdir / sub
        d.mkdir(parents=True, exist_ok=True)
        d.chmod(0o700)

    # Silent audio policy: null ALSA + disabled PulseAudio autospawn + disabled PipeWire remote
    alsa_conf = workdir / "config" / "alsa-null.conf"
    alsa_conf.write_text("pcm.!default { type null }\nctl.!default { type null }\n", encoding="utf-8")
    pulse_client = workdir / "pulse" / "client.conf"
    pulse_client.write_text("autospawn = no\n", encoding="utf-8")

    # Private DBus session bus without host service auto-activation
    bus_conf = workdir / "bus.conf"
    bus_conf.write_text(
        '<busconfig><type>session</type><listen>unix:tmpdir='
        + escape(str(workdir / "runtime"))
        + '</listen><auth>EXTERNAL</auth>'
        '<policy context="default"><allow send_destination="*" eavesdrop="true"/>'
        '<allow eavesdrop="true"/><allow own="*"/></policy></busconfig>\n',
        encoding="utf-8",
    )

    env.update(
        HOME=str(workdir / "home"),
        TMPDIR=str(workdir / "tmp"),
        XDG_RUNTIME_DIR=str(workdir / "runtime"),
        XDG_CONFIG_HOME=str(workdir / "config"),
        XDG_CACHE_HOME=str(workdir / "cache"),
        XDG_DATA_HOME=str(workdir / "data"),
        XDG_STATE_HOME=str(workdir / "state"),
        XDG_SESSION_TYPE="x11",
        MEOWCHAN_DESKTOP_SMOKE_XVFB="1",
        MEOWCHAN_DISABLE_UPDATE_CHECK="1",
        MEOWCHAN_MOTION="off",
        ALSA_CONFIG_PATH=str(alsa_conf),
        PULSE_CLIENTCONFIG=str(pulse_client),
        PULSE_SERVER="unix:" + str(workdir / "runtime" / "disabled-pulse"),
        PIPEWIRE_REMOTE="disabled-private-no-server",
        SDL_AUDIODRIVER="dummy",
    )
    if profile is not None:
        env["MEOWCHAN_PROFILE"] = str(profile)
    if extra:
        env.update(extra)
    return env


def configure_xvfb_app_environment(env: dict[str, str]) -> None:
    env["LIBGL_ALWAYS_SOFTWARE"] = "1"
    mesa = Path("/usr/share/glvnd/egl_vendor.d/50_mesa.json")
    if mesa.is_file():
        env["__EGL_VENDOR_LIBRARY_FILENAMES"] = str(mesa)
    if env.get("MEOWCHAN_LOG_LEVEL", "").lower() not in ("verbose", "debug", "information"):
        env["MEOWCHAN_LOG_LEVEL"] = "Information"


def run_in_private_xvfb(
    command: list[str],
    *,
    timeout_s: float = 120.0,
    screen: str = "1414x900x24",
    log_path: Path | None = None,
    profile: Path | None = None,
    extra_env: dict[str, str] | None = None,
) -> dict[str, object]:
    """Run command inside a private silent Xvfb + Openbox + DBus session."""
    for tool in ("dbus-run-session", "xvfb-run", "Xvfb", "xauth", "openbox", "xprop"):
        if shutil.which(tool) is None:
            raise RuntimeError(f"Erforderliches Xvfb/WM-Werkzeug fehlt: {tool}")

    wm_helper = REPO_ROOT / "scripts" / "with-isolated-window-manager.py"
    if not wm_helper.is_file():
        raise FileNotFoundError(f"Fenstermanager-Helfer fehlt: {wm_helper}")

    with tempfile.TemporaryDirectory(prefix="mca-", dir="/tmp") as td:
        workdir = Path(td)
        if len(os.fsencode(str(workdir))) + len(LONGEST_SOCKET_SUFFIX) > SOCKET_PATH_LIMIT:
            raise ValueError(f"Arbeitsverzeichnis zu lang für AF_UNIX-Sockets: {workdir}")
        env = build_isolated_env(workdir, profile=profile, extra=extra_env)
        configure_xvfb_app_environment(env)
        exit_file = workdir / "harness.exit"
        env["MEOWCHAN_SMOKE_HARNESS_EXIT_FILE"] = str(exit_file)

        wrapped = [
            "dbus-run-session",
            "--config-file=" + str(workdir / "bus.conf"),
            "--",
            "xvfb-run",
            "--auto-servernum",
            "--server-args=-screen 0 " + screen + " -nolisten tcp",
            sys.executable,
            str(wm_helper),
            "--",
            *command,
        ]

        started = time.monotonic()
        timed_out = False
        proc = subprocess.Popen(
            wrapped,
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            start_new_session=True,
        )
        try:
            out_bytes, _ = proc.communicate(timeout=timeout_s)
        except subprocess.TimeoutExpired:
            timed_out = True
            stop_owned_process_group(proc)
            out_bytes, _ = proc.communicate(timeout=5)
        cleanup_proven = stop_owned_process_group(proc)
        duration = round(time.monotonic() - started, 2)

        output = out_bytes.decode("utf-8", errors="replace")
        # Append any DesktopLog file written into the isolated XDG_STATE_HOME
        logs_dir = workdir / "state" / "MeowChan" / "logs"
        app_logs = ""
        if logs_dir.is_dir():
            for lf in sorted(logs_dir.glob("*.log")):
                app_logs += f"\n--- {lf.name} ---\n" + lf.read_text(encoding="utf-8", errors="replace")
        combined = output + app_logs
        if log_path is not None:
            log_path.parent.mkdir(parents=True, exist_ok=True)
            log_path.write_text(combined, encoding="utf-8")

        rc = proc.returncode
        if exit_file.is_file():
            try:
                rc = int(exit_file.read_text(encoding="utf-8").strip())
            except ValueError:
                pass
        if timed_out:
            rc = 124
        return {
            "returncode": rc,
            "timed_out": timed_out,
            "cleanup_proven": cleanup_proven,
            "duration_s": duration,
            "output": combined,
        }


def _find_app_windows(pid: int) -> list[str]:
    if shutil.which("xdotool") is None:
        return []
    r = subprocess.run(
        ["xdotool", "search", "--onlyvisible", "--pid", str(pid)],
        capture_output=True,
        text=True,
        check=False,
        timeout=5,
    )
    if r.returncode != 0:
        return []
    return [line.strip() for line in r.stdout.splitlines() if line.strip().isdigit()]


def _window_title(win_id: str) -> str:
    r = subprocess.run(
        ["xdotool", "getwindowname", win_id],
        capture_output=True,
        text=True,
        check=False,
        timeout=3,
    )
    return r.stdout.strip() if r.returncode == 0 else ""


def request_x11_window_close(windows: list[str]) -> None:
    """Ask the private window manager to close each window through WM_DELETE_WINDOW."""
    if os.environ.get("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1" or not os.environ.get("DISPLAY"):
        raise RuntimeError("Die X11-Schließanforderung benötigt das private Xvfb.")

    class ClientMessage(ctypes.Structure):
        _fields_ = [
            ("type", ctypes.c_int), ("serial", ctypes.c_ulong), ("send_event", ctypes.c_int),
            ("display", ctypes.c_void_p), ("window", ctypes.c_ulong), ("message_type", ctypes.c_ulong),
            ("format", ctypes.c_int), ("data", ctypes.c_long * 5),
        ]

    class Event(ctypes.Union):
        _fields_ = [("client", ClientMessage), ("padding", ctypes.c_long * 24)]

    x11 = ctypes.CDLL("libX11.so.6")
    x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
    x11.XOpenDisplay.restype = ctypes.c_void_p
    x11.XDefaultRootWindow.argtypes = [ctypes.c_void_p]
    x11.XDefaultRootWindow.restype = ctypes.c_ulong
    x11.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
    x11.XInternAtom.restype = ctypes.c_ulong
    x11.XSendEvent.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_long, ctypes.POINTER(Event)]
    x11.XCloseDisplay.argtypes = [ctypes.c_void_p]

    display = x11.XOpenDisplay(None)
    if not display:
        raise RuntimeError("Privates X11-Display konnte für die Schließanforderung nicht geöffnet werden.")
    try:
        root = x11.XDefaultRootWindow(display)
        close = x11.XInternAtom(display, b"_NET_CLOSE_WINDOW", False)
        for win_id in windows:
            event = Event()
            event.client = ClientMessage(type=33, display=display, window=int(win_id), message_type=close, format=32)
            event.client.data[1] = 2  # EWMH source indication for a pager or window-management tool.
            if not x11.XSendEvent(display, root, False, (1 << 19) | (1 << 20), ctypes.byref(event)):
                raise RuntimeError(f"X11-Schließanforderung für Fenster {win_id} fehlgeschlagen.")
    finally:
        x11.XCloseDisplay(display)


def _capture_root_screenshot(dest: Path) -> bool:
    if shutil.which("import") is None:
        return False
    dest.parent.mkdir(parents=True, exist_ok=True)
    r = subprocess.run(
        ["import", "-window", "root", str(dest)],
        capture_output=True,
        check=False,
        timeout=15,
    )
    return r.returncode == 0 and dest.is_file() and dest.stat().st_size > 0


def drive_app_session(
    app_bin: str,
    profile: str,
    *,
    extra_args: list[str],
    wait_ready_s: float,
    dwell_s: float,
    actions: list[str],
    screenshot_dir: Path | None,
    crash_kill: bool = False,
) -> int:
    """Run INSIDE the private Xvfb session to launch MeowChan, run X11 steps, capture PNGs, and close cleanly."""
    if os.environ.get("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1" or not os.environ.get("DISPLAY"):
        print("DRIVER ERROR: Darf nur im privaten Xvfb laufen!", file=sys.stderr)
        return 2

    cmd = [app_bin, "--profile", profile, *extra_args]
    print(f"DRIVER START: {' '.join(cmd)}", flush=True)
    app_log = tempfile.TemporaryFile()
    proc: subprocess.Popen | None = None
    main_win: str | None = None
    try:
        proc = subprocess.Popen(cmd, start_new_session=True, stdout=app_log, stderr=subprocess.STDOUT)
        deadline = time.monotonic() + wait_ready_s
        log_position = 0
        log_tail = b""
        marker = PLATFORM_READY_MARKER.encode("utf-8")
        platform_ready = False
        # A visible ProfileCopyWindow can precede the actual main window.
        while time.monotonic() < deadline:
            if proc.poll() is not None:
                print(f"DRIVER EARLY EXIT: rc={proc.returncode}", flush=True)
                return proc.returncode or 2
            if not platform_ready:
                data = os.pread(app_log.fileno(), 65536, log_position)
                log_position += len(data)
                text = log_tail + data
                platform_ready = marker in text
                log_tail = text[-(len(marker) - 1):]
            wins = _find_app_windows(proc.pid) if platform_ready else []
            if wins:
                main_win = wins[-1]
                title = _window_title(main_win)
                print(f"DRIVER WINDOW: id={main_win} count={len(wins)} title={title!r}", flush=True)
                break
            time.sleep(0.25)

        if main_win is None:
            print(f"DRIVER ERROR: App innerhalb der Startfrist nicht bereit (Platform-Meldung={platform_ready}).", flush=True)
            return 124

        # Let session restore + startup hooks settle
        time.sleep(dwell_s)
        if proc.poll() is not None:
            print(f"DRIVER EXITED DURING DWELL: rc={proc.returncode}", flush=True)
            return proc.returncode or 2

        # Refresh main window ID (ProfileCopyWindow may have closed and MainWindow opened)
        wins = _find_app_windows(proc.pid)
        if wins:
            main_win = wins[-1]
            print(f"DRIVER ACTIVE WINDOW: id={main_win} count={len(wins)} title={_window_title(main_win)!r}", flush=True)

        for action in actions:
            if proc.poll() is not None:
                print(f"DRIVER EXITED BEFORE ACTION {action}: rc={proc.returncode}", flush=True)
                return proc.returncode or 2
            kind, _, arg = action.partition(":")
            if kind == "sleep":
                time.sleep(float(arg))
            elif kind == "key" and main_win is not None and shutil.which("xdotool"):
                subprocess.run(["xdotool", "windowactivate", "--sync", main_win], check=False, timeout=5)
                subprocess.run(["xdotool", "key", "--window", main_win, arg], check=False, timeout=5)
                print(f"DRIVER KEY: {arg}", flush=True)
                time.sleep(0.8)
            elif kind == "shot" and screenshot_dir is not None:
                dest = screenshot_dir / arg
                ok = _capture_root_screenshot(dest)
                print(f"DRIVER SHOT: {dest.name} ok={ok}", flush=True)
            elif kind == "wait-file":
                # arg = path|timeout_s
                fpath, _, t_str = arg.partition("|")
                t_end = time.monotonic() + float(t_str or "10")
                while time.monotonic() < t_end and proc.poll() is None and not Path(fpath).is_file():
                    time.sleep(0.2)
                ready = Path(fpath).is_file()
                print(f"DRIVER WAIT-FILE: {fpath} exists={ready}", flush=True)
                if not ready:
                    return 124

        if crash_kill:
            print("DRIVER CRASH-KILL: Sending SIGKILL to simulate abrupt crash.", flush=True)
            stop_owned_process_group(proc)
            return 0

        # Graceful X11 window close (WM_DELETE_WINDOW) when CloseToTray=false
        wins = _find_app_windows(proc.pid)
        if wins and shutil.which("xdotool"):
            close_started = time.monotonic()
            request_x11_window_close(list(reversed(wins)))
            close_deadline = close_started + DEFAULT_SHUTDOWN_WAIT
            while time.monotonic() < close_deadline:
                if proc.poll() is not None:
                    print(f"DRIVER WINDOW EXIT: rc={proc.returncode} after={time.monotonic() - close_started:.2f}s", flush=True)
                    return proc.returncode
                time.sleep(0.2)
            print("DRIVER WARN: Fenster schloss nicht fristgerecht nach WM-Schließanforderung; sende SIGTERM.", flush=True)

        if proc.poll() is None:
            proc.terminate()
            try:
                rc = proc.wait(timeout=15)
                print(f"DRIVER SIGTERM EXIT: rc={rc}", flush=True)
                return 124
            except subprocess.TimeoutExpired:
                stop_owned_process_group(proc)
                print("DRIVER SIGKILL FALLBACK", flush=True)
                return 124
        return proc.returncode
    finally:
        if proc is not None:
            stop_owned_process_group(proc)
        app_log.seek(0)
        shutil.copyfileobj(app_log, sys.stdout.buffer)
        sys.stdout.buffer.flush()
        app_log.close()


# ---------------------------------------------------------------------------
# Prüfprotokoll renderer (JSON + German Markdown)
# ---------------------------------------------------------------------------

def write_protocol(
    output_dir: Path,
    *,
    suite_id: str,
    title: str,
    stand_info: dict[str, object],
    checks: list[dict[str, object]],
    artifacts: list[str],
    notes: list[str] | None = None,
) -> tuple[Path, Path, bool]:
    """Write protocol.json and protocol.md. Returns (json_path, md_path, all_passed)."""
    output_dir.mkdir(parents=True, exist_ok=True)
    failed = [c for c in checks if c.get("status") == "FAIL"]
    passed = [c for c in checks if c.get("status") == "PASS"]
    skipped = [c for c in checks if c.get("status") == "SKIP"]
    overall = len(failed) == 0 and len(passed) > 0
    now_iso = dt.datetime.now(dt.timezone.utc).astimezone().isoformat(timespec="seconds")

    doc = {
        "suite": suite_id,
        "title": title,
        "timestamp": now_iso,
        "overall": "PASS" if overall else "FAIL",
        "passed": len(passed),
        "failed": len(failed),
        "skipped": len(skipped),
        "stand": stand_info,
        "checks": checks,
        "artifacts": artifacts,
        "notes": notes or [],
    }
    json_path = output_dir / "protocol.json"
    json_path.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    lines = [
        f"# Prüfprotokoll: {title}",
        "",
        f"- **Abnahme-ID:** `{suite_id}`",
        f"- **Zeitpunkt:** `{now_iso}`",
        f"- **Gesamtergebnis:** **{'BESTANDEN (PASS)' if overall else 'FEHLGESCHLAGEN (FAIL)'}** "
        f"({len(passed)} PASS / {len(failed)} FAIL / {len(skipped)} SKIP)",
        f"- **Gebauter Stand:** `{stand_info.get('app_bin', 'n/a')}`",
        f"- **Binary-SHA-256:** `{stand_info.get('app_sha256', 'n/a')}`",
        "",
        "## Einzelprüfungen",
        "",
        "| # | Prüfpunkt | Ergebnis | Beleg / Detail |",
        "|---:|---|---|---|",
    ]
    for idx, c in enumerate(checks, start=1):
        detail = str(c.get("detail", "")).replace("\n", " ").replace("|", "\\|")
        lines.append(f"| {idx} | `{c['id']}` — {c['name']} | **{c['status']}** | {detail} |")
    if artifacts:
        lines += ["", "## Artefakte", ""]
        for art in artifacts:
            lines.append(f"- `{art}`")
    if notes:
        lines += ["", "## Hinweise", ""]
        for note in notes:
            lines.append(f"- {note}")
    lines.append("")
    md_path = output_dir / "protocol.md"
    md_path.write_text("\n".join(lines), encoding="utf-8")
    return json_path, md_path, overall


def read_media_index_cache(profile: Path) -> dict[str, object] | None:
    """Read cache/media-index-v1.json.gz or cache/media-index-v1.json if written by MediaPage."""
    gz = profile / "cache" / "media-index-v1.json.gz"
    plain = profile / "cache" / "media-index-v1.json"
    if gz.is_file():
        return json.loads(gzip.decompress(gz.read_bytes()).decode("utf-8"))
    if plain.is_file():
        return json.loads(plain.read_text(encoding="utf-8"))
    return None


# ---------------------------------------------------------------------------
# CLI subcommands for Bash wrappers
# ---------------------------------------------------------------------------

def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_safe = sub.add_parser("assert-safe-path")
    p_safe.add_argument("--repo-root", required=True)
    p_safe.add_argument("--path", required=True)

    p_res = sub.add_parser("resolve-stand")
    p_res.add_argument("--stand", required=True)

    p_vol = sub.add_parser("volume-id")
    p_vol.add_argument("--path", required=True)

    p_tok = sub.add_parser("relocation-token")
    p_tok.add_argument("--path", required=True)

    p_xvfb = sub.add_parser("run-xvfb")
    p_xvfb.add_argument("--timeout", type=float, default=120.0)
    p_xvfb.add_argument("--screen", default="1414x900x24")
    p_xvfb.add_argument("--log", type=Path)
    p_xvfb.add_argument("--profile", type=Path)
    p_xvfb.add_argument("command", nargs=argparse.REMAINDER)

    p_drive = sub.add_parser("drive-app")
    p_drive.add_argument("--app-bin", required=True)
    p_drive.add_argument("--profile", required=True)
    p_drive.add_argument("--wait-ready", type=float, default=35.0)
    p_drive.add_argument("--dwell", type=float, default=4.0)
    p_drive.add_argument("--screenshot-dir", type=Path)
    p_drive.add_argument("--crash-kill", action="store_true")
    p_drive.add_argument("--action", action="append", default=[])
    p_drive.add_argument("--app-arg", action="append", default=[])

    args = parser.parse_args(argv)
    try:
        if args.cmd == "assert-safe-path":
            assert_safe_path(args.path, Path(args.repo_root))
            return 0
        if args.cmd == "resolve-stand":
            info = resolve_stand(args.stand)
            print(info["app_bin"])
            print(info["app_dir"])
            return 0
        if args.cmd == "volume-id":
            vid = read_linux_volume_identity(args.path, require_existing_directory=True)
            if not vid:
                print(f"Volume-ID unlesbar für: {args.path}", file=sys.stderr)
                return 1
            print(vid)
            return 0
        if args.cmd == "relocation-token":
            print(capture_relocation_token(args.path))
            return 0
        if args.cmd == "run-xvfb":
            cmd = args.command
            if cmd and cmd[0] == "--":
                cmd = cmd[1:]
            if not cmd:
                parser.error("run-xvfb benötigt einen Befehl nach --")
            res = run_in_private_xvfb(
                cmd,
                timeout_s=args.timeout,
                screen=args.screen,
                log_path=args.log,
                profile=args.profile,
            )
            return int(res["returncode"])
        if args.cmd == "drive-app":
            return drive_app_session(
                args.app_bin,
                args.profile,
                extra_args=args.app_arg,
                wait_ready_s=args.wait_ready,
                dwell_s=args.dwell,
                actions=args.action,
                screenshot_dir=args.screenshot_dir,
                crash_kill=args.crash_kill,
            )
    except Exception as exc:
        print(f"FEHLER ({args.cmd}): {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
