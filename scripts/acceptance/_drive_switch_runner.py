#!/usr/bin/env python3
"""Acceptance runner for 'Laufwerkswechsel' (drive switch, relocation, recovery after interruption).

Invoked by scripts/acceptance/drive-switch.sh (typically inside `unshare -r -m`).
Drives the real built MeowChan executable inside private silent Xvfb with isolated test profiles.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import _helpers as h


THREAD_URL = "https://boards.4chan.org/g/thread/123"
THREAD_SOURCE = "4chan"
THREAD_BOARD = "g"
THREAD_ID = "123"
MEDIA_FILE = "1700000000001.png"
MEDIA_ID = "1700000000001"
MEDIA_URL = "https://i.4cdn.org/g/1700000000001.png"
STAGE_ID_COPYING = "4e77e66b-3b31-4287-9cb6-62fd1f8bc901"
STAGE_ID_SWITCHING = "7f11c820-9a14-4d62-8c43-90e8b3a2c115"
JOURNAL_FILE = ".meowchan-storage-relocation-v1.json"


def _mount_tmpfs(target: Path, label: str, size: str = "64M") -> None:
    target.mkdir(parents=True, exist_ok=True)
    subprocess.run(["mount", "-t", "tmpfs", "-o", f"size={size}", label, str(target)], check=True)


def _bind_mount(source: Path, mountpoint: Path) -> None:
    mountpoint.mkdir(parents=True, exist_ok=True)
    subprocess.run(["mount", "--bind", str(source), str(mountpoint)], check=True)


def _umount(mountpoint: Path) -> None:
    subprocess.run(["umount", str(mountpoint)], check=False)


def _files_under(directory: Path) -> list[str]:
    if not directory.exists():
        return []
    out: list[str] = []
    for root, _, files in os.walk(directory):
        for name in files:
            out.append(str(Path(root) / name))
    return sorted(out)


def _run_app(
    app_bin: str,
    profile: Path,
    log_path: Path,
    *,
    timeout_s: float,
    dwell_s: float = 4.5,
    actions: list[str] | None = None,
    screenshot_dir: Path | None = None,
    extra_app_args: list[str] | None = None,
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
        str(min(40.0, max(15.0, timeout_s - 15.0))),
        "--dwell",
        str(dwell_s),
    ]
    if screenshot_dir is not None:
        cmd.extend(["--screenshot-dir", str(screenshot_dir)])
    for arg in extra_app_args or ["--accept-bundled-plugins"]:
        cmd.append(f"--app-arg={arg}")
    for act in actions or []:
        cmd.extend(["--action", act])
    return h.run_in_private_xvfb(cmd, timeout_s=timeout_s, log_path=log_path, profile=profile)


def _bootstrap_ready_profile(app_bin: str, profile: Path, download_root: Path, log_path: Path, timeout_s: float,
                             bound_volume: str | None) -> dict[str, object]:
    overrides: dict[str, object] = {
        "DownloadsPaused": True,
        "SaveUrlsOnExit": False,
    }
    if bound_volume is not None:
        overrides["DownloadRootBinding"] = {"Path": str(download_root), "Volume": bound_volume}
    h.write_settings_json(profile, download_root, **overrides)
    h.write_ready_profile_manifest(profile, download_root)
    return _run_app(app_bin, profile, log_path, timeout_s=timeout_s, dwell_s=3.5)


def _query_archive_dirs(archive_db: Path) -> tuple[list[str], list[str], list[str]]:
    con = sqlite3.connect(str(archive_db))
    try:
        t_dirs = [r[0] for r in con.execute(
            "SELECT media_directory FROM archive_threads WHERE source=? AND board=? AND thread=?",
            (THREAD_SOURCE, THREAD_BOARD, THREAD_ID),
        )]
        m_dirs = [r[0] for r in con.execute(
            "SELECT directory FROM archive_media_directories WHERE source=? AND board=? AND thread=?",
            (THREAD_SOURCE, THREAD_BOARD, THREAD_ID),
        )]
        att_paths = [r[0] for r in con.execute(
            "SELECT planned_path FROM archive_attachments WHERE source=? AND board=? AND thread=?",
            (THREAD_SOURCE, THREAD_BOARD, THREAD_ID),
        )]
        return t_dirs, m_dirs, att_paths
    finally:
        con.close()


def _query_work_media(work_db: Path) -> list[dict[str, object]]:
    con = sqlite3.connect(str(work_db))
    try:
        rows = con.execute("SELECT target, payload FROM work_media WHERE resource_url=?", (THREAD_URL,)).fetchall()
        return [{"target": r[0], "payload": json.loads(r[1])} for r in rows]
    finally:
        con.close()


def _make_relocation_journal(
    *,
    profile: Path,
    source_root: Path,
    source_dir: Path,
    target_root: Path,
    stage_dir: Path,
    stage_id: str,
    media_meta: dict[str, object],
    state: int,
    copied: bool,
    switching: bool,
    include_volumes: bool,
    target_volume: str | None,
    profile_volume: str | None,
) -> dict[str, object]:
    files = [
        {"name": MEDIA_FILE, "length": media_meta["length"], "sha256": str(media_meta["sha256"]).upper()},
        {"name": ".meowchan-manifest.json", "length": media_meta["manifest_length"], "sha256": str(media_meta["manifest_sha256"]).upper()},
    ]
    journal: dict[str, object] = {
        "version": 1,
        "id": str(uuid.uuid4()),
        "request": {
            "destinationRoot": str(target_root),
            "scope": 0,
            "threads": [{"source": THREAD_SOURCE, "board": THREAD_BOARD, "thread": THREAD_ID}],
            "includeBooru": False,
            "previousRoot": str(source_root),
        },
        "profileIdentity": h.capture_relocation_token(profile),
        "targetIdentity": h.capture_relocation_token(target_root),
        "sourceIdentities": {str(source_dir): h.capture_relocation_token(source_dir)},
        "selection": {
            "threads": [{"source": THREAD_SOURCE, "board": THREAD_BOARD, "thread": THREAD_ID}],
            "workUrls": [THREAD_URL],
            "booru": [],
            "imports": [],
            "directories": [str(source_dir)],
            "pendingBooru": [],
        },
        "completed": [],
        "current": {
            "id": stage_id,
            "source": str(source_dir),
            "sourceIdentity": h.capture_relocation_token(source_dir),
            "targetIdentity": h.capture_relocation_token(stage_dir),
            "threads": [{"source": THREAD_SOURCE, "board": THREAD_BOARD, "thread": THREAD_ID}],
            "workUrls": [THREAD_URL],
            "booru": [],
            "imports": [],
            "files": files,
            "requestedNames": [MEDIA_FILE],
            "copied": copied,
            "switching": switching,
            "releasing": False,
            "released": False,
        },
        "state": state,
        "releaseRequested": False,
        "findings": [],
    }
    if include_volumes:
        journal["targetVolume"] = target_volume
        journal["profileVolume"] = profile_volume
    return journal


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

    fixture_png = h.REPO_ROOT / "tests" / "MeowChan.DesktopTests" / "Fixtures" / "UpgradeProfiles" / "v113-sample-original.png"
    sample_png = fixture_png.read_bytes() if fixture_png.is_file() else h.make_solid_png(4, 4, (64, 140, 210))
    sample_sha256 = hashlib.sha256(sample_png).hexdigest()

    work_dir = Path(tempfile.mkdtemp(prefix="mc120-ds-", dir="/tmp"))
    work_dir.chmod(0o700)
    mounts_to_clean: list[Path] = []

    try:
        # ------------------------------------------------------------------
        # Volume setup: 3 independent tmpfs mounts (A, B, C) or external dirs
        # ------------------------------------------------------------------
        if args.mode == "unshare-tmpfs":
            backing_a = work_dir / "backing-a"
            backing_b = work_dir / "backing-b"
            backing_c = work_dir / "backing-c"
            shared_mount = work_dir / "drive-mount"
            target_mount = work_dir / "target-mount"
            _mount_tmpfs(backing_a, "mc120-vol-a", "64M")
            mounts_to_clean.append(backing_a)
            _mount_tmpfs(backing_b, "mc120-vol-b", "64M")
            mounts_to_clean.append(backing_b)
            _mount_tmpfs(backing_c, "mc120-vol-c", "64M")
            mounts_to_clean.append(backing_c)
            vol_a = h.read_linux_volume_identity(backing_a)
            vol_b = h.read_linux_volume_identity(backing_b)
            vol_c = h.read_linux_volume_identity(backing_c)
            distinct_ok = bool(vol_a and vol_b and vol_c and len({vol_a, vol_b, vol_c}) == 3)
            record(
                "DS-01",
                "Getrennte Linux-Volume-IDs (A, B, C via unshare+tmpfs)",
                distinct_ok,
                f"volA={vol_a}, volB={vol_b}, volC={vol_c}",
            )
            if not distinct_ok:
                raise RuntimeError("Konnte keine 3 unterschiedlichen Linux-Volume-IDs erzeugen.")
        else:
            backing_a = Path(args.vol_a_dir).resolve() / f"ds-a-{uuid.uuid4().hex[:8]}"
            backing_b = Path(args.vol_b_dir).resolve() / f"ds-b-{uuid.uuid4().hex[:8]}"
            backing_c = None
            backing_a.mkdir(parents=True, exist_ok=True)
            backing_b.mkdir(parents=True, exist_ok=True)
            shared_mount = backing_a
            target_mount = backing_b
            vol_a = h.read_linux_volume_identity(backing_a)
            vol_b = h.read_linux_volume_identity(backing_b)
            vol_c = None
            distinct_ok = bool(vol_a and vol_b and vol_a != vol_b)
            record(
                "DS-01",
                "Getrennte Linux-Volume-IDs (externe Verzeichnisse A, B)",
                distinct_ok,
                f"volA={vol_a}, volB={vol_b}",
            )
            if not distinct_ok:
                raise RuntimeError("Externe Verzeichnisse A und B haben keine unterschiedlichen Volume-IDs.")
            notes.append("Modus external-dirs: Same-Path-Bind-Mount-Wechsel (A->B->A und C->B) erfordert unshare -r -m.")

        # ------------------------------------------------------------------
        # Phase 1: Same-path drive swap A -> B -> A (volume-bound pending work)
        # ------------------------------------------------------------------
        if args.mode == "unshare-tmpfs":
            p1_profile = work_dir / "p1-swap"
            _bind_mount(backing_a, shared_mount)
            mounts_to_clean.append(shared_mount)
            dl_root_p1 = shared_mount / "downloads"
            dl_root_p1.mkdir(parents=True, exist_ok=True)

            # Bootstrap ready 1.2.0 profile on Volume A
            r_boot1 = _bootstrap_ready_profile(app_bin, p1_profile, dl_root_p1, logs_dir / "p1-bootstrap.log", args.timeout, vol_a)
            artifacts.append(str(logs_dir / "p1-bootstrap.log"))
            boot1_ok = r_boot1["returncode"] == 0 and r_boot1["cleanup_proven"] and (p1_profile / "profile.json").is_file()
            record(
                "DS-02",
                "Phase 1: Testprofil auf Volume A initialisiert (profile.json + Bindung)",
                boot1_ok,
                f"rc={r_boot1['returncode']}, cleanup={r_boot1['cleanup_proven']}, volA={vol_a}",
            )

            # Seed committed file on Volume A + pending due retry bound to vol_a
            thread_dir_a = dl_root_p1 / THREAD_SOURCE / THREAD_BOARD / THREAD_ID
            meta_a = h.write_v4_media_entry(thread_dir_a, MEDIA_FILE, MEDIA_ID, MEDIA_URL, sample_png, "swap-fixture.png")
            h.seed_archive_thread_in_db(
                p1_profile / "archive.db",
                source=THREAD_SOURCE,
                board=THREAD_BOARD,
                thread=THREAD_ID,
                url=THREAD_URL,
                title="Drive-Switch Acceptance Thread",
                media_directory=str(thread_dir_a),
                media_id=MEDIA_ID,
                media_url=MEDIA_URL,
                planned_path=str(meta_a["media_path"]),
                original_name="swap-fixture.png",
                expected_size=int(meta_a["length"]),
                expected_md5=str(meta_a["md5"]),
            )
            # Status 1 = Failed/Retry due in past, explicitly bound to vol_a
            h.seed_work_state_row(
                p1_profile / "work-state.sqlite",
                url=THREAD_URL,
                output_root=str(dl_root_p1),
                destination_path=str(thread_dir_a / "pending-retry.png"),
                media_id="1700000000002",
                download_url="https://i.4cdn.org/g/1700000000002.png",
                expected_md5=str(meta_a["md5"]),
                expected_size=len(sample_png),
                original_file_name="pending-retry.png",
                committed_asset_id=None,
                status=1,
                target_volume=vol_a,
                due_at="2026-01-01T00:00:00+00:00",
            )
            # Unpause downloads so target gate actually evaluates Volume B on swap
            h.write_settings_json(
                p1_profile,
                dl_root_p1,
                DownloadsPaused=False,
                DownloadRootBinding={"Path": str(dl_root_p1), "Volume": vol_a},
            )

            # Swap SAME mountpoint from Volume A -> foreign Volume B
            _umount(shared_mount)
            _bind_mount(backing_b, shared_mount)
            dl_root_p1.mkdir(parents=True, exist_ok=True)
            obs_vol_b = h.read_linux_volume_identity(dl_root_p1)
            r_swap_b = _run_app(
                app_bin,
                p1_profile,
                logs_dir / "p1-foreign-vol-b.log",
                timeout_s=args.timeout,
                dwell_s=5.0,
                actions=["shot:p1-foreign-vol-b.png"],
                screenshot_dir=shots_dir,
            )
            artifacts.extend([str(logs_dir / "p1-foreign-vol-b.log"), str(shots_dir / "p1-foreign-vol-b.png")])
            files_on_b = _files_under(backing_b)
            work_after_b = _query_work_media(p1_profile / "work-state.sqlite")
            vol_still_a = bool(work_after_b) and all(w["payload"].get("targetVolume") == vol_a for w in work_after_b)
            swap_b_ok = (
                obs_vol_b == vol_b
                and obs_vol_b != vol_a
                and len(files_on_b) == 0
                and vol_still_a
                and r_swap_b["cleanup_proven"]
            )
            record(
                "DS-03",
                "Phase 1: Fremdvolume B am selben Mountpfad blockiert (0 Dateien auf B, Bindung bleibt volA)",
                swap_b_ok,
                f"obsVol={obs_vol_b}, filesOnB={len(files_on_b)}, targetVolPreserved={vol_still_a}, rc={r_swap_b['returncode']}",
            )

            # Reconnect original Volume A at the SAME mountpoint
            _umount(shared_mount)
            _bind_mount(backing_a, shared_mount)
            obs_vol_a_back = h.read_linux_volume_identity(dl_root_p1)
            h.write_settings_json(
                p1_profile,
                dl_root_p1,
                DownloadsPaused=True,
                DownloadRootBinding={"Path": str(dl_root_p1), "Volume": vol_a},
            )
            r_return_a = _run_app(
                app_bin,
                p1_profile,
                logs_dir / "p1-return-vol-a.log",
                timeout_s=args.timeout,
                dwell_s=4.0,
                actions=["shot:p1-return-vol-a.png"],
                screenshot_dir=shots_dir,
            )
            artifacts.extend([str(logs_dir / "p1-return-vol-a.log"), str(shots_dir / "p1-return-vol-a.png")])
            sha_back = h.sha256_file(thread_dir_a / MEDIA_FILE) if (thread_dir_a / MEDIA_FILE).is_file() else ""
            return_a_ok = (
                obs_vol_a_back == vol_a
                and sha_back == sample_sha256
                and r_return_a["returncode"] == 0
                and r_return_a["cleanup_proven"]
                and "Failed to restore the desktop session" not in str(r_return_a["output"])
            )
            record(
                "DS-04",
                "Phase 1: Wiederanbindung von Volume A am selben Mountpfad (Wiederanlauf sauber, SHA-256 intakt)",
                return_a_ok,
                f"obsVol={obs_vol_a_back}, sha256_ok={sha_back == sample_sha256}, rc={r_return_a['returncode']}",
            )
            _umount(shared_mount)
            if shared_mount in mounts_to_clean:
                mounts_to_clean.remove(shared_mount)

        # ------------------------------------------------------------------
        # Phase 2: Interrupted Copying relocation (A -> B, pre-volume -> volume migration)
        # ------------------------------------------------------------------
        p2_profile = work_dir / "p2-copying-abort"
        src_root_p2 = backing_a / "p2-src"
        dst_root_p2 = backing_b / "p2-dst"
        src_root_p2.mkdir(parents=True, exist_ok=True)
        dst_root_p2.mkdir(parents=True, exist_ok=True)

        r_boot2 = _bootstrap_ready_profile(app_bin, p2_profile, dst_root_p2, logs_dir / "p2-bootstrap.log", args.timeout, vol_b)
        artifacts.append(str(logs_dir / "p2-bootstrap.log"))
        src_dir_p2 = src_root_p2 / THREAD_SOURCE / THREAD_BOARD / THREAD_ID
        meta_p2 = h.write_v4_media_entry(src_dir_p2, MEDIA_FILE, MEDIA_ID, MEDIA_URL, sample_png, "copy-abort.png", compact=False)
        h.seed_archive_thread_in_db(
            p2_profile / "archive.db",
            source=THREAD_SOURCE,
            board=THREAD_BOARD,
            thread=THREAD_ID,
            url=THREAD_URL,
            title="Copying Abort Relocation Thread",
            media_directory=str(src_dir_p2),
            media_id=MEDIA_ID,
            media_url=MEDIA_URL,
            planned_path=str(meta_p2["media_path"]),
            original_name="copy-abort.png",
            expected_size=int(meta_p2["length"]),
            expected_md5=str(meta_p2["md5"]),
        )
        # Stage partial relocation folder on Volume B (.meowchan-relocation-part-<id>)
        part_dir_p2 = dst_root_p2 / (".meowchan-relocation-part-" + uuid.UUID(STAGE_ID_COPYING).hex)
        part_dir_p2.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src_dir_p2 / MEDIA_FILE, part_dir_p2 / MEDIA_FILE)
        shutil.copy2(src_dir_p2 / ".meowchan-manifest.json", part_dir_p2 / ".meowchan-manifest.json")

        # Write pre-volume Copying journal (state=0, no profileVolume/targetVolume) to verify atomic volume migration + pause
        journal_p2 = _make_relocation_journal(
            profile=p2_profile,
            source_root=src_root_p2,
            source_dir=src_dir_p2,
            target_root=dst_root_p2,
            stage_dir=part_dir_p2,
            stage_id=STAGE_ID_COPYING,
            media_meta=meta_p2,
            state=0,  # Copying
            copied=False,
            switching=False,
            include_volumes=False,
            target_volume=None,
            profile_volume=None,
        )
        jpath_p2 = p2_profile / JOURNAL_FILE
        initial_jbytes_p2 = json.dumps(journal_p2, separators=(",", ":")).encode("utf-8")
        jpath_p2.write_bytes(initial_jbytes_p2)

        r_p2 = _run_app(
            app_bin,
            p2_profile,
            logs_dir / "p2-copying-recovery.log",
            timeout_s=args.timeout,
            dwell_s=4.5,
            actions=["shot:p2-copying-paused.png"],
            screenshot_dir=shots_dir,
        )
        artifacts.extend([str(logs_dir / "p2-copying-recovery.log"), str(shots_dir / "p2-copying-paused.png")])
        after_j2 = json.loads(jpath_p2.read_text(encoding="utf-8"))
        pre_vol_backups = sorted(p2_profile.glob(JOURNAL_FILE + ".pre-volume-*"))
        t_dirs_p2, _, _ = _query_archive_dirs(p2_profile / "archive.db")
        prof_vol = h.read_linux_volume_identity(p2_profile)
        p2_ok = (
            r_boot2["returncode"] == 0
            and r_p2["returncode"] == 0
            and r_p2["cleanup_proven"]
            and after_j2.get("state") == 3  # StorageRelocationState.Paused
            and after_j2.get("targetVolume") == vol_b
            and after_j2.get("profileVolume") == prof_vol
            and len(pre_vol_backups) == 1
            and pre_vol_backups[0].read_bytes() == initial_jbytes_p2
            and t_dirs_p2 == [str(src_dir_p2)]
            and h.sha256_file(src_dir_p2 / MEDIA_FILE) == sample_sha256
        )
        record(
            "DS-05",
            "Phase 2: Abgebrochener Umzug (Copying -> Paused) übernimmt Ziel-Volume B + .pre-volume-Backup atomar",
            p2_ok,
            f"state={after_j2.get('state')} (erwartet 3=Paused), targetVol={after_j2.get('targetVolume')}, "
            f"preVolBackups={len(pre_vol_backups)}, archiveDirUnchanged={t_dirs_p2 == [str(src_dir_p2)]}",
        )

        # ------------------------------------------------------------------
        # Phase 3: Interrupted Switching crash -> Foreign Vol C blocks -> Return Vol B finishes switch + Completed
        # ------------------------------------------------------------------
        p3_profile = work_dir / "p3-switching-abort"
        src_root_p3 = backing_a / "p3-src"
        src_root_p3.mkdir(parents=True, exist_ok=True)
        if args.mode == "unshare-tmpfs":
            _bind_mount(backing_b, target_mount)
            mounts_to_clean.append(target_mount)
        dst_root_p3 = target_mount / "p3-dst"
        dst_root_p3.mkdir(parents=True, exist_ok=True)

        r_boot3 = _bootstrap_ready_profile(app_bin, p3_profile, dst_root_p3, logs_dir / "p3-bootstrap.log", args.timeout, vol_b)
        artifacts.append(str(logs_dir / "p3-bootstrap.log"))

        src_dir_p3 = src_root_p3 / THREAD_SOURCE / THREAD_BOARD / THREAD_ID
        meta_p3 = h.write_v4_media_entry(src_dir_p3, MEDIA_FILE, MEDIA_ID, MEDIA_URL, sample_png, "switch-abort.png", compact=True)
        h.seed_archive_thread_in_db(
            p3_profile / "archive.db",
            source=THREAD_SOURCE,
            board=THREAD_BOARD,
            thread=THREAD_ID,
            url=THREAD_URL,
            title="Switching Recovery Thread",
            media_directory=str(src_dir_p3),
            media_id=MEDIA_ID,
            media_url=MEDIA_URL,
            planned_path=str(meta_p3["media_path"]),
            original_name="switch-abort.png",
            expected_size=int(meta_p3["length"]),
            expected_md5=str(meta_p3["md5"]),
        )
        h.seed_work_state_row(
            p3_profile / "work-state.sqlite",
            url=THREAD_URL,
            output_root=str(src_root_p3),
            destination_path=str(meta_p3["media_path"]),
            media_id=MEDIA_ID,
            download_url=MEDIA_URL,
            expected_md5=str(meta_p3["md5"]),
            expected_size=int(meta_p3["length"]),
            original_file_name="switch-abort.png",
            committed_asset_id=str(meta_p3["asset_id"]),
            status=2,  # Succeeded
            target_volume=vol_a,
        )

        # Published target directory on Volume B (meowchan-relocated-<stageId>)
        published_dir_p3 = dst_root_p3 / ("meowchan-relocated-" + uuid.UUID(STAGE_ID_SWITCHING).hex)
        published_dir_p3.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src_dir_p3 / MEDIA_FILE, published_dir_p3 / MEDIA_FILE)
        shutil.copy2(src_dir_p3 / ".meowchan-manifest.json", published_dir_p3 / ".meowchan-manifest.json")

        prof_vol_p3 = h.read_linux_volume_identity(p3_profile)
        journal_p3 = _make_relocation_journal(
            profile=p3_profile,
            source_root=src_root_p3,
            source_dir=src_dir_p3,
            target_root=dst_root_p3,
            stage_dir=published_dir_p3,
            stage_id=STAGE_ID_SWITCHING,
            media_meta=meta_p3,
            state=1,  # Switching
            copied=True,
            switching=True,
            include_volumes=True,
            target_volume=vol_b,
            profile_volume=prof_vol_p3,
        )
        jpath_p3 = p3_profile / JOURNAL_FILE
        jpath_p3.write_text(json.dumps(journal_p3, separators=(",", ":")), encoding="utf-8")

        # Step 3a: Swap target_mount -> foreign Volume C (must FAIL-CLOSED at startup!)
        if args.mode == "unshare-tmpfs" and backing_c is not None:
            _umount(target_mount)
            _bind_mount(backing_c, target_mount)
            dst_root_p3.mkdir(parents=True, exist_ok=True)
            r_p3_wrong = _run_app(
                app_bin,
                p3_profile,
                logs_dir / "p3-switching-foreign-vol-c.log",
                timeout_s=args.timeout,
                dwell_s=4.0,
                actions=["shot:p3-switching-foreign-vol-c.png"],
                screenshot_dir=shots_dir,
            )
            artifacts.extend([
                str(logs_dir / "p3-switching-foreign-vol-c.log"),
                str(shots_dir / "p3-switching-foreign-vol-c.png"),
            ])
            j_after_c = json.loads(jpath_p3.read_text(encoding="utf-8"))
            t_dirs_c, _, _ = _query_archive_dirs(p3_profile / "archive.db")
            files_on_c = _files_under(backing_c)
            out_c = str(r_p3_wrong["output"])
            blocked_logged = (
                "Failed to restore the desktop session" in out_c
                or "StorageRelocationTargetRecoveryException" in out_c
                or "DeviceChanged" in out_c
            )
            p3_wrong_ok = (
                blocked_logged
                and j_after_c.get("current") is not None
                and j_after_c["current"].get("switching") is True
                and t_dirs_c == [str(src_dir_p3)]
                and len(files_on_c) == 0
                and r_p3_wrong["cleanup_proven"]
            )
            record(
                "DS-06",
                "Phase 3a: Abgebrochener Switch blockiert fail-closed bei Fremdvolume C (0 Dateien auf C, DB unberührt)",
                p3_wrong_ok,
                f"blockedLogged={blocked_logged}, stillSwitching={bool(j_after_c.get('current', {}).get('switching'))}, "
                f"archiveStillOnA={t_dirs_c == [str(src_dir_p3)]}, filesOnC={len(files_on_c)}",
            )

            # Reconnect original Volume B at target_mount
            _umount(target_mount)
            _bind_mount(backing_b, target_mount)

        # Step 3b: Original Volume B back -> startup automatically finishes FinishSwitch + follow-up Completed!
        r_p3_recover = _run_app(
            app_bin,
            p3_profile,
            logs_dir / "p3-switching-recover-vol-b.log",
            timeout_s=args.timeout,
            dwell_s=7.5,  # allow 4s StartFollowUp PeriodicTimer to settle WaitingForTransfers -> Completed
            actions=["shot:p3-switching-recovered-vol-b.png"],
            screenshot_dir=shots_dir,
        )
        artifacts.extend([
            str(logs_dir / "p3-switching-recover-vol-b.log"),
            str(shots_dir / "p3-switching-recovered-vol-b.png"),
        ])
        j_after_b = json.loads(jpath_p3.read_text(encoding="utf-8"))
        t_dirs_b, m_dirs_b, att_paths_b = _query_archive_dirs(p3_profile / "archive.db")
        work_b = _query_work_media(p3_profile / "work-state.sqlite")
        expected_moved_file = str(published_dir_p3 / MEDIA_FILE)
        work_switched = (
            len(work_b) == 1
            and work_b[0]["payload"].get("destinationPath") == expected_moved_file
            and work_b[0]["payload"].get("targetVolume") == vol_b
        )
        journal_done = (
            j_after_b.get("current") is None
            and len(j_after_b.get("completed") or []) == 1
            and j_after_b.get("state") in (2, 5)  # WaitingForTransfers (2) or Completed (5)
        )
        sha_src = h.sha256_file(src_dir_p3 / MEDIA_FILE) if (src_dir_p3 / MEDIA_FILE).is_file() else ""
        sha_dst = h.sha256_file(published_dir_p3 / MEDIA_FILE) if (published_dir_p3 / MEDIA_FILE).is_file() else ""
        p3_recover_ok = (
            r_boot3["returncode"] == 0
            and r_p3_recover["returncode"] == 0
            and r_p3_recover["cleanup_proven"]
            and "Failed to restore the desktop session" not in str(r_p3_recover["output"])
            and journal_done
            and t_dirs_b == [str(published_dir_p3)]
            and m_dirs_b == [str(published_dir_p3)]
            and att_paths_b == [expected_moved_file]
            and work_switched
            and sha_dst == sample_sha256
            and sha_src == sample_sha256  # non-destructive switch on Linux
        )
        record(
            "DS-07",
            "Phase 3b: Rückkehr von Volume B schließt Switch beim Wiederanlauf ab (archive.db + work-state -> B, Quelle geschützt)",
            p3_recover_ok,
            f"state={j_after_b.get('state')}, completed={len(j_after_b.get('completed') or [])}, "
            f"archiveDir={t_dirs_b}, workSwitched={work_switched}, shaDstOk={sha_dst == sample_sha256}, shaSrcPreserved={sha_src == sample_sha256}",
        )

        # Step 3c: Idempotent second restart after completed recovery
        r_p3_second = _run_app(
            app_bin,
            p3_profile,
            logs_dir / "p3-switching-second-restart.log",
            timeout_s=args.timeout,
            dwell_s=4.0,
        )
        artifacts.append(str(logs_dir / "p3-switching-second-restart.log"))
        j_second = json.loads(jpath_p3.read_text(encoding="utf-8"))
        t_dirs_2, _, _ = _query_archive_dirs(p3_profile / "archive.db")
        p3_second_ok = (
            r_p3_second["returncode"] == 0
            and r_p3_second["cleanup_proven"]
            and "Failed to restore the desktop session" not in str(r_p3_second["output"])
            and j_second.get("current") is None
            and t_dirs_2 == [str(published_dir_p3)]
        )
        record(
            "DS-08",
            "Phase 3c: Idempotenter Zweitstart nach abgeschlossenem Umzug",
            p3_second_ok,
            f"rc={r_p3_second['returncode']}, state={j_second.get('state')}, archiveDir={t_dirs_2}",
        )
    finally:
        for m in reversed(mounts_to_clean):
            _umount(m)
        if not args.keep_work:
            shutil.rmtree(work_dir, ignore_errors=True)
        else:
            notes.append(f"Arbeitsverzeichnis behalten (--keep-work): {work_dir}")

    _, md_path, overall = h.write_protocol(
        output_dir,
        suite_id="drive-switch",
        title="Abnahme Laufwerkswechsel (Umzug, Bind-Mount-Wechsel & Wiederanlauf nach Abbruch)",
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
    ap.add_argument("--mode", choices=("unshare-tmpfs", "external-dirs"), default="unshare-tmpfs")
    ap.add_argument("--vol-a-dir")
    ap.add_argument("--vol-b-dir")
    ap.add_argument("--timeout", type=float, default=90.0)
    ap.add_argument("--keep-work", action="store_true")
    return run_acceptance(ap.parse_args(argv))


if __name__ == "__main__":
    raise SystemExit(main())
