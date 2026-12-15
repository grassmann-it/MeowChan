import importlib.util
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import unittest
from unittest import mock
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("intel_cache", ROOT / "scripts/intel-vlc-cache.py")
cache = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cache)


class IntelCacheTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.output = self.root / "build with spaces"
        self.lib = self.output / cache.LIB
        self.plugins = self.lib / cache.PLUGINS
        self.plugins.mkdir(parents=True)
        (self.output / "MeowChan.dll").write_bytes(b"fixture")
        for library in ("libvlc", "libvlccore"):
            (self.lib / (library + ".dylib")).write_bytes(b"library")
        for module in cache.POSTER_MODULES:
            (self.plugins / f"lib{module}_plugin.dylib").write_bytes(b"plugin")
        self.receipt = self.root / "obj/index.sha256"

    def test_receipt_reuses_exact_output_and_detects_replaced_cache_and_changed_plugins(self):
        plugin = self.plugins / "libavcodec_plugin.dylib"
        original = plugin.stat()
        with mock.patch.object(cache, "generate", return_value=b"generated") as generate:
            cache.ensure(self.output, self.receipt)
            cache.ensure(self.output, self.receipt)
            generate.assert_called_once()
            plugin.write_bytes(b"change")
            os.utime(plugin, ns=(original.st_atime_ns, original.st_mtime_ns))
            cache.ensure(self.output, self.receipt)
            extra = self.plugins / "libextra_plugin.dylib"
            extra.write_bytes(b"extra")
            cache.ensure(self.output, self.receipt)
            extra.unlink()
            cache.ensure(self.output, self.receipt)
            (self.lib / cache.CACHE).write_bytes(b"damaged")
            cache.ensure(self.output, self.receipt)
            self.assertEqual(5, generate.call_count)
        self.assertEqual(b"generated", (self.lib / cache.CACHE).read_bytes())

    def test_native_record_checks_signed_size_and_integer_timestamp(self):
        header = b"cache vlc 3.0.24"
        data = header + struct.pack("<II", 34, len(header) + 4)
        for plugin in sorted(self.plugins.glob("*_plugin.dylib")):
            name = plugin.name.encode() + b"\0"
            info = plugin.stat()
            data += struct.pack("<H", len(name)) + name + struct.pack("<BqQ", 1, info.st_mtime_ns // 10**9, info.st_size)
        cache.verify_index(data, self.lib)
        with self.assertRaisesRegex(ValueError, "expected"):
            cache.verify_index(b"not an index", self.lib)
        plugin = self.plugins / "libmp4_plugin.dylib"
        os.utime(plugin, ns=(0, 0))
        with self.assertRaisesRegex(ValueError, "libmp4"):
            cache.verify_index(data, self.lib)
        plugin.write_bytes(b"longer signed bytes")
        with self.assertRaisesRegex(ValueError, "libmp4"):
            cache.verify_index(data, self.lib)

    @unittest.skipIf(os.name == "nt", "POSIX symlink and hardlink contracts")
    def test_source_links_and_shared_signing_inputs_are_never_modified(self):
        source = self.root / "original"
        source.write_bytes(b"original")
        target = self.lib / cache.CACHE
        target.symlink_to(source)
        with self.assertRaisesRegex(ValueError, "link"):
            cache.ensure(self.output, self.receipt)
        self.assertEqual(b"original", source.read_bytes())
        target.unlink()
        signed = self.root / "MeowChan.app/Contents/Resources/application"
        signed.parent.mkdir(parents=True)
        self.output.rename(signed)
        plugin = signed / cache.LIB / cache.PLUGINS / "libavcodec_plugin.dylib"
        plugin.unlink()
        os.link(source, plugin)
        before = source.stat()
        with self.assertRaisesRegex(ValueError, "shared"):
            cache.ensure(signed, signing=True)
        self.assertEqual(before.st_mtime_ns, source.stat().st_mtime_ns)

    def test_failed_or_concurrent_generation_preserves_previous_index(self):
        dest = self.lib / cache.CACHE
        dest.write_bytes(b"previous")
        with mock.patch.object(cache, "generate", side_effect=ValueError("native error")):
            with self.assertRaisesRegex(ValueError, "native error"):
                cache.ensure(self.output, self.receipt)

        def change(library):
            (library / "libvlc.dylib").write_bytes(b"updated")
            return b"from old engine"

        with mock.patch.object(cache, "generate", side_effect=change):
            with self.assertRaisesRegex(ValueError, "changed"):
                cache.ensure(self.output, self.receipt)
        self.assertEqual(b"previous", dest.read_bytes())
        self.assertFalse(self.receipt.exists())

    def test_signed_private_copy_uses_zip_timestamps_and_leaves_prior_publish_intact(self):
        for plugin in self.plugins.glob("*.dylib"):
            os.utime(plugin, ns=(0, 1_731_000_001_900_000_000))
        stage = self.root / "MeowChan.app/Contents/Resources/application"
        shutil.copytree(self.output, stage)
        with mock.patch.object(cache, "generate", return_value=b"native index"):
            cache.ensure(stage, signing=True)
        for source in self.plugins.glob("*.dylib"):
            copy = stage / cache.LIB / cache.PLUGINS / source.name
            self.assertEqual(source.read_bytes(), copy.read_bytes())
            self.assertEqual(0, copy.stat().st_mtime_ns % (2 * 10**9))
            self.assertEqual(1_731_000_001, source.stat().st_mtime_ns // 10**9)
        self.assertFalse((self.lib / cache.CACHE).exists())

    @unittest.skipIf(os.name == "nt", "macOS build tool launcher uses POSIX sh")
    def test_ordinary_build_falls_back_on_missing_or_incompatible_python_but_propagates_generator_errors(self):
        launcher = ROOT / "scripts/try-index-intel-vlc.sh"
        tools = self.root / "tools"
        tools.mkdir()
        (tools / "dirname").symlink_to(shutil.which("dirname"))

        def attempt():
            return subprocess.run(["/bin/sh", launcher, self.output, "--receipt", self.receipt],
                                  env={"PATH": str(tools)}, capture_output=True, text=True)

        self.assertIn("normal plugin scan", attempt().stdout)
        python = tools / "python3"
        python.write_text("#!/bin/sh\nexit 1\n")
        python.chmod(0o755)
        self.assertEqual(0, attempt().returncode)
        python.write_text('#!/bin/sh\n[ "$2" = "-c" ] && exit 0\nexit 13\n')
        self.assertEqual(13, attempt().returncode)
        self.assertFalse((self.lib / cache.CACHE).exists())

    def test_build_and_publish_use_final_destination_in_each_eligible_consumer(self):
        targets = ET.parse(ROOT / "Directory.Build.targets")
        policy = next(group for group in targets.findall("PropertyGroup") if group.find("_MeowChanIndexIntelVlc") is not None)
        condition = policy.attrib["Condition"]
        for required in ("NETCoreSdkPortableRuntimeIdentifier", "osx-x64", "'$(RuntimeIdentifier)' == ''",
                         "'$(VlcMacEnabled)' != 'false'", "MeowChan.DesktopTests", "MeowChan.DesktopSmoke", "'MeowChan'", "MeowChanIntelVlcCache"):
            self.assertIn(required, condition)
        for hook, suffix, directory in (("CopyFilesToOutputDirectory", "Build", "TargetDir"),
                                         ("CopyFilesToPublishDirectory", "Publish", "PublishDir")):
            target = targets.find(f"Target[@Name='IndexIntelVlc{suffix}Output']")
            self.assertEqual(hook, target.attrib["AfterTargets"])
            self.assertIn("_MeowChanIndexIntelVlc", target.attrib["Condition"])
            self.assertIn(f"$({directory})", target.find("Exec").attrib["Command"])
