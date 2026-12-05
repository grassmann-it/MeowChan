# Release-Screenshot-Galerie 1.2.0 (`scripts/ui/release-gallery.sh`)

Dieses Dokument beschreibt die vorbereitete Pipeline zur Erstellung der kuratierten 1.2.0-Release-Screenshots (Plan C1) für `README.md`, `docs/Help.md` und die GitHub-Release-Notes.

## 1. Leitprinzipien & Isolation

- **Neutrales SFW-Demo-Profil:** [tests/Fixtures/demo-profile/](../../tests/Fixtures/demo-profile/README.md) erzeugt deterministisch ein vollständig synthetisches, SFW-beschränktes Profil (8 prozedurale Platzhaltermotive, 3 erfundene SFW-Threads mit Antworten/Zitaten, private Tags, Bewertungen, Tagging-Warteschlange, 8 `General`-bewertete Booru-Demo-Posts + 3 Watcher, RFC-2606-`.invalid`-Adressen). Persönliche Profile (`~/.oChan*`, `~/.config/MeowChan`, `oChan-120-dogfood`) werden niemals gelesen oder berührt.
- **Privater Linux-Xvfb:** Jeder Capture-Lauf delegiert ausschließlich an [scripts/ui/screenshot-matrix.sh](../../scripts/ui/screenshot-matrix.sh) und [scripts/run-desktop-smoke.py](../../scripts/run-desktop-smoke.py) (privates `Xvfb` `3200×2000×24`, `openbox`, private `dbus-run-session`, bereinigte Umgebung, kein Host-`DISPLAY`/`WAYLAND_DISPLAY`, kein `pkill -f`).
- **Einheitliches Format & PNG-Optimierung:** Zielformat ist `1600×1000` px bei Skalierung `1×`. Alle kuratierten PNGs werden verlustfrei optimiert (`oxipng` → `optipng` → `pngcrush` → eingebautes Python-Pillow `optimize=True, compress_level=9`), Dateigrößen werden in `KiB`/`MiB` protokolliert.

## 2. Kuratierte Motive (9 Motive × Hell/Dunkel × EN/DE = 36 Bilder)

| Motiv-Slug | Ansicht (DE) | Ansicht (EN) | Zielpfad unter `Assets/screenshots/1.2.0/` |
|---|---|---|---|
| `downloads-details` | Downloads mit Details | Downloads with Details | `downloads-details-{en,de}-{light,dark}.png` |
| `reader` | Thread-Leser | Thread Reader | `reader-{en,de}-{light,dark}.png` |
| `media-gallery` | Medien-Galerie | Media & Gallery | `media-gallery-{en,de}-{light,dark}.png` |
| `tagging` | Tagging | Tagging Queue & Panel | `tagging-{en,de}-{light,dark}.png` |
| `booru-gallery` | Booru-Galerie | Booru Search & Gallery | `booru-gallery-{en,de}-{light,dark}.png` |
| `booru-watchers` | Booru-Watcher | Booru Watchers | `booru-watchers-{en,de}-{light,dark}.png` |
| `plugins` | Pluginseite | Sources & Plugins | `plugins-{en,de}-{light,dark}.png` |
| `settings` | Einstellungen | Settings | `settings-{en,de}-{light,dark}.png` |
| `status-performance` | Status / Leistung | Status & Performance | `status-performance-{en,de}-{light,dark}.png` |

## 3. Betriebsmodi (`auto`, `direct-gallery`, `smoke-reuse`)

### `smoke-reuse` (sofort nutzbar mit bestehendem Stand `fbb3953c1` / INT-R12)

Solange `dotnet <assembly> --list-scenarios` kein eigenes Szenario `release-gallery` meldet, nutzt `--mode auto` automatisch `smoke-reuse`:

1. Erzeugt das neutrale SFW-Demo-Profil unter `<output>/demo-profile`.
2. Ruft `scripts/ui/screenshot-matrix.sh --mode smoke-reuse` für `details`, `booru-gallery`, `watchers`, `plugins`, `settings` bei `--widths 1600 --height 1000` auf.
3. Ruft `scripts/run-desktop-smoke.py` für `ui-catalog` (eingegrenzt auf die 9 Zielmotive in Light/Dark × EN/DE) sowie `statistics` (synthetische I/O-Verlaufskurven) auf.
4. Kuratiert die besten PNGs je `(motiv, sprache, theme)` nach `<output>/curated/`, optimiert sie verlustfrei und dokumentiert **ehrlich** die echte Pixelauflösung (`exact` vs. `reference_size` bzw. optional `--geometry-policy pad`) in `gallery-manifest.json` sowie `index.html`.

### `direct-gallery` (Vertrag für das native `1600×1000`-Szenario)

Sobald ein Folgeschritt das Szenario `release-gallery` (`MEOWCHAN_RELEASE_GALLERY_ONLY=1`) in `MeowChan.DesktopSmoke` registriert (inkl. C3-Segment **Leistung** unter **Status**), erkennt `--mode auto` es automatisch und übergibt:

| Umgebungsvariable | Beschreibung |
|---|---|
| `MEOWCHAN_RELEASE_GALLERY_ONLY=1` | Aktiviert das kuratierte Galerie-Szenario. |
| `MEOWCHAN_RELEASE_GALLERY_PROFILE` | Pfad zum erzeugten neutralen SFW-Demo-Profil (`<output>/demo-profile`). |
| `MEOWCHAN_RELEASE_GALLERY_MOTIFS` | Kommagetrennte Motivliste (`downloads-details,…`). |
| `MEOWCHAN_RELEASE_GALLERY_LANGUAGES` | Kommagetrennte Sprachen (`en,de`). |
| `MEOWCHAN_RELEASE_GALLERY_THEMES` | Kommagetrennte Themes (`light,dark`). |
| `MEOWCHAN_RELEASE_GALLERY_WIDTH` / `HEIGHT` | Feste Zielgröße (`1600` / `1000` DIP). |
| `MEOWCHAN_RELEASE_GALLERY_VIEW` | Arbeitsansicht (`Simple`). |
| `MEOWCHAN_RELEASE_GALLERY_OUTPUT` | Zielordner für `<motif>-<lang>-<theme>.png`. |

## 4. Aufrufbeispiele

```sh
# 1. Voraussetzung: Release-Stand separat bauen (nur im Build-Slot)
dotnet build tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj -c Release

# 2. Trockenlauf (prüft Parameter & zeigt Kommandos ohne Prozessstart)
scripts/ui/release-gallery.sh \
  tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/release-gallery-preview --dry-run

# 3. Kuratierte Bilder in frisches Staging-Verzeichnis rendern & optimieren (für Sichtprüfung / Opus-Auswahl)
scripts/ui/release-gallery.sh \
  tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/release-gallery-1.2.0

# 4. Nach Sichtprüfung in Assets/screenshots/1.2.0 übernehmen und README-/Help.md-Blöcke aktivieren
scripts/ui/release-gallery.sh \
  tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/release-gallery-1.2.0-final \
  --publish-dir Assets/screenshots/1.2.0 \
  --activate-docs
```

> Hinweis zu `MeowChan.csproj`: `Assets/screenshots/**` ist vom `<AvaloniaResource>`-Glob ausgenommen, damit die Dokumentations-Screenshots niemals in die Release-Binaries eingebettet werden.
