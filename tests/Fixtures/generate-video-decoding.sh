#!/bin/sh
# Synthetic, silent clips for VideoDecodingNativeTests. The output directory is local to the caller.
set -eu
mkdir -p "$1"
ffmpeg -hide_banner -loglevel error -nostdin -n -filter_threads 2 \
    -f lavfi -i testsrc2=size=1920x1080:rate=30 -t 8 -an -c:v libx264 -threads 2 -preset fast -crf 21 "$1/h264.mp4"
ffmpeg -hide_banner -loglevel error -nostdin -n -filter_threads 2 \
    -f lavfi -i testsrc2=size=1920x1080:rate=30 -t 8 -an -c:v libvpx-vp9 -threads 2 -deadline realtime -cpu-used 5 -crf 30 -b:v 0 "$1/vp9.webm"
ffmpeg -hide_banner -loglevel error -nostdin -n -filter_threads 2 \
    -f lavfi -i testsrc2=size=320x180:rate=30 -t 8 -an -vf "drawbox=color=black:t=fill:enable='lt(t,3)'" \
    -c:v libx264 -threads 2 -preset fast "$1/black-intro.mp4"
# ISO base media header followed by an incomplete file, for the LibVLC error path.
printf '\000\000\000\030ftypisom\000\000\000\000isomiso2' > "$1/invalid.mp4"
