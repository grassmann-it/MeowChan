# Feather icons for MeowChan

The upstream SVGs are from [Feather Icons v4.29.2](https://github.com/feathericons/feather/releases/tag/v4.29.2),
commit [`1b002399e8758fb2bccea4d07312dc9e0f43dcb8`](https://github.com/feathericons/feather/tree/1b002399e8758fb2bccea4d07312dc9e0f43dcb8/icons).
Copyright (c) 2013-2023 Cole Bemis. Distributed under the [MIT license](LICENSE);
retain the copyright and license notice when redistributing these assets.

The files in `masks/` are transparent 48 × 48 PNG raster derivatives. The original
batch used rsvg-convert 2.62.3 / Cairo 1.18.4. Use their alpha channel with the existing
Avalonia `ImageBrush`/`OpacityMask` approach and a theme foreground color. They
cover 16–24 logical pixels through 200% display scaling. Larger sizes need larger
derivatives or vector rendering.
`download.svg` uses a narrower tray and a wider arrowhead to center the ink in its square.
`masks/download.png` is rendered from it with `rsvg-convert -w 48 -h 48`.
`masks/star-filled.png` is the one filled derivative: `star.svg` rendered the same way
with `fill="currentColor"` instead of `fill="none"`; it now marks a rated star only.
`masks/heart-filled.png` is the filled derivative of `heart.svg` made the same way (`fill="currentColor"`, `rsvg-convert -w 48 -h 48`,
rsvg-convert 2.62.4 / Cairo 1.18.6, the same call reproduces `heart.png` byte for byte): the marked favorite (Tom, 25.11.2026: the favorite
is a heart everywhere, the star belongs to the rating).
`skip-forward` (next frame) and `repeat` (A–B loop) of the video transport were added from the
same release with the same renderer and size; `rotate-cw` (rotate 90°) likewise.
`tag` (the tagging page in the footer) likewise.
`film` (gallery filmstrip), `layers` (post overlay), `mouse-pointer` (wheel navigation)
and `pause-circle` (pause on focus loss) are from the same pinned release.
Their masks were rendered with `rsvg-convert -w 48 -h 48` (rsvg-convert 2.62.4 / Cairo 1.18.6).
`shuffle` (another header tagline) is unchanged from the same pinned release,
with a 48 × 48 mask rendered using `rsvg-convert` 2.62.4 / Cairo 1.18.6.
`trending-up`/`trending-down` (download priority) and `maximize-2` (fit one
column) are unchanged from the same pinned release and rendered like `shuffle`.
`hard-drive` (footer disk activity) is from the same release and rendered the same way.
`chevrons-up` and `chevrons-down` (move to the start or the end of the tagging queue) are two stacked chevrons in the same stroke
style, written as SVG and rendered with the same renderer and size; Feather's own chevrons-up/down use the same two polylines.
`chevron-down` and `chevron-up` (the open/closed state arrow of the tagging selection state) are the single-polyline mirrors of `chevron-left`,
written as SVG in the same stroke style and rendered with the same renderer and size (rsvg-convert 2.62.3; the same call reproduces `chevron-left.png` byte for byte).
`star-half` (the media rating: edit, set, remove and manage ratings, so a rating no longer shares the favourite's star) is `star.svg`'s outline with
its left half filled (the left points of the same polygon with `fill="currentColor"`), written as SVG in the same stroke style and rendered with the
same renderer and size (`rsvg-convert -w 48 -h 48`).
`help` (the plain question mark for the shortcut hints, no ring) is the question-mark stroke of `help-circle.svg` without the circle, enlarged about 1.4 times
about the centre so it fills the 24 grid like the other marks, written as SVG in the same stroke style and rendered with the same renderer and size (`rsvg-convert -w 48 -h 48`).

`panel-left`, `panel-right`, `workspace-expand` and `workspace-shrink` are MeowChan's own drawings, not Feather originals (MIT-licensed
Feather is only their style reference: 24 grid, 2 px round stroke, the frame of `sidebar.svg`). `panel-left`/`panel-right` are that frame with
the divider and the filled left or right part (the side panel the switch controls); `workspace-expand`/`workspace-shrink` are the frame with
two arrows pointing apart or together (viewer focus mode). Rendered like the others (`rsvg-convert -w 48 -h 48`). `sidebar.svg` is no longer
used by a command.

`flip-horizontal` uses MeowChan’s own Feather-style drawing of two triangles
around a vertical mirror axis. The 48 × 48 mask uses the same renderer.

`folder-check` (Downloads: confirm the storage location and adopt existing files) is MeowChan's own drawing, not a Feather original:
the unchanged outline of `folder.svg` with a check mark inside, in the same stroke style. Rendered like the others
(`rsvg-convert -w 48 -h 48`, rsvg-convert 2.62.4 / Cairo 1.18.6; the same call reproduces `folder.png` byte for byte).

`panel-bottom` rotates MeowChan’s `panel-right` artwork for the bottom dock, with the same 48 × 48 mask. `panel-top` mirrors it vertically.

`calendar` (the reader's "Jump to day" calendar) is the Feather calendar in its own stroke style: the 18 × 18 rounded frame (`x="3" y="4"`, `rx="2"`),
the two binder pins at `x = 8` and `x = 16` and the header rule at `y = 10`. Rendered like the others (`rsvg-convert -w 48 -h 48`).

`droplet`, `shield`, `upload`, `package` and `trash-2` are unchanged originals from the same
pinned release. They mark color customization, rules, export, archive import and archive cleanup,
respectively. Their masks use `rsvg-convert -w 48 -h 48` (rsvg-convert 2.62.4 / Cairo 1.18.6).

`keyboard` and `bookmark` are MeowChan drawings in the Feather stroke style. Their masks use `rsvg-convert -w 48 -h 48`.
