#!/usr/bin/env python3
"""Build-time plugin index for the pinned Intel macOS LibVLC, from its output copy."""
from __future__ import annotations

import argparse
import ctypes
import hashlib
import os
from pathlib import Path
import platform
import shutil
import struct
import subprocess
import sys
import tempfile

LIB = Path("libvlc/osx-x64/lib")
PLUGINS = Path("vlc/plugins")
CACHE = PLUGINS / "plugins.dat"
POSTER_MODULES = ("avcodec", "mp4", "mkv", "vpx", "vmem")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def index_inputs(library):
    # The pinned package ships regular files. Never follow build output aliases into
    # a shared NuGet installation, including dangling aliases at the cache destination.
    for path in library.rglob("*"):
        if path.is_symlink() or not (path.is_file() or path.is_dir()):
            raise ValueError(f"Unexpected link or special file in Intel LibVLC output: {path}")
    plugins = sorted((library / PLUGINS).rglob("*_plugin.dylib"))
    for module in POSTER_MODULES:
        if library / PLUGINS / f"lib{module}_plugin.dylib" not in plugins:
            raise ValueError(f"Missing Intel poster module {module} in {library}")
    return [library / "libvlccore.dylib", library / "libvlc.dylib", *plugins]


def fingerprint(library, inputs):
    key = hashlib.sha256(Path(__file__).read_bytes())
    for path in inputs:
        info = path.stat()
        key.update(f"{path.relative_to(library)}\0{info.st_mtime_ns // 10**9}\0{info.st_size}\0{digest(path)}\n".encode())
    return key.hexdigest()


def verify_index(data, library):
    # VLC 3.0.24 src/modules/cache.c (CacheSaveBank), little-endian Intel ABI.
    header = b"cache vlc 3.0.24"
    if not data.startswith(header + struct.pack("<II", 34, len(header) + 4)):
        raise ValueError("Intel LibVLC did not produce its expected 3.0.24 plugin index")
    for module in POSTER_MODULES:
        plugin = library / PLUGINS / f"lib{module}_plugin.dylib"
        name = os.fsencode(plugin.name) + b"\0"
        info = plugin.stat()
        prefix = struct.pack("<H", len(name)) + name
        meta = struct.pack("<qQ", info.st_mtime_ns // 10**9, info.st_size)
        if all(prefix + flag + meta not in data for flag in (b"\0", b"\1")):
            raise ValueError(f"Intel plugin index lacks current file metadata for {plugin.name}")


def load_plugins(library, reset):
    # Reset is restricted to the private mirror; read mode also tests installed
    # output. Preload the exact core to resolve the unsigned package's @rpath.
    core = ctypes.CDLL(str(library / "libvlccore.dylib"), mode=ctypes.RTLD_GLOBAL)
    vlc = ctypes.CDLL(str(library / "libvlc.dylib"))
    vlc.libvlc_get_changeset.restype = ctypes.c_char_p
    if b"6de05adcba" not in vlc.libvlc_get_changeset():
        raise ValueError("Unexpected LibVLC build in Intel runtime")
    vlc.libvlc_new.argtypes = [ctypes.c_int, ctypes.POINTER(ctypes.c_char_p)]
    vlc.libvlc_new.restype = ctypes.c_void_p
    vlc.libvlc_release.argtypes = [ctypes.c_void_p]
    vlc.libvlc_release.restype = None
    policy = b"--reset-plugins-cache" if reset else b"--no-plugins-scan"
    args = (ctypes.c_char_p * 4)(b"--quiet", b"--ignore-config", policy, b"--")
    instance = vlc.libvlc_new(len(args), args)
    if not instance:
        raise ValueError("Intel LibVLC failed to initialize its plugin index")
    try:
        if not reset:
            # With scanning disabled, the pinned external video filters can only be
            # discovered from the cache. Enumeration does not open a display or media.
            vlc.libvlc_video_filter_list_get.argtypes = [ctypes.c_void_p]
            vlc.libvlc_video_filter_list_get.restype = ctypes.c_void_p
            vlc.libvlc_module_description_list_release.argtypes = [ctypes.c_void_p]
            vlc.libvlc_module_description_list_release.restype = None
            filters = vlc.libvlc_video_filter_list_get(instance)
            if not filters:
                raise ValueError("Intel LibVLC could not read video filters from its plugin index")
            vlc.libvlc_module_description_list_release(filters)
    finally:
        vlc.libvlc_release(instance)


def run_native(library, private, policy):
    env = {key: value for key, value in os.environ.items()
           if not key.startswith(("DYLD_", "VLC_", "XDG_"))}
    env.update(HOME=str(private), CFFIXED_USER_HOME=str(private))
    worker = """from pathlib import Path
import runpy, sys
runpy.run_path(sys.argv[1])["load_plugins"](Path(sys.argv[2]), sys.argv[3] == "reset")
"""
    subprocess.run([sys.executable, "-I", "-c", worker, str(Path(__file__).resolve()), str(library), policy],
                   cwd=private, env=env, stdin=subprocess.DEVNULL, check=True, timeout=120)


def generate(library):
    with tempfile.TemporaryDirectory(prefix="meowchan-intel-vlc-") as private:
        work = Path(private).resolve()
        mirror = work / "lib"
        shutil.copytree(library, mirror, ignore=shutil.ignore_patterns("plugins.dat"))
        run_native(mirror, work, "reset")
        data = (mirror / CACHE).read_bytes()
        verify_index(data, library)
        run_native(mirror, work, "read")
        return data


def write_atomic(path, data, mode):
    pending = tempfile.NamedTemporaryFile(dir=path.parent, delete=False)
    temporary = Path(pending.name)
    try:
        with pending:
            pending.write(data)
        temporary.chmod(mode)
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def ensure(output, receipt=None, *, signing=False):
    output = output.resolve(strict=True)
    library = output / LIB
    if library.resolve(strict=True) != library:
        raise ValueError(f"Refusing a linked Intel LibVLC output directory: {library}")
    if not any((output / name).is_file() for name in ("MeowChan.dll", "MeowChan")):
        raise ValueError(f"Expected a copied MeowChan build or publish output at {output}")
    inputs = index_inputs(library)
    if signing:
        if output.parts[-3:] != ("Contents", "Resources", "application") or (output.parents[1] / "_CodeSignature").exists():
            raise ValueError("Expected the private macOS signing stage before its outer signature")
        # DOS ZIP timestamps have two-second resolution. Work only on private
        # inner-signed files; changing a timestamp leaves the Mach-O bytes intact.
        for path in inputs[2:]:
            info = path.stat()
            if info.st_nlink != 1:
                raise ValueError(f"Refusing to retime a shared signed plugin: {path}")
            zip_time = info.st_mtime_ns // (2 * 10**9) * (2 * 10**9)
            if info.st_mtime_ns != zip_time:
                os.utime(path, ns=(info.st_atime_ns, zip_time))
    cache = library / CACHE
    key = fingerprint(library, inputs)
    if receipt and receipt.is_file() and cache.is_file():
        if receipt.read_bytes() == f"{key} {digest(cache)}\n".encode():
            return
    data = generate(library)
    if fingerprint(library, index_inputs(library)) != key:
        raise ValueError("Intel LibVLC files changed during plugin indexing; repeat the build")
    write_atomic(cache, data, 0o644)
    if receipt:
        receipt.parent.mkdir(parents=True, exist_ok=True)
        write_atomic(receipt, f"{key} {hashlib.sha256(data).hexdigest()}\n".encode(), 0o600)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    options = parser.add_mutually_exclusive_group(required=True)
    options.add_argument("--receipt", type=Path)
    options.add_argument("--signing-stage", action="store_true")
    options.add_argument("--verify", action="store_true", help="read the index with a fresh cache-only engine")
    args = parser.parse_args()
    if sys.platform != "darwin" or platform.machine() != "x86_64":
        parser.exit(1, "Intel LibVLC indexing requires an x86_64 macOS Python interpreter.\n")
    try:
        if args.verify:
            library = args.output.resolve(strict=True) / LIB
            verify_index((library / CACHE).read_bytes(), library)
            with tempfile.TemporaryDirectory(prefix="meowchan-vlc-read-") as work:
                run_native(library, Path(work), "read")
            print(f"Fresh Intel LibVLC enumerated video filters from {library / CACHE} with scanning disabled.")
        else:
            ensure(args.output, args.receipt, signing=args.signing_stage)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        parser.exit(1, f"Intel LibVLC plugin indexing failed: {error}\n")
