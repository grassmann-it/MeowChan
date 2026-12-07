#!/usr/bin/env python3
"""Self-test suite for MeowChan 1.2.0 acceptance scripts (strictly without dotnet build/test).

Validates:
- Bash syntax and CLI help/error handling of all scripts/acceptance/*.sh entrypoints
- Python compilation of all scripts/acceptance/*.py modules
- Hard path safety guard against real user/dogfood/repo paths
- Real unshare -r -m + 3 tmpfs mounts + mount --bind A->B->A volume & RelocationToken checks
- MediaStore v4 manifest / asset-ID compatibility against checked-in v1.1.3 fixture
- Checked-in 1.1.x plugin fixtures against releases.lock.json
- PluginProfileStore V1/V2 envelope round-trip & tamper detection
- Exact JSON schemas for settings.json, relocation journal, booru-content, booru-catalog,
  booru-search-tabs v3, and media-favorites v2
- Real private silent Xvfb execution + Openbox WM + audio muting + PGID cleanup proof
"""
from __future__ import annotations

import base64
import hashlib
import json
import os
from pathlib import Path
import py_compile
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
import uuid

ACC_DIR = Path(__file__).resolve().parent
REPO_ROOT = ACC_DIR.parent.parent
sys.path.insert(0, str(ACC_DIR))

import _booru_revocation_runner as br
import _drive_switch_runner as ds
import _helpers as h
import _legacy_plugins_runner as lp


class AcceptanceScriptsSelfTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = Path(tempfile.mkdtemp(prefix="mc120-selftest-", dir="/tmp"))
        self.tmp.chmod(0o700)

    def tearDown(self) -> None:
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_bash_syntax_and_python_compile(self) -> None:
        sh_files = sorted(ACC_DIR.glob("*.sh"))
        self.assertGreaterEqual(len(sh_files), 5)
        for sh_file in sh_files:
            res = subprocess.run(["bash", "-n", str(sh_file)], capture_output=True, text=True, check=False)
            self.assertEqual(res.returncode, 0, f"bash -n failed for {sh_file}: {res.stderr}")
            self.assertTrue(os.access(sh_file, os.X_OK), f"missing +x on {sh_file}")

        py_files = sorted(ACC_DIR.glob("*.py"))
        self.assertGreaterEqual(len(py_files), 5)
        for py_file in py_files:
            py_compile.compile(str(py_file), cfile=str(self.tmp / f"{py_file.stem}.pyc"), doraise=True)

    def test_cli_help_and_missing_stand_argument(self) -> None:
        entrypoints = [
            "drive-switch.sh",
            "legacy-plugins.sh",
            "booru-revocation.sh",
            "run-misc-acceptance.sh",
        ]
        for name in entrypoints:
            script = str(ACC_DIR / name)
            r_help = subprocess.run([script, "--help"], capture_output=True, text=True, check=False)
            self.assertEqual(r_help.returncode, 0, f"{name} --help failed: {r_help.stderr}")
            self.assertIn("Verwendung:", r_help.stdout)

            r_missing = subprocess.run([script], capture_output=True, text=True, check=False)
            self.assertEqual(r_missing.returncode, 2, f"{name} without args should exit 2, got {r_missing.returncode}")

    def test_safe_path_guard_blocks_protected_locations(self) -> None:
        home = Path.home()
        forbidden = [
            home / ".oChan.1.2.0",
            home / ".oChan.1.2.0" / "sub",
            home / ".oChan",
            home / "Desktop" / "oChan",
            home / "Desktop" / "oChan-120-dogfood",
            REPO_ROOT,
            REPO_ROOT / "scripts" / "acceptance",
        ]
        for bad in forbidden:
            with self.assertRaises(ValueError, msg=f"assert_safe_path must reject {bad}"):
                h.assert_safe_path(bad)
        # Isolated /tmp output dir must pass
        h.assert_safe_path(self.tmp / "out")

    def test_resolve_stand_with_mock_directory(self) -> None:
        stand = self.tmp / "mock-stand"
        (stand / "plugins").mkdir(parents=True)
        (stand / "plugin-worker").mkdir(parents=True)
        app_bin = stand / "MeowChan"
        worker_bin = stand / "plugin-worker" / "MeowChan.PluginWorker"
        for p in (app_bin, worker_bin):
            p.write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
            p.chmod(p.stat().st_mode | stat.S_IXUSR)

        info_dir = h.resolve_stand(str(stand))
        info_bin = h.resolve_stand(str(app_bin))
        self.assertEqual(info_dir["app_bin"], str(app_bin.resolve()))
        self.assertEqual(info_bin["app_bin"], str(app_bin.resolve()))
        self.assertEqual(len(str(info_dir["app_sha256"])), 64)
        self.assertEqual(info_dir["worker_bin"], str(worker_bin.resolve()))

    def test_compute_asset_id_matches_checked_in_v113_manifest(self) -> None:
        manifest_path = REPO_ROOT / "tests" / "MeowChan.DesktopTests" / "Fixtures" / "UpgradeProfiles" / "v113-media-manifest-v4.json"
        if not manifest_path.is_file():
            self.skipTest(f"Fixture not present: {manifest_path}")
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        for expected_asset_id, asset_obj in manifest["Assets"].items():
            entry = asset_obj["Entry"]
            computed = h.compute_asset_id(
                asset_obj["RequestedFileName"],
                entry["MediaIdentifier"],
                entry["FileName"],
                entry["Sha256"],
                entry["Variant"],
            )
            self.assertEqual(computed, expected_asset_id)

        png = h.make_solid_png(8, 6, (40, 120, 200))
        self.assertTrue(png.startswith(b"\x89PNG\r\n\x1a\n"))
        meta = h.write_v4_media_entry(self.tmp / "media", "sample.png", "1001", "https://example.test/sample.png", png)
        self.assertEqual(len(base64.b64decode(str(meta["md5"]))), 16)
        self.assertEqual(len(str(meta["sha256"])), 64)

    def test_checked_in_legacy_plugin_fixtures_match_lockfile(self) -> None:
        fixtures_dir = REPO_ROOT / "tests" / "MeowChan.PluginRuntime.Tests" / "Fixtures" / "LegacyCompatibility"
        ok, detail = lp._verify_fixture_lock(fixtures_dir)
        self.assertTrue(ok, detail)

    def test_plugin_state_envelope_roundtrip_and_tamper_detection(self) -> None:
        state_path = self.tmp / "plugin-state" / "state.json"
        payload = {"revision": 1, "plugins": [], "grants": [], "selectedSourceOwners": {}}
        raw = h.write_plugin_state_envelope(state_path, version=1, payload_obj=payload)
        env = json.loads(raw.decode("utf-8"))
        self.assertEqual(env["version"], 1)
        self.assertEqual(env["sha256"], env["sha256"].upper())

        ver, decoded = h.read_plugin_state_envelope(state_path)
        self.assertEqual(ver, 1)
        self.assertEqual(decoded, payload)

        # Tamper SHA-256 -> must fail closed
        env["sha256"] = "0" * 64
        state_path.write_text(json.dumps(env), encoding="utf-8")
        with self.assertRaises(ValueError):
            h.read_plugin_state_envelope(state_path)

    def test_unshare_tmpfs_volume_ids_and_bind_mount_swap(self) -> None:
        if shutil.which("unshare") is None:
            self.skipTest("unshare not available")
        probe = """
import json, pathlib, subprocess, sys
sys.path.insert(0, %r)
import _helpers as h

base = pathlib.Path(%r)
a, b, c = base / "a", base / "b", base / "c"
mnt = base / "mnt"
for d in (a, b, c, mnt):
    d.mkdir(parents=True, exist_ok=True)
subprocess.run(["mount", "-t", "tmpfs", "-o", "size=8M", "va", str(a)], check=True)
subprocess.run(["mount", "-t", "tmpfs", "-o", "size=8M", "vb", str(b)], check=True)
subprocess.run(["mount", "-t", "tmpfs", "-o", "size=8M", "vc", str(c)], check=True)

va = h.read_linux_volume_identity(a)
vb = h.read_linux_volume_identity(b)
vc = h.read_linux_volume_identity(c)

subprocess.run(["mount", "--bind", str(a), str(mnt)], check=True)
(mnt / "dl").mkdir()
tok_a1 = h.capture_relocation_token(mnt / "dl")
m1 = h.read_linux_volume_identity(mnt / "dl")
subprocess.run(["umount", str(mnt)], check=True)

subprocess.run(["mount", "--bind", str(b), str(mnt)], check=True)
(mnt / "dl").mkdir()
m2 = h.read_linux_volume_identity(mnt / "dl")
subprocess.run(["umount", str(mnt)], check=True)

subprocess.run(["mount", "--bind", str(a), str(mnt)], check=True)
tok_a2 = h.capture_relocation_token(mnt / "dl")
m3 = h.read_linux_volume_identity(mnt / "dl")
subprocess.run(["umount", str(mnt)], check=True)

print(json.dumps({
    "va": va, "vb": vb, "vc": vc,
    "m1": m1, "m2": m2, "m3": m3,
    "tok_a1": tok_a1, "tok_a2": tok_a2,
}))
""" % (str(ACC_DIR), str(self.tmp / "ns"))
        res = subprocess.run(
            ["unshare", "-r", "-m", sys.executable, "-c", probe],
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(res.returncode, 0, f"unshare probe failed: {res.stderr}")
        data = json.loads(res.stdout)
        self.assertEqual(len({data["va"], data["vb"], data["vc"]}), 3)
        self.assertEqual(data["m1"], data["va"])
        self.assertEqual(data["m2"], data["vb"])
        self.assertEqual(data["m3"], data["va"])
        self.assertEqual(len(data["tok_a1"]), 67)
        self.assertEqual(data["tok_a1"], data["tok_a2"])

    def test_relocation_token_uses_pal_device_and_inode(self) -> None:
        status = self.tmp.stat()
        token = h.capture_relocation_token(self.tmp)
        self.assertEqual([status.st_dev, status.st_ino, 0, 0], [int(field, 16) for field in token.split("-")])
        link = self.tmp / "linked-directory"
        link.symlink_to(self.tmp, target_is_directory=True)
        with self.assertRaises(ValueError):
            h.capture_relocation_token(link)

    def test_ready_profile_manifest_names_the_real_profile_and_download_root(self) -> None:
        downloads = self.tmp / "downloads"
        h.write_settings_json(self.tmp, downloads)
        identity_path, manifest_path = h.write_ready_profile_manifest(self.tmp, downloads)
        identity = json.loads(identity_path.read_text(encoding="utf-8"))
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        self.assertEqual(identity["id"], manifest["profileId"])
        self.assertEqual("ready", manifest["state"])
        self.assertEqual([str(downloads)], manifest["externalMediaRoots"])
        self.assertEqual(13, manifest["parts"]["archive.db"]["version"])

    def test_drive_switch_and_booru_json_schemas(self) -> None:
        # 1. Relocation journal schema & DownloadRootBinding key
        profile = self.tmp / "prof"
        src_root = self.tmp / "src"
        src_dir = src_root / "4chan" / "g" / "123"
        dst_root = self.tmp / "dst"
        stage_dir = dst_root / ".meowchan-relocation-part-stage"
        for d in (profile, src_dir, stage_dir):
            d.mkdir(parents=True, exist_ok=True)
        png = h.make_solid_png(4, 4, (10, 20, 30))
        meta = h.write_v4_media_entry(src_dir, ds.MEDIA_FILE, ds.MEDIA_ID, ds.MEDIA_URL, png)
        journal = ds._make_relocation_journal(
            profile=profile,
            source_root=src_root,
            source_dir=src_dir,
            target_root=dst_root,
            stage_dir=stage_dir,
            stage_id=ds.STAGE_ID_COPYING,
            media_meta=meta,
            state=0,
            copied=False,
            switching=False,
            include_volumes=False,
            target_volume=None,
            profile_volume=None,
        )
        self.assertEqual(journal["version"], 1)
        self.assertNotIn("targetVolume", journal)
        self.assertEqual(len(str(journal["profileIdentity"])), 67)
        self.assertEqual(journal["current"]["files"][0]["sha256"], str(meta["sha256"]).upper())

        # Ensure _drive_switch_runner uses DownloadRootBinding (matching Config.cs JsonPropertyName)
        ds_source = (ACC_DIR / "_drive_switch_runner.py").read_text(encoding="utf-8")
        self.assertIn("DownloadRootBinding", ds_source)
        self.assertNotIn("StoredDownloadRoot", ds_source)

        # 2. Booru content / catalog / tabs v3 / favorites v2 schemas
        bprof = self.tmp / "bprof"
        bdl = self.tmp / "bdl"
        bprof.mkdir()
        bdl.mkdir()
        posts_meta = {
            pid: h.write_v4_media_entry(bdl / "danbooru" / pid, f"{pid}.png", f"booru-danbooru-{pid}",
                                        f"https://cdn.donmai.us/original/{pid}.png", png, f"{pid}.png")
            for pid in ("123", "124", "125")
        }
        c_path = br._write_booru_content(bprof, revision=1, active_profile_id=br.DEFAULT_PROFILE_ID)
        c_doc = json.loads(c_path.read_text(encoding="utf-8"))
        self.assertEqual(c_doc["schemaVersion"], 2)
        self.assertEqual(c_doc["profiles"][0]["settings"]["maximumRating"], "explicit")
        self.assertEqual(c_doc["profiles"][1]["settings"]["maximumRating"], "general")
        self.assertEqual(c_doc["profiles"][1]["settings"]["sensitivePreviewTreatment"], "hide")

        cat_path = br._write_booru_catalog(bprof, posts_meta, bdl)
        cat_doc = json.loads(cat_path.read_text(encoding="utf-8"))
        self.assertEqual(cat_doc["schemaVersion"], 2)
        self.assertEqual(len(cat_doc["posts"]), 4)
        for rec in cat_doc["posts"]:
            fields = {f.strip() for f in rec["post"]["fields"].split(",")}
            self.assertTrue({"CreatedAt", "Rating", "Score", "FavoriteCount", "Tags", "Media"}.issubset(fields))
            self.assertNotIn("instanceId", rec)
            if rec["originalIntent"] == "Requested":
                self.assertEqual(rec["originalOutputRoot"], os.path.realpath(str(bdl)).rstrip("/"))
            else:
                self.assertNotIn("originalOutputRoot", rec)

        t_path = br._write_booru_search_tabs(bprof, {"123": png, "124": png, "125": png})
        tabs = br._inspect_tabs(t_path)
        self.assertEqual(sorted(tabs.keys()), ["tab0:123", "tab0:124", "tab0:125", "tab1:125"])
        self.assertTrue(all(v["hasPreview"] for v in tabs.values()))

        fav_path = br._write_media_favorites(bprof, posts_meta)
        fav_doc = json.loads(fav_path.read_text(encoding="utf-8"))
        self.assertEqual(fav_doc["Version"], 2)
        self.assertTrue(uuid.UUID(fav_doc["InstanceId"]))
        self.assertGreaterEqual(fav_doc["Revision"], 1)
        for entry in fav_doc["Entries"]:
            sha = entry["Key"]["Sha256"]
            self.assertEqual(len(sha), 64)
            self.assertEqual(sha, sha.lower())

    def test_protocol_writer_pass_and_fail(self) -> None:
        stand_info = {
            "app_bin": "/mock/MeowChan",
            "app_dir": "/mock",
            "app_sha256": "a" * 64,
            "plugins_dir": "/mock/plugins",
            "worker_bin": "/mock/MeowChan.PluginWorker",
        }
        out_pass = self.tmp / "proto-pass"
        jp, mp, ok = h.write_protocol(
            out_pass,
            suite_id="selftest-pass",
            title="Selbsttest PASS",
            stand_info=stand_info,
            checks=[
                {"id": "ST-01", "name": "Check 1", "status": "PASS", "detail": "ok"},
                {"id": "ST-02", "name": "Check 2", "status": "SKIP", "detail": "optional"},
            ],
            artifacts=[],
            notes=["Hinweis"],
        )
        self.assertTrue(ok)
        self.assertTrue(jp.is_file() and mp.is_file())
        self.assertEqual(json.loads(jp.read_text(encoding="utf-8"))["overall"], "PASS")
        self.assertIn("BESTANDEN", mp.read_text(encoding="utf-8"))

        out_fail = self.tmp / "proto-fail"
        _, mp2, ok2 = h.write_protocol(
            out_fail,
            suite_id="selftest-fail",
            title="Selbsttest FAIL",
            stand_info=stand_info,
            checks=[{"id": "ST-01", "name": "Check 1", "status": "FAIL", "detail": "boom"}],
            artifacts=[],
            notes=[],
        )
        self.assertFalse(ok2)
        self.assertIn("FEHLGESCHLAGEN", mp2.read_text(encoding="utf-8"))

    def test_private_silent_xvfb_isolation_and_pgid_cleanup(self) -> None:
        if shutil.which("xvfb-run") is None or shutil.which("openbox") is None:
            self.skipTest("xvfb-run/openbox not installed")
        marker = self.tmp / "xvfb-marker.json"
        inner = """
import json, os, pathlib, subprocess, sys
xprop = subprocess.run(["xprop", "-root", "_NET_SUPPORTING_WM_CHECK"], capture_output=True, text=True, check=False)
info = {
    "display": os.environ.get("DISPLAY"),
    "wayland": os.environ.get("WAYLAND_DISPLAY"),
    "pulse": os.environ.get("PULSE_SERVER"),
    "pipewire": os.environ.get("PIPEWIRE_REMOTE"),
    "sdl": os.environ.get("SDL_AUDIODRIVER"),
    "alsa": os.environ.get("ALSA_CONFIG_PATH"),
    "update_disabled": os.environ.get("MEOWCHAN_DISABLE_UPDATE_CHECK"),
    "motion": os.environ.get("MEOWCHAN_MOTION"),
    "xprop_rc": xprop.returncode,
    "xprop_out": xprop.stdout.strip(),
}
pathlib.Path(%r).write_text(json.dumps(info), encoding="utf-8")
""" % str(marker)
        log_path = self.tmp / "xvfb.log"
        res = h.run_in_private_xvfb(
            [sys.executable, "-c", inner],
            timeout_s=30.0,
            log_path=log_path,
            profile=self.tmp / "xvfb-prof",
        )
        self.assertEqual(res["returncode"], 0, f"private Xvfb failed:\n{res['output']}")
        self.assertTrue(res["cleanup_proven"], f"PGID cleanup failed:\n{res['output']}")
        self.assertTrue(marker.is_file())
        info = json.loads(marker.read_text(encoding="utf-8"))
        self.assertTrue(str(info["display"]).startswith(":"))
        self.assertIsNone(info["wayland"])
        self.assertTrue(str(info["pulse"]).startswith("unix:") and "disabled-pulse" in str(info["pulse"]))
        self.assertEqual(info["pipewire"], "disabled-private-no-server")
        self.assertEqual(info["sdl"], "dummy")
        self.assertTrue(info["alsa"])
        self.assertEqual(info["update_disabled"], "1")
        self.assertEqual(info["motion"], "off")
        self.assertEqual(info["xprop_rc"], 0)
        self.assertIn("_NET_SUPPORTING_WM_CHECK", info["xprop_out"])


if __name__ == "__main__":
    unittest.main()
