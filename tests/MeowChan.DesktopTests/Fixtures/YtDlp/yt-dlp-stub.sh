#!/bin/sh
set -eu
fixture=${0%/*}
mode=$(cat "$fixture/mode")
printf '%s\n' "$PWD" >> "$fixture/workspaces"
printf '%s\n' "$@" > "$fixture/arguments"
marker='meowchan-result:{"filepath":"video.mp4","title":"Fixture video","uploader":"Fixture uploader"}'

case "$mode" in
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
    symlink) ln -s "$fixture/clip.mp4" video.mp4 ;;
    leftover) cp "$fixture/clip.mp4" video.mp4; touch video.webm.part ;;
    *) cp "$fixture/clip.mp4" video.mp4 ;;
esac
printf '%s\n' 'meowchan-progress:34.5'
printf '%s\n' 'meowchan-postprocess' >&2
[ "$mode" = no-marker ] || printf '%s\n' "$marker"
[ "$mode" != two-markers ] || printf '%s\n' "$marker"
[ "$mode" != failed-after-marker ] || exit 1
