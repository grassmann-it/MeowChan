"""Pure-Python contract and fail-closed verification tests for scripts/acceptance/upgrade-113.sh.

Runs completely offline without `dotnet build`, `dotnet test`, or personal profiles.
"""
from __future__ import annotations

import copy
import datetime
import fcntl
import importlib.util
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import unittest


REPO_ROOT = Path(__file__).resolve().parents[1]
SCRIPT_SH = REPO_ROOT / "scripts" / "acceptance" / "upgrade-113.sh"
RUNNER_PY = REPO_ROOT / "scripts" / "acceptance" / "upgrade_113_runner.py"

SPEC = importlib.util.spec_from_file_location("upgrade_113_runner", RUNNER_PY)
assert SPEC is not None and SPEC.loader is not None
runner = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = runner
sys.path.insert(0, str(RUNNER_PY.parent))
try:
    SPEC.loader.exec_module(runner)
finally:
    sys.path.pop(0)


def _make_healthy_run(run_dir: Path, label: str) -> dict[str, object]:
    run_dir.mkdir(parents=True, exist_ok=True)
    log_path = run_dir / "app.log"
    log_path.write_text(
        "[16:00:01 INF] Platform MeowChan 1.2.0 | os=Linux x64 | backend=Avalonia.X11\n"
        "[16:00:02 WRN] --accept-bundled-plugins is active.\n"
        "[16:00:04 INF] Application shutdown finished after 0.3 s; window visible False.\n",
        encoding="utf-8",
    )
    return {
        "label": label,
        "ready": True,
        "readyElapsedSeconds": 1.8,
        "shutdownMethod": "dbus-tray-quit",
        "exitCode": 0,
        "fatalLogLine": None,
        "error": None,
        "platformSummary": "Platform MeowChan 1.2.0 | os=Linux x64",
        "logPath": str(log_path),
    }


def _build_synthetic_shipped_reference_state(path: Path) -> None:
    """Write a synthetic V2 reference probe state.json with 4chan + Endchan(endchan+magrathea)."""
    sdk_fp = runner.compiler_wire_hash(b"test-sdk-fp")
    comp_fp = runner.compiler_wire_hash(b"test-comp-fp")

    def make_art(name: str) -> dict[str, object]:
        asm = runner.compiler_wire_hash(f"shipped-{name}".encode("utf-8"))
        comp = runner.compiler_wire_hash_parts("prebuilt-v1", asm, sdk_fp, comp_fp)
        exe = runner.compiler_wire_hash_parts("artifact-v1", comp)
        return {
            "executionRevision": exe,
            "compilationFingerprint": comp,
            "assemblyPath": f"/opt/meowchan/plugins/{name}.dll",
            "assemblySha256": asm,
            "sdkFingerprint": sdk_fp,
            "compilerFingerprint": comp_fp,
            "resources": [],
            "resourceRootPath": None,
            "marketplacePackageId": None,
        }

    four_path = "/opt/meowchan/plugins/" + runner.FOURCHAN_MANIFEST_NAME
    four_cid = runner.compiler_wire_hash(four_path.encode("utf-8"))
    four_art = make_art("fourchan")
    four_desc = {
        "pluginId": runner.FOURCHAN_PLUGIN_ID,
        "name": "4chan",
        "pluginVersion": "1.2.0",
        "sdkVersion": "1.2.0",
        "description": "4chan shipped",
        "sources": [
            {
                "sourceId": "4chan",
                "name": "4chan",
                "baseUri": "https://boards.4chan.org/",
                "capabilities": "ThreadRead, BoardCatalog, PostCapture, OriginalMedia",
                "routes": [
                        {"kind": "Board", "host": "boards.4chan.org", "pathTemplate": "/{board}/", "isCanonical": True},
                    {
                        "kind": "Thread",
                        "host": "boards.4chan.org",
                        "pathTemplate": "/{board}/thread/{thread}",
                        "isCanonical": True,
                        "allowTrailingSlash": True,
                        "boardIdentifierKind": "AsciiWord",
                        "threadIdentifierKind": "Decimal",
                        "normalizeDecimalThreadId": False,
                    }
                ],
                "httpHosts": [{"host": "a.4cdn.org", "purpose": "Metadata"}],
                    "settings": {"version": "1", "fields": []},
                "postOrder": "DecimalPostId",
                    "maturity": "Unspecified",
            }
        ],
        "filters": [],
        "settings": {"version": "1", "fields": []},
        "information": [],
        "declarationStatus": "Available",
    }
    four_cfg = {
        "revision": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        "pluginSettings": {"schemaVersion": "1", "values": []},
        "sourceSettings": {"4chan": {"schemaVersion": "1", "values": []}},
    }

    end_path = "/opt/meowchan/plugins/" + runner.ENDCHAN_MANIFEST_NAME
    end_cid = runner.compiler_wire_hash(end_path.encode("utf-8"))
    end_art = make_art("endchan")
    end_desc = {
        "pluginId": runner.ENDCHAN_PLUGIN_ID,
        "name": "Endchan",
        "pluginVersion": "1.1.0",
        "sdkVersion": "1.2.0",
        "description": "Reads Endchan threads and board catalogs.",
        "sources": [
            {
                "sourceId": "endchan",
                "name": "Endchan",
                "baseUri": "https://endchan.net/",
                "capabilities": "ThreadRead, BoardCatalog, PostCapture, OriginalMedia",
                "routes": [
                    {"kind": "Board", "host": "endchan.net", "pathTemplate": "/{board}/", "isCanonical": True},
                    {"kind": "Thread", "host": "endchan.net", "pathTemplate": "/{board}/res/{thread}.html", "isCanonical": True},
                    {"kind": "Board", "host": "endchan.org", "pathTemplate": "/{board}/", "isCanonical": False},
                ],
                "httpHosts": [{"host": "endchan.net", "purpose": "Metadata, OriginalMedia"}],
                "settings": {"version": "1", "fields": []},
                "postOrder": "DecimalPostId",
                "maturity": "Experimental",
            },
            {
                "sourceId": "magrathea",
                "name": "Endchan Magrathea",
                "baseUri": "https://magrathea.endchan.net/",
                "capabilities": "ThreadRead, BoardCatalog, PostCapture, OriginalMedia",
                "routes": [
                    {"kind": "Board", "host": "magrathea.endchan.net", "pathTemplate": "/{board}/", "isCanonical": True},
                    {"kind": "Thread", "host": "magrathea.endchan.net", "pathTemplate": "/{board}/thread/{thread}.html", "isCanonical": True},
                ],
                "httpHosts": [{"host": "magrathea.endchan.net", "purpose": "Metadata, OriginalMedia"}],
                "settings": {"version": "1", "fields": []},
                "postOrder": "DecimalPostId",
                "maturity": "Experimental",
            },
        ],
        "filters": [],
        "settings": {"version": "1", "fields": []},
        "information": [],
        "declarationStatus": "Available",
    }
    end_cfg = {
        "revision": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        "pluginSettings": {"schemaVersion": "1", "values": []},
        "sourceSettings": {
            "endchan": {"schemaVersion": "1", "values": []},
            "magrathea": {"schemaVersion": "1", "values": []},
        },
    }

    doc = {
        "profile": {
            "revision": 1,
            "plugins": [
                {
                    "pluginId": runner.FOURCHAN_PLUGIN_ID,
                    "enabled": True,
                    "lifecycleRevision": 1,
                    "selectedCandidateId": four_cid,
                    "active": {"candidateId": four_cid, "artifact": four_art, "description": four_desc, "configuration": four_cfg},
                    "pending": None,
                    "lastGood": {"candidateId": four_cid, "artifact": four_art, "description": four_desc, "configuration": four_cfg},
                    "pinned": None,
                    "candidates": [
                        {
                            "candidateId": four_cid,
                            "pluginId": runner.FOURCHAN_PLUGIN_ID,
                            "artifact": four_art,
                            "description": four_desc,
                            "isPresent": True,
                            "problem": None,
                            "candidatePath": four_path,
                        }
                    ],
                    "problem": None,
                },
                {
                    "pluginId": runner.ENDCHAN_PLUGIN_ID,
                    "enabled": True,
                    "lifecycleRevision": 1,
                    "selectedCandidateId": end_cid,
                    "active": {"candidateId": end_cid, "artifact": end_art, "description": end_desc, "configuration": end_cfg},
                    "pending": None,
                    "lastGood": {"candidateId": end_cid, "artifact": end_art, "description": end_desc, "configuration": end_cfg},
                    "pinned": None,
                    "candidates": [
                        {
                            "candidateId": end_cid,
                            "pluginId": runner.ENDCHAN_PLUGIN_ID,
                            "artifact": end_art,
                            "description": end_desc,
                            "isPresent": True,
                            "problem": None,
                            "candidatePath": end_path,
                        }
                    ],
                    "problem": None,
                },
            ],
            "grants": [],
            "selectedSourceOwners": {},
        },
        "provenance": [
            {
                "version": 1,
                "slotId": runner.bundled_slot_id(runner.FOURCHAN_MANIFEST_NAME),
                "candidateId": four_cid,
                "pluginId": runner.FOURCHAN_PLUGIN_ID,
                "executionRevision": four_art["executionRevision"],
                "candidatePath": four_path,
                "manifestSha256": runner.compiler_wire_hash(b"four-manifest"),
                "descriptionSha256": runner.compiler_wire_hash(runner.sdk_json_bytes(four_desc)),
                "assemblySha256": four_art["assemblySha256"],
                "sdkFingerprint": sdk_fp,
                "compilerFingerprint": comp_fp,
            },
            {
                "version": 1,
                "slotId": runner.bundled_slot_id(runner.ENDCHAN_MANIFEST_NAME),
                "candidateId": end_cid,
                "pluginId": runner.ENDCHAN_PLUGIN_ID,
                "executionRevision": end_art["executionRevision"],
                "candidatePath": end_path,
                "manifestSha256": runner.compiler_wire_hash(b"end-manifest"),
                "descriptionSha256": runner.compiler_wire_hash(runner.sdk_json_bytes(end_desc)),
                "assemblySha256": end_art["assemblySha256"],
                "sdkFingerprint": sdk_fp,
                "compilerFingerprint": comp_fp,
            },
        ],
        "bindings": [],
        "restrictedSourceIds": [],
        "reselectionBackupSha256": None,
        "acceptedSdkUpgrades": [],
    }
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(runner.encode_plugin_envelope(2, doc))


class SafetyAndDiscoveryTests(unittest.TestCase):
    def test_refuses_personal_profiles_dogfood_and_repo_checkout(self) -> None:
        fake_home = Path("/home/tomka")
        for forbidden in (
            fake_home / ".oChan",
            fake_home / ".oChan.1.2.0",
            fake_home / ".oChan.1.2.0" / "sub",
            fake_home / "Desktop" / "oChan",
            fake_home / "Desktop" / "oChan" / "sub",
            fake_home / "Desktop" / "oChan-120-dogfood",
            REPO_ROOT / "tmp-out",
        ):
            with self.subTest(path=str(forbidden)):
                with self.assertRaises(runner.AcceptanceError):
                    runner.assert_safe_work_path(forbidden, "--output", repo_root=REPO_ROOT, home_dir=fake_home)

    def test_allows_private_tmp_directory(self) -> None:
        safe = runner.assert_safe_work_path(Path("/tmp/mc120-acc-upgrade-test"), "--output", repo_root=REPO_ROOT)
        self.assertEqual(safe, Path("/tmp/mc120-acc-upgrade-test").resolve(strict=False))

    def test_local_v113_discovery_is_strictly_local_only(self) -> None:
        with tempfile.TemporaryDirectory(prefix="mc-v113-disc-") as tmp:
            cache = Path(tmp) / "cache"
            cache.mkdir()
            self.assertIsNone(runner.discover_local_v113_package(None, env={}, cache_dir=cache))

            tar_pkg = cache / "MeowChan-1.1.3-linux-x64.tar.gz"
            tar_pkg.write_bytes(b"placeholder")
            found = runner.discover_local_v113_package(None, env={}, cache_dir=cache)
            self.assertEqual(found, tar_pkg.resolve())

            with self.assertRaises(runner.AcceptanceError):
                runner.discover_local_v113_package(Path(tmp) / "missing.tar.gz", env={}, cache_dir=cache)

    def test_linux_identities_and_sdk_json_encoding(self) -> None:
        with tempfile.TemporaryDirectory(prefix="mc-id-") as tmp:
            root = Path(tmp)
            token = runner.linux_directory_relocation_token(root)
            parts = token.split("-")
            self.assertEqual(len(token), 67)
            self.assertEqual(len(parts), 4)
            for part in parts:
                self.assertEqual(len(part), 16)
                int(part, 16)

            vol = runner.linux_download_volume_identity(root)
            self.assertTrue(vol.startswith("linux:"), vol)

            encoded = runner.sdk_json_bytes({"text": "<a&b+c'ü>"}).decode("utf-8")
            self.assertIn("\\u003C", encoded)
            self.assertIn("\\u0026", encoded)
            self.assertIn("\\u002B", encoded)
            self.assertIn("\\u0027", encoded)
            self.assertIn("\\u00FC", encoded)


class MaterializationAndGateTests(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory(prefix="mc-acc-unit-", dir="/tmp")
        self.addCleanup(self._tmp.cleanup)
        self.root = Path(self._tmp.name)
        self.ref_state = self.root / "ref" / "plugin-state" / "state.json"
        _build_synthetic_shipped_reference_state(self.ref_state)

    def test_materialize_both_profiles_matches_csharp_contracts(self) -> None:
        v113 = runner.materialize_v113_profile(
            self.root / "v113-case",
            reference_archive=None,
            reference_plugin_state=self.ref_state,
        )
        src: Path = v113["sourceProfile"]
        self.assertFalse((src / "profile.json").exists())
        self.assertEqual((src / "booru-search-tabs.json").read_bytes(), runner.BOORU_TABS_FIXTURE.read_bytes())
        src_tabs = runner.read_json_strict(src / "booru-search-tabs.json")
        self.assertEqual(src_tabs["version"], 1)
        self.assertEqual(src_tabs["providerId"], "danbooru")
        self.assertEqual(src_tabs["activeIndex"], 17)
        self.assertEqual(len(src_tabs["tabs"]), 33)
        self.assertEqual(runner.sha256_file(v113["mediaPath"]), runner.THREAD_MEDIA_SHA256)
        v1_ver, v1_snap = runner.decode_plugin_envelope(src / "plugin-state" / "state.json")
        self.assertEqual(v1_ver, 1)
        endchan_v1 = next(p for p in v1_snap["plugins"] if p["pluginId"] == runner.ENDCHAN_PLUGIN_ID)
        self.assertEqual([s["sourceId"] for s in endchan_v1["active"]["description"]["sources"]], ["endchan"])

        early12 = runner.materialize_early12_profile(
            self.root / "early12-case",
            reference_archive=None,
            reference_plugin_state=self.ref_state,
        )
        prof: Path = early12["profile"]
        self.assertTrue((prof / "profile.json").is_file())
        self.assertTrue((prof / "archive.db-wal").is_file())
        self.assertTrue((prof / "work-state.sqlite-wal").is_file())
        self.assertTrue(early12["pluginMeta"]["seededEndchanEarly12"])

        # Exact StorageRelocationJournal.HasLegacyEnvelope (128-byte header) prefix check:
        legacy_bytes = (prof / "storage-relocation.json").read_bytes()
        self.assertTrue(legacy_bytes.startswith(b'{"version":1,"id":"'))
        self.assertIn(b'","request":{"destinationRoot":', legacy_bytes[:128])

        # Verify WAL contents are readable by sqlite3.
        conn = sqlite3.connect(str(prof / "archive.db"))
        try:
            title = conn.execute("SELECT title FROM archive_threads WHERE thread='123'").fetchone()[0]
        finally:
            conn.close()
        self.assertEqual(title, "Recovered WAL thread")

        conn = sqlite3.connect(str(prof / "work-state.sqlite"))
        try:
            payload = json.loads(conn.execute("SELECT payload FROM work_media WHERE media_id='1700000000001'").fetchone()[0])
        finally:
            conn.close()
        self.assertEqual(payload["attempts"], 4)
        self.assertIsNotNone(payload["verificationReceipt"])
        self.assertNotIn("assetId", payload["verificationReceipt"]["stamp"])

    def _simulate_successful_upgrade(self):
        v113 = runner.materialize_v113_profile(
            self.root / "sim-v113",
            reference_archive=None,
            reference_plugin_state=self.ref_state,
        )
        early12 = runner.materialize_early12_profile(
            self.root / "sim-early12",
            reference_archive=None,
            reference_plugin_state=self.ref_state,
        )

        # Simulate v113-full upgrade into <src>.1.2.0/{before-upgrade,profile}
        src: Path = v113["sourceProfile"]
        gen: Path = v113["generationDir"]
        work: Path = v113["workingProfile"]
        shutil.copytree(src, gen / "before-upgrade" / "data")
        (gen / "before-upgrade" / "snapshot.json").write_text('{"version":1}\n', encoding="utf-8")
        shutil.copytree(src, work)

        # The checked-in legacy tabs are all closable Danbooru tag tabs (migrated v1 -> v4).
        tabs_path = work / "booru-search-tabs.json"
        legacy_tabs = runner.read_json_strict(tabs_path)
        for tab in legacy_tabs["tabs"]:
            draft = tab.pop("input")
            tab["draft"] = {"kind": 1, "query": draft} if draft else {"kind": 0}
            tab["sourceId"] = legacy_tabs["providerId"]
            tab["instanceId"] = "default"
        tabs_path.write_text(json.dumps({
            "version": 4,
            "state": {"activeIndex": legacy_tabs["activeIndex"], "tabs": legacy_tabs["tabs"]},
        }) + "\n", encoding="utf-8")

        pid = "11111111-2222-3333-4444-555555555555"
        (work / "profile-identity.json").write_text(
            json.dumps({"schemaVersion": 1, "id": pid, "createdUtc": "2026-12-05T15:00:00.0000000+00:00"}) + "\n",
            encoding="utf-8",
        )
        (work / "profile.json").write_text(
            json.dumps({
                "version": 1,
                "profileId": pid,
                "generation": "99999999-2222-3333-4444-555555555555",
                "state": "ready",
                "parts": {"settings.json": {"version": 1, "minimumReader": "1.1.3", "minimumWriter": "1.1.3"}},
                "externalMediaRoots": [str(v113["downloads"])],
            }) + "\n",
            encoding="utf-8",
        )

        # Simulate upgraded archive.db (schema 13 + watch_validators + capture_order index)
        conn = sqlite3.connect(str(work / "archive.db"))
        try:
            conn.execute("PRAGMA user_version=13")
            conn.execute("CREATE TABLE archive_watch_validators(source TEXT, board TEXT, thread TEXT)")
            conn.execute("CREATE INDEX archive_thread_capture_order ON archive_threads(last_captured_at DESC)")
            conn.commit()
        finally:
            conn.close()

        # Simulate settings.json flush with 1.2.0 defaults + .bak
        shutil.copy2(work / "settings.json", work / "settings.json.bak")
        v113_s = runner.read_json_strict(work / "settings.json")
        v113_s.update(runner.EXPECTED_NEW_120_DEFAULTS)
        (work / "settings.json").write_text(json.dumps(v113_s, indent=2) + "\n", encoding="utf-8")

        # Simulate V1->V2 plugin migration + Endchan+magrathea reselection
        pdir = work / "plugin-state"
        shutil.copy2(pdir / "state.json", pdir / "state.pre-v2.json")
        (pdir / "state.pre-v2.json.sha256").write_text(runner.sha256_file(pdir / "state.pre-v2.json").upper() + "\n", encoding="utf-8")
        _, ref_doc = runner.decode_plugin_envelope(self.ref_state)
        migrated_v113_doc = copy.deepcopy(ref_doc)
        # Keep foreign local candidate on 4chan
        four = next(p for p in migrated_v113_doc["profile"]["plugins"] if p["pluginId"] == runner.FOURCHAN_PLUGIN_ID)
        four["candidates"].append({
            "candidateId": v113["pluginMeta"]["foreign4chanCandidateId"],
            "pluginId": runner.FOURCHAN_PLUGIN_ID,
            "artifact": None,
            "description": None,
            "isPresent": False,
            "problem": "Candidate is missing from the startup inventory.",
            "candidatePath": "/tmp/v113-foreign",
        })
        shutil.copy2(self.ref_state, pdir / "state.pre-reselection.json")
        (pdir / "state.pre-reselection.json.sha256").write_text(
            runner.sha256_file(pdir / "state.pre-reselection.json").upper() + "\n", encoding="utf-8"
        )
        (pdir / "state.json").write_bytes(runner.encode_plugin_envelope(2, migrated_v113_doc))

        # Simulate early12-migration post-run state
        eprof: Path = early12["profile"]
        # Checkpoint & remove WALs
        for db_name in ("archive.db", "work-state.sqlite"):
            conn = sqlite3.connect(str(eprof / db_name))
            try:
                conn.execute("PRAGMA wal_checkpoint(TRUNCATE)")
                conn.execute("PRAGMA journal_mode=DELETE")
            finally:
                conn.close()
            for suffix in ("-wal", "-shm"):
                p = Path(str(eprof / db_name) + suffix)
                if p.exists():
                    p.unlink()

        # Simulate Linux provisional receipt upgraded with 72h stagger (~51.76h for AssetId 0xb807d0a9...)
        now = datetime.datetime(2026, 12, 5, 16, 0, 0, tzinfo=datetime.timezone.utc)
        slot = int(runner.THREAD_ASSET_ID[:8], 16)
        due = now + datetime.timedelta(seconds=(slot / (1 << 32)) * 72 * 3600)
        conn = sqlite3.connect(str(eprof / "work-state.sqlite"))
        try:
            row_json = json.loads(conn.execute("SELECT payload FROM work_media WHERE media_id='1700000000001'").fetchone()[0])
            row_json["status"] = 2
            row_json["targetVolume"] = early12["downloadVolume"]
            row_json["attempts"] = 0
            row_json["verificationReceipt"]["stamp"]["assetId"] = runner.THREAD_ASSET_ID
            row_json["verificationReceipt"]["volume"] = early12["downloadVolume"]
            row_json["verificationReceipt"]["verifiedAt"] = now.isoformat().replace("+00:00", "Z")
            row_json["verificationReceipt"]["provisionalUntil"] = due.isoformat().replace("+00:00", "Z")
            conn.execute(
                "UPDATE work_media SET payload=? WHERE media_id='1700000000001'",
                (json.dumps(row_json, separators=(",", ":")),),
            )
            conn.commit()
        finally:
            conn.close()

        # Simulate migrated relocation journal with Linux volumes
        j_doc = runner.read_json_strict(eprof / "storage-relocation.json")
        j_doc["profileVolume"] = early12["profileVolume"]
        j_doc["targetVolume"] = early12["targetVolume"]
        (eprof / ".meowchan-storage-relocation-v1.json").write_text(json.dumps(j_doc, separators=(",", ":")), encoding="utf-8")

        # Simulate early12 settings.json 24->72h + Rev 2->3 + .bak
        shutil.copy2(eprof / "settings.json", eprof / "settings.json.bak")
        e_s = runner.read_json_strict(eprof / "settings.json")
        e_s.update(runner.EXPECTED_EARLY12_DEFAULTS)
        (eprof / "settings.json").write_text(json.dumps(e_s, indent=2) + "\n", encoding="utf-8")

        # Simulate V2 plugin candidate cleanup (install1 pruned, install2 LastGood kept, foreignLocal kept, pre-inventory backup)
        epdir = eprof / "plugin-state"
        orig_sha = early12["pluginMeta"]["originalV2Sha256"]
        shutil.copy2(epdir / "state.json", epdir / f"state.pre-inventory-{orig_sha}.json")
        cleaned_doc = copy.deepcopy(ref_doc)
        cleaned_doc["inventoryBackupSha256"] = orig_sha
        four_e = next(p for p in cleaned_doc["profile"]["plugins"] if p["pluginId"] == runner.FOURCHAN_PLUGIN_ID)
        four_e["lastGood"] = copy.deepcopy(four_e["active"])
        four_e["lastGood"]["candidateId"] = early12["pluginMeta"]["retainedInstall2CandidateId"]
        four_e["candidates"].extend([
            {
                "candidateId": early12["pluginMeta"]["retainedInstall2CandidateId"],
                "pluginId": runner.FOURCHAN_PLUGIN_ID,
                "artifact": None,
                "description": None,
                "isPresent": False,
                "problem": "missing",
                "candidatePath": "/tmp/install2",
            },
            {
                "candidateId": early12["pluginMeta"]["foreignLocalCandidateId"],
                "pluginId": runner.FOURCHAN_PLUGIN_ID,
                "artifact": None,
                "description": None,
                "isPresent": False,
                "problem": "missing",
                "candidatePath": "/tmp/foreign",
            },
        ])
        (epdir / "state.json").write_bytes(runner.encode_plugin_envelope(2, cleaned_doc))
        start1_sha = runner.sha256_file(epdir / "state.json")

        v113_runs = [
            _make_healthy_run(self.root / "runs" / "v1", "v113-full-start1"),
            _make_healthy_run(self.root / "runs" / "v2", "v113-full-start2"),
        ]
        early12_runs = [
            _make_healthy_run(self.root / "runs" / "e1", "early12-start1"),
            _make_healthy_run(self.root / "runs" / "e2", "early12-start2"),
        ]
        return v113, v113_runs, early12, early12_runs, start1_sha

    def test_all_7_gates_pass_on_valid_migrated_state_and_render_protocol(self) -> None:
        v113, v113_runs, early12, early12_runs, start1_sha = self._simulate_successful_upgrade()
        g1 = runner.verify_gate_1_profile_migrated(v113, v113_runs, early12, early12_runs)
        g2 = runner.verify_gate_2_journal_manifests_receipts(v113, early12)
        g3 = runner.verify_gate_3_endchan_magrathea(v113, early12)
        g4 = runner.verify_gate_4_plugin_candidates_cleaned(v113, early12, start1_sha)
        g5 = runner.verify_gate_5_booru_catalog(v113, early12)
        g6 = runner.verify_gate_6_settings_defaults(v113, early12)
        g7, file_counts = runner.verify_gate_7_no_data_loss(v113, early12)

        for gate in (g1, g2, g3, g4, g5, g6, g7):
            with self.subTest(gate=gate.gate_id):
                self.assertTrue(gate.passed, gate.errors)
        self.assertTrue(any("33 Booru-Tabs (v4)" in check for check in g5.checks), g5.checks)

        report = {
            "passed": True,
            "timestampUtc": "2026-12-05T16:30:00Z",
            "mode": "all",
            "profileSource": "checked-in-fixtures",
            "v113Package": None,
            "app120": {"executable": "/tmp/fake/MeowChan", "sha256": "0" * 64},
            "networkIsolated": True,
            "workDir": str(self.root),
            "gates": [g.to_dict() for g in (g1, g2, g3, g4, g5, g6, g7)],
            "fileCounts": file_counts,
            "runs": v113_runs + early12_runs,
        }
        md = runner.render_protocol_markdown(report)
        self.assertIn("BESTANDEN (PASS)", md)
        self.assertIn("Dateizählung vorher / nachher", md)
        self.assertIn("Endchan + magrathea", md)
        self.assertIn("33 Booru-Tabs (v4)", md)

    def test_gates_fail_closed_on_regressions(self) -> None:
        v113, v113_runs, early12, early12_runs, start1_sha = self._simulate_successful_upgrade()

        # A persistent empty inode is expected. An active lease must still fail Gate 1.
        lock_file = v113["workingProfile"] / ".meowchan-profile.lock"
        with lock_file.open("wb") as active_lease:
            fcntl.flock(active_lease.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.assertFalse(runner.verify_gate_1_profile_migrated(v113, v113_runs, early12, early12_runs).passed)
        self.assertTrue(runner.verify_gate_1_profile_migrated(v113, v113_runs, early12, early12_runs).passed)

        # Regression 2: 24h not migrated to 72h fails Gate 2 & Gate 6
        e_settings_path = early12["profile"] / "settings.json"
        orig_e_settings = e_settings_path.read_text(encoding="utf-8")
        bad_e_settings = json.loads(orig_e_settings)
        bad_e_settings["CompletedMediaVerificationHours"] = 24
        e_settings_path.write_text(json.dumps(bad_e_settings, indent=2) + "\n", encoding="utf-8")
        self.assertFalse(runner.verify_gate_2_journal_manifests_receipts(v113, early12).passed)
        self.assertFalse(runner.verify_gate_6_settings_defaults(v113, early12).passed)
        e_settings_path.write_text(orig_e_settings, encoding="utf-8")

        # Regression 3: Integrity permission leaked onto magrathea fails Gate 3
        bad_perm = json.loads(orig_e_settings)
        bad_perm["SourceMediaIntegrityPermissions"]["meowchan.source.endchan/magrathea"] = {
            "PluginOwnerId": runner.ENDCHAN_PLUGIN_ID,
            "SourceId": "magrathea",
            "AllowProviderSizeMd5Mismatch": True,
            "Revision": 1,
        }
        e_settings_path.write_text(json.dumps(bad_perm, indent=2) + "\n", encoding="utf-8")
        self.assertFalse(runner.verify_gate_3_endchan_magrathea(v113, early12).passed)
        e_settings_path.write_text(orig_e_settings, encoding="utf-8")

        # Regression 4: stale install1 candidate still present fails Gate 4
        ep_state = early12["profile"] / "plugin-state" / "state.json"
        orig_ep_bytes = ep_state.read_bytes()
        _, doc = runner.decode_plugin_envelope(ep_state)
        four_e = next(p for p in doc["profile"]["plugins"] if p["pluginId"] == runner.FOURCHAN_PLUGIN_ID)
        four_e["candidates"].append({
            "candidateId": early12["pluginMeta"]["staleInstall1CandidateId"],
            "pluginId": runner.FOURCHAN_PLUGIN_ID,
            "artifact": None,
            "description": None,
            "isPresent": False,
            "problem": "stale",
            "candidatePath": "/tmp/install1",
        })
        ep_state.write_bytes(runner.encode_plugin_envelope(2, doc))
        self.assertFalse(runner.verify_gate_4_plugin_candidates_cleaned(v113, early12, start1_sha).passed)
        ep_state.write_bytes(orig_ep_bytes)

        # Regression 5: booru-content-pending.json mutated fails Gate 5
        pending = early12["profile"] / "booru-content-pending.json"
        orig_pending = pending.read_bytes()
        pending.write_bytes(b"[]")
        self.assertFalse(runner.verify_gate_5_booru_catalog(v113, early12).passed)
        pending.write_bytes(orig_pending)

        # Regression 7: missing media file fails Gate 7
        media_backup = v113["mediaPath"].read_bytes()
        v113["mediaPath"].unlink()
        g7, _ = runner.verify_gate_7_no_data_loss(v113, early12)
        self.assertFalse(g7.passed)
        v113["mediaPath"].write_bytes(media_backup)

    def test_gate_5_enforces_booru_tabs_v4_envelope_and_tab_contents(self) -> None:
        v113, _, early12, _, _ = self._simulate_successful_upgrade()
        src_tabs_path = v113["sourceProfile"] / "booru-search-tabs.json"
        work_tabs_path = v113["workingProfile"] / "booru-search-tabs.json"
        orig_work_text = work_tabs_path.read_text(encoding="utf-8")
        base_doc = json.loads(orig_work_text)

        # Input remains the original 1.1.3 v1 fixture.
        self.assertEqual(src_tabs_path.read_bytes(), runner.BOORU_TABS_FIXTURE.read_bytes())
        self.assertEqual(json.loads(src_tabs_path.read_text(encoding="utf-8"))["version"], 1)

        # Key-only redaction of unverified legacy rows preserves the v4 envelope and row count.
        redacted_doc = copy.deepcopy(base_doc)
        redacted_doc["state"]["tabs"][17]["rows"] = [
            {"post": {"id": {"sourceId": "danbooru", "postId": row["post"]["id"]["postId"]}, "fields": 0}, "preview": None}
            for row in redacted_doc["state"]["tabs"][17]["rows"]
        ]
        work_tabs_path.write_text(json.dumps(redacted_doc) + "\n", encoding="utf-8")
        redacted_gate = runner.verify_gate_5_booru_catalog(v113, early12)
        self.assertTrue(redacted_gate.passed, redacted_gate.errors)

        # Wrong output versions (including stale v3 and unmigrated v1) must fail with a version error.
        for label, bad_doc in (
            ("stale-v3", {**copy.deepcopy(base_doc), "version": 3}),
            ("unmigrated-v1", json.loads(src_tabs_path.read_text(encoding="utf-8"))),
            ("old-v2", {**copy.deepcopy(base_doc), "version": 2}),
            ("future-v5", {**copy.deepcopy(base_doc), "version": 5}),
            ("string-version", {**copy.deepcopy(base_doc), "version": "4"}),
            ("float-version", {**copy.deepcopy(base_doc), "version": 4.0}),
            ("missing-version", {"state": copy.deepcopy(base_doc["state"])}),
        ):
            with self.subTest(case=label):
                work_tabs_path.write_text(json.dumps(bad_doc) + "\n", encoding="utf-8")
                gate = runner.verify_gate_5_booru_catalog(v113, early12)
                self.assertFalse(gate.passed)
                self.assertTrue(
                    any("unerwartete Version" in err and "statt 4" in err for err in gate.errors),
                    gate.errors,
                )

        # Extra top-level keys on a v4 envelope or non-object payloads must fail closed.
        for label, bad_payload in (
            ("extra-envelope-key", {**copy.deepcopy(base_doc), "providerId": "danbooru"}),
            ("non-object-json", []),
        ):
            with self.subTest(case=label):
                work_tabs_path.write_text(json.dumps(bad_payload) + "\n", encoding="utf-8")
                gate = runner.verify_gate_5_booru_catalog(v113, early12)
                self.assertFalse(gate.passed)

        # Valid v4 envelope with any content drift must fail closed.
        def _mutate_selection(doc: dict[str, object]) -> None:
            doc["state"]["activeIndex"] = 0  # type: ignore[index]

        def _mutate_order(doc: dict[str, object]) -> None:
            tabs = doc["state"]["tabs"]  # type: ignore[index]
            tabs[16], tabs[17] = tabs[17], tabs[16]

        def _mutate_query(doc: dict[str, object]) -> None:
            doc["state"]["tabs"][17]["query"] = "different_query"  # type: ignore[index]

        def _mutate_post_id(doc: dict[str, object]) -> None:
            doc["state"]["tabs"][17]["postId"] = "101"  # type: ignore[index]

        def _mutate_mode(doc: dict[str, object]) -> None:
            doc["state"]["tabs"][17]["mode"] = 1  # type: ignore[index]

        def _mutate_bool_mode(doc: dict[str, object]) -> None:
            doc["state"]["tabs"][17]["mode"] = False  # type: ignore[index]

        def _mutate_row_count(doc: dict[str, object]) -> None:
            doc["state"]["tabs"][17]["rows"] = doc["state"]["tabs"][17]["rows"][:1]  # type: ignore[index]

        def _mutate_empty_rows(doc: dict[str, object]) -> None:
            doc["state"]["tabs"][17]["rows"] = []  # type: ignore[index]

        for label, mutate in (
            ("active-selection", _mutate_selection),
            ("tab-order", _mutate_order),
            ("query", _mutate_query),
            ("post-id", _mutate_post_id),
            ("mode", _mutate_mode),
            ("bool-mode", _mutate_bool_mode),
            ("row-count", _mutate_row_count),
            ("empty-rows", _mutate_empty_rows),
        ):
            with self.subTest(case=label):
                mutated = copy.deepcopy(base_doc)
                mutate(mutated)
                work_tabs_path.write_text(json.dumps(mutated) + "\n", encoding="utf-8")
                gate = runner.verify_gate_5_booru_catalog(v113, early12)
                self.assertFalse(gate.passed)
                self.assertTrue(
                    any("Booru-Tabs v4 weichen" in err for err in gate.errors),
                    gate.errors,
                )

        # Restoring valid v4 output makes Gate 5 pass again.
        work_tabs_path.write_text(orig_work_text, encoding="utf-8")
        restored_gate = runner.verify_gate_5_booru_catalog(v113, early12)
        self.assertTrue(restored_gate.passed, restored_gate.errors)


class ShellEntrypointCliTests(unittest.TestCase):
    def test_prepare_only_end_to_end_via_bash_script(self) -> None:
        with tempfile.TemporaryDirectory(prefix="mc-acc-cli-", dir="/tmp") as tmp:
            out_dir = Path(tmp) / "out"
            res = subprocess.run(
                [str(SCRIPT_SH), "--prepare-only", "--output", str(out_dir)],
                capture_output=True,
                text=True,
                timeout=30,
                check=False,
            )
            self.assertEqual(res.returncode, 0, res.stderr + res.stdout)
            payload = json.loads((out_dir / "prepare-only.json").read_text(encoding="utf-8"))
            self.assertTrue(payload["passed"])
            self.assertGreaterEqual(payload["v113SourceFiles"], 8)
            self.assertGreaterEqual(payload["early12ProfileFiles"], 10)

            for case, expected_version in (
                ("v113-full/v113-profile", 1),
                ("early12-migration/early12-profile", 2),
            ):
                with self.subTest(case=case):
                    version, document = runner.decode_plugin_envelope(out_dir / case / "plugin-state" / "state.json")
                    self.assertEqual(version, expected_version)
                    profile = document["profile"] if version == 2 else document
                    for plugin in profile["plugins"]:
                        for item in [*plugin["candidates"], plugin["active"], plugin["lastGood"]]:
                            description = item["description"]
                            sources = description["sources"]
                            self.assertTrue(sources)
                            for declaration in [description, *sources]:
                                self.assertEqual(declaration["settings"], {"version": "1", "fields": []})
                            if "configuration" in item:
                                settings = {"schemaVersion": "1", "values": []}
                                self.assertEqual(item["configuration"]["pluginSettings"], settings)
                                self.assertEqual(
                                    item["configuration"]["sourceSettings"],
                                    {source["sourceId"]: settings for source in sources},
                                )
                    if version == 2:
                        fourchan, = profile["plugins"]
                        candidates = {c["candidateId"]: c for c in fourchan["candidates"]}
                        self.assertEqual(len(document["provenance"]), 2)
                        for proof in document["provenance"]:
                            description = candidates[proof["candidateId"]]["description"]
                            self.assertEqual(
                                proof["descriptionSha256"], runner.compiler_wire_hash(runner.sdk_json_bytes(description))
                            )

    def test_cli_refuses_personal_profile_path(self) -> None:
        res = subprocess.run(
            [str(SCRIPT_SH), "--prepare-only", "--output", str(Path.home() / ".oChan.1.2.0" / "bad")],
            capture_output=True,
            text=True,
            timeout=15,
            check=False,
        )
        self.assertEqual(res.returncode, 2)
        self.assertIn("personal profile", res.stderr)

    def test_private_xvfb_openbox_dbus_tray_quit_pipeline_real(self) -> None:
        missing = runner.check_xvfb_prerequisites()
        if missing:
            self.skipTest(f"Xvfb prerequisites unavailable: {missing}")
        with tempfile.TemporaryDirectory(prefix="mc-acc-xvfb-", dir="/tmp") as tmp:
            root = Path(tmp)
            profile = root / "profile"
            profile.mkdir()
            fake_app = root / "fake_meowchan.py"
            fake_app.write_text(
                "#!/usr/bin/python3\n"
                "import json, os, sys\n"
                "from pathlib import Path\n"
                "import dbus, dbus.service\n"
                "from dbus.mainloop.glib import DBusGMainLoop\n"
                "from gi.repository import GLib\n"
                "prof = Path(sys.argv[sys.argv.index('--profile') + 1])\n"
                "assert os.environ.get('MEOWCHAN_DISABLE_UPDATE_CHECK') == '1'\n"
                "assert os.environ.get('MEOWCHAN_DESKTOP_SMOKE_XVFB') == '1'\n"
                "assert os.environ.get('DISPLAY')\n"
                "DBusGMainLoop(set_as_default=True)\n"
                "bus = dbus.SessionBus()\n"
                "bus.request_name('org.meowchan.FakeApp')\n"
                "loop = GLib.MainLoop()\n"
                "class Item(dbus.service.Object):\n"
                "    @dbus.service.method('org.freedesktop.DBus.Properties', in_signature='ss', out_signature='v')\n"
                "    def Get(self, iface, prop):\n"
                "        if prop == 'Menu': return dbus.ObjectPath('/MenuBar')\n"
                "        raise dbus.exceptions.DBusException('unknown')\n"
                "class Menu(dbus.service.Object):\n"
                "    @dbus.service.method('com.canonical.dbusmenu', in_signature='i', out_signature='b')\n"
                "    def AboutToShow(self, item_id): return False\n"
                "    @dbus.service.method('com.canonical.dbusmenu', in_signature='iias', out_signature='u(ia{sv}av)')\n"
                "    def GetLayout(self, parent_id, depth, props):\n"
                "        items = [\n"
                "            dbus.Struct((dbus.Int32(1), dbus.Dictionary({'label': dbus.String('Open'), 'visible': dbus.Boolean(True)}, signature='sv'), dbus.Array([], signature='v')), signature='ia{sv}av'),\n"
                "            dbus.Struct((dbus.Int32(2), dbus.Dictionary({'type': dbus.String('separator'), 'visible': dbus.Boolean(True)}, signature='sv'), dbus.Array([], signature='v')), signature='ia{sv}av'),\n"
                "            dbus.Struct((dbus.Int32(3), dbus.Dictionary({'label': dbus.String('Beenden'), 'visible': dbus.Boolean(True)}, signature='sv'), dbus.Array([], signature='v')), signature='ia{sv}av'),\n"
                "        ]\n"
                "        return dbus.UInt32(1), (dbus.Int32(0), dbus.Dictionary({}, signature='sv'), dbus.Array(items, signature='v'))\n"
                "    @dbus.service.method('com.canonical.dbusmenu', in_signature='isvu', out_signature='')\n"
                "    def Event(self, item_id, event_id, data, ts):\n"
                "        if item_id == 3 and event_id == 'clicked':\n"
                "            print('[16:00:02 INF] Application shutdown finished after 0.1 s; window visible False.', flush=True)\n"
                "            GLib.idle_add(loop.quit)\n"
                "Item(bus, '/StatusNotifierItem')\n"
                "Menu(bus, '/MenuBar')\n"
                "watcher = bus.get_object('org.kde.StatusNotifierWatcher', '/StatusNotifierWatcher', introspect=False)\n"
                "watcher.RegisterStatusNotifierItem('org.meowchan.FakeApp', dbus_interface='org.kde.StatusNotifierWatcher')\n"
                "(prof / 'profile.json').write_text(json.dumps({'version': 1, 'state': 'ready'}), encoding='utf-8')\n"
                "print('[16:00:01 INF] Platform MeowChan 1.2.0 | os=Linux x64 | backend=Avalonia.X11', flush=True)\n"
                "print('[16:00:01 WRN] --accept-bundled-plugins is active.', flush=True)\n"
                "loop.run()\n",
                encoding="utf-8",
            )
            fake_app.chmod(0o755)
            use_net = runner.check_bwrap_unshare_net_available()
            result = runner.launch_in_private_xvfb(
                root / "run",
                ["/usr/bin/python3", str(fake_app), "--profile", str(profile), "--accept-bundled-plugins"],
                profile,
                timeout_s=20.0,
                settle_s=0.3,
                expect_profile_ready=True,
                ready_sentinels=["profile.json"],
                ready_log_markers=["--accept-bundled-plugins is active"],
                use_bwrap_net=use_net,
            )
            self.assertIsNone(result["error"], result)
            self.assertEqual(result["exitCode"], 0, result)
            self.assertTrue(result["ready"], result)
            self.assertTrue(result["trayRegistered"], result)
            self.assertEqual(result["shutdownMethod"], "dbus-tray-quit", result)
            self.assertIn("Beenden", str(result["shutdownDetail"]))


if __name__ == "__main__":
    unittest.main()
