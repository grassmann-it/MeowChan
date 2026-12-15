#!/bin/sh
# Developer build/publish can use VLC's normal scan when no native Python is available.
set -eu
python=$(command -v python3 || true)
if [ -z "$python" ] ||
   { [ "$python" = /usr/bin/python3 ] && ! /usr/bin/xcode-select -p >/dev/null 2>&1; } ||
   ! "$python" -I -c 'import ctypes, platform, sys; sys.exit(not (sys.version_info >= (3, 9) and sys.platform == "darwin" and platform.machine() == "x86_64"))' >/dev/null 2>&1
then
    echo "MeowChan: no compatible Intel macOS Python build tool; using LibVLC's normal plugin scan."
    exit 0
fi
exec "$python" -I "$(dirname "$0")/intel-vlc-cache.py" "$@"
