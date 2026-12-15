# Neutral SFW Demo Profile Fixture (`tests/Fixtures/demo-profile/`)

Dieses Verzeichnis enthält die deklarative Spezifikation und den deterministischen Generator für ein neutrales, vollständig synthetisches **SFW-Demo-Profil** zur Erstellung der MeowChan-1.2.0-Release-Screenshots.

## Schutz- & Inhaltsregeln

- **Keine echten Nutzerdaten:** Es werden weder persönliche Profile (`~/.oChan*`, `~/.config/MeowChan`, `oChan-120-dogfood`) noch reale Threads oder heruntergeladene Fremddateien gelesen.
- **Keine NSFW-Inhalte:** Alle Motive sind abstrakte/landschaftliche/architektonische/botanische Eigenzeichnungen (CC0-1.0, deterministisch aus Koordinaten gerendert). Der Booru-Katalog erzwingt `maximumRating: "general"` (`rating:g`).
- **Vollständig offline (RFC 2606):** Alle enthaltenen Quell- und Medien-URLs nutzen ausschließlich `.invalid`-Domains (`demo-board.invalid`, `demo-booru.invalid`), sodass selbst bei versehentlichem Start keine realen Hosts kontaktiert werden.
- **Kein Überschreiben:** `generate-demo-profile.py` lehnt bestehende Zielverzeichnisse sowie geschützte Profilpfade mit Exit-Code != 0 ab.

## Dateien

- [demo-spec.json](demo-spec.json) — 8 prozedurale SFW-Platzhaltermotive, 3 erfundene SFW-Threads (9 Posts mit Antworten, Zitaten `>>…` und Greentext), 8 private Tags, Favoriten, 1–5-Sterne-Bewertungen, Farbmarkierungen und Tagging-Warteschlange samt Stempel.
- [booru-demo-posts.json](booru-demo-posts.json) — 8 General-bewertete (`rating:g`) SFW-Demo-Posts und 3 Booru-Watcher (`Active` / `Paused`) für die Booru-Galerie- und Watcher-Ansichten.
- [generate-demo-profile.py](generate-demo-profile.py) — deterministischer Python-3-Generator (nutzt Pillow falls vorhanden, sonst einen Stdlib-PNG-Fallback) inklusive automatischer Nachprüfung (`--verify`) auf PNG-Header, SHA-256-Integrität, SQLite-Schema (`archive.db` mit FTS5-Trigramm-Index), JSON-Verträge und SFW-Filter.

## Aufruf

```sh
# Frisches neutrales Demo-Profil erzeugen und prüfen (z. B. im temporären Arbeitsordner):
python3 tests/Fixtures/demo-profile/generate-demo-profile.py \
  --output /tmp/meowchan-demo-profile \
  --width 1600 --height 1000 --language en --theme Light --work-view Simple

# Bereits erzeugtes Demo-Profil erneut prüfen:
python3 tests/Fixtures/demo-profile/generate-demo-profile.py --verify /tmp/meowchan-demo-profile
```

Das Skript [scripts/ui/release-gallery.sh](../../../scripts/ui/release-gallery.sh) erzeugt das Demo-Profil automatisch in seinem isolierten Arbeitsverzeichnis und übergibt es per `MEOWCHAN_RELEASE_GALLERY_PROFILE` an die Capture-Infrastruktur.
