"""Small offline packaging/provenance fixtures; not native distribution proof."""
import configparser
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import struct
import shutil
import subprocess
import tarfile
import tempfile
import unittest
import xml.etree.ElementTree as ET
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]


def module(name, filename):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / filename)
    result = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(result)
    return result


pack = module("linux_pack_test", "package-linux.py")
sources = module("linux_sources_test", "package-linux-sources.py")
checker = module("linux_native_check_test", "check-video-native.py")


def elf(machine=62):
    header = bytearray(64)
    header[:6] = b"\x7fELF\x02\x01"
    struct.pack_into("<H", header, 18, machine)
    return bytes(header)


class LinuxPackagingTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="linux package fixture ")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def test_appstream_release_matches_the_product_and_changelog(self):
        component = ET.parse(pack.METAINFO)
        version = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")
        self.assertEqual("MeowChan.desktop", component.findtext("launchable"))
        release = component.find("releases/release")
        self.assertEqual(version, release.get("version"))
        self.assertEqual(f"https://github.com/grassmann-it/MeowChan/releases/tag/v{version}", release.findtext("url"))
        heading = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8").splitlines()[2]
        self.assertEqual(f"## {version} – {release.get('date')}", heading)

    def test_desktop_entry_passes_one_scheme_url_to_the_launcher(self):
        entry = configparser.ConfigParser(interpolation=None)
        entry.read_string(pack.desktop_entry())
        self.assertEqual("MeowChan %u", entry["Desktop Entry"]["Exec"])
        self.assertEqual("MeowChan", entry["Desktop Entry"]["StartupWMClass"])
        self.assertEqual("MeowChan", entry["Desktop Entry"]["Icon"])
        self.assertEqual("x-scheme-handler/meowchan;x-scheme-handler/meow-open;x-scheme-handler/meow-add;", entry["Desktop Entry"]["MimeType"])

    def test_ubuntu_maintained_vlc_3020_supported_without_allowing_older_or_other_abi(self):
        for version in ("3.0.20 Vetinari", "3.0.21 Vetinari", "3.0.22", "3.1.0"):
            pack.check_vlc_version(version)
        for version in ("3.0.19 Vetinari", "2.2.8", "4.0.0", "not a version"):
            with self.assertRaises(ValueError):
                pack.check_vlc_version(version)

    def test_refresh_installs_only_stale_closure_owner_and_rediscovers_before_metadata(self):
        library = self.root / "library"
        data = self.root / "data"
        calls = []
        def metadata(owner):
            if owner == "stale:amd64" and not calls:
                raise ValueError("Missing Filename provenance")
            return {"package": owner}
        with mock.patch.object(pack, "native_host"), mock.patch.object(pack, "runtime_inputs", return_value=([], [data])) as discover, mock.patch.object(pack, "collect_closure", return_value=({"lib/libfixture.so": library}, [])), mock.patch.object(pack, "package_owner", side_effect=lambda p: "stale:amd64" if p == library else "current:amd64"), mock.patch.object(pack, "package_metadata", side_effect=metadata), mock.patch.object(pack, "run", side_effect=lambda *args: calls.append(args)), mock.patch.object(pack.ctypes, "CDLL") as load:
            result = pack.refresh_runtime_packages("linux-x64")
        self.assertEqual(calls, [("sudo", "apt-get", "install", "--yes", "--only-upgrade", "--no-remove", "stale:amd64")])
        self.assertEqual(discover.call_count, 2)
        self.assertEqual(result["verified_packages"], ["current:amd64", "stale:amd64"])
        load.assert_not_called()

    def test_refresh_never_accepts_unavailable_exact_metadata_after_update(self):
        with mock.patch.object(pack, "native_host"), mock.patch.object(pack, "runtime_inputs", return_value=([], [])), mock.patch.object(pack, "collect_closure", return_value=({"lib/file": self.root / "library"}, [])), mock.patch.object(pack, "package_owner", return_value="stale:amd64"), mock.patch.object(pack, "package_metadata", side_effect=ValueError("Missing SHA256")), mock.patch.object(pack, "run") as update:
            with self.assertRaisesRegex(ValueError, "still lack exact repository provenance"):
                pack.refresh_runtime_packages("linux-x64")
        self.assertEqual(update.call_count, 2)

    def test_architecture_checked_from_real_header_not_filename(self):
        path = self.root / "misleading-aarch64.so"
        path.write_bytes(elf())
        pack.check_elf(path, "linux-x64")
        with self.assertRaises(ValueError):
            pack.check_elf(path, "linux-arm64")
        path.write_bytes(b"not an ELF")
        with self.assertRaises(ValueError):
            pack.elf_machine(path)

    def test_every_selected_plugin_contributes_recursive_dependency_closure(self):
        a, b, c, d = [self.root / name for name in ("core", "plugin", "codec", "common")]
        for path in (a, b, c, d):
            path.write_bytes(elf())
        graph = {a: [], b: ["libcodec.so.1"], c: ["libcommon.so.0", "libc.so.6"], d: []}
        resolved = {a: {}, b: {"libcodec.so.1": c}, c: {"libcommon.so.0": d}, d: {}}
        with mock.patch.object(pack, "needed", side_effect=lambda p: graph[p]), mock.patch.object(pack, "dependency_paths", side_effect=lambda p: resolved[p]):
            files, edges = pack.collect_closure([(a, Path("lib/core.so")), (b, Path("lib/vlc/plugins/codec/plugin.so"))], "linux-x64")
        self.assertEqual(set(files), {"lib/core.so", "lib/vlc/plugins/codec/plugin.so", "lib/libcodec.so.1", "lib/libcommon.so.0"})
        self.assertTrue(any(e["needed"] == "libc.so.6" and e["host"] for e in edges))

    def test_missing_and_absolute_dependency_fail_before_packaging(self):
        path = self.root / "plugin"
        path.write_bytes(elf())
        for dependency in ("missing.so", "/build/private.so"):
            with mock.patch.object(pack, "needed", return_value=[dependency]), mock.patch.object(pack, "dependency_paths", return_value={}):
                with self.assertRaises(ValueError):
                    pack.collect_closure([(path, Path("lib/plugin.so"))], "linux-x64")

    def test_version_definitions_do_not_inflate_host_requirements(self):
        text = "Version definition section\nName: GLIBCXX_3.4.99\nVersion needs section\nName: GLIBC_2.27\nName: GLIBCXX_3.4.22\n"
        with mock.patch.object(pack, "run", return_value=text):
            self.assertEqual(pack.symbols(self.root / "lib"), {"GLIBC": "2.27", "GLIBCXX": "3.4.22"})

    def test_exact_deb_verification_checks_archive_bytes_usrmerge_members_and_completeness(self):
        content = b"canonical distro ELF fixture"
        archive_bytes = io.BytesIO()
        with tarfile.open(fileobj=archive_bytes, mode="w") as archive:
            entry = tarfile.TarInfo("./lib/example.so.1")
            entry.size = len(content)
            archive.addfile(entry, io.BytesIO(content))
        deb_bytes = b"checksum-bound deb fixture"
        package = {"package": "fixture:amd64", "version": "1.0-1", "deb_sha256": hashlib.sha256(deb_bytes).hexdigest()}
        mappings = [{"package": package["package"], "original_path": "/usr/lib/example.so.1", "original_sha256": hashlib.sha256(content).hexdigest()}]
        def download(*args, cwd=None):
            self.assertEqual(args, ("apt-get", "download", "fixture:amd64=1.0-1"))
            (cwd / "fixture.deb").write_bytes(deb_bytes)
        def inspect(*args, **kwargs):
            return mock.Mock(stdout=io.BytesIO(archive_bytes.getvalue()), wait=mock.Mock(return_value=0), poll=mock.Mock(return_value=0))
        with mock.patch.object(pack, "run", side_effect=download), mock.patch.object(pack.subprocess, "Popen", side_effect=inspect), mock.patch.object(pack, "reserve"):
            pack.verify_distro_binary(package, mappings, self.root)
            self.assertEqual(package["verified_original_files"], 1)
            mappings[0]["original_sha256"] = "0" * 64
            with self.assertRaisesRegex(ValueError, "differs from its exact .deb"):
                pack.verify_distro_binary(package, mappings, self.root)
            mappings[0]["original_path"] = "/usr/lib/missing.so"
            with self.assertRaisesRegex(ValueError, "not mapped"):
                pack.verify_distro_binary(package, mappings, self.root)
            package["deb_sha256"] = "0" * 64
            with self.assertRaisesRegex(ValueError, "checksum mismatch"):
                pack.verify_distro_binary(package, mappings, self.root)
        self.assertFalse(list(self.root.glob("deb-*")))

    def test_runtime_profile_includes_all_gallery_container_demuxers(self):
        self.assertTrue({"mkv", "mp4", "avi", "avformat"} <= set(pack.PLUGIN_FILES["demux"]))
        self.assertIn("avcodec", pack.REQUIRED_PLUGINS)
        self.assertIn("avformat", pack.REQUIRED_PLUGINS)
        root = self.root / "plugins"
        for name in pack.REQUIRED_PLUGINS:
            category = next(category for category, names in pack.PLUGIN_FILES.items() if name in names)
            path = root / category / ("lib" + name + "_plugin.so")
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(elf())
        self.assertEqual(len(pack.selected_plugins(root)), len(pack.REQUIRED_PLUGINS))
        (root / "demux/libmp4_plugin.so").unlink()
        with self.assertRaises(ValueError):
            pack.selected_plugins(root)

    def test_embedded_x11_requires_window_provider_in_addition_to_display_plugin(self):
        self.assertIn("xcb_window", pack.PLUGIN_FILES["video_output"])
        self.assertIn("xcb_window", pack.REQUIRED_PLUGINS)
        root = self.root / "plugins"
        for name in pack.REQUIRED_PLUGINS:
            if name == "xcb_window":
                continue
            category = next(category for category, names in pack.PLUGIN_FILES.items() if name in names)
            path = root / category / ("lib" + name + "_plugin.so")
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(elf())
        self.assertTrue((root / "video_output/libxcb_x11_plugin.so").is_file())
        with self.assertRaisesRegex(ValueError, "xcb_window"):
            pack.selected_plugins(root)
        (root / "video_output/libxcb_window_plugin.so").write_bytes(elf())
        self.assertEqual(len(pack.selected_plugins(root)), len(pack.REQUIRED_PLUGINS))

    def fixture(self):
        publish = self.root / "publish"
        (publish / "Assets").mkdir(parents=True)
        (publish / "MeowChan").write_bytes(elf())
        (publish / "MeowChan.dll").write_bytes(b"managed fixture")
        (publish / "Assets/meowchan.png").write_bytes(b"Simba PNG")
        (publish / "Assets/meowchan-dark.png").write_bytes(b"Mila PNG")
        directory = self.root / "native"
        runtime = directory / "runtime"
        (runtime / "lib/vlc/plugins/video_output").mkdir(parents=True)
        (runtime / "lib/vlc/share").mkdir()
        for relative in ("lib/libvlc.so.5", "lib/libvlccore.so.9", "lib/vlc/plugins/video_output/libvmem_plugin.so"):
            (runtime / relative).write_bytes(elf())
        (runtime / "lib/vlc/share/data").write_bytes(b"VLC data")
        licenses = directory / "licenses"
        licenses.mkdir()
        (licenses / "VLC.copyright").write_text("fixture LGPL/GPL notices")
        inventory = {"schema": "meowchan.linux-runtime.v1", "runtime": "linux-x64", "files": pack.file_hashes(runtime), "licenses": pack.file_hashes(licenses), "packages": []}
        manifest = directory / "runtime-manifest.json"
        pack.write_json(manifest, inventory)
        return publish, runtime, manifest

    def test_three_artifacts_bind_apphost_markers_licenses_and_complete_payload(self):
        publish, runtime, manifest = self.fixture()
        output = self.root / "output"
        appdir_files = {}
        def appimage(appdir, destination, rid, tools):
            appdir_files.update(pack.file_hashes(appdir))
            self.assertEqual(pack.desktop_entry(), (appdir / "MeowChan.desktop").read_text())
            self.assertEqual(pack.METAINFO.read_bytes(), (appdir / "usr/share/metainfo" / pack.METAINFO.name).read_bytes())
            for path in (".DirIcon", "MeowChan.png", "usr/share/icons/hicolor/512x512/apps/MeowChan.png"):
                self.assertFalse((appdir / path).is_symlink())
                self.assertEqual(b"Mila PNG", (appdir / path).read_bytes())
            self.assertIn('exec "$HERE/usr/lib/meowchan/MeowChan" "$@"', (appdir / "AppRun").read_text())
            destination.write_bytes(elf() + b"fixture image")
        with mock.patch.object(pack, "build_appimage", side_effect=appimage), mock.patch.object(pack, "symbols", return_value={}), mock.patch.object(pack, "reserve"):
            result = pack.package(publish, "linux-x64", "0.9.0", "a" * 40, runtime, manifest, self.root / "tools", output)
        self.assertEqual(len(result["artifacts"]), 3)
        self.assertEqual(result["source_commit"], "a" * 40)
        self.assertEqual(result["apphost_sha256"], pack.digest(publish / "MeowChan"))
        for artifact in result["artifacts"]:
            self.assertEqual(artifact["sha256"], pack.digest(output / artifact["file"]))
            if artifact["flavor"] == "appimage":
                self.assertEqual(artifact["payload_files"], appdir_files)
                continue
            extracted = self.root / artifact["flavor"]
            with tarfile.open(output / artifact["file"]) as archive:
                self.assertTrue(all(m.isfile() or m.isdir() for m in archive))
                archive.extractall(extracted, filter="data")
            self.assertEqual(artifact["payload_files"], pack.file_hashes(extracted))
            self.assertTrue((extracted / "MeowChan").stat().st_mode & 0o111)
            self.assertEqual(pack.desktop_entry(), (extracted / "MeowChan.desktop").read_text())
            self.assertEqual(pack.METAINFO.read_bytes(), (extracted / pack.METAINFO.name).read_bytes())
            self.assertEqual(b"Mila PNG", (extracted / "MeowChan.png").read_bytes())
            marker = json.loads((extracted / "linux-video-runtime.json").read_text())
            self.assertEqual(marker["Mode"], "bundled" if artifact["bundled"] else "system")
            checked = checker.validate(extracted, "linux-x64")
            self.assertIn("backend", checked)
            if artifact["bundled"]:
                legal = json.loads((extracted / "linux-video-runtime-inventory.json").read_text())
                self.assertEqual(legal["license_files"], pack.file_hashes(extracted / "linux-video-licenses"))
                self.assertEqual(marker["Files"], pack.file_hashes(extracted / "libvlc/linux-x64"))
                (extracted / "libvlc/linux-x64/lib/libvlc.so.5").write_bytes(b"corruption")
                with self.assertRaises(ValueError):
                    checker.validate(extracted, "linux-x64")

    def test_missing_mila_fails_before_emitting_any_linux_package(self):
        publish, runtime, manifest = self.fixture()
        (publish / "Assets/meowchan-dark.png").unlink()
        output = self.root / "output"
        with mock.patch.object(pack, "build_appimage"), mock.patch.object(pack, "symbols", return_value={}), mock.patch.object(pack, "reserve"):
            with self.assertRaisesRegex(ValueError, "application icon"):
                pack.package(publish, "linux-x64", "1.2.1", "a" * 40, runtime, manifest, self.root, output)
        self.assertFalse(output.exists() and any(output.iterdir()))

    def test_changed_private_runtime_rejected_before_emitting_artifacts(self):
        publish, runtime, manifest = self.fixture()
        (runtime / "lib/libvlc.so.5").write_bytes(b"changed")
        with mock.patch.object(pack, "symbols", return_value={}):
            with self.assertRaises(ValueError):
                pack.package(publish, "linux-x64", "0.9.0", "a" * 40, runtime, manifest, self.root, self.root / "out")
        self.assertFalse((self.root / "out").exists())

    def test_symlinks_and_unlisted_files_are_not_silently_accepted(self):
        root = self.root / "payload"
        root.mkdir()
        (root / "file").write_bytes(b"original")
        known = pack.file_hashes(root)
        (root / "unlisted").write_bytes(b"extra")
        with self.assertRaises(ValueError):
            pack.verify_files(root, known)
        (root / "link").symlink_to("file")
        with self.assertRaises(ValueError):
            pack.file_hashes(root)

    def test_pinned_tools_reject_wrong_bytes_without_executing_them(self):
        tools = self.root / "tools"
        tools.mkdir()
        for item in pack.tool_assets("linux-x64").values():
            (tools / item["file"]).write_bytes(elf())
        with mock.patch.object(pack.subprocess, "run") as execute:
            with self.assertRaises(ValueError):
                pack.build_appimage(self.root, self.root / "out.AppImage", "linux-x64", tools)
            execute.assert_not_called()

    @unittest.skipUnless(shutil.which("cc") and shutil.which("patchelf") and shutil.which("readelf"), "Small native ELF tools unavailable")
    def test_real_small_elf_plugin_dependency_can_be_relocated_without_loader_environment(self):
        dep = self.root / "dependency.c"
        dep.write_text("int dependency(void) { return 42; }\n")
        plugin = self.root / "plugin.c"
        plugin.write_text("extern int dependency(void); int plugin(void) { return dependency(); }\n")
        subprocess.run(["cc", "-shared", "-fPIC", str(dep), "-Wl,-soname,libfixture.so.1", "-o", str(self.root / "libfixture.so.1")], check=True, capture_output=True)
        subprocess.run(["cc", "-shared", "-fPIC", str(plugin), "-L" + str(self.root), "-l:libfixture.so.1", "-Wl,-rpath," + str(self.root), "-o", str(self.root / "plugin.so")], check=True, capture_output=True)
        self.assertIn("libfixture.so.1", pack.needed(self.root / "plugin.so"))
        target = self.root / "moved/lib/vlc/plugins/codec"
        target.mkdir(parents=True)
        shutil.copyfile(self.root / "plugin.so", target / "plugin.so")
        shutil.copyfile(self.root / "libfixture.so.1", self.root / "moved/lib/libfixture.so.1")
        pack.run("patchelf", "--set-rpath", "$ORIGIN/../../..", str(target / "plugin.so"))
        resolved = pack.dependency_paths(target / "plugin.so")
        self.assertEqual(resolved["libfixture.so.1"].resolve(), (self.root / "moved/lib/libfixture.so.1").resolve())


class LinuxSourceTests(unittest.TestCase):
    def test_dsc_exact_version_archives_and_tamper_check(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            data = root / "vlc.orig.tar.xz"
            data.write_bytes(b"source archive fixture")
            dsc = root / "vlc.dsc"
            dsc.write_text(f"Source: vlc\nVersion: 3.0.21-1ubuntu1\nChecksums-Sha256:\n {pack.digest(data)} {data.stat().st_size} {data.name}\n")
            result = sources.dsc_files(dsc, "vlc", "3.0.21-1ubuntu1")
            self.assertEqual(set(result), {data.name, dsc.name})
            with self.assertRaises(ValueError):
                sources.dsc_files(dsc, "vlc", "3.0.20-1")
            data.write_bytes(b"tampered")
            with self.assertRaises(ValueError):
                sources.dsc_files(dsc, "vlc", "3.0.21-1ubuntu1")

    def test_stalled_source_fetch_is_bounded_and_retried_from_an_empty_folder(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            attempts = []
            def flaky(*command, cwd=None, timeout=None):
                attempts.append(timeout)
                self.assertIn("Acquire::http::Timeout=60", command)
                self.assertEqual([], list(cwd.iterdir()), "A retry must start without the partial download.")
                if len(attempts) == 1:
                    (cwd / "partial.orig.tar.xz").write_bytes(b"partial")
                    raise subprocess.TimeoutExpired(command, timeout)
                return "fetched\n"
            command = ["apt-get", "source", "--download-only", "--only-source", "--yes", *sources.APT_NETWORK_BOUNDS, "vlc=3.0.21-1"]
            with mock.patch.object(sources.common, "run", side_effect=flaky):
                self.assertEqual("fetched\n", sources.fetch_bounded(command, folder))
            self.assertEqual([sources.FETCH_TIMEOUT_SECONDS] * 2, attempts)

    def test_source_fetch_gives_up_after_the_bounded_attempts(self):
        with tempfile.TemporaryDirectory() as temporary:
            def stalled(*command, cwd=None, timeout=None):
                raise subprocess.TimeoutExpired(command, timeout)
            with mock.patch.object(sources.common, "run", side_effect=stalled) as run:
                with self.assertRaises(subprocess.TimeoutExpired):
                    sources.fetch_bounded(["apt-get", "source", "vlc=1"], Path(temporary))
            self.assertEqual(sources.FETCH_ATTEMPTS, run.call_count)

    def test_source_assignments_are_unique_and_confined_to_supported_rids(self):
        self.assertEqual(sources.assignments(["linux-x64=a=b.json"]), {"linux-x64": Path("a=b.json")})
        for values in (["linux-x64=a", "linux-x64=b"], ["osx-x64=a"], ["linux-x64="]):
            with self.assertRaises(ValueError):
                sources.assignments(values)

    def test_exact_static_lgpl_input_is_pinned(self):
        fuse = next(item for item in sources.RUNTIME_INPUTS if item["kind"] == "static-LGPL-library")
        self.assertEqual(fuse["file"], "fuse-3.15.0.tar.xz")
        self.assertEqual(fuse["sha256"], "70589cfd5e1cff7ccd6ac91c86c01be340b227285c5e200baa284e401eea2ca0")

    def test_source_companion_streams_exact_distro_and_runtime_inputs_with_commit_binding(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            manifests = {}
            for rid in pack.RIDS:
                directory = root / rid
                (directory / "licenses").mkdir(parents=True)
                (directory / "licenses/copyright").write_text("license fixture")
                manifest = directory / "runtime-manifest.json"
                pack.write_json(manifest, {"schema": "meowchan.linux-runtime.v1", "runtime": rid, "files": {}, "packages": [{"source": "vlc", "source_version": "3.0.21-1"}]})
                manifests[rid] = manifest
            calls = []
            def source_download(*command, cwd=None, timeout=None):
                calls.append(command)
                if "--print-uris" in command:
                    return "'https://fixture.invalid/source.tar.xz' source.tar.xz 100 SHA256:" + "a" * 64 + "\n"
                payload = cwd / "vlc.orig.tar.xz"
                payload.write_bytes(b"source")
                (cwd / "vlc.dsc").write_text(f"Source: vlc\nVersion: 3.0.21-1\nChecksums-Sha256:\n {pack.digest(payload)} {payload.stat().st_size} {payload.name}\n")
                return "Verified exact source fixture\n"
            def runtime_download(url, destination, expected=None):
                if destination.name.startswith("type2-runtime-"):
                    with tarfile.open(destination, "w:gz") as archive:
                        data = b"pinned runtime recipe fixture"
                        member = tarfile.TarInfo("type2-runtime-" + pack.RUNTIME_COMMIT + "/BUILD.md")
                        member.size = len(data)
                        archive.addfile(member, io.BytesIO(data))
                else:
                    self.assertIsNotNone(expected)
                    destination.write_bytes(b"source input fixture")
            output = root / "sources.tar.gz"
            with mock.patch.object(sources.common, "run", side_effect=source_download), mock.patch.object(sources.common, "download", side_effect=runtime_download), mock.patch.object(sources.common, "reserve"):
                result = sources.collect(manifests, output, root / "cache", "b" * 40)
            self.assertEqual(len(calls), 2)  # one size query/download, shared by both CPUs
            self.assertEqual(result["source_commit"], "b" * 40)
            self.assertEqual(len(result["appimage_runtime"]), 3)
            self.assertEqual(result["managed_binding"]["file"], "libvlcsharp-3.10.2.tar.gz")
            with tarfile.open(output) as archive:
                names = archive.getnames()
                self.assertIn("manifest.json", names)
                self.assertIn("packaging/scripts/package-linux.py", names)
                self.assertTrue(any(name.endswith("/vlc.dsc") for name in names))
                stored = json.load(archive.extractfile("manifest.json"))
                self.assertEqual(stored["source_commit"], "b" * 40)
            record = json.loads(output.with_name(output.name + ".json").read_text())
            self.assertEqual(record["sha256"], pack.digest(output))


if __name__ == "__main__":
    unittest.main()
