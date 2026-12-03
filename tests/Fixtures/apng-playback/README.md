These original synthetic fixtures were generated for MeowChan from one row of
RGBA color values using Python's `struct` and `zlib`. They are covered by the
repository license.

- `finite.png` includes the PNG default image as the first frame and plays twice.
- `separate-default.apng` has an all-green PNG default image outside the animation
  and repeats indefinitely.
- `still.apng` is an ordinary green PNG with an APNG suffix.

Both animations show these 3×1 pixel rows in order. A dash denotes transparency.

| Duration | Left | Center | Right |
| --- | --- | --- | --- |
| 190 ms | red | — | — |
| 270 ms | — | blue | — |
| 300 ms | — | half-white over blue | — |
| 340 ms | — | blue | green |
| 410 ms | — | — | — |

The fixtures split compressed frame bytes across multiple chunks. The first
frame specifies restore-previous disposal, which clears its area because the
canvas starts transparent. The third frame restores the previous blue center.
The fourth frame clears the green pixel after its delay. The fifth uses source
replacement with a transparent pixel to clear the blue center.
