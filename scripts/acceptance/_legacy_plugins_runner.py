#!/usr/bin/env python3
"""Acceptance runner for 'Alte Plugins' (1.1.x plugin fixtures, candidates & repair).

Invoked by scripts/acceptance/legacy-plugins.sh.
Drives the real built MeowChan 1.2.0 stand inside private silent Xvfb with isolated test profiles.
"""
from __future__ import annotations

import argparse
import copy
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import _helpers as h


FOURCHAN_ID = "meowchan.official.4chan"
DANBOORU_ID = "meowchan.official.danbooru"


def _stage_legacy_bundle(fixtures_dir: Path, release: str, plugin_name: str, dest_plugins_dir: Path,
                         manifest_override_name: str | None = None, tamper_dll: bool = False) -> tuple[Path, dict[str, object]]:
    src_plugins = fixtures_dir / release / "plugins"
    src_manifest = src_plugins / f"{plugin_name}.plugin.json"
    if not src_manifest.is_file():
        raise FileNotFoundError(f"1.1.x-Plugin-Manifest fehlt: {src_manifest}")
    manifest = json.loads(src_manifest.read_text(encoding="utf-8"))
    asm_rel = manifest["AssemblyRelativePath"]
    src_dll = src_plugins / asm_rel
    if not src_dll.is_file():
        raise FileNotFoundError(f"1.1.x-Plugin-DLL fehlt: {src_dll}")

    dest_plugins_dir.mkdir(parents=True, exist_ok=True)
    dest_dll = dest_plugins_dir / asm_rel
    dest_dll.parent.mkdir(parents=True, exist_ok=True)
    dll_bytes = src_dll.read_bytes()
    if tamper_dll:
        dll_bytes = dll_bytes + b"\x00TAMPERED-ACCEPTANCE-TEST"
    dest_dll.write_bytes(dll_bytes)

    dest_manifest = dest_plugins_dir / (manifest_override_name or src_manifest.name)
    dest_manifest.write_bytes(src_manifest.read_bytes())
    return dest_manifest, manifest


def _verify_fixture_lock(fixtures_dir: Path) -> tuple[bool, str]:
    lock_path = fixtures_dir / "releases.lock.json"
    if not lock_path.is_file():
        return False, f"releases.lock.json fehlt unter {fixtures_dir}"
    lock = json.loads(lock_path.read_text(encoding="utf-8"))
    checked = 0
    for rel in ("1.0.0", "1.1.0", "pre-account"):
        entry = lock.get(rel)
        if not entry:
            return False, f"Eintrag '{rel}' fehlt in releases.lock.json"
        for rel_file, expected_sha in entry.get("files", {}).items():
            if not rel_file.startswith("plugins/"):
                continue
            target = fixtures_dir / rel / rel_file
            if not target.is_file():
                return False, f"Fixture-Datei fehlt: {target}"
            actual = h.sha256_file(target)
            if actual != expected_sha:
                return False, f"SHA-256-Abweichung für {rel}/{rel_file}: {actual} != {expected_sha}"
            checked += 1
    return True, f"{checked} eingecheckte 1.0.0/1.1.0/pre-account-Plugin-Dateien gegen releases.lock.json verifiziert"


def _run_app(
    app_bin: str,
    profile: Path,
    log_path: Path,
    *,
    timeout_s: float,
    accept_bundled: bool,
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
    ]
    if screenshot_dir is not None:
        cmd.extend(["--screenshot-dir", str(screenshot_dir)])
    if accept_bundled:
        cmd.append("--app-arg=--accept-bundled-plugins")
    for act in actions or []:
        cmd.extend(["--action", act])
    return h.run_in_private_xvfb(cmd, timeout_s=timeout_s, log_path=log_path, profile=profile)


def _find_plugin(payload: dict[str, object], plugin_id: str) -> dict[str, object] | None:
    profile_obj = payload.get("profile") if "profile" in payload else payload
    for p in profile_obj.get("plugins", []):
        if p.get("pluginId") == plugin_id:
            return p
    return None


def _build_legacy_v1_state(
    *,
    legacy_candidate: dict[str, object],
    vanished_path: str,
    local_candidate: dict[str, object],
    base_configuration: dict[str, object],
) -> dict[str, object]:
    """Construct an authentic FormatVersion-1 PluginProfileSnapshot selecting a vanished 1.1.0 install path."""
    vanished_id = h.plugin_candidate_id(vanished_path)
    desc = copy.deepcopy(legacy_candidate["description"])
    art = copy.deepcopy(legacy_candidate["artifact"])

    # Narrow sourceSettings to only the sourceIds declared by the 1.1.0 description
    declared_sources = {s["sourceId"] for s in desc.get("sources", [])}
    src_settings = {
        k: v for k, v in (base_configuration.get("sourceSettings") or {}).items()
        if k in declared_sources
    }
    for s in desc.get("sources", []):
        sid = s["sourceId"]
        if sid not in src_settings:
            ver = (s.get("settings") or {}).get("version", 1)
            src_settings[sid] = {"version": ver, "values": {}}
    cfg = {
        "revision": base_configuration.get("revision") or "1",
        "pluginSettings": copy.deepcopy(base_configuration.get("pluginSettings") or {"version": 1, "values": {}}),
        "sourceSettings": src_settings,
    }

    vanished_cand = {
        "candidateId": vanished_id,
        "pluginId": FOURCHAN_ID,
        "artifact": art,
        "description": desc,
        "isPresent": True,
        "problem": None,
        "candidatePath": vanished_path,
    }
    local_cand = copy.deepcopy(local_candidate)
    local_cand["isPresent"] = True
    local_cand["problem"] = None

    release = {
        "candidateId": vanished_id,
        "artifact": art,
        "description": desc,
        "configuration": cfg,
    }
    return {
        "revision": 3,
        "plugins": [
            {
                "pluginId": FOURCHAN_ID,
                "enabled": True,
                "lifecycleRevision": 2,
                "selectedCandidateId": vanished_id,
                "active": release,
                "pending": None,
                "lastGood": release,
                "pinned": None,
                "candidates": [vanished_cand, local_cand],
                "problem": None,
            }
        ],
        "grants": [],
        "selectedSourceOwners": {sid: FOURCHAN_ID for sid in sorted(declared_sources)},
    }


def run_acceptance(args: argparse.Namespace) -> int:
    stand_info = h.resolve_stand(args.app_bin)
    app_bin = str(stand_info["app_bin"])
    output_dir = Path(args.output).resolve()
    h.assert_safe_path(output_dir)
    fixtures_dir = Path(args.fixtures_dir).resolve()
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

    # LP-01: Verify checked-in 1.1.x plugin fixtures
    lock_ok, lock_detail = _verify_fixture_lock(fixtures_dir)
    record("LP-01", "Integrität eingecheckter 1.1.x-Plugin-Fixtures (releases.lock.json)", lock_ok, lock_detail)
    if not lock_ok:
        _, md_path, _ = h.write_protocol(
            output_dir,
            suite_id="legacy-plugins",
            title="Abnahme Alte Plugins (1.1.x-Fixtures, Kandidaten & Reparatur)",
            stand_info=stand_info,
            checks=checks,
            artifacts=artifacts,
            notes=notes,
        )
        print(f"\nPrüfprotokoll geschrieben: {md_path}", flush=True)
        return 1

    work_dir = Path(tempfile.mkdtemp(prefix="mc120-lp-", dir="/tmp"))
    work_dir.chmod(0o700)

    try:
        # ------------------------------------------------------------------
        # Phase 1a: Bootstrap bundled 1.2.0 plugins, then load 1.1.0 FourChan & Danbooru fixtures into <profile>/plugins
        # ------------------------------------------------------------------
        p1_profile = work_dir / "p1-load-110"
        p1_downloads = work_dir / "p1-downloads"
        p1_downloads.mkdir(parents=True, exist_ok=True)
        h.write_settings_json(p1_profile, p1_downloads)
        h.write_ready_profile_manifest(p1_profile, p1_downloads)

        # First start without extra profile plugins selects and activates the delivered 1.2.0 builds (present.Length == 1).
        r1_boot = _run_app(
            app_bin,
            p1_profile,
            logs_dir / "p1-bootstrap-bundled.log",
            timeout_s=args.timeout,
            accept_bundled=True,
            dwell_s=4.5,
        )
        artifacts.append(str(logs_dir / "p1-bootstrap-bundled.log"))

        fc110_path, fc110_manifest = _stage_legacy_bundle(fixtures_dir, "1.1.0", "MeowChan.Plugin.FourChan", p1_profile / "plugins")
        db110_path, db110_manifest = _stage_legacy_bundle(fixtures_dir, "1.1.0", "MeowChan.Plugin.Danbooru", p1_profile / "plugins")

        r1 = _run_app(
            app_bin,
            p1_profile,
            logs_dir / "p1-load-110-fixtures.log",
            timeout_s=args.timeout,
            accept_bundled=True,
            dwell_s=6.0,
            actions=["key:ctrl+shift+x", "sleep:1.5", "shot:01-legacy-110-candidates.png"],
            screenshot_dir=shots_dir,
        )
        artifacts.extend([str(logs_dir / "p1-load-110-fixtures.log"), str(shots_dir / "01-legacy-110-candidates.png")])

        state1_path = p1_profile / "plugin-state" / "state.json"
        fc110_cand = None
        db110_cand = None
        fc120_active = None
        if state1_path.is_file():
            ver1, payload1 = h.read_plugin_state_envelope(state1_path)
            fc_plug = _find_plugin(payload1, FOURCHAN_ID)
            db_plug = _find_plugin(payload1, DANBOORU_ID)
            if fc_plug:
                fc120_active = fc_plug.get("active")
                for c in fc_plug.get("candidates", []):
                    if (c.get("artifact") or {}).get("assemblySha256") == fc110_manifest["AssemblySha256"]:
                        fc110_cand = c
            if db_plug:
                for c in db_plug.get("candidates", []):
                    if (c.get("artifact") or {}).get("assemblySha256") == db110_manifest["AssemblySha256"]:
                        db110_cand = c
        else:
            ver1 = -1

        lp02_ok = (
            r1_boot["returncode"] == 0
            and r1["returncode"] == 0
            and r1["cleanup_proven"]
            and ver1 == 2
            and fc110_cand is not None
            and fc110_cand.get("isPresent") is True
            and fc110_cand.get("problem") is None
            and (fc110_cand.get("description") or {}).get("sdkVersion") == "1.1.0"
            and db110_cand is not None
            and db110_cand.get("isPresent") is True
            and db110_cand.get("problem") is None
            and (db110_cand.get("description") or {}).get("sdkVersion") == "1.1.0"
            and fc120_active is not None
            and (fc120_active.get("description") or {}).get("sdkVersion") == "1.2.0"
        )
        record(
            "LP-02",
            "Phase 1a: 1.1.0-Fixtures (FourChan & Danbooru) im 1.2.0-Worker als Kandidaten geladen",
            lp02_ok,
            f"bootRc={r1_boot['returncode']}, rc={r1['returncode']}, stateVer={ver1}, fc110Sdk={(fc110_cand or {}).get('description', {}).get('sdkVersion')}, "
            f"db110Sdk={(db110_cand or {}).get('description', {}).get('sdkVersion')}, "
            f"bundledActiveSdk={(fc120_active or {}).get('description', {}).get('sdkVersion')}",
        )

        # ------------------------------------------------------------------
        # Phase 1b: Load pre-account (1.1.x) FourChan fixture into separate profile
        # ------------------------------------------------------------------
        p1b_profile = work_dir / "p1b-load-preaccount"
        p1b_downloads = work_dir / "p1b-downloads"
        p1b_downloads.mkdir(parents=True, exist_ok=True)
        h.write_settings_json(p1b_profile, p1b_downloads)
        h.write_ready_profile_manifest(p1b_profile, p1b_downloads)
        r1b_boot = _run_app(
            app_bin,
            p1b_profile,
            logs_dir / "p1b-bootstrap-bundled.log",
            timeout_s=args.timeout,
            accept_bundled=True,
            dwell_s=4.5,
        )
        artifacts.append(str(logs_dir / "p1b-bootstrap-bundled.log"))
        _, pre_manifest = _stage_legacy_bundle(fixtures_dir, "pre-account", "MeowChan.Plugin.FourChan", p1b_profile / "plugins")

        r1b = _run_app(
            app_bin,
            p1b_profile,
            logs_dir / "p1b-load-preaccount.log",
            timeout_s=args.timeout,
            accept_bundled=True,
            dwell_s=5.0,
        )
        artifacts.append(str(logs_dir / "p1b-load-preaccount.log"))
        pre_cand = None
        state1b_path = p1b_profile / "plugin-state" / "state.json"
        if state1b_path.is_file():
            _, payload1b = h.read_plugin_state_envelope(state1b_path)
            fc_pre = _find_plugin(payload1b, FOURCHAN_ID)
            if fc_pre:
                for c in fc_pre.get("candidates", []):
                    if (c.get("artifact") or {}).get("assemblySha256") == pre_manifest["AssemblySha256"]:
                        pre_cand = c
        lp03_ok = (
            r1b_boot["returncode"] == 0
            and r1b["returncode"] == 0
            and r1b["cleanup_proven"]
            and pre_cand is not None
            and pre_cand.get("isPresent") is True
            and pre_cand.get("problem") is None
            and (pre_cand.get("description") or {}).get("sdkVersion") == "1.1.0"
        )
        record(
            "LP-03",
            "Phase 1b: pre-account-1.1.x-Fixture (FourChan) im 1.2.0-Worker beschrieben & als Kandidat gelistet",
            lp03_ok,
            f"rc={r1b['returncode']}, preSdk={(pre_cand or {}).get('description', {}).get('sdkVersion')}, problem={(pre_cand or {}).get('problem')}",
        )

        # ------------------------------------------------------------------
        # Phase 2: Realistic 1.1.x V1 profile (missing old install path + foreign local candidate)
        # ------------------------------------------------------------------
        if fc110_cand is None or fc120_active is None:
            record("LP-04", "Phase 2a: V1->V2-Migration & Reparatur-Banner", False, "Übersprungen wegen fehlgeschlagener Phase 1a (kein 1.1.0-Kandidat).")
            record("LP-05", "Phase 2b: Reparatur/Neuwahl bestätigen", False, "Übersprungen wegen fehlgeschlagener Phase 1a.")
            record("LP-06", "Phase 2c: Neustart-Dauerhaftigkeit", False, "Übersprungen wegen fehlgeschlagener Phase 1a.")
        else:
            p2_source = work_dir / "p2-v11x-source"
            p2_downloads = work_dir / "p2-downloads"
            p2_downloads.mkdir(parents=True, exist_ok=True)
            h.write_settings_json(p2_source, p2_downloads)
            # Keep one local unowned candidate path recorded in V1 (also absent on disk, simulating foreign local path)
            foreign_local_path = str(work_dir / "foreign-local-v11x" / "CustomFourChan.plugin.json")
            foreign_local_cand = copy.deepcopy(fc110_cand)
            foreign_local_cand["candidatePath"] = foreign_local_path
            foreign_local_cand["candidateId"] = h.plugin_candidate_id(foreign_local_path)

            vanished_install_path = str(work_dir / "old-v113-install" / "plugins" / "MeowChan.Plugin.FourChan.plugin.json")
            v1_snapshot = _build_legacy_v1_state(
                legacy_candidate=fc110_cand,
                vanished_path=vanished_install_path,
                local_candidate=foreign_local_cand,
                base_configuration=fc120_active["configuration"],
            )
            v1_state_path = p2_source / "plugin-state" / "state.json"
            original_v1_bytes = h.write_plugin_state_envelope(v1_state_path, version=1, payload_obj=v1_snapshot)
            original_v1_sha = hashlib.sha256(original_v1_bytes).hexdigest()
            working_profile = Path(str(p2_source) + ".1.2.0") / "profile"
            ps_dir = working_profile / "plugin-state"
            pre_v2 = ps_dir / "state.pre-v2.json"
            pre_v2_sha = ps_dir / "state.pre-v2.json.sha256"
            cur_state_path = ps_dir / "state.json"

            # Step 2a: Launch 1.2.0 WITHOUT --accept-bundled-plugins
            # Note: p2_source has NO profile.json -> ProfileUpgrade migrates into <p2_source>.1.2.0/profile!
            r2a = _run_app(
                app_bin,
                p2_source,
                logs_dir / "p2a-v11x-no-autoaccept.log",
                timeout_s=args.timeout,
                accept_bundled=False,
                dwell_s=6.0,
                actions=[f"wait-file:{pre_v2_sha}|15", "shot:02-v11x-repair-banner.png"],
                screenshot_dir=shots_dir,
            )
            artifacts.extend([str(logs_dir / "p2a-v11x-no-autoaccept.log"), str(shots_dir / "02-v11x-repair-banner.png")])

            source_untouched = v1_state_path.is_file() and v1_state_path.read_bytes() == original_v1_bytes
            pre_v2_exact = pre_v2.is_file() and pre_v2.read_bytes() == original_v1_bytes and pre_v2_sha.is_file()
            ver2a, payload2a = h.read_plugin_state_envelope(cur_state_path) if cur_state_path.is_file() else (-1, {})
            fc2a = _find_plugin(payload2a, FOURCHAN_ID) if payload2a else None
            vanished_id = h.plugin_candidate_id(vanished_install_path)
            foreign_id = foreign_local_cand["candidateId"]
            vanished_row = next((c for c in (fc2a or {}).get("candidates", []) if c.get("candidateId") == vanished_id), None)
            foreign_row = next((c for c in (fc2a or {}).get("candidates", []) if c.get("candidateId") == foreign_id), None)

            lp04_ok = (
                r2a["returncode"] == 0
                and r2a["cleanup_proven"]
                and source_untouched
                and pre_v2_exact
                and ver2a == 2
                and fc2a is not None
                and fc2a.get("active") is None  # fail-closed: no silent unconfirmed reselection
                and vanished_row is not None
                and vanished_row.get("isPresent") is False
                and "missing from the startup inventory" in str(vanished_row.get("problem") or "")
                and foreign_row is not None
                and foreign_row.get("isPresent") is False
            )
            record(
                "LP-04",
                "Phase 2a: 1.1.x-V1-Profil ohne Auto-Accept sichert state.pre-v2.json, blockiert stilles Umschalten & erhält Alt-Kandidaten",
                lp04_ok,
                f"rc={r2a['returncode']}, working={working_profile.name}, sourceUntouched={source_untouched}, "
                f"preV2Exact={pre_v2_exact}, activeIsNull={(fc2a or {}).get('active') is None}, "
                f"vanishedMissing={vanished_row is not None and not vanished_row.get('isPresent')}, "
                f"foreignKept={foreign_row is not None}, origV1Sha={original_v1_sha[:12]}",
            )

            # Step 2b: Repair / accept bundled replacement (--accept-bundled-plugins)
            r2b = _run_app(
                app_bin,
                p2_source,
                logs_dir / "p2b-v11x-repair-accept.log",
                timeout_s=args.timeout,
                accept_bundled=True,
                dwell_s=6.0,
                actions=["key:ctrl+shift+x", "sleep:1.5", "shot:03-v11x-repaired.png"],
                screenshot_dir=shots_dir,
            )
            artifacts.extend([str(logs_dir / "p2b-v11x-repair-accept.log"), str(shots_dir / "03-v11x-repaired.png")])
            ver2b, payload2b = h.read_plugin_state_envelope(cur_state_path) if cur_state_path.is_file() else (-1, {})
            fc2b = _find_plugin(payload2b, FOURCHAN_ID) if payload2b else None
            pre_reselect = ps_dir / "state.pre-reselection.json"
            active2b = (fc2b or {}).get("active")
            out2b = str(r2b["output"])
            accept_logged = "--accept-bundled-plugins accepted bundled" in out2b and FOURCHAN_ID in out2b
            lp05_ok = (
                r2b["returncode"] == 0
                and r2b["cleanup_proven"]
                and ver2b == 2
                and pre_reselect.is_file()
                and accept_logged
                and active2b is not None
                and (active2b.get("description") or {}).get("sdkVersion") == "1.2.0"
                and (fc2b or {}).get("problem") is None
            )
            rev2b = ((payload2b.get("profile") or payload2b).get("revision")) if payload2b else None
            record(
                "LP-05",
                "Phase 2b: Reparatur/Neuwahl bestätigt gebündelten 1.2.0-Stand, legt state.pre-reselection.json an & aktiviert 4chan",
                lp05_ok,
                f"rc={r2b['returncode']}, preReselection={pre_reselect.is_file()}, acceptLogged={accept_logged}, "
                f"activeSdk={(active2b or {}).get('description', {}).get('sdkVersion')}, problem={(fc2b or {}).get('problem')}",
            )

            # Step 2c: Clean restart WITHOUT --accept-bundled-plugins (idempotence & persistence)
            r2c = _run_app(
                app_bin,
                p2_source,
                logs_dir / "p2c-v11x-clean-restart.log",
                timeout_s=args.timeout,
                accept_bundled=False,
                dwell_s=5.0,
            )
            artifacts.append(str(logs_dir / "p2c-v11x-clean-restart.log"))
            ver2c, payload2c = h.read_plugin_state_envelope(cur_state_path) if cur_state_path.is_file() else (-1, {})
            fc2c = _find_plugin(payload2c, FOURCHAN_ID) if payload2c else None
            active2c = (fc2c or {}).get("active")
            rev2c = ((payload2c.get("profile") or payload2c).get("revision")) if payload2c else None
            lp06_ok = (
                r2c["returncode"] == 0
                and r2c["cleanup_proven"]
                and ver2c == 2
                and active2c is not None
                and active2c.get("candidateId") == (active2b or {}).get("candidateId")
                and (active2c.get("description") or {}).get("sdkVersion") == "1.2.0"
                and (fc2c or {}).get("problem") is None
                and rev2c == rev2b
            )
            record(
                "LP-06",
                "Phase 2c: Zweitstart ohne --accept-bundled-plugins bleibt dauerhaft aktiv & revisionsstabil",
                lp06_ok,
                f"rc={r2c['returncode']}, activeSdk={(active2c or {}).get('description', {}).get('sdkVersion')}, "
                f"revBefore={rev2b}, revAfter={rev2c}",
            )

        # ------------------------------------------------------------------
        # Phase 3: Tampered 1.1.0 fixture DLL must be rejected fail-closed
        # ------------------------------------------------------------------
        p3_profile = work_dir / "p3-tampered-110"
        p3_downloads = work_dir / "p3-downloads"
        p3_downloads.mkdir(parents=True, exist_ok=True)
        h.write_settings_json(p3_profile, p3_downloads)
        h.write_ready_profile_manifest(p3_profile, p3_downloads)
        r3_boot = _run_app(
            app_bin,
            p3_profile,
            logs_dir / "p3-bootstrap-bundled.log",
            timeout_s=args.timeout,
            accept_bundled=True,
            dwell_s=4.5,
        )
        artifacts.append(str(logs_dir / "p3-bootstrap-bundled.log"))
        tampered_manifest_path, _ = _stage_legacy_bundle(
            fixtures_dir,
            "1.1.0",
            "MeowChan.Plugin.FourChan",
            p3_profile / "plugins",
            manifest_override_name="TamperedFourChan110.plugin.json",
            tamper_dll=True,
        )
        tampered_id = h.plugin_candidate_id(str(tampered_manifest_path))

        r3 = _run_app(
            app_bin,
            p3_profile,
            logs_dir / "p3-tampered-110.log",
            timeout_s=args.timeout,
            accept_bundled=True,
            dwell_s=5.0,
        )
        artifacts.append(str(logs_dir / "p3-tampered-110.log"))
        state3_path = p3_profile / "plugin-state" / "state.json"
        tampered_rejected = False
        bundled_healthy = False
        tampered_detail = ""
        if state3_path.is_file():
            _, payload3 = h.read_plugin_state_envelope(state3_path)
            all_plugins3 = (payload3.get("profile") or payload3).get("plugins", [])
            tampered_cands = [
                c for p in all_plugins3 for c in p.get("candidates", [])
                if c.get("candidateId") == tampered_id
            ]
            tampered_active = any(
                (p.get("active") or {}).get("candidateId") == tampered_id
                for p in all_plugins3
            )
            fc3 = _find_plugin(payload3, FOURCHAN_ID)
            bundled_healthy = bool(fc3 and (fc3.get("active") or {}).get("description", {}).get("sdkVersion") == "1.2.0")
            if not tampered_active and (
                not tampered_cands or all(c.get("problem") is not None and c.get("artifact") is None for c in tampered_cands)
            ):
                tampered_rejected = True
            tampered_detail = f"bootRc={r3_boot['returncode']}, tamperedActive={tampered_active}, candProblems={[c.get('problem') for c in tampered_cands]}, bundledHealthy={bundled_healthy}"
        lp07_ok = r3_boot["returncode"] == 0 and r3["returncode"] == 0 and r3["cleanup_proven"] and tampered_rejected and bundled_healthy
        record(
            "LP-07",
            "Phase 3: Manipulierte 1.1.0-Plugin-DLL wird fail-closed abgewiesen (Hash-Prüfung, gebündeltes Plugin bleibt gesund)",
            lp07_ok,
            f"rc={r3['returncode']}, {tampered_detail}",
        )

        # ------------------------------------------------------------------
        # Optional Phase 4: Native GUI repair & reselection checks via already-built DesktopSmoke
        # ------------------------------------------------------------------
        if args.smoke_assembly:
            smoke_runner = h.REPO_ROOT / "scripts" / "run-desktop-smoke.py"
            smoke_out = output_dir / "desktop-smoke-plugins"
            env_repair = dict(os.environ)
            env_repair["MEOWCHAN_STARTUP_PLUGIN_REPAIR_ONLY"] = "1"
            p_rep = subprocess.run(
                [sys.executable, str(smoke_runner), "--assembly", args.smoke_assembly, "--mode", "normal",
                 "--timeout", "180", "--output", str(smoke_out / "startup-plugin-repair")],
                env=env_repair,
                capture_output=True,
                text=True,
                check=False,
            )
            env_resel = dict(os.environ)
            env_resel["MEOWCHAN_PLUGIN_RESELECTION_ONLY"] = "1"
            p_res = subprocess.run(
                [sys.executable, str(smoke_runner), "--assembly", args.smoke_assembly, "--mode", "plugins",
                 "--timeout", "180", "--output", str(smoke_out / "plugin-reselection")],
                env=env_resel,
                capture_output=True,
                text=True,
                check=False,
            )
            artifacts.append(str(smoke_out))
            record(
                "LP-08",
                "Optional Phase 4: Native GUI-Reparatur- & Reselection-Modals (MeowChan.DesktopSmoke)",
                p_rep.returncode == 0 and p_res.returncode == 0,
                f"startup-plugin-repair rc={p_rep.returncode}, plugin-reselection rc={p_res.returncode}",
            )
        else:
            record(
                "LP-08",
                "Optional Phase 4: Native GUI-Reparatur- & Reselection-Modals (MeowChan.DesktopSmoke)",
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
        suite_id="legacy-plugins",
        title="Abnahme Alte Plugins (1.1.x-Fixtures, Kandidaten & Reparatur)",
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
    ap.add_argument("--fixtures-dir", required=True)
    ap.add_argument("--smoke-assembly")
    ap.add_argument("--timeout", type=float, default=120.0)
    ap.add_argument("--keep-work", action="store_true")
    return run_acceptance(ap.parse_args(argv))


if __name__ == "__main__":
    raise SystemExit(main())
