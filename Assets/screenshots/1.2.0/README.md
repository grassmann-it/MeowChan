# MeowChan 1.2.0 screenshots

## Release screenshots

Capture the scenes below on the final release candidate in **Dark** mode at 1×.
The README uses scenes 1–4, the release notes use 1–8, and this gallery uses 1–12.
Use an isolated capture profile with visually reviewed, safe-for-work subjects.
Use 1920 × 1080 for the app window, except for scene 4 at 900 × 920.

| Scene | Window contents | UI | PNG |
| --- | --- | --- | --- |
| 1 | Downloads → Details → Posts | EN | `rc-01-downloads-inline-reply-en-dark.png` |
| 2 | Danbooru → Gallery → Details and Posts | EN | `rc-02-booru-danbooru-gallery-en-dark.png` |
| 3 | Media → Gallery → View | EN | `rc-03-media-gallery-filmstrip-en-dark.png` |
| 4 | Downloads → Details → Posts in the bottom dock | DE | `rc-04-downloads-bottom-dock-de-dark.png` |
| 5 | Downloads → Details → Media | EN | `rc-05-downloads-thread-media-en-dark.png` |
| 6 | Media → Cats and cameras → Grid | EN | `rc-06-media-album-grid-en-dark.png` |
| 7 | Gallery → Tag | DE | `rc-07-gallery-tagging-de-dark.png` |
| 8 | Plugins → Sources → Boorus | EN | `rc-08-plugins-booru-sources-en-dark.png` |
| 9 | e926 → Grid → Details | EN | `rc-09-booru-e926-grid-en-dark.png` |
| 10 | Archive → Reader → Find in thread | EN | `rc-10-archive-reader-find-en-dark.png` |
| 11 | Downloads → Booru Watchers → Findings | EN | `rc-11-downloads-aibooru-watcher-en-dark.png` |
| 12 | Media → Find similar → Compare | EN | `rc-12-media-photo-similarity-en-dark.png` |

<!-- Publish this gallery after the twelve final release screenshots are in place.

[![Downloads shows a saved cat photo with the reply expanded underneath.](rc-01-downloads-inline-reply-en-dark.png)](rc-01-downloads-inline-reply-en-dark.png)

*Read the reply right below the cat photo while you stay in Downloads.*

*Die Antwort steht direkt unter dem Katzenfoto in der Downloadliste.*

[![A large Danbooru cat image sits beside its source tags and the current page’s thumbnails.](rc-02-booru-danbooru-gallery-en-dark.png)](rc-02-booru-danbooru-gallery-en-dark.png)

*One Danbooru post up close, with its source tags and the rest of the page beside it.*

*Ein Danbooru-Bild in Großansicht. Daneben stehen seine Quell-Tags und die übrigen Treffer der Seite.*

[![A night photo from the Recent Photo Thread fills the Gallery above its filmstrip.](rc-03-media-gallery-filmstrip-en-dark.png)](rc-03-media-gallery-filmstrip-en-dark.png)

*Open a photo from Media and browse the saved shots in the filmstrip.*

*Ein Foto aus der Medienseite öffnen und im Filmstreifen durch die gespeicherten Aufnahmen blättern.*

[![A narrow German Downloads window shows the post and photo side by side below the download list.](rc-04-downloads-bottom-dock-de-dark.png)](rc-04-downloads-bottom-dock-de-dark.png)

*At 900 pixels wide, the photo and its replies sit below the download list.*

*Bei 900 Pixeln Breite stehen Foto und Antworten unter der Downloadliste.*

[![The Downloads Media tab shows a grid of saved cat photos next to the selected watch.](rc-05-downloads-thread-media-en-dark.png)](rc-05-downloads-thread-media-en-dark.png)

*The Media tab gathers the photos from this cat thread in one grid.*

*Der Medien-Reiter zeigt die Fotos dieses Katzenthreads in einem Raster.*

[![The Media grid for Cats and cameras shows cat portraits and shots from the photography board.](rc-06-media-album-grid-en-dark.png)](rc-06-media-album-grid-en-dark.png)

*One local album brings together cat photos and shots from the photography board.*

*Ein lokales Album vereint Katzenbilder und Aufnahmen vom Fotografie-Board.*

[![A cat portrait stays visible beside the German tag panel, with Katze and Porträt tags and a favorite heart.](rc-07-gallery-tagging-de-dark.png)](rc-07-gallery-tagging-de-dark.png)

*Tag a cat portrait and mark it as a favorite while it stays in view.*

*Das Katzenporträt bleibt beim Taggen und Favorisieren im Blick.*

[![The Booru sources list shows Gelbooru.com switched off with its Beta notice.](rc-08-plugins-booru-sources-en-dark.png)](rc-08-plugins-booru-sources-en-dark.png)

*Browse Booru sources and check the support level for each one.*

*Die Quellenliste zeigt, welche Boorus verfügbar sind und welchen Reifestand sie haben.*

[![An e926 grid shows a safe-rated cat search in a tab beside Danbooru.](rc-09-booru-e926-grid-en-dark.png)](rc-09-booru-e926-grid-en-dark.png)

*A safe-rated cat search on e926 opens in its own tab.*

*Die Safe-Katzensuche auf e926 hat ihren eigenen Reiter.*

[![The Reader highlights a search result in a reply about a night photo.](rc-10-archive-reader-find-en-dark.png)](rc-10-archive-reader-find-en-dark.png)

*A word from the critique leads back to the reply about the night photo.*

*Ein Wort aus der Fotokritik führt zurück zur Antwort auf die Nachtaufnahme.*

[![A paused AIBooru cat watcher shows the saved findings.](rc-11-downloads-aibooru-watcher-en-dark.png)](rc-11-downloads-aibooru-watcher-en-dark.png)

*Revisit the cat posts found by an AIBooru watcher.*

*Die Suchbeobachtung zeigt die auf AIBooru gefundenen Katzenbilder.*

[![Two files of the same cat photo appear beside each other with different pixel dimensions.](rc-12-media-photo-similarity-en-dark.png)](rc-12-media-photo-similarity-en-dark.png)

*Compare two sizes of the same cat photo side by side.*

*Dasselbe Katzenfoto in zwei Auflösungen direkt nebeneinander vergleichen.*
-->

## Documentation smoke captures

- **Capture tool:** Generate reference PNGs for `docs/Help.md` against a built candidate with [scripts/ui/release-gallery.sh](../../../scripts/ui/release-gallery.sh) in an isolated Linux Xvfb session.
- **Window geometry:** Fixed `1600×1000` DIP at `1×` render scaling (`Simple` work view).
- **Content provenance:** 100% synthetic, neutral SFW demo profile generated by [tests/Fixtures/demo-profile/generate-demo-profile.py](../../../tests/Fixtures/demo-profile/generate-demo-profile.py) (procedural CC0-1.0 artwork, fictional SFW threads, `General`-rated Booru demo posts & watchers, RFC 2606 `.invalid` URLs). Zero personal user profiles, zero real third-party board posts, zero NSFW content.
- **Themes & languages:** Light and Dark themes in English (`en`, used in `README.md`, `docs/Help.md`, and release notes) and German (`de`, additionally used in `docs/Help.md`).
- **PNG optimization:** Lossless PNG optimization (`oxipng` / `optipng` / `pngcrush` / Pillow `compress_level=9`), file sizes reported in `KiB` / `MiB` in `gallery-manifest.json`.
- **Packaging safety:** `Assets/screenshots/**` is excluded from `<AvaloniaResource>` in [MeowChan.csproj](../../../MeowChan.csproj) so documentation images are never embedded in desktop application binaries.

### Reference inventory (36 PNGs)

| Motif | English (Light / Dark) | Deutsch (Hell / Dunkel) | Subject |
| --- | --- | --- | --- |
| Downloads with Details | `downloads-details-en-light.png` / `downloads-details-en-dark.png` | `downloads-details-de-light.png` / `downloads-details-de-dark.png` | Downloads workspace with docked Details inspector |
| Thread Reader | `reader-en-light.png` / `reader-en-dark.png` | `reader-de-light.png` / `reader-de-dark.png` | Offline thread reader with quotes, replies, and media sidebar |
| Media & Gallery | `media-gallery-en-light.png` / `media-gallery-en-dark.png` | `media-gallery-de-light.png` / `media-gallery-de-dark.png` | Media grid / Gallery viewer with filmstrip, hearts, and ratings |
| Tagging | `tagging-en-light.png` / `tagging-en-dark.png` | `tagging-de-light.png` / `tagging-de-dark.png` | Tagging queue, stamp set, and quick-tag surface |
| Booru Gallery | `booru-gallery-en-light.png` / `booru-gallery-en-dark.png` | `booru-gallery-de-light.png` / `booru-gallery-de-dark.png` | Booru search and inline gallery over SFW General demo posts |
| Booru Watchers | `booru-watchers-en-light.png` / `booru-watchers-en-dark.png` | `booru-watchers-de-light.png` / `booru-watchers-de-dark.png` | Booru watchers list and status indicators |
| Sources & Plugins | `plugins-en-light.png` / `plugins-en-dark.png` | `plugins-de-light.png` / `plugins-de-dark.png` | Merged Sources & Plugins page with bundled sources and filters |
| Settings | `settings-en-light.png` / `settings-en-dark.png` | `settings-de-light.png` / `settings-de-dark.png` | Settings editor with category navigation and search |
| Status & Performance | `status-performance-en-light.png` / `status-performance-en-dark.png` | `status-performance-de-light.png` / `status-performance-de-dark.png` | Status page (Statistics, Performance diagnostics, and Diagnostics) |

### Regeneration and Help activation

```sh
# 1. Capture and optimize into a fresh staging directory for visual review:
scripts/ui/release-gallery.sh \
  tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/release-gallery-1.2.0

# 2. Promote approved PNGs into Assets/screenshots/1.2.0 and activate the Help.md image blocks:
scripts/ui/release-gallery.sh \
  tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/release-gallery-1.2.0-final \
  --publish-dir Assets/screenshots/1.2.0 \
  --activate-docs
```

Detailed pipeline documentation: [docs/development/release-gallery.md](../../../docs/development/release-gallery.md).
