#!/bin/sh
set -eu
fixture=${0%/*}
mode=$(cat "$fixture/mode")
printf '%s\n' "$PWD" >> "$fixture/workspaces"
printf '%s\n' "$@" > "$fixture/arguments"
marker='meowchan-result:{"filepath":"video.mp4","title":"Fixture video","uploader":"Fixture uploader"}'

case "$mode" in
    success)
        if command -v python3 >/dev/null 2>&1 \
            && HOME="$PWD" XDG_CONFIG_HOME="$PWD" python3 -c 'import yt_dlp' >/dev/null 2>&1; then
            HOME="$PWD" XDG_CONFIG_HOME="$PWD" python3 - "$@" <<'PY'
import sys
import yt_dlp

_, opts, urls, ydl_opts = yt_dlp.parse_options(sys.argv[1:])
assert not getattr(opts, "usenetrc", False) and not ydl_opts.get("usenetrc"), "usenetrc must be false"
assert getattr(opts, "ignoreconfig", False), "ignoreconfig must be true"
assert not ydl_opts.get("cookiefile") and not ydl_opts.get("cookiesfrombrowser"), "cookies must be disabled"
assert getattr(opts, "noplaylist", False), "noplaylist must be true"
assert len(urls) == 1, f"expected one url, got {urls!r}"
PY
            printf '1\n' > "$fixture/parsed-with-ytdlp"
        fi ;;
    missing-ffmpeg)
        printf '%s\n' 'ERROR: You have requested merging of multiple formats but ffmpeg is not installed' >&2
        exit 1 ;;
    old-tool)
        printf '%s\n' 'yt-dlp: error: no such option: --no-remote-components' >&2
        exit 2 ;;
    cancel)
        printf '%s' 'partial' > video.mp4.part
        sleep 30 &
        printf '%s\n' "$!" > "$fixture/child"
        printf '%s\n' 'meowchan-progress:12.5'
        wait ;;
    orphan-cancel)
        printf '%s' 'partial' > video.mp4.part
        printf '%s\n' "$$" > "$fixture/parent"
        sleep 30 &
        printf '%s\n' "$!" > "$fixture/child"
        printf '%s\n' 'meowchan-progress:12.5'
        exit 0 ;;
    partial)
        cp "$fixture/clip.mp4" video.mp4.part
        printf '%s\n' 'meowchan-result:{"filepath":"video.mp4.part"}'
        exit 0 ;;
    outside)
        printf 'meowchan-result:{"filepath":"../clip.mp4"}\n'
        exit 0 ;;
    private)
        marker='meowchan-result:{"filepath":"video.mp4","availability":"private"}' ;;
    playlist)
        marker='meowchan-result:{"filepath":"video.mp4","playlist_index":1}' ;;
esac

case "$mode" in
    bad-content) printf '%s' 'not a video' > video.mp4 ;;
    truncated-ftyp) head -c 12 "$fixture/clip.mp4" > video.mp4 ;;
    truncated-mdat) head -c 1000 "$fixture/clip.mp4" > video.mp4 ;;
    symlink) ln -s "$fixture/clip.mp4" video.mp4 ;;
    leftover) cp "$fixture/clip.mp4" video.mp4; touch video.webm.part ;;
    *) cp "$fixture/clip.mp4" video.mp4 ;;
esac
printf '%s\n' 'meowchan-progress:34.5'
printf '%s\n' 'meowchan-postprocess' >&2
[ "$mode" = no-marker ] || printf '%s\n' "$marker"
[ "$mode" != two-markers ] || printf '%s\n' "$marker"
[ "$mode" != failed-after-marker ] || exit 1
