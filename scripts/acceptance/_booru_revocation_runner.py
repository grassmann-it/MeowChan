#!/usr/bin/env python3
"""Acceptance runner for 'Booru-Widerruf' (tightening Booru rating ceiling -> immediate lock of Media/Tabs/Previews/Export).

Invoked by scripts/acceptance/booru-revocation.sh.
Drives the real built MeowChan 1.2.0 stand inside private silent Xvfb with isolated test profiles.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import _helpers as h


DEFAULT_PROFILE_ID = "6878a071-90bf-46fb-b93d-683464d75727"
STRICT_PROFILE_ID = "89a4d2c1-7b30-4f88-a114-2c6e910f5531"
OBSERVED_UTC = "2026-12-05T09:00:00Z"


def _write_booru_content(
    profile: Path,
    *,
    revision: int,
    active_profile_id: str,
    strict_blacklist: str = "",
) -> Path:
    doc = {
        "schemaVersion": 2,
        "revision": revision,
        "activeProfileId": active_profile_id,
        "profiles": [
            {
                "id": DEFAULT_PROFILE_ID,
                "name": None,
                "settings": {
                    "maximumRating": "explicit",
                    "globalBlacklist": "",
                    "sourceBlacklists": [],
                    "sensitivePreviewTreatment": "show",
                },
            },
            {
                "id": STRICT_PROFILE_ID,
                "name": "General only",
                "settings": {
                    "maximumRating": "general",
                    "globalBlacklist": strict_blacklist,
                    "sourceBlacklists": [],
                    "sensitivePreviewTreatment": "hide",
                },
            },
        ],
    }
    path = profile / "booru-content.json"
    path.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return path


def _make_tab_row(post_id: str, rating_int: int, raw_rating: str, tag: str, preview_png: bytes) -> dict[str, object]:
    return {
        "post": {
            "id": {"sourceId": "danbooru", "postId": post_id},
            "fields": 511,
            "postUrl": f"https://danbooru.donmai.us/posts/{post_id}",
            "createdAt": "2026-12-01T08:00:00+00:00",
            "rating": rating_int,
            "rawRating": raw_rating,
            "score": 15,
            "favoriteCount": 4,
            "tags": [
                {"name": "cat_ears", "category": 1},
                {"name": tag, "category": 1},
            ],
            "media": [
                {
                    "role": 2,
                    "url": f"https://cdn.donmai.us/180x180/{post_id}.png",
                    "extension": ".png",
                    "expectedSize": len(preview_png),
                    "width": 60,
                    "height": 40,
                    "expectedMd5": None,
                },
                {
                    "role": 0,
                    "url": f"https://cdn.donmai.us/original/{post_id}.png",
                    "extension": ".png",
                    "expectedSize": len(preview_png),
                    "width": 240,
                    "height": 180,
                    "expectedMd5": None,
                },
            ],
            "sourceClaim": None,
            "isDeleted": False,
            "isBanned": False,
        },
        "preview": base64.b64encode(preview_png).decode("ascii"),
    }


def _write_booru_search_tabs(profile: Path, previews: dict[str, bytes]) -> Path:
    """Write a Version-3 booru-search-tabs.json with embedded preview bytes for g/s/e posts."""
    doc = {
        "version": 3,
        "state": {
            "activeIndex": 0,
            "tabs": [
                {
                    "sourceId": "danbooru",
                    "instanceId": "default",
                    "postId": None,
                    "query": "cat_ears",
                    "page": 1,
                    "mode": 0,
                    "isEnd": True,
                    "empty": False,
                    "rows": [
                        _make_tab_row("123", 1, "g", "blue_sky", previews["123"]),
                        _make_tab_row("124", 2, "s", "evening_light", previews["124"]),
                        _make_tab_row("125", 4, "e", "explicit_fixture", previews["125"]),
                    ],
                    "maximumPage": 5,
                    "postsPerPage": 20,
                },
                {
                    "sourceId": "danbooru",
                    "instanceId": "default",
                    "postId": "125",
                    "query": None,
                    "page": 1,
                    "mode": 1,
                    "isEnd": True,
                    "empty": False,
                    "rows": [
                        _make_tab_row("125", 4, "e", "explicit_fixture", previews["125"]),
                    ],
                    "maximumPage": 5,
                    "postsPerPage": 20,
                },
            ],
        },
    }
    path = profile / "booru-search-tabs.json"
    path.write_text(json.dumps(doc, separators=(",", ":"), ensure_ascii=False), encoding="utf-8")
    return path


def _write_booru_catalog(profile: Path, posts_meta: dict[str, dict[str, object]], downloads_root: Path) -> Path:
    """Write Schema-2 booru-catalog.json linking 123(g), 124(s), 125(e) plus pending 126(e)."""
    norm_root = os.path.realpath(str(downloads_root)).rstrip("/") or "/"

    def post_entry(pid: str, rating_name: str, raw_rating: str, extra_tag: str,
                   meta: dict[str, object] | None, intent: str) -> dict[str, object]:
        record: dict[str, object] = {
            "sourceId": "danbooru",
            "postId": pid,
            "post": {
                "sourceId": "danbooru",
                "postId": pid,
                "fields": "CreatedAt, Rating, Score, FavoriteCount, Tags, Media",
                "postUrl": f"https://danbooru.donmai.us/posts/{pid}",
                "createdAtUtc": "2026-12-01T08:00:00Z",
                "rating": rating_name,
                "rawRating": raw_rating,
                "score": 15,
                "favoriteCount": 4,
                "tags": [
                    {"name": "cat_ears", "category": "General"},
                    {"name": extra_tag, "category": "General"},
                ],
                "media": [
                    {
                        "role": "Original",
                        "url": f"https://cdn.donmai.us/original/{pid}.png",
                        "extension": ".png",
                        "expectedSize": int(meta["length"]) if meta else 2048,
                        "width": 240,
                        "height": 180,
                        "expectedMd5": str(meta["md5"]) if meta else None,
                    }
                ],
                "sourceClaim": None,
                "isDeleted": False,
                "isBanned": False,
            },
            "firstSeenAtUtc": OBSERVED_UTC,
            "lastSeenAtUtc": OBSERVED_UTC,
            "localAssetId": str(meta["asset_id"]) if meta else None,
            "localPath": str(meta["media_path"]) if meta else None,
            "findings": [
                {
                    "findingId": f"danbooru|{pid}|Search||cat_ears",
                    "kind": "Search",
                    "watcherId": None,
                    "query": "cat_ears",
                    "foundAtUtc": OBSERVED_UTC,
                }
            ],
            "originalIntent": intent,
        }
        if intent == "Requested":
            record["originalOutputRoot"] = norm_root
        return record

    doc = {
        "schemaVersion": 2,
        "posts": [
            post_entry("123", "General", "g", "blue_sky", posts_meta["123"], "Linked"),
            post_entry("124", "Sensitive", "s", "evening_light", posts_meta["124"], "Linked"),
            post_entry("125", "Explicit", "e", "explicit_fixture", posts_meta["125"], "Linked"),
            post_entry("126", "Explicit", "e", "pending_explicit", None, "Requested"),
        ],
        "watchers": [],
    }
    path = profile / "booru-catalog.json"
    path.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return path


def _write_media_favorites(profile: Path, posts_meta: dict[str, dict[str, object]]) -> Path:
    entries = []
    for pid in ("123", "125"):
        m = posts_meta[pid]
        entries.append(
            {
                "Key": {
                    "Thread": {"Source": "danbooru", "Board": "posts", "Thread": pid},
                    "MediaIdentifier": f"booru-danbooru-{pid}",
                    "Variant": "original",
                    "Sha256": str(m["sha256"]).lower(),
                },
                "Length": int(m["length"]),
                "OriginalFileName": f"{pid}.png",
            }
        )
    doc = {
        "Version": 2,
        "Entries": entries,
        "InstanceId": str(uuid.uuid4()),
        "Revision": 1,
    }
    path = profile / "media-favorites.json"
    path.write_text(json.dumps(doc, separators=(",", ":"), ensure_ascii=False), encoding="utf-8")
    return path


def _run_app(
    app_bin: str,
    profile: Path,
    log_path: Path,
    *,
    timeout_s: float,
    dwell_s: float = 5.0,
    actions: list[str] | None = None,
    screenshot_dir: Path | None = None,
) -> dict[str, object]:
    cmd = [
        sys.executable,
        str(Path(__file__).resolve().parent / "_helpers.py"),
        "drive-app",
        "--app-bin",
        app_bin,
        "--profile",
        str(profile),
        "--wait-ready",
        str(min(45.0, max(20.0, timeout_s - 20.0))),
        "--dwell",
        str(dwell_s),
        "--app-arg=--accept-bundled-plugins",
    ]
    if screenshot_dir is not None:
        cmd.extend(["--screenshot-dir", str(screenshot_dir)])
    for act in actions or []:
        cmd.extend(["--action", act])
    return h.run_in_private_xvfb(cmd, timeout_s=timeout_s, log_path=log_path, profile=profile)


def _inspect_tabs(tabs_path: Path) -> dict[str, dict[str, object]]:
    doc = json.loads(tabs_path.read_text(encoding="utf-8"))
    summary: dict[str, dict[str, object]] = {}
    for idx, tab in enumerate(doc.get("state", {}).get("tabs", [])):
        if not isinstance(tab, dict):
            continue
        for row in tab.get("rows") or []:
            post = row.get("post") or {}
            pid = (post.get("id") or {}).get("postId", "?")
            key = f"tab{idx}:{pid}"
            summary[key] = {
                "fields": post.get("fields"),
                "hasPreview": row.get("preview") is not None,
                "hasTags": bool(post.get("tags")),
                "hasMedia": bool(post.get("media")),
            }
    return summary


def run_acceptance(args: argparse.Namespace) -> int:
    stand_info = h.resolve_stand(args.app_bin)
    app_bin = str(stand_info["app_bin"])
    output_dir = Path(args.output).resolve()
    h.assert_safe_path(output_dir)
    logs_dir = output_dir / "logs"
    shots_dir = output_dir / "screenshots"
    logs_dir.mkdir(parents=True, exist_ok=True)
    shots_dir.mkdir(parents=True, exist_ok=True)

    checks: list[dict[str, object]] = []
    artifacts: list[str] = []
    notes: list[str] = []

    def record(cid: str, name: str, ok: bool, detail: str, *, skip: bool = False) -> None:
        status = "SKIP" if skip else ("PASS" if ok else "FAIL")
        checks.append({"id": cid, "name": name, "status": status, "detail": detail})
        print(f"[{status}] {cid}: {name} — {detail}", flush=True)

    work_dir = Path(tempfile.mkdtemp(prefix="mc120-br-", dir="/tmp"))
    work_dir.chmod(0o700)

    try:
        profile = work_dir / "profile"
        downloads = work_dir / "downloads"
        export_out = work_dir / "export-out"
        downloads.mkdir(parents=True, exist_ok=True)
        export_out.mkdir(parents=True, exist_ok=True)

        # Bootstrap a ready 1.2.0 profile (writes profile.json, archive.db, bundled Danbooru plugin state)
        h.write_settings_json(
            profile,
            downloads,
            Language="en",
            Theme="Dark",
            WorkspaceMode="Advanced",
            ShowBooruTools=True,
            RestoreBooruSearchTabs=True,
            DownloadsPaused=True,
            LastExportDirectory=str(export_out),
        )
        h.write_ready_profile_manifest(profile, downloads)
        r_boot = _run_app(app_bin, profile, logs_dir / "00-bootstrap.log", timeout_s=args.timeout, dwell_s=4.5)
        artifacts.append(str(logs_dir / "00-bootstrap.log"))

        # Seed distinct, unmistakable PNG originals + v4 manifests for danbooru:123(g), 124(s), 125(e) + 4chan/g/900
        png_123 = h.make_solid_png(240, 180, (55, 130, 215))   # SteelBlue (General)
        png_124 = h.make_solid_png(240, 180, (215, 65, 75))    # Crimson (Sensitive)
        png_125 = h.make_solid_png(240, 180, (235, 185, 40))   # Gold (Explicit)
        png_chan = h.make_solid_png(240, 180, (55, 175, 105))  # SeaGreen (Non-Booru Chan control)

        prev_123 = h.make_solid_png(60, 40, (55, 130, 215))
        prev_124 = h.make_solid_png(60, 40, (215, 65, 75))
        prev_125 = h.make_solid_png(60, 40, (235, 185, 40))

        posts_meta = {
            "123": h.write_v4_media_entry(downloads / "danbooru" / "123", "123.png", "booru-danbooru-123",
                                          "https://cdn.donmai.us/original/123.png", png_123, "123.png"),
            "124": h.write_v4_media_entry(downloads / "danbooru" / "124", "124.png", "booru-danbooru-124",
                                          "https://cdn.donmai.us/original/124.png", png_124, "124.png"),
            "125": h.write_v4_media_entry(downloads / "danbooru" / "125", "125.png", "booru-danbooru-125",
                                          "https://cdn.donmai.us/original/125.png", png_125, "125.png"),
        }
        chan_dir = downloads / "4chan" / "g" / "900"
        chan_meta = h.write_v4_media_entry(chan_dir, "chan.png", "900001", "https://i.4cdn.org/g/chan.png", png_chan, "chan.png")
        h.seed_archive_thread_in_db(
            profile / "archive.db",
            source="4chan",
            board="g",
            thread="900",
            url="https://boards.4chan.org/g/thread/900",
            title="Non-Booru Control Thread",
            media_directory=str(chan_dir),
            media_id="900001",
            media_url="https://i.4cdn.org/g/chan.png",
            planned_path=str(chan_meta["media_path"]),
            original_name="chan.png",
            expected_size=int(chan_meta["length"]),
            expected_md5=str(chan_meta["md5"]),
            width=240,
            height=180,
        )
        _write_booru_catalog(profile, posts_meta, downloads)
        tabs_path = _write_booru_search_tabs(profile, {"123": prev_123, "124": prev_124, "125": prev_125})
        _write_media_favorites(profile, posts_meta)
        _write_booru_content(profile, revision=1, active_profile_id=DEFAULT_PROFILE_ID)

        # ------------------------------------------------------------------
        # Phase 1: Baseline under maximumRating="explicit" / preview="show"
        # ------------------------------------------------------------------
        r_exp = _run_app(
            app_bin,
            profile,
            logs_dir / "01-baseline-explicit.log",
            timeout_s=args.timeout,
            dwell_s=5.0,
            actions=[
                "key:ctrl+shift+b",
                "sleep:2.5",
                "shot:01-booru-explicit.png",
                "key:ctrl+shift+e",
                "sleep:3.5",
                "shot:02-media-explicit.png",
            ],
            screenshot_dir=shots_dir,
        )
        artifacts.extend([
            str(logs_dir / "01-baseline-explicit.log"),
            str(shots_dir / "01-booru-explicit.png"),
            str(shots_dir / "02-media-explicit.png"),
        ])

        tabs_exp = _inspect_tabs(tabs_path)
        exp_tabs_intact = (
            all(tabs_exp.get(k, {}).get("fields", 0) != 0 and tabs_exp.get(k, {}).get("hasPreview") is True
                for k in ("tab0:123", "tab0:124", "tab0:125", "tab1:125"))
        )
        br01_ok = r_boot["returncode"] == 0 and r_exp["returncode"] == 0 and r_exp["cleanup_proven"] and exp_tabs_intact
        record(
            "BR-01",
            "Phase 1: Baseline unter maximumRating='explicit' behält alle Tab-Zeilen & eingebetteten Vorschauen (g/s/e)",
            br01_ok,
            f"bootRc={r_boot['returncode']}, rc={r_exp['returncode']}, tabs={tabs_exp}",
        )

        shot_booru_exp = shots_dir / "01-booru-explicit.png"
        shot_media_exp = shots_dir / "02-media-explicit.png"
        idx_exp = h.read_media_index_cache(profile)
        idx_exp_ids = sorted({
            str(e.get("BooruPostId"))
            for e in (idx_exp or {}).get("Entries", [])
            if e.get("BooruPostId") is not None
        }) if idx_exp else []
        br02_ok = (
            shot_booru_exp.is_file() and shot_booru_exp.stat().st_size > 0
            and shot_media_exp.is_file() and shot_media_exp.stat().st_size > 0
        )
        record(
            "BR-02",
            "Phase 1: Baseline-Ansichten Booru & Medien im privaten Xvfb erfasst",
            br02_ok,
            f"booruShot={shot_booru_exp.stat().st_size if shot_booru_exp.is_file() else 0}B, "
            f"mediaShot={shot_media_exp.stat().st_size if shot_media_exp.is_file() else 0}B, indexedBooru={idx_exp_ids}",
        )

        # ------------------------------------------------------------------
        # Phase 2: Tighten ceiling explicit -> general (and preview -> hide)
        # ------------------------------------------------------------------
        _write_booru_content(profile, revision=2, active_profile_id=STRICT_PROFILE_ID, strict_blacklist="")

        r_gen = _run_app(
            app_bin,
            profile,
            logs_dir / "02-tightened-general.log",
            timeout_s=args.timeout,
            dwell_s=5.0,
            actions=[
                "key:ctrl+shift+b",
                "sleep:2.5",
                "shot:03-booru-general.png",
                "key:ctrl+shift+e",
                "sleep:3.5",
                "shot:04-media-general.png",
            ],
            screenshot_dir=shots_dir,
        )
        artifacts.extend([
            str(logs_dir / "02-tightened-general.log"),
            str(shots_dir / "03-booru-general.png"),
            str(shots_dir / "04-media-general.png"),
        ])

        # BR-03: Tabs & embedded previews IMMEDIATELY redacted on disk by TryRedactSavedTabsAdmitted!
        tabs_gen = _inspect_tabs(tabs_path)
        t0_123_kept = tabs_gen.get("tab0:123", {}).get("fields", 0) != 0 and tabs_gen.get("tab0:123", {}).get("hasPreview") is True
        blocked_redacted = all(
            tabs_gen.get(k, {}).get("fields") == 0
            and tabs_gen.get(k, {}).get("hasPreview") is False
            and tabs_gen.get(k, {}).get("hasTags") is False
            and tabs_gen.get(k, {}).get("hasMedia") is False
            for k in ("tab0:124", "tab0:125", "tab1:125")
        )
        br03_ok = r_gen["returncode"] == 0 and r_gen["cleanup_proven"] and t0_123_kept and blocked_redacted
        record(
            "BR-03",
            "Phase 2 (Tabs & Tab-Vorschauen): Sensitive (124) & Explicit (125) sofort redigiert (fields=0, preview=null), General (123) bleibt",
            br03_ok,
            f"rc={r_gen['returncode']}, general123Kept={t0_123_kept}, blockedRedacted={blocked_redacted}, tabs={tabs_gen}",
        )

        # BR-04: Visual verification of Booru & Media views (explicit vs general) + non-destructive local originals + blocked pending 126
        shot_booru_gen = shots_dir / "03-booru-general.png"
        shot_media_gen = shots_dir / "04-media-general.png"
        booru_visual_changed = (
            shot_booru_exp.is_file() and shot_booru_gen.is_file()
            and h.sha256_file(shot_booru_exp) != h.sha256_file(shot_booru_gen)
        )
        media_visual_changed = (
            shot_media_exp.is_file() and shot_media_gen.is_file()
            and h.sha256_file(shot_media_exp) != h.sha256_file(shot_media_gen)
        )
        originals_preserved = all(
            Path(posts_meta[pid]["media_path"]).is_file()
            and h.sha256_file(Path(posts_meta[pid]["media_path"])) == posts_meta[pid]["sha256"]
            for pid in ("123", "124", "125")
        )
        pending_126_dir = downloads / "danbooru" / "126"
        pending_126_blocked = not pending_126_dir.exists() or not any(pending_126_dir.iterdir())
        catalog_after = json.loads((profile / "booru-catalog.json").read_text(encoding="utf-8"))
        post_126 = next((p for p in catalog_after.get("posts", []) if p.get("postId") == "126"), None)
        post_126_unlinked = post_126 is not None and post_126.get("localAssetId") is None and post_126.get("localPath") is None

        br04_ok = booru_visual_changed and media_visual_changed and originals_preserved and pending_126_blocked and post_126_unlinked
        record(
            "BR-04",
            "Phase 2 (Medien & Vorschauen): Sichtbare Sperre in Booru- & Medienansicht, Originale erhalten, Pending-Explicit (126) blockiert",
            br04_ok,
            f"booruChanged={booru_visual_changed}, mediaChanged={media_visual_changed}, "
            f"originalsPreserved={originals_preserved}, pending126Blocked={pending_126_blocked and post_126_unlinked}",
        )

        # ------------------------------------------------------------------
        # Phase 3: Further tightening via globalBlacklist="cat_ears" -> even General 123 redacted everywhere + Export dir empty
        # ------------------------------------------------------------------
        _write_booru_content(profile, revision=3, active_profile_id=STRICT_PROFILE_ID, strict_blacklist="cat_ears")
        r_blk = _run_app(
            app_bin,
            profile,
            logs_dir / "03-tightened-blacklist.log",
            timeout_s=args.timeout,
            dwell_s=4.5,
            actions=[
                "key:ctrl+shift+b",
                "sleep:2.0",
                "shot:05-booru-blacklisted.png",
                "key:ctrl+shift+e",
                "sleep:2.5",
                "shot:06-media-blacklisted.png",
            ],
            screenshot_dir=shots_dir,
        )
        artifacts.extend([
            str(logs_dir / "03-tightened-blacklist.log"),
            str(shots_dir / "05-booru-blacklisted.png"),
            str(shots_dir / "06-media-blacklisted.png"),
        ])
        tabs_blk = _inspect_tabs(tabs_path)
        all_rows_redacted = bool(tabs_blk) and all(
            row.get("fields") == 0 and row.get("hasPreview") is False and row.get("hasTags") is False and row.get("hasMedia") is False
            for row in tabs_blk.values()
        )
        exported_files = sorted(str(p) for p in export_out.rglob("*") if p.is_file())
        br05_ok = r_blk["returncode"] == 0 and r_blk["cleanup_proven"] and all_rows_redacted and len(exported_files) == 0
        record(
            "BR-05",
            "Phase 3 (Vollständiger Widerruf & Export-Grenze): Blacklist 'cat_ears' redigiert auch Post 123 (0 Vorschauen, 0 gesperrte Exporte)",
            br05_ok,
            f"rc={r_blk['returncode']}, allRowsRedacted={all_rows_redacted}, exportedBlockedFiles={len(exported_files)}, tabs={tabs_blk}",
        )

        # ------------------------------------------------------------------
        # Optional Phase 4: Live mid-session revocation of Comparison/Previews & Export via already-built DesktopSmoke
        # ------------------------------------------------------------------
        if args.smoke_assembly:
            smoke_runner = h.REPO_ROOT / "scripts" / "run-desktop-smoke.py"
            smoke_out = output_dir / "desktop-smoke-booru"
            env_cmp = dict(os.environ)
            env_cmp["MEOWCHAN_MEDIA_COMPARISON_CONTENT_ONLY"] = "1"
            p_cmp = subprocess.run(
                [sys.executable, str(smoke_runner), "--assembly", args.smoke_assembly, "--mode", "normal",
                 "--timeout", "180", "--output", str(smoke_out / "media-comparison-content")],
                env=env_cmp,
                capture_output=True,
                text=True,
                check=False,
            )
            env_bm = dict(os.environ)
            env_bm["MEOWCHAN_BOORU_MEDIA_ONLY"] = "1"
            p_bm = subprocess.run(
                [sys.executable, str(smoke_runner), "--assembly", args.smoke_assembly, "--mode", "normal",
                 "--timeout", "240", "--output", str(smoke_out / "booru-media")],
                env=env_bm,
                capture_output=True,
                text=True,
                check=False,
            )
            artifacts.append(str(smoke_out))
            record(
                "BR-06",
                "Optional Phase 4 (Live-Widerruf Medien/Vorschau/Export im laufenden Prozess via DesktopSmoke)",
                p_cmp.returncode == 0 and p_bm.returncode == 0,
                f"media-comparison-content rc={p_cmp.returncode} (schließt offenen Vergleich & Kontaktbogen-Export sofort, 0 Export-Bytes), "
                f"booru-media rc={p_bm.returncode}",
            )
        else:
            record(
                "BR-06",
                "Optional Phase 4 (Live-Widerruf Medien/Vorschau/Export im laufenden Prozess via DesktopSmoke)",
                True,
                "Keine bereits gebaute MeowChan.DesktopSmoke.dll übergeben/gefunden (Standalone-Paket-Modus; kein dotnet build).",
                skip=True,
            )
    finally:
        if not args.keep_work:
            shutil.rmtree(work_dir, ignore_errors=True)
        else:
            notes.append(f"Arbeitsverzeichnis behalten (--keep-work): {work_dir}")

    _, md_path, overall = h.write_protocol(
        output_dir,
        suite_id="booru-revocation",
        title="Abnahme Booru-Widerruf (Rating-Verschärfung sperrt Medien, Tabs, Vorschauen & Export sofort)",
        stand_info=stand_info,
        checks=checks,
        artifacts=artifacts,
        notes=notes,
    )
    print(f"\nPrüfprotokoll geschrieben: {md_path}", flush=True)
    return 0 if overall else 1


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--app-bin", required=True)
    ap.add_argument("--output", required=True)
    ap.add_argument("--smoke-assembly")
    ap.add_argument("--timeout", type=float, default=120.0)
    ap.add_argument("--keep-work", action="store_true")
    return run_acceptance(ap.parse_args(argv))


if __name__ == "__main__":
    raise SystemExit(main())
