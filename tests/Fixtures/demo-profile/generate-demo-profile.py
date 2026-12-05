#!/usr/bin/env python3
"""Generate and verify a neutral, 100% SFW MeowChan 1.2.0 demo profile fixture.

All artwork, threads, posts, private tags, ratings, tagging-queue entries, and
Booru demo posts/watchers are generated deterministically from the declarative
JSON specifications in this directory (demo-spec.json and booru-demo-posts.json).

Safety guarantees:
  - Never reads any real user profile, personal directory, or network resource.
  - Refuses output paths inside protected user profile locations (~/.oChan*,
    ~/.config/MeowChan, ~/.local/share/MeowChan, oChan-120-dogfood) or any
    existing directory so prior state is never overwritten.
  - Uses RFC 2606 .invalid domains exclusively and enforces a General (SFW)
    Booru content rating ceiling.
"""
from __future__ import annotations

import argparse
import base64
from datetime import datetime, timedelta, timezone
import hashlib
import html
import io
import json
import math
import os
from pathlib import Path
import re
import sqlite3
import struct
import sys
import zlib

try:
    from PIL import Image, ImageDraw
except ImportError:  # pragma: no cover - stdlib fallback handles minimal hosts
    Image = None
    ImageDraw = None


SCRIPT_DIR = Path(__file__).resolve().parent
DEFAULT_SPEC = SCRIPT_DIR / "demo-spec.json"
DEFAULT_BOORU_SPEC = SCRIPT_DIR / "booru-demo-posts.json"
ARCHIVE_APPLICATION_ID = 0x4F43484E
ARCHIVE_SCHEMA_VERSION = 5  # Upgraded in-place to 13 by ArchiveCatalog.OpenAsync

# Conservative SFW safety guard against accidental non-SFW tokens in demo specs.
NSFW_BLOCKLIST_RE = re.compile(
    r"\b(?:nsfw|explicit|questionable|hentai|ecchi|nude|nudity|porn|lewd|gore|r18|r-18)\b",
    re.IGNORECASE,
)


def parse_hex_color(value: str) -> tuple[int, int, int]:
    cleaned = value.strip().lstrip("#")
    if len(cleaned) != 6:
        raise ValueError(f"Expected 6-digit hex color, got: {value!r}")
    return int(cleaned[0:2], 16), int(cleaned[2:4], 16), int(cleaned[4:6], 16)


def lerp_color(
    c1: tuple[int, int, int], c2: tuple[int, int, int], t: float
) -> tuple[int, int, int]:
    t = max(0.0, min(1.0, t))
    return (
        int(round(c1[0] + (c2[0] - c1[0]) * t)),
        int(round(c1[1] + (c2[1] - c1[1]) * t)),
        int(round(c1[2] + (c2[2] - c1[2]) * t)),
    )


def assert_safe_output_path(target: Path) -> None:
    resolved = target.resolve(strict=False)
    home_env = os.environ.get("HOME", "")
    home = Path(home_env).resolve(strict=False) if home_env else None
    forbidden: list[Path] = []
    if home is not None:
        forbidden.extend(
            [
                home / ".oChan",
                home / ".oChan.1.2.0",
                home / ".config" / "MeowChan",
                home / ".local" / "share" / "MeowChan",
            ]
        )
    for bad in forbidden:
        if resolved == bad or resolved.is_relative_to(bad):
            raise ValueError(
                f"Refusing output inside protected user profile path: {resolved} (protected: {bad})"
            )
    for part in resolved.parts:
        if part == "oChan-120-dogfood" or part.startswith(".oChan"):
            raise ValueError(f"Refusing output touching protected profile directory: {resolved}")


def assert_sfw_and_offline_spec(spec: dict, booru_spec: dict) -> None:
    combined = json.dumps({"spec": spec, "booru": booru_spec}, ensure_ascii=False)
    hit = NSFW_BLOCKLIST_RE.search(combined)
    if hit:
        raise ValueError(f"Demo specification failed SFW guard (matched {hit.group(0)!r})")
    for url in re.findall(r"https?://[^\s\"'<>]+", combined):
        host = url.split("://", 1)[1].split("/", 1)[0].lower()
        if not host.endswith(".invalid"):
            raise ValueError(f"Demo specification must use RFC 2606 .invalid URLs only, found: {url}")
    if booru_spec.get("contentRatingCeiling") != "general":
        raise ValueError("Booru demo spec must enforce contentRatingCeiling='general'")
    for post in booru_spec.get("posts", []):
        if post.get("rating") != "General" or post.get("rawRating") != "g":
            raise ValueError(f"Booru demo post {post.get('postId')} is not General-rated SFW")


def encode_png_stdlib(width: int, height: int, rows_rgb: list[bytes]) -> bytes:
    """Minimal deterministic RGB PNG encoder using stdlib zlib (used when Pillow is absent)."""
    raw = bytearray()
    for row in rows_rgb:
        raw.append(0)  # Filter type 0 (None)
        raw.extend(row)

    def chunk(tag: bytes, data: bytes) -> bytes:
        body = tag + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    idat = zlib.compress(bytes(raw), level=9)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def render_artwork_png(art: dict) -> bytes:
    """Render deterministic, original geometric/landscape SFW placeholder artwork as PNG."""
    width = int(art["width"])
    height = int(art["height"])
    scene = str(art.get("scene", "mountains"))
    seed = int(art.get("seed", 1))
    palette = [parse_hex_color(c) for c in art["palette"]]
    while len(palette) < 5:
        palette.append((240, 240, 240))
    sky_top, sky_bot, mid, dark, accent = palette[:5]

    if Image is None or ImageDraw is None:
        # Pure-stdlib deterministic fallback: smooth vertical sky/horizon gradient with ridge silhouette.
        rows: list[bytes] = []
        horizon = int(height * 0.68)
        for y in range(height):
            if y < horizon:
                c = lerp_color(sky_top, sky_bot, y / max(1, horizon - 1))
            else:
                c = lerp_color(mid, dark, (y - horizon) / max(1, height - horizon - 1))
            rows.append(bytes(c) * width)
        return encode_png_stdlib(width, height, rows)

    img = Image.new("RGB", (width, height), sky_top)
    draw = ImageDraw.Draw(img)

    # Background vertical gradient
    horizon = int(height * (0.72 if scene != "botanical" else 1.0))
    for y in range(horizon):
        color = lerp_color(sky_top, sky_bot, y / max(1, horizon - 1))
        draw.line([(0, y), (width, y)], fill=color)
    for y in range(horizon, height):
        color = lerp_color(mid, dark, (y - horizon) / max(1, height - horizon - 1))
        draw.line([(0, y), (width, y)], fill=color)

    if scene in ("mountains", "dunes", "harbor"):
        # Sun / moon disc
        cx = int(width * (0.72 if scene != "harbor" else 0.30))
        cy = int(height * 0.28)
        r = int(min(width, height) * 0.075)
        draw.ellipse([cx - r, cy - r, cx + r, cy + r], fill=accent)
        # Layered ridges / dunes
        layers = 5 if scene != "dunes" else 4
        for layer in range(layers):
            base_y = int(height * (0.48 + layer * 0.065))
            amp = height * (0.095 - layer * 0.012)
            pts: list[tuple[int, int]] = [(-20, height)]
            steps = 20
            for i in range(steps + 1):
                x = int(-20 + (width + 40) * i / steps)
                wave = math.sin(i * 1.45 + layer * 1.15 + seed * 0.37)
                if scene == "dunes":
                    wave = math.sin(i * 0.85 + layer * 1.3 + seed * 0.25)
                y = int(base_y - amp * (0.5 + 0.5 * wave))
                pts.append((x, y))
            pts.append((width + 20, height))
            ridge_color = lerp_color(mid, dark, layer / max(1, layers - 1))
            draw.polygon(pts, fill=ridge_color)
        # Water reflections
        if scene in ("mountains", "harbor"):
            water_y = int(height * 0.74)
            for y in range(water_y, height):
                c = lerp_color(mid, sky_top, (y - water_y) / max(1, height - water_y - 1))
                draw.line([(0, y), (width, y)], fill=c)
            for idx in range(42):
                ry = water_y + 6 + int(idx * (height - water_y - 12) / 42)
                half = int(14 + idx * 1.4 + math.sin(idx * 1.9 + seed) * 12)
                rx = cx + int(math.sin(idx * 0.9) * 18)
                draw.line([(rx - half, ry), (rx + half, ry)], fill=accent, width=2)

    elif scene == "lighthouse":
        # Sun and ocean
        cx, cy, r = int(width * 0.26), int(height * 0.30), int(min(width, height) * 0.07)
        draw.ellipse([cx - r, cy - r, cx + r, cy + r], fill=accent)
        # Headland
        draw.polygon(
            [
                (int(width * 0.56), int(height * 0.72)),
                (int(width * 0.70), int(height * 0.58)),
                (width, int(height * 0.62)),
                (width, int(height * 0.76)),
            ],
            fill=dark,
        )
        # Lighthouse tower
        tx = int(width * 0.74)
        top_y, bot_y = int(height * 0.30), int(height * 0.60)
        draw.polygon(
            [(tx - 18, top_y), (tx + 18, top_y), (tx + 34, bot_y), (tx - 34, bot_y)],
            fill=(242, 240, 232),
        )
        draw.rectangle([tx - 24, top_y - 26, tx + 24, top_y], fill=dark)
        draw.ellipse([tx - 16, top_y - 22, tx + 16, top_y - 2], fill=accent)
        # Light beam
        draw.polygon(
            [(tx - 16, top_y - 14), (int(width * 0.12), int(height * 0.16)), (int(width * 0.12), int(height * 0.34))],
            fill=lerp_color(sky_bot, accent, 0.55),
        )
        # Water stripes
        for idx in range(36):
            ry = int(height * 0.74) + idx * max(2, int(height * 0.24 / 36))
            sx = int(width * 0.14 + (idx * 37) % int(width * 0.55))
            draw.line([(sx, ry), (sx + 64 + (idx % 5) * 14, ry)], fill=accent, width=2)

    elif scene == "forest":
        # Tall vertical misty pine layers
        for layer in range(4):
            base = int(height * (0.46 + layer * 0.14))
            color = lerp_color(mid, dark, layer / 3.0)
            draw.rectangle([0, base, width, height], fill=color)
            count = 14 + layer * 4
            for t in range(count):
                x = int(t * width / count + ((layer * 29 + t * 17) % 31))
                h = int(height * (0.14 + (t * 23 % 7) * 0.015))
                w = int(h * 0.36)
                draw.polygon([(x, base - h), (x + w, base + 12), (x - w, base + 12)], fill=color)

    elif scene == "architecture":
        # Clean minimalist atrium arches and grid
        margin_x = int(width * 0.08)
        col_count = 6
        col_w = int((width - 2 * margin_x) / col_count)
        for i in range(col_count):
            x0 = margin_x + i * col_w
            x1 = x0 + col_w - 18
            draw.rectangle([x0, int(height * 0.16), x1, int(height * 0.78)], outline=accent, width=4)
            draw.arc(
                [x0 + 12, int(height * 0.18), x1 - 12, int(height * 0.42)],
                start=180,
                end=0,
                fill=accent,
                width=4,
            )
            draw.polygon(
                [
                    (x0, int(height * 0.78)),
                    (x1, int(height * 0.78)),
                    (x1 + 70, height),
                    (x0 + 70, height),
                ],
                fill=lerp_color(mid, dark, 0.35 + 0.1 * (i % 3)),
            )

    elif scene == "observatory":
        # Crisp starfield + observatory dome
        for i in range(140):
            sx = (i * 197 + seed * 53) % width
            sy = (i * 113 + seed * 31) % int(height * 0.64)
            sr = 2 if i % 9 == 0 else 1
            draw.ellipse([sx - sr, sy - sr, sx + sr, sy + sr], fill=accent)
        # Hill and dome
        draw.chord(
            [int(-width * 0.1), int(height * 0.62), int(width * 1.1), int(height * 1.25)],
            start=180,
            end=360,
            fill=dark,
        )
        dx, dy, dr = int(width * 0.56), int(height * 0.68), int(min(width, height) * 0.16)
        draw.chord([dx - dr, dy - dr, dx + dr, dy + dr], start=180, end=360, fill=mid, outline=accent, width=3)
        draw.rectangle([dx - dr, dy, dx + dr, dy + int(dr * 0.45)], fill=dark, outline=accent, width=3)
        draw.line([(dx + 12, dy - dr + 10), (dx + int(dr * 0.85), dy - int(dr * 1.55))], fill=accent, width=5)

    elif scene == "botanical":
        # Notebook margin lines + stylized symmetric leaves
        for gy in range(80, height - 60, 48):
            draw.line([(60, gy), (width - 60, gy)], fill=sky_bot, width=1)
        draw.rectangle([48, 48, width - 48, height - 48], outline=mid, width=3)
        stems = [int(width * 0.28), int(width * 0.50), int(width * 0.72)]
        for s_idx, sx in enumerate(stems):
            draw.line([(sx, int(height * 0.82)), (sx, int(height * 0.18))], fill=dark, width=5)
            for pair in range(5):
                ly = int(height * (0.28 + pair * 0.105))
                lw = 84 - abs(pair - 2) * 14
                lh = 34
                leaf_c = mid if (pair + s_idx) % 2 == 0 else accent
                draw.ellipse([sx - lw - 6, ly - lh // 2, sx - 4, ly + lh // 2], fill=leaf_c, outline=dark, width=2)
                draw.ellipse([sx + 4, ly - lh // 2, sx + lw + 6, ly + lh // 2], fill=leaf_c, outline=dark, width=2)

    buf = io.BytesIO()
    img.save(buf, format="PNG", optimize=True, compress_level=9)
    return buf.getvalue()


def render_thumbnail_png(png_bytes: bytes, max_edge: int = 240) -> bytes:
    if Image is None:
        return png_bytes
    with Image.open(io.BytesIO(png_bytes)) as src:
        thumb = src.copy()
        thumb.thumbnail((max_edge, max_edge))
        out = io.BytesIO()
        thumb.save(out, format="PNG", optimize=True, compress_level=9)
        return out.getvalue()


def media_revision_key(
    prefix: str,
    source: str,
    board: str,
    thread: str,
    media_id: str,
    variant: str,
    url: str,
    original_file_name: str | None,
    expected_size: int | None,
    expected_md5: str | None,
    expected_sha256: str | None,
    post_id: str | None = None,
    position: int | None = None,
) -> str:
    """Exact replica of MeowChan.Storage.MediaRevisionKeys (att-v1: / acq-v1:)."""
    fields: list[str | None] = [
        prefix,
        source,
        board,
        thread,
        media_id,
        variant,
        url,
        original_file_name,
        None if expected_size is None else str(expected_size),
        expected_md5,
        expected_sha256,
    ]
    if position is not None:
        fields.extend([post_id, str(position)])
    buf = bytearray()
    for val in fields:
        if val is None:
            buf.extend(struct.pack(">i", -1))
        else:
            raw = val.encode("utf-8")
            buf.extend(struct.pack(">i", len(raw)))
            buf.extend(raw)
    return prefix + hashlib.sha256(bytes(buf)).hexdigest()


def media_asset_id(requested_name: str, media_id: str, file_name: str, sha256_lower: str, variant: str = "original") -> str:
    """Exact replica of MeowChan.Storage.MediaStore.GetAssetId."""
    payload = (
        [requested_name, media_id, file_name, sha256_lower]
        if variant == "original"
        else [requested_name, media_id, file_name, sha256_lower, variant]
    )
    encoded = json.dumps(payload, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    return hashlib.sha256(encoded).hexdigest()


def plain_archive_text(raw_html: str | None) -> str:
    if not raw_html:
        return ""
    text = re.sub(r"<br\s*/?>", "\n", raw_html, flags=re.IGNORECASE)
    text = re.sub(r"<[^>]+>", "", text)
    return html.unescape(text).strip()


def iso_utc(base: datetime, minutes_offset: int) -> str:
    dt = (base + timedelta(minutes=minutes_offset)).astimezone(timezone.utc)
    return dt.strftime("%Y-%m-%dT%H:%M:%S.0000000+00:00")


def init_archive_db(db_path: Path) -> sqlite3.Connection:
    """Create archive.db matching MeowChan ArchiveSql schema version 5 (upgrades in-place to 13)."""
    conn = sqlite3.connect(str(db_path))
    conn.execute("PRAGMA journal_mode=DELETE;")
    conn.execute("PRAGMA foreign_keys=ON;")
    conn.executescript(
        f"""
        PRAGMA application_id={ARCHIVE_APPLICATION_ID};

        CREATE TABLE archive_threads (
            source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
            url TEXT NOT NULL, title TEXT NOT NULL, media_directory TEXT NOT NULL,
            source_state INTEGER NOT NULL CHECK(source_state BETWEEN 0 AND 2),
            capture_enabled INTEGER NOT NULL CHECK(capture_enabled IN (0,1)),
            first_seen_at TEXT NOT NULL, last_captured_at TEXT, revision INTEGER NOT NULL,
            search_text TEXT NOT NULL DEFAULT '',
            PRIMARY KEY(source,board,thread)
        );
        CREATE TABLE archive_posts (
            source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
            ordinal INTEGER NOT NULL CHECK(ordinal>=0), fields INTEGER NOT NULL,
            posted_at TEXT, subject TEXT, author TEXT, html TEXT,
            search_text TEXT NOT NULL DEFAULT '',
            is_deleted INTEGER NOT NULL CHECK(is_deleted IN (0,1)),
            PRIMARY KEY(source,board,thread,post),
            FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread)
        );
        CREATE TABLE archive_media_directories (
            source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, directory TEXT NOT NULL,
            PRIMARY KEY(source,board,thread,directory),
            FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread)
        );
        CREATE TABLE archive_attachments (
            source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
            position INTEGER NOT NULL CHECK(position>=0), media_id TEXT, variant TEXT NOT NULL,
            url TEXT, original_name TEXT, planned_path TEXT,
            expected_size INTEGER CHECK(expected_size>=0), expected_md5 TEXT,
            is_deleted INTEGER NOT NULL CHECK(is_deleted IN (0,1)),
            expected_sha1 TEXT, provider_size_hint_json TEXT,
            expected_sha256 TEXT, attachment_revision_key TEXT,
            PRIMARY KEY(source,board,thread,post,position),
            FOREIGN KEY(source,board,thread,post) REFERENCES archive_posts(source,board,thread,post)
        );
        CREATE TABLE media_decisions (
            source_id TEXT NOT NULL, board_id TEXT NOT NULL, thread_id TEXT NOT NULL,
            media_id TEXT NOT NULL, variant TEXT NOT NULL, download_uri TEXT NOT NULL,
            destination_path TEXT NOT NULL,
            expected_size INTEGER CHECK(expected_size IS NULL OR expected_size >= 0),
            expected_md5 TEXT, original_filename TEXT, legacy_path TEXT, extension TEXT,
            selection_json TEXT NOT NULL, decided_at_utc TEXT NOT NULL,
            expected_sha1 TEXT, provider_size_hint_json TEXT,
            expected_sha256 TEXT, acquisition_revision_key TEXT, attachment_references_json TEXT,
            PRIMARY KEY(source_id,board_id,thread_id,media_id,variant)
        );
        CREATE INDEX archive_thread_order ON archive_threads(last_captured_at DESC,source,board,thread);
        CREATE INDEX archive_post_order ON archive_posts(source,board,thread,ordinal,post);

        CREATE VIRTUAL TABLE archive_thread_search USING fts5(
            search_text, content='archive_threads', content_rowid='rowid', tokenize='trigram'
        );
        CREATE VIRTUAL TABLE archive_post_search USING fts5(
            search_text, content='archive_posts', content_rowid='rowid', tokenize='trigram'
        );
        CREATE TABLE archive_quotes (
            source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
            position INTEGER NOT NULL,
            target_source TEXT, target_board TEXT, target_thread TEXT, target_post TEXT,
            label TEXT NOT NULL, url TEXT,
            is_external INTEGER NOT NULL CHECK(is_external IN (0,1)),
            PRIMARY KEY(source,board,thread,post,position),
            FOREIGN KEY(source,board,thread,post) REFERENCES archive_posts(source,board,thread,post) ON DELETE CASCADE
        );
        CREATE INDEX archive_quote_target ON archive_quotes(target_source,target_board,target_thread,target_post);
        CREATE TABLE archive_quote_index_version (version INTEGER PRIMARY KEY);
        INSERT INTO archive_quote_index_version(version) VALUES(2);

        CREATE TRIGGER archive_thread_search_insert AFTER INSERT ON archive_threads BEGIN
            INSERT INTO archive_thread_search(rowid,search_text) VALUES(new.rowid,new.search_text);
        END;
        CREATE TRIGGER archive_thread_search_update AFTER UPDATE OF search_text ON archive_threads
        WHEN old.search_text IS NOT new.search_text BEGIN
            INSERT INTO archive_thread_search(archive_thread_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
            INSERT INTO archive_thread_search(rowid,search_text) VALUES(new.rowid,new.search_text);
        END;
        CREATE TRIGGER archive_thread_search_delete AFTER DELETE ON archive_threads BEGIN
            INSERT INTO archive_thread_search(archive_thread_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
        END;

        CREATE TRIGGER archive_post_search_insert AFTER INSERT ON archive_posts BEGIN
            INSERT INTO archive_post_search(rowid,search_text) VALUES(new.rowid,new.search_text);
        END;
        CREATE TRIGGER archive_post_search_update AFTER UPDATE OF search_text ON archive_posts
        WHEN old.search_text IS NOT new.search_text BEGIN
            INSERT INTO archive_post_search(archive_post_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
            INSERT INTO archive_post_search(rowid,search_text) VALUES(new.rowid,new.search_text);
        END;
        CREATE TRIGGER archive_post_search_delete AFTER DELETE ON archive_posts BEGIN
            INSERT INTO archive_post_search(archive_post_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
        END;

        CREATE TABLE archive_source_contracts (
            source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
            decimal_post_order INTEGER NOT NULL CHECK(decimal_post_order IN (0,1)),
            PRIMARY KEY(source,board,thread),
            FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread) ON DELETE CASCADE
        );

        PRAGMA user_version={ARCHIVE_SCHEMA_VERSION};
        """
    )
    return conn


def write_json(path: Path, payload: object, *, compact: bool = False) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    text = (
        json.dumps(payload, separators=(",", ":"), ensure_ascii=False)
        if compact
        else json.dumps(payload, indent=2, ensure_ascii=False) + "\n"
    )
    path.write_text(text, encoding="utf-8")


def generate_demo_profile(
    output_dir: Path,
    spec_path: Path,
    booru_spec_path: Path,
    *,
    language: str = "en",
    theme: str = "Light",
    work_view: str = "Simple",
    window_width: int = 1600,
    window_height: int = 1000,
) -> dict:
    assert_safe_output_path(output_dir)
    if output_dir.exists():
        raise FileExistsError(f"Refusing existing output directory: {output_dir}")

    spec = json.loads(spec_path.read_text(encoding="utf-8"))
    booru_spec = json.loads(booru_spec_path.read_text(encoding="utf-8"))
    assert_sfw_and_offline_spec(spec, booru_spec)

    epoch = datetime.fromisoformat(spec["epochUtc"])
    output_dir.mkdir(parents=True, exist_ok=False)
    downloads_root = output_dir / "Downloads"
    downloads_root.mkdir(parents=True, exist_ok=True)

    # 1. Render all deterministic SFW artworks once in memory
    artworks_by_id: dict[str, dict] = {}
    for art in spec["artworks"]:
        png_bytes = render_artwork_png(art)
        artworks_by_id[art["id"]] = {
            **art,
            "bytes": png_bytes,
            "length": len(png_bytes),
            "sha256": hashlib.sha256(png_bytes).hexdigest(),
            "md5": base64.b64encode(hashlib.md5(png_bytes).digest()).decode("ascii"),
            "thumb_bytes": render_thumbnail_png(png_bytes),
        }

    # 2. Build settings.json and profile-identity.json
    profile_id = str(spec["profileId"])
    profile_generation = str(spec["profileGeneration"])
    write_json(
        output_dir / "settings.json",
        {
            "DownloadPath": str(downloads_root.resolve()),
            "WorkspaceMode": work_view,
            "Language": language,
            "Theme": theme,
            "WindowWidth": window_width,
            "WindowHeight": window_height,
            "DownloadsPaused": True,
            "SaveUrlsOnExit": False,
            "ShowBooruTools": True,
            "AutomaticUpdateChecks": False,
            "IncludePrereleaseUpdates": False,
            "FirstRunSetupVersion": 1,
        },
    )
    write_json(
        output_dir / "profile-identity.json",
        {
            "schemaVersion": 1,
            "id": profile_id,
            "createdUtc": iso_utc(epoch, 0),
        },
    )

    # 3. Populate archive.db, media files, .meowchan-manifest.json, tags, favorites, ratings, tag-queue
    tag_ids = {t["name"]: t["id"] for t in spec["tags"]}
    thread_tag_rows: list[dict] = []
    media_tag_rows: list[dict] = []
    favorite_entries: list[dict] = []
    rating_entries: list[dict] = []
    label_entries: list[dict] = []
    tag_queue_items: list[dict] = []

    conn = init_archive_db(output_dir / "archive.db")
    try:
        with conn:
            for t_idx, thread in enumerate(spec["threads"]):
                source = str(thread["source"])
                board = str(thread["board"])
                thread_id = str(thread["thread"])
                title = str(thread["title"])
                thread_url = f"https://demo-board.invalid/{board}/thread/{thread_id}"
                media_dir = (downloads_root / source / board / thread_id).resolve()
                media_dir.mkdir(parents=True, exist_ok=True)
                first_seen = iso_utc(epoch, t_idx * 10)
                last_captured = iso_utc(epoch, t_idx * 10 + 45)
                thread_search = f"{source}\n{board}\n{thread_id}\n{title}"

                conn.execute(
                    """
                    INSERT INTO archive_threads(
                        source,board,thread,url,title,media_directory,source_state,
                        capture_enabled,first_seen_at,last_captured_at,revision,search_text
                    ) VALUES (?,?,?,?,?,?,?,?,?,?,?,?)
                    """,
                    (
                        source,
                        board,
                        thread_id,
                        thread_url,
                        title,
                        str(media_dir),
                        int(thread["sourceState"]),
                        1 if thread.get("captureEnabled", True) else 0,
                        first_seen,
                        last_captured,
                        1,
                        thread_search,
                    ),
                )
                conn.execute(
                    "INSERT INTO archive_media_directories(source,board,thread,directory) VALUES (?,?,?,?)",
                    (source, board, thread_id, str(media_dir)),
                )
                conn.execute(
                    "INSERT INTO archive_source_contracts(source,board,thread,decimal_post_order) VALUES (?,?,?,1)",
                    (source, board, thread_id),
                )
                for tag_name in thread.get("tags", []):
                    thread_tag_rows.append(
                        {"Tag": tag_ids[tag_name], "Source": source, "Board": board, "Thread": thread_id}
                    )

                manifest_entries: dict[str, dict] = {}
                manifest_assets: dict[str, dict] = {}
                manifest_bindings: dict[str, dict] = {}

                for ordinal, post in enumerate(thread["posts"]):
                    post_id = str(post["postId"])
                    subject = post.get("subject")
                    author = post.get("author")
                    body_html = post.get("html")
                    posted_at = iso_utc(epoch, int(post.get("minutesOffset", ordinal * 5)))
                    post_search = f"{post_id}\n{subject or ''}\n{author or ''}\n{plain_archive_text(body_html)}"

                    conn.execute(
                        """
                        INSERT INTO archive_posts(
                            source,board,thread,post,ordinal,fields,posted_at,subject,author,html,search_text,is_deleted
                        ) VALUES (?,?,?,?,?,63,?,?,?,?,?,0)
                        """,
                        (source, board, thread_id, post_id, ordinal, posted_at, subject, author, body_html, post_search),
                    )

                    # Extract intra-thread quotes (>>postId)
                    for q_pos, quoted_id in enumerate(re.findall(r"&gt;&gt;(\d+)", body_html or "")):
                        conn.execute(
                            """
                            INSERT INTO archive_quotes(
                                source,board,thread,post,position,target_source,target_board,
                                target_thread,target_post,label,url,is_external
                            ) VALUES (?,?,?,?,?,?,?,?,?,?,?,0)
                            """,
                            (
                                source,
                                board,
                                thread_id,
                                post_id,
                                q_pos,
                                source,
                                board,
                                thread_id,
                                quoted_id,
                                f">>{quoted_id}",
                                f"#p{quoted_id}",
                            ),
                        )

                    artwork_id = post.get("artworkId")
                    if not artwork_id:
                        continue
                    art = artworks_by_id[artwork_id]
                    file_name = art["fileName"]
                    dest_path = media_dir / file_name
                    dest_path.write_bytes(art["bytes"])
                    media_id = f"demo-{artwork_id}"
                    media_url = f"https://cdn.demo-board.invalid/{board}/{file_name}"
                    att_key = media_revision_key(
                        "att-v1:",
                        source,
                        board,
                        thread_id,
                        media_id,
                        "original",
                        media_url,
                        file_name,
                        art["length"],
                        art["md5"],
                        art["sha256"],
                        post_id=post_id,
                        position=0,
                    )
                    acq_key = media_revision_key(
                        "acq-v1:",
                        source,
                        board,
                        thread_id,
                        media_id,
                        "original",
                        media_url,
                        file_name,
                        art["length"],
                        art["md5"],
                        art["sha256"],
                    )
                    asset_id = media_asset_id(file_name, media_id, file_name, art["sha256"])

                    entry_obj = {
                        "MediaIdentifier": media_id,
                        "Variant": "original",
                        "SourceUrl": media_url,
                        "FileName": file_name,
                        "OriginalFileName": file_name,
                        "Length": art["length"],
                        "Md5": art["md5"],
                        "Sha256": art["sha256"],
                    }
                    manifest_entries[file_name] = entry_obj
                    manifest_assets[asset_id] = {"RequestedFileName": file_name, "Entry": entry_obj}
                    manifest_bindings[att_key] = {
                        "Reference": {
                            "Resource": {"Source": source, "Board": board, "Thread": thread_id},
                            "PostId": post_id,
                            "Position": 0,
                            "RevisionKey": att_key,
                        },
                        "AcquisitionRevisionKey": acq_key,
                        "AssetId": asset_id,
                        "Provider": {
                            "MediaId": media_id,
                            "Variant": "original",
                            "Url": media_url,
                            "OriginalFileName": file_name,
                            "ExpectedSize": art["length"],
                            "ExpectedMd5": art["md5"],
                            "ExpectedSha256": art["sha256"],
                        },
                        "Actual": {
                            "Length": art["length"],
                            "Md5": art["md5"],
                            "Sha256": art["sha256"],
                        },
                        "Acceptance": {
                            "Kind": 0,  # MediaAcceptanceKind.Strict
                            "SizeMismatch": False,
                            "Md5Mismatch": False,
                            "AcceptedAtUtc": posted_at,
                        },
                    }

                    conn.execute(
                        """
                        INSERT INTO archive_attachments(
                            source,board,thread,post,position,media_id,variant,url,original_name,
                            planned_path,expected_size,expected_md5,is_deleted,expected_sha1,
                            provider_size_hint_json,expected_sha256,attachment_revision_key
                        ) VALUES (?,?,?,?,0,?,'original',?,?,?,?,?,0,NULL,NULL,?,?)
                        """,
                        (
                            source,
                            board,
                            thread_id,
                            post_id,
                            media_id,
                            media_url,
                            file_name,
                            str(dest_path),
                            art["length"],
                            art["md5"],
                            art["sha256"],
                            att_key,
                        ),
                    )

                    for tag_name in post.get("mediaTags", []):
                        media_tag_rows.append(
                            {
                                "Tag": tag_ids[tag_name],
                                "Source": source,
                                "Board": board,
                                "Thread": thread_id,
                                "Post": post_id,
                                "Position": 0,
                                "RevisionKey": att_key,
                                "MediaId": media_id,
                                "Variant": "original",
                                "Role": "original",
                                "Sha256": art["sha256"],
                            }
                        )

                    fav_key = {
                        "Thread": {"Source": source, "Board": board, "Thread": thread_id},
                        "MediaIdentifier": media_id,
                        "Variant": "original",
                        "Sha256": art["sha256"],
                    }
                    if post.get("favorite"):
                        favorite_entries.append(
                            {
                                "Key": fav_key,
                                "Length": art["length"],
                                "OriginalFileName": file_name,
                            }
                        )
                    if post.get("rating") is not None:
                        rating_entries.append({"Key": fav_key, "Value": int(post["rating"])})
                    if post.get("label") is not None:
                        label_entries.append({"Key": fav_key, "Color": str(post["label"])})

                    if post.get("inTagQueue"):
                        q_state = str(post.get("queueState") or "Open")
                        tag_queue_items.append(
                            {
                                "Thread": {"Source": source, "Board": board, "Thread": thread_id},
                                "Directory": str(media_dir),
                                "AssetId": asset_id,
                                "Sha256": art["sha256"],
                                "Length": art["length"],
                                "MediaId": media_id,
                                "Variant": "original",
                                "PostId": post_id,
                                "Position": 0,
                                "ImportItem": None,
                                "BooruPost": None,
                                "Historical": False,
                                "LocalSlot": None,
                                "Name": file_name,
                                "Kind": "Image",
                                "State": q_state,
                                "AddedAtUtc": posted_at,
                                "DoneAtUtc": iso_utc(epoch, 50) if q_state == "Done" else None,
                                "GroupId": None,
                            }
                        )

                write_json(
                    media_dir / ".meowchan-manifest.json",
                    {
                        "Version": 3,
                        "Entries": manifest_entries,
                        "Assets": manifest_assets,
                        "AttachmentBindings": manifest_bindings,
                    },
                )
    finally:
        conn.close()

    # 4. Private tags, favorites, ratings, tagging queue
    write_json(
        output_dir / "private-tags.json",
        {
            "Version": 1,
            "Revision": 1,
            "Tags": [{"Id": t["id"], "Name": t["name"]} for t in spec["tags"]],
            "Threads": thread_tag_rows,
            "Media": media_tag_rows,
        },
    )
    write_json(
        output_dir / "media-favorites.json",
        {
            "Version": 1,
            "Entries": favorite_entries,
            "InstanceId": profile_id,
            "Revision": 1,
        },
    )
    write_json(
        output_dir / "media-ratings.json",
        {
            "Version": 1,
            "Entries": rating_entries,
            "Labels": label_entries,
        },
    )
    open_cursor = next((i for i, item in enumerate(tag_queue_items) if item["State"] == "Open"), 0)
    write_json(
        output_dir / "tag-queue.json",
        {
            "Version": 2,
            "Revision": 1,
            "Cursor": open_cursor,
            "Stamp": list(spec.get("stampTags", [])),
            "Groups": [],
            "Items": tag_queue_items,
        },
        compact=True,
    )

    # 5. Booru SFW demo content rules, catalog (v2), search tabs (v3), and local demo files
    booru_source = str(booru_spec["sourceId"])
    booru_origin = str(booru_spec["origin"]).rstrip("/")
    booru_media_dir = (downloads_root / "booru" / booru_source).resolve()
    booru_preview_dir = (booru_media_dir / "previews").resolve()
    booru_media_dir.mkdir(parents=True, exist_ok=True)
    booru_preview_dir.mkdir(parents=True, exist_ok=True)

    write_json(
        output_dir / "booru-content.json",
        {
            "schemaVersion": 1,
            "revision": 1,
            "settings": {
                "maximumRating": "general",
                "globalBlacklist": "",
                "sourceBlacklists": [],
            },
        },
    )

    booru_catalog_posts: list[dict] = []
    booru_tab_rows: list[dict] = []
    for p in booru_spec["posts"]:
        post_id = str(p["postId"])
        art = artworks_by_id[p["artworkId"]]
        orig_file = booru_media_dir / f"{post_id}-{art['fileName']}"
        prev_file = booru_preview_dir / f"{post_id}-preview.png"
        prev_file.write_bytes(art["thumb_bytes"])
        linked = bool(p.get("linkedLocal", False))
        local_asset_id = None
        local_path = None
        original_intent = "None"
        if linked:
            orig_file.write_bytes(art["bytes"])
            local_asset_id = media_asset_id(orig_file.name, f"{booru_source}:{post_id}", orig_file.name, art["sha256"])
            local_path = str(orig_file)
            original_intent = "Linked"

        orig_url = f"https://cdn.demo-booru.invalid/original/{post_id}.png"
        prev_url = f"https://cdn.demo-booru.invalid/preview/{post_id}.png"
        claim = {
            "sourceId": booru_source,
            "postId": post_id,
            "fields": "All",
            "postUrl": f"{booru_origin}/posts/{post_id}",
            "createdAtUtc": p["createdAtUtc"],
            "rating": p["rating"],
            "rawRating": p["rawRating"],
            "score": int(p["score"]),
            "favoriteCount": int(p["favoriteCount"]),
            "tags": [{"name": t["name"], "category": t["category"]} for t in p["tags"]],
            "media": [
                {
                    "role": "Preview",
                    "url": prev_url,
                    "extension": ".png",
                    "expectedSize": len(art["thumb_bytes"]),
                    "width": 240,
                    "height": max(1, int(round(240 * art["height"] / art["width"]))),
                    "expectedMd5": base64.b64encode(hashlib.md5(art["thumb_bytes"]).digest()).decode("ascii"),
                },
                {
                    "role": "Original",
                    "url": orig_url,
                    "extension": ".png",
                    "expectedSize": art["length"],
                    "width": art["width"],
                    "height": art["height"],
                    "expectedMd5": art["md5"],
                },
            ],
            "sourceClaim": p.get("sourceClaim"),
            "isDeleted": False,
            "isBanned": False,
        }
        watcher_id = p.get("watcherId")
        query = p.get("query") or "landscape"
        finding_kind = "Watcher" if watcher_id else "Search"
        finding_id = "|".join([booru_source, post_id, finding_kind, watcher_id or "", query])
        booru_catalog_posts.append(
            {
                "sourceId": booru_source,
                "postId": post_id,
                "post": claim,
                "firstSeenAtUtc": p["createdAtUtc"],
                "lastSeenAtUtc": iso_utc(epoch, 0),
                "localAssetId": local_asset_id,
                "localPath": local_path,
                "findings": [
                    {
                        "findingId": finding_id,
                        "kind": finding_kind,
                        "watcherId": watcher_id,
                        "query": query,
                        "foundAtUtc": p["createdAtUtc"],
                    }
                ],
                "originalIntent": original_intent,
            }
        )
        # Numeric enum values for BooruTabDocument cached rows (SDK DTO format)
        tag_cat_num = {"Unknown": 0, "General": 1, "Artist": 2, "Copyright": 3, "Character": 4, "Meta": 5}
        booru_tab_rows.append(
            {
                "post": {
                    "id": {"sourceId": booru_source, "postId": post_id},
                    "fields": 511,
                    "postUrl": f"{booru_origin}/posts/{post_id}",
                    "createdAt": p["createdAtUtc"],
                    "rating": 1,  # General
                    "rawRating": "g",
                    "score": int(p["score"]),
                    "favoriteCount": int(p["favoriteCount"]),
                    "tags": [{"name": t["name"], "category": tag_cat_num[t["category"]]} for t in p["tags"]],
                    "media": [
                        {
                            "role": 2,  # Preview
                            "url": prev_url,
                            "extension": ".png",
                            "expectedSize": len(art["thumb_bytes"]),
                            "width": 240,
                            "height": max(1, int(round(240 * art["height"] / art["width"]))),
                            "expectedMd5": None,
                        },
                        {
                            "role": 0,  # Original
                            "url": orig_url,
                            "extension": ".png",
                            "expectedSize": art["length"],
                            "width": art["width"],
                            "height": art["height"],
                            "expectedMd5": art["md5"],
                        },
                    ],
                    "sourceClaim": p.get("sourceClaim"),
                    "isDeleted": False,
                    "isBanned": False,
                },
                "preview": None,
            }
        )

    booru_watchers = []
    for w in booru_spec["watchers"]:
        known_sorted = sorted(w["knownPostIds"], key=lambda x: (int(x), x))
        booru_watchers.append(
            {
                "watcherId": w["watcherId"],
                "sourceId": w["sourceId"],
                "query": w["query"],
                "state": w["state"],
                "createdAtUtc": w["createdAtUtc"],
                "lastCheckedAtUtc": w["lastCheckedAtUtc"],
                "cooldownUntilUtc": None,
                "errorCode": None,
                "highWaterMark": w["highWaterMark"],
                "nextPage": int(w["nextPage"]),
                "baselineEstablished": bool(w["baselineEstablished"]),
                "knownPostIds": known_sorted,
            }
        )

    write_json(
        output_dir / "booru-catalog.json",
        {
            "schemaVersion": 2,
            "posts": booru_catalog_posts,
            "watchers": booru_watchers,
        },
    )
    write_json(
        output_dir / "booru-search-tabs.json",
        {
            "version": 3,
            "state": {
                "activeIndex": 0,
                "startDraft": None,
                "tabs": [
                    {
                        "sourceId": booru_source,
                        "instanceId": "default",
                        "mode": 0,
                        "query": "landscape mountain_range",
                        "postId": None,
                        "page": 1,
                        "isEnd": True,
                        "empty": False,
                        "rows": booru_tab_rows,
                        "maximumPage": 5,
                        "postsPerPage": 20,
                    }
                ],
            },
        },
    )

    # 6. ProfileManifest (profile.json) marking profile ready for MeowChan 1.2.0 in-place open
    write_json(
        output_dir / "profile.json",
        {
            "version": 1,
            "profileId": profile_id,
            "generation": profile_generation,
            "state": "ready",
            "parts": {
                "settings.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
                "profile-identity.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
                "archive.db": {"version": ARCHIVE_SCHEMA_VERSION, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
                "private-tags.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
                "tag-queue.json": {"version": 2, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"},
                "booru-content.json": {"version": 1, "minimumReader": "1.2.0", "minimumWriter": "1.2.0"},
                "booru-catalog.json": {"version": 2, "minimumReader": "1.2.0", "minimumWriter": "1.2.0"},
                "booru-search-tabs.json": {"version": 3, "minimumReader": "1.2.0", "minimumWriter": "1.2.0"},
            },
            "externalMediaRoots": [],
        },
    )

    # 7. Write fixture provenance manifest
    files_index = []
    for path in sorted(output_dir.rglob("*")):
        if path.is_file() and path.name != "demo-profile-manifest.json":
            rel = path.relative_to(output_dir).as_posix()
            raw = path.read_bytes()
            files_index.append(
                {
                    "path": rel,
                    "bytes": len(raw),
                    "sha256": hashlib.sha256(raw).hexdigest(),
                }
            )
    manifest = {
        "schemaVersion": 1,
        "privacy": spec["privacy"],
        "license": spec["license"],
        "pillowUsed": Image is not None,
        "window": {"width": window_width, "height": window_height},
        "language": language,
        "theme": theme,
        "workView": work_view,
        "counts": {
            "artworks": len(artworks_by_id),
            "threads": len(spec["threads"]),
            "posts": sum(len(t["posts"]) for t in spec["threads"]),
            "privateTags": len(spec["tags"]),
            "favorites": len(favorite_entries),
            "ratings": len(rating_entries),
            "tagQueueItems": len(tag_queue_items),
            "booruPosts": len(booru_catalog_posts),
            "booruWatchers": len(booru_watchers),
            "files": len(files_index),
        },
        "files": files_index,
    }
    write_json(output_dir / "demo-profile-manifest.json", manifest)
    return manifest


def verify_demo_profile(profile_dir: Path) -> None:
    if not profile_dir.is_dir():
        raise FileNotFoundError(f"Demo profile directory does not exist: {profile_dir}")
    required = [
        "profile.json",
        "profile-identity.json",
        "settings.json",
        "archive.db",
        "private-tags.json",
        "media-favorites.json",
        "media-ratings.json",
        "tag-queue.json",
        "booru-content.json",
        "booru-catalog.json",
        "booru-search-tabs.json",
        "demo-profile-manifest.json",
    ]
    for name in required:
        if not (profile_dir / name).is_file():
            raise ValueError(f"Missing required demo profile file: {name}")

    # Verify profile.json <-> profile-identity.json consistency
    p_manifest = json.loads((profile_dir / "profile.json").read_text(encoding="utf-8"))
    p_identity = json.loads((profile_dir / "profile-identity.json").read_text(encoding="utf-8"))
    if p_manifest["state"] != "ready" or p_manifest["profileId"] != p_identity["id"]:
        raise ValueError("profile.json state/profileId disagrees with profile-identity.json")

    # Verify Booru SFW ceiling and ratings
    b_content = json.loads((profile_dir / "booru-content.json").read_text(encoding="utf-8"))
    if b_content["settings"]["maximumRating"] != "general":
        raise ValueError("booru-content.json must restrict maximumRating to 'general'")
    b_catalog = json.loads((profile_dir / "booru-catalog.json").read_text(encoding="utf-8"))
    if b_catalog["schemaVersion"] != 2 or not b_catalog["posts"] or not b_catalog["watchers"]:
        raise ValueError("booru-catalog.json missing expected v2 posts/watchers")
    for rec in b_catalog["posts"]:
        if rec["post"]["rating"] != "General":
            raise ValueError(f"Non-General Booru post found: {rec['postId']}")

    # Verify SQLite schema, FTS5 trigram search, and integrity
    conn = sqlite3.connect(str(profile_dir / "archive.db"))
    try:
        app_id = conn.execute("PRAGMA application_id").fetchone()[0]
        user_ver = conn.execute("PRAGMA user_version").fetchone()[0]
        j_mode = conn.execute("PRAGMA journal_mode").fetchone()[0]
        if app_id != ARCHIVE_APPLICATION_ID or user_ver != ARCHIVE_SCHEMA_VERSION or j_mode.lower() != "delete":
            raise ValueError(f"Unexpected archive.db pragmas: app_id={app_id:#x}, user_version={user_ver}, journal={j_mode}")
        if conn.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
            raise ValueError("archive.db failed SQLite integrity_check")
        threads = conn.execute("SELECT COUNT(*) FROM archive_threads").fetchone()[0]
        posts = conn.execute("SELECT COUNT(*) FROM archive_posts").fetchone()[0]
        atts = conn.execute("SELECT COUNT(*) FROM archive_attachments").fetchone()[0]
        fts_hits = conn.execute(
            "SELECT COUNT(*) FROM archive_thread_search WHERE archive_thread_search MATCH 'landscape'"
        ).fetchone()[0]
        if threads < 3 or posts < 5 or atts < 5 or fts_hits < 1:
            raise ValueError(f"Unexpected archive.db counts: threads={threads}, posts={posts}, atts={atts}, fts={fts_hits}")
    finally:
        conn.close()

    # Verify every PNG file header & manifest SHA-256 + SFW/offline text guard
    manifest = json.loads((profile_dir / "demo-profile-manifest.json").read_text(encoding="utf-8"))
    png_count = 0
    for item in manifest["files"]:
        fp = profile_dir / item["path"]
        raw = fp.read_bytes()
        if hashlib.sha256(raw).hexdigest() != item["sha256"]:
            raise ValueError(f"SHA-256 mismatch for {item['path']}")
        if fp.suffix.lower() == ".png":
            if len(raw) < 24 or raw[:8] != b"\x89PNG\r\n\x1a\n" or raw[12:16] != b"IHDR":
                raise ValueError(f"Invalid PNG header: {item['path']}")
            png_count += 1
        elif fp.suffix.lower() == ".json":
            txt = raw.decode("utf-8")
            if NSFW_BLOCKLIST_RE.search(txt):
                raise ValueError(f"SFW guard hit in {item['path']}")
            for url in re.findall(r"https?://[^\s\"'<>]+", txt):
                host = url.split("://", 1)[1].split("/", 1)[0].lower()
                if not host.endswith(".invalid"):
                    raise ValueError(f"Non-.invalid URL in {item['path']}: {url}")
    if png_count < 8:
        raise ValueError(f"Expected at least 8 generated PNGs, found {png_count}")


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, help="Fresh target directory for the generated demo profile.")
    parser.add_argument("--verify", type=Path, help="Verify an already-generated demo profile directory.")
    parser.add_argument("--spec", type=Path, default=DEFAULT_SPEC, help="Path to demo-spec.json.")
    parser.add_argument("--booru-spec", type=Path, default=DEFAULT_BOORU_SPEC, help="Path to booru-demo-posts.json.")
    parser.add_argument("--language", default="en", choices=("en", "de"), help="Initial UI language in settings.json.")
    parser.add_argument("--theme", default="Light", choices=("Light", "Dark"), help="Initial UI theme in settings.json.")
    parser.add_argument(
        "--work-view", default="Simple", choices=("Barebones", "Simple", "Advanced"), help="Initial workspace view."
    )
    parser.add_argument("--width", type=int, default=1600, help="Initial window width in DIP (default: 1600).")
    parser.add_argument("--height", type=int, default=1000, help="Initial window height in DIP (default: 1000).")
    args = parser.parse_args(argv)
    if not args.output and not args.verify:
        parser.error("Specify --output <fresh-dir> and/or --verify <dir>.")
    return args


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    if args.output:
        manifest = generate_demo_profile(
            args.output,
            args.spec,
            args.booru_spec,
            language=args.language,
            theme=args.theme,
            work_view=args.work_view,
            window_width=args.width,
            window_height=args.height,
        )
        verify_demo_profile(args.output)
        print(json.dumps(manifest["counts"], ensure_ascii=False))
    elif args.verify:
        verify_demo_profile(args.verify)
        print("OK")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
