#!/usr/bin/python3
"""Capture the 1.2.0 release tour from a curated, disposable Linux RC profile."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time
import uuid

sys.dont_write_bytecode = True
from rc_screenshot_scenes import SCENES, CaptureError, run_scene

SCRIPT = Path(__file__).resolve()
ROOT = SCRIPT.parents[2]
ARTIFACTS = ROOT / "artifacts"
DEFAULT_OUTPUT = ARTIFACTS / "screenshots-1.2.0"
SEED_MARKER = ".meowchan-rc-screenshot-seed.json"
SEED_DIRS = ("profile", "downloads", "media", "cache")
PRIVATE_DIRS = ("home", "config", "cache", "data", "state", "runtime")
SESSION_RC = "/rc/MeowChan"
TOOLS = ("bwrap", "dbus-run-session", "xvfb-run", "Xvfb", "xauth", "openbox",
         "xprop", "xdotool", "gdbus", "import", "fc-match")


def read_json(path):
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                raise CaptureError(f"Duplicate JSON key: {key}")
            result[key] = value
        return result

    return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=pairs)


def read_plan_file(path):
    status = path.lstat()
    if not stat.S_ISREG(status.st_mode) or status.st_nlink != 1:
        raise CaptureError(f"Expected a regular, private file: {path}")
    return read_json(path)


def write_json(path, value):
    pending = path.with_suffix(".tmp")
    pending.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    pending.replace(path)


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def artifact_path(path):
    resolved = path.resolve()
    # Check before creating anything. artifacts itself must also be in this checkout.
    if not resolved.is_relative_to(ARTIFACTS) or resolved == ARTIFACTS:
        raise CaptureError(f"Path must be below {ARTIFACTS}: {path}")
    if any("dogfood" in part.casefold() or part.casefold().startswith((".ochan", ".meowchan"))
           for part in resolved.relative_to(ARTIFACTS).parts):
        raise CaptureError(f"Use a dedicated RC screenshot path: {path}")
    return resolved


def checked_tree(directory):
    if directory.is_symlink() or not directory.is_dir():
        raise CaptureError(f"Expected a regular directory: {directory}")
    for parent, directories, files in os.walk(directory, followlinks=False):
        for name in directories + files:
            path = Path(parent) / name
            mode = path.lstat()
            if stat.S_ISDIR(mode.st_mode):
                continue
            if not stat.S_ISREG(mode.st_mode) or mode.st_nlink != 1:
                raise CaptureError(f"Seed contains a link or special file: {path}")


def verify_media(data, scene, seed):
    measures = {}
    seen = set()
    for entry in data.get("images", []):
        filename = Path(entry["file"])
        if filename.is_absolute() or ".." in filename.parts or not filename.parts or filename.parts[0] not in SEED_DIRS:
            raise CaptureError(f"Scene {scene}: reference must be inside the seed: {filename}")
        checksum = sha256(seed / filename)
        if checksum != entry["sha256"]:
            raise CaptureError(f"Scene {scene}: SHA-256 mismatch for {filename}")
        if entry["key"] in seen:
            raise CaptureError(f"Scene {scene}: duplicate image key {entry['key']}")
        seen.add(entry["key"])
        measures[entry["key"]] = checksum
    return measures


def frozen_seed_id(directory):
    fingerprint = hashlib.sha256()
    files = sorted(path for path in directory.rglob("*") if path.is_file())
    for path in files:
        fingerprint.update(os.fsencode(path.relative_to(directory)) + b"\0")
        fingerprint.update(bytes.fromhex(sha256(path)))
    return fingerprint.hexdigest()


def check_booru_limit(seed):
    rules = read_json(seed / "profile/booru-content.json")
    if rules.get("schemaVersion") == 1:
        settings = rules["settings"]
    elif rules.get("schemaVersion") == 2:
        active = rules["activeProfileId"]
        settings, = [profile["settings"] for profile in rules["profiles"] if profile["id"] == active]
    else:
        raise CaptureError("Unknown Booru content rules version")
    if settings.get("maximumRating") != "general":
        raise CaptureError("The frozen Booru content limit must be General only")


def check_shared_media(prepared):
    groups = ((("01", "stage"), ("07", "stage"), ("12", "original")),
              (("03", "stage"), ("04", "stage")))
    for group in groups:
        identifiers = set()
        for number, key in group:
            if number in prepared:
                data = prepared[number]
                source = data["source"]
                image = next(image for image in data["images"] if image["key"] == key)
                identifiers.add((source["board"], source["thread"], source["post"], image["sha256"]))
        if len(identifiers) > 1:
            raise CaptureError(f"These scenes must share the same source post and media: {group}")


def update_settings(directory, scene):
    path = directory / "profile/settings.json"
    values = read_json(path) if path.exists() else {}
    width, height = scene.size
    overrides = dict(
        Theme="Dark", Language=scene.language, Animations="Off", WorkspaceMode="Advanced",
        WindowWidth=width, WindowHeight=height, WindowMaximized=False, WorkViewNoticePending=False,
        LastWorkspacePage="downloads", DownloadPath="/capture/downloads", ShowBooruTools=True,
        RestoreBooruSearchTabs=True, ThreadPreviewPlacement="Auto",
        DownloadsDetailsDockSize="Custom", DownloadsDetailsDockHeight=400,
        DownloadsInspectorDockWidth=800 if scene.number == "05" else 700,
        InspectorStartupTab="Media" if scene.number == "05" else "Posts",
        InspectorPostLimit=24, InspectorSplitMode="On" if scene.number == "04" else "Off",
        GalleryOverlayControls=False, GalleryFitMode="Fit", MediaBooruMode=False,
        MediaLayout="size=m;panel=0" if scene.number == "06" else "size=m;pwidth=620",
        BooruPageView="Gallery" if scene.number.startswith("02") else "Grid",
        BooruGalleryDockOpen=True, BooruGalleryDockView="Tiles", BooruGalleryDockHeight=360,
    )
    # Config reads case-insensitively. Replace existing spellings to avoid two active keys.
    changed = {key.casefold() for key in overrides}
    values = {key: value for key, value in values.items() if key.casefold() not in changed}
    values.update(overrides)
    # A per-work-view override wins over the base mini-reader setting.
    layouts = next((value for key, value in values.items() if key.casefold() == "layoutprofiles"), {})
    for layout in layouts.values():
        for key in list(layout):
            if key.casefold() == "inspectorsplitmodeoverride":
                del layout[key]
    write_json(path, values)


def require_tools(prepare):
    tools = (*TOOLS, "x0vncserver") if prepare else TOOLS
    missing = [name for name in tools if not shutil.which(name, path="/usr/bin:/bin")]
    if missing:
        raise CaptureError("Missing tools: " + ", ".join(missing))


def sandbox(work, rc, action, *options):
    # The RC only sees its own bundle, the disposable work area, and system dependencies.
    # In particular no mount contains the host HOME, host X11 sockets or host session bus.
    command = ["/usr/bin/bwrap", "--clearenv", "--die-with-parent", "--unshare-pid", "--unshare-ipc",
               "--unshare-uts", "--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp",
               "--perms", "1777", "--dir", "/tmp/.X11-unix",
               "--ro-bind", "/usr", "/usr", "--bind", str(work), "/capture",
               "--ro-bind", str(rc.parent), "/rc", "--ro-bind", str(SCRIPT.parent), "/checkout/scripts/ui",
               "--ro-bind", str(ROOT / "scripts/with-isolated-window-manager.py"), "/window-manager.py",
               "--chdir", "/capture"]
    for path in ("/bin", "/sbin", "/lib", "/lib64", "/lib32"):
        if os.path.islink(path):
            command += ["--symlink", os.readlink(path), path]
        elif os.path.isdir(path):
            command += ["--ro-bind", path, path]
    for path in ("/etc/fonts", "/etc/ld.so.cache", "/etc/localtime", "/etc/passwd", "/etc/group",
                 "/var/cache/fontconfig", "/etc/xdg/openbox/menu.xml"):
        command += ["--ro-bind-try", path, path]
    command += ["--ro-bind", str(work / "machine-id"), "/etc/machine-id"]
    if action == "prepare":
        for path in ("/etc/nsswitch.conf", "/etc/resolv.conf", "/etc/hosts", "/etc/ssl", "/etc/ca-certificates"):
            command += ["--ro-bind-try", path, path]
    else:
        command += ["--unshare-net"]
        # AT-SPI falls back to dbus-daemon when the broker is unavailable.
        # The broker would otherwise try to open the unmounted host journal.
        if Path("/usr/bin/dbus-broker-launch").exists():
            command += ["--ro-bind", "/dev/null", "/usr/bin/dbus-broker-launch"]
    environment = {
        "PATH": "/usr/bin:/bin", "HOME": "/capture/home", "TMPDIR": "/tmp", "LANG": "C.UTF-8",
        "TZ": "UTC", "XDG_SESSION_TYPE": "x11", "GDK_BACKEND": "x11", "LIBGL_ALWAYS_SOFTWARE": "1",
        "AVALONIA_GLOBAL_SCALE_FACTOR": "1", "MEOWCHAN_DISABLE_UPDATE_CHECK": "1",
        "MEOWCHAN_DESKTOP_SMOKE_XVFB": "1", "MEOWCHAN_MOTION": "off", "NO_AT_BRIDGE": "0",
    }
    environment.update({f"XDG_{key}_HOME": f"/capture/{key.lower()}" for key in ("CONFIG", "CACHE", "DATA", "STATE")})
    environment["XDG_RUNTIME_DIR"] = "/capture/runtime"
    for key, value in environment.items():
        command += ["--setenv", key, value]
    command += ["--", "dbus-run-session", "--config-file=/capture/bus.conf", "--",
                "xvfb-run", "--auto-servernum", "--error-file=/dev/stderr",
                "--server-args=-screen 0 2560x1440x24 -dpi 96 -nolisten tcp -nolisten local -extension GLX",
                sys.executable, "/window-manager.py", "--", sys.executable,
                f"/checkout/scripts/ui/{SCRIPT.name}", "--session", action, *options]
    return command


def private_environment(work):
    for name in PRIVATE_DIRS:
        (work / name).mkdir(mode=0o700, exist_ok=True)
    (work / "machine-id").write_text(uuid.uuid4().hex + "\n", encoding="ascii")
    (work / "bus.conf").write_text(
        '<busconfig><type>session</type><listen>unix:path=/capture/runtime/session</listen>'
        '<auth>EXTERNAL</auth><policy context="default"><allow send_destination="*"/>'
        '<allow receive_sender="*"/><allow own="*"/></policy></busconfig>', encoding="utf-8")


def invoke_session(command, log, timeout=None):
    process = subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
    try:
        return process.wait(timeout=timeout)
    finally:
        if process.poll() is None:
            # bwrap tears down its PID namespace when its parent exits.
            os.killpg(process.pid, signal.SIGTERM)
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                os.killpg(process.pid, signal.SIGKILL)
                process.wait()


def start_accessibility():
    # The private D-Bus configuration has no service activation directories.
    def atspi_executable(name):
        for directory in ("/usr/lib", "/usr/libexec", "/usr/lib/at-spi2-core"):
            path = Path(directory) / name
            if path.is_file():
                return path
        raise CaptureError(f"Missing accessibility service: {name}")

    registry = atspi_executable("at-spi2-registryd")
    launcher = subprocess.Popen([atspi_executable("at-spi-bus-launcher"), "--launch-immediately",
                                 "--a11y=1", "--screen-reader=1"])
    try:
        for _ in range(30):
            answer = subprocess.run(
                ["gdbus", "call", "--session", "--dest", "org.a11y.Bus",
                 "--object-path", "/org/a11y/bus", "--method", "org.a11y.Bus.GetAddress"],
                capture_output=True, text=True, timeout=2)
            match = re.search(r"'(unix:[^']+)'", answer.stdout)
            if match:
                os.environ["AT_SPI_BUS_ADDRESS"] = match[1]
                return launcher, subprocess.Popen([registry])
            time.sleep(0.1)
        raise CaptureError("Private AT-SPI bus did not start")
    except BaseException:
        launcher.terminate()
        raise


def session(action, *options):
    private = Path("/capture")
    if (os.environ.get("HOME") != "/capture/home"
            or not os.environ.get("DBUS_SESSION_BUS_ADDRESS", "").startswith("unix:path=/capture/runtime/session,")
            or not os.environ.get("DISPLAY") or not Path("/rc/MeowChan").is_file()):
        raise CaptureError("A runner-owned Xvfb/D-Bus session is required")
    helper = []
    app = None
    try:
        if action == "prepare":
            helper.append(subprocess.Popen(
                ["x0vncserver", "-display", os.environ["DISPLAY"], "-rfbport", "-1",
                 "-rfbunixpath", "/capture/runtime/viewer.sock", "-rfbunixmode", "0600", "-SecurityTypes", "None"]))
        else:
            helper.extend(start_accessibility())
        app = subprocess.Popen([SESSION_RC, "--profile", "/capture/profile"])
        if action == "prepare":
            status = app.wait()
            write_json(private / "result.json", {"appExit": status})
            return status
        number, raw_timeout = options
        scene = SCENES[number]
        data = read_json(private / "scene.json")
        result = run_scene(scene, data, app, float(raw_timeout))
        write_json(private / "result.json", result)
        return 0 if result["status"] == "captured" else 1
    finally:
        if app is not None and app.poll() is None:
            app.terminate()
        for process in reversed(helper):
            if process.poll() is None:
                process.terminate()


def prepare_seed(seed, rc, marker):
    seed.mkdir(mode=0o700, parents=True)
    with tempfile.TemporaryDirectory(prefix=".prepare-", dir=seed) as path:
        work = Path(path)
        private_environment(work)
        for directory in SEED_DIRS:
            (work / directory).mkdir(exist_ok=True)
        write_json(work / "profile/settings.json", {
            "Language": "en", "Theme": "Dark", "Animations": "Off", "WorkspaceMode": "Advanced",
            "WindowWidth": 1920, "WindowHeight": 1080, "DownloadPath": "/capture/downloads",
        })
        # A long worktree path may exceed the Unix socket path limit on the viewer side.
        print(f"Connect to the private VNC socket and close MeowChan normally when the seed is ready.\n"
              f"cd {shlex.quote(str(work))} && vncviewer /proc/self/cwd/runtime/viewer.sock", flush=True)
        if invoke_session(sandbox(work, rc, "prepare"), None) or read_json(work / "result.json")["appExit"]:
            raise CaptureError("Preparation did not exit cleanly")
        for directory in SEED_DIRS:
            checked_tree(work / directory)
            (work / directory).rename(seed / directory)
        write_json(seed / SEED_MARKER, marker)
    print(f"Frozen seed: {seed}")


def capture(args, rc, seed, output, scenes, marker):
    if read_plan_file(seed / SEED_MARKER) != marker:
        raise CaptureError("Seed must have been prepared with this exact final RC")
    for directory in SEED_DIRS:
        checked_tree(seed / directory)
    if any(scene.number in ("02", "02-ko", "09", "11") for scene in scenes):
        check_booru_limit(seed)
    plan_path = artifact_path(args.plan) if args.plan else seed / "scenes.json"
    plan = read_plan_file(plan_path)
    if plan.get("schema") != 1 or plan.get("rc") != args.rc_id or plan.get("curatedSfw") is not True:
        raise CaptureError("Scene input must attest to a curated SFW seed for this RC")
    if any(scene.language == "ko" for scene in scenes) and not (
            isinstance(plan.get("koreanReview"), str) and plan["koreanReview"].strip()):
        raise CaptureError("Record the human Korean language review before taking 02-ko")

    prepared = {}
    for scene in scenes:
        data = plan["scenes"]["02" if scene.number == "02-ko" else scene.number].copy()
        data.setdefault("images", [])
        if scene.number == "02-ko":
            locale = plan["scenes"].get("02-ko", {})
            # Both versions use the same verified source/post and image files.
            data["selectors"] = locale.get("selectors", {})
            localized_images = []
            for entry in data["images"]:
                placement = locale.get("imageTargets", {}).get(entry["key"], {})
                if placement.keys() - {"target", "rect", "fit"}:
                    raise CaptureError("02-ko may override placement, not media identity")
                if placement:
                    entry = {key: value for key, value in entry.items() if key not in ("target", "rect", "fit")} | placement
                localized_images.append(entry)
            data["images"] = localized_images
        scene.validate(data)
        prepared[scene.number] = data
    check_shared_media(prepared)
    output.mkdir(mode=0o700, parents=True)
    manifest = {
        "schema": 1, "rc": marker, "theme": "Dark", "scale": 1, "offline": True,
        "createdUtc": datetime.now(timezone.utc).isoformat(), "planSha256": sha256(plan_path),
        "koreanReview": plan.get("koreanReview"), "scenes": [],
    }
    with tempfile.TemporaryDirectory(prefix=".frozen-", dir=output) as path:
        frozen = Path(path)
        for directory in SEED_DIRS:
            shutil.copytree(seed / directory, frozen / directory)
        manifest["seedSha256"] = frozen_seed_id(frozen)
        if any(scene.number in ("02", "02-ko", "09", "11") for scene in scenes):
            check_booru_limit(frozen)
        return capture_scenes(args, rc, frozen, output, scenes, prepared, manifest)


def capture_scenes(args, rc, seed, output, scenes, prepared, manifest):
    for scene in scenes:
        data = prepared[scene.number]
        hashes = {}
        result = {"status": "needs-repeat", "reason": "Scene setup did not finish"}
        with tempfile.TemporaryDirectory(prefix=".scene-", dir=output) as path:
            work = Path(path)
            log = output / f"{scene.number}.log"
            try:
                hashes = verify_media(data, scene.number, seed)
                for directory in SEED_DIRS:
                    shutil.copytree(seed / directory, work / directory)
                private_environment(work)
                update_settings(work, scene)
                write_json(work / "scene.json", data)
                with log.open("w", encoding="utf-8") as stream:
                    code = invoke_session(sandbox(work, rc, "capture", scene.number, str(args.timeout)),
                                          stream, args.timeout)
                if (work / "result.json").is_file():
                    result = read_json(work / "result.json")
                else:
                    result["reason"] = f"Private session exited {code} before reporting; inspect {log.name}"
                if result["status"] == "captured":
                    image = output / f"{scene.number}.png"
                    (work / "frame.png").rename(image)
                    result.update(png=image.name, pngSha256=sha256(image))
                if (work / "controls.json").is_file():
                    (work / "controls.json").rename(output / f"{scene.number}-controls.json")
            except (CaptureError, OSError, subprocess.SubprocessError) as error:
                result = {"status": "needs-repeat", "reason": str(error)}
        manifest["scenes"].append(scene.public_info() | {
            "source": data["source"], "mediaSha256": hashes, **result,
        })
        manifest["needsVisualReview"] = [item["id"] for item in manifest["scenes"] if item["status"] == "captured"]
        manifest["needsRepeat"] = [item["id"] for item in manifest["scenes"] if item["status"] == "needs-repeat"]
        write_json(output / "manifest.json", manifest)
        print(f"{scene.number} {result['status']}", flush=True)
    return int(bool(manifest["needsRepeat"]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    selection = parser.add_mutually_exclusive_group()
    selection.add_argument("--tier", choices=("4", "8", "12"), default="12")
    selection.add_argument("--scene", action="append", choices=SCENES)
    parser.add_argument("--list", action="store_true", help="Print selected scenes; start nothing and write nothing")
    parser.add_argument("--prepare", action="store_true", help="Create a fresh SFW seed in private Xvfb via local VNC")
    parser.add_argument("--rc", type=Path, help="Prebuilt final RC executable in its extracted bundle under artifacts/")
    parser.add_argument("--rc-id", help="Integration's final RC identifier")
    parser.add_argument("--confirm-final-rc", action="store_true", help="Confirm that integration has provided the final RC")
    parser.add_argument("--seed", type=Path, help="Frozen disposable seed under artifacts/")
    parser.add_argument("--plan", type=Path, help="Curated input JSON (default: SEED/scenes.json)")
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT, help="Fresh output below artifacts/")
    parser.add_argument("--timeout", type=int, default=180, help="Maximum seconds per capture scene")
    args = parser.parse_args()
    numbers = args.scene or [number for number in SCENES if int(number[:2]) <= int(args.tier)]
    scenes = [SCENES[number] for number in dict.fromkeys(numbers)]
    if args.list:
        print(json.dumps([scene.public_info() for scene in scenes], ensure_ascii=False, indent=2))
        return 0
    if not all((args.rc, args.rc_id, args.seed, args.confirm_final_rc)):
        parser.error("--rc, --rc-id, --seed and --confirm-final-rc are required")
    if args.timeout < 15:
        parser.error("--timeout must be at least 15 seconds")
    rc, seed, output = map(artifact_path, (args.rc, args.seed, args.output))
    if rc.name != "MeowChan" or not rc.is_file() or not os.access(rc, os.X_OK):
        raise CaptureError("Supply the extracted executable named MeowChan")
    paths = (rc.parent, seed, output)
    if any(first.is_relative_to(second) for i, first in enumerate(paths)
           for j, second in enumerate(paths) if i != j):
        raise CaptureError("RC bundle, seed and output must use separate directories")
    require_tools(args.prepare)
    marker = {"id": args.rc_id, "executableSha256": sha256(rc)}
    if args.prepare:
        prepare_seed(seed, rc, marker)
        return 0
    return capture(args, rc, seed, output, scenes, marker)


if __name__ == "__main__":
    os.umask(0o077)

    def interrupted(signum, _frame):
        raise KeyboardInterrupt

    signal.signal(signal.SIGTERM, interrupted)
    try:
        raise SystemExit(session(*sys.argv[2:]) if sys.argv[1:2] == ["--session"] else main())
    except KeyboardInterrupt:
        raise SystemExit(130)
    except (CaptureError, OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError) as error:
        print(f"RC screenshot: {error}", file=sys.stderr)
        raise SystemExit(2)
