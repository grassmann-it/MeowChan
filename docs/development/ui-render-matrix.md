# Gerenderte UI-Abnahme: Screenshot-Matrix (`scripts/ui/screenshot-matrix.sh`)

Dieses Dokument beschreibt die vorbereitete Screenshot-Matrix für die visuelle Abnahme der neuen 1.2.0-Oberflächen in MeowChan. Das Skript [screenshot-matrix.sh](../../scripts/ui/screenshot-matrix.sh) startet einen **bereits gebauten** Stand von `MeowChan.DesktopSmoke` in einer vollständig isolierten Linux-Xvfb-Sitzung mit Wegwerf-Testprofilen und sammelt alle PNGs samt Manifest und Offline-Übersicht (`index.html`).

Es ersetzt weder `dotnet test` noch die interaktive Desktop-Abnahme auf dem Zielsystem; es liefert reproduzierbare gerenderte Sichtprüfungs-Artefakte ohne Netzwerkzugriff und ohne Berührung realer Nutzerprofile.

---

## 1. Zielmatrix (108 Zellen)

| Achse | Werte (Standard) | Zweck |
|---|---|---|
| **Flächen (6)** | `plugins`, `details`, `watchers`, `settings`, `firstrun`, `booru-gallery` | Neue / überarbeitete 1.2.0-UI-Flächen |
| **Breiten (3)** | `800`, `1414`, `1920` px (DIP bei Skalierung 1×) | Schmaler Umbruch (< 886 DIP), Referenzbreite (1414 px), Full-HD-Breite (1920 px) |
| **Sprachen (3)** | `de`, `en`, `ru` | Deutsch (lange Wörter), Englisch (Basis), Russisch (Kyrillisch, gebündeltes Sprachpaket) |
| **Themes (2)** | `light`, `dark` | Hell- und Dunkel-Kontrast / Rahmen / Zustandsfarben |

Daraus ergeben sich `6 × 3 × 3 × 2 = 108` Matrix-Zellen. Standardhöhe ist `920` DIP (per `--height` konfigurierbar).

---

## 2. Isolation & Schutzregeln (wiederverwendete Smoke-Infrastruktur)

Das Skript baut kein eigenes Xvfb-/Fenstermanager-Gerüst nach, sondern delegiert jeden Lauf an die bestehenden Runner der `MeowChan.DesktopSmoke`-Infrastruktur:

- [scripts/run-desktop-smoke.py](../../scripts/run-desktop-smoke.py) — startet je Lauf eine eigene `dbus-run-session` (ohne Host-Portals/AT-SPI/systemd), eine eigene `xvfb-run`-Instanz (`3200×2000×24`, `-nolisten tcp`), einen privaten `openbox`-Fenstermanager ([scripts/with-isolated-window-manager.py](../../scripts/with-isolated-window-manager.py)), eine temporäre Arbeitskopie der Smoke-Assembly sowie ein privates Wegwerf-`MEOWCHAN_PROFILE` mit `MEOWCHAN_DISABLE_UPDATE_CHECK=1` und `MEOWCHAN_MOTION=off`.
- [scripts/run-review-fixtures.py](../../scripts/run-review-fixtures.py) — nutzt denselben isolierten Runner für parametrisierte `ReviewFixtureScenes`-Breiten (`--scene settings-<W>-<theme>-<lang> --media 0`) inklusive `control-tree.json`, `state.json`, `grayscale.png` und `bundle.json`.

Zusätzliche Schutzmaßnahmen in `scripts/ui/screenshot-matrix.sh`:

1. **Kein Zugriff auf echte Profile:** `--output` wird gegen `~/.oChan`, `~/.oChan.1.2.0`, `~/.config/MeowChan`, `~/.local/share/MeowChan` und Pfadsegmente mit `.oChan*` oder `oChan-120-dogfood` geprüft und bei Treffer mit Exit-Code `2` abgelehnt.
2. **Kein Fallback auf den persönlichen Desktop:** Nur Linux mit vollständigem Xvfb/Openbox/DBus-Werkzeugsatz (`python3`, `dotnet`, `dbus-run-session`, `xvfb-run`, `Xvfb`, `xauth`, `openbox`, `xprop`). Alle geerbten `DISPLAY`-, `WAYLAND_DISPLAY`-, `XAUTHORITY`-, `DBUS_*`-, `XDG_*DESKTOP*`-, `GIT_*`-, `MEOWCHAN_*`- und `OCHAN_*`-Variablen werden vor jedem Kindaufruf per `env -0`/`env -u` entfernt.
3. **Frisches Ausgabeverzeichnis:** Bereits vorhandene `--output`-Pfade werden nie überschrieben.
4. **Xvfb-Geometrieprüfung vor Start:** Prüft `ceil(width * scale) <= 3200` und `ceil(height * scale) <= 2000` (entspricht dem virtuellen Bildschirm von `run-desktop-smoke.py`). Bei `1920 DIP` ist daher `--scale 1` (1920 px) oder `--scale 1.5` (2880 px) zulässig, `--scale 2` (3840 px > 3200 px) wird vor dem Start abgelehnt.
5. **Saubere Prozessbereinigung:** Kein `pkill -f`. Jeder Kindlauf nutzt die Prozessgruppen-Bereinigung von `run-desktop-smoke.py`; ein einmaliger Retry erfolgt ausschließlich bei der bekannten sporadischen Openbox-Startmeldung (`The isolated window manager exited during startup|did not become ready`) in einem frischen `-retry`-Verzeichnis.

---

## 3. Voraussetzungen (Linux)

Systempakete (Debian/Ubuntu):

```sh
sudo apt-get install -y xvfb xauth openbox x11-utils dbus-daemon libdbus-1-3 libxtst6 python3
```

Gebaute `MeowChan.DesktopSmoke`-Assembly (separat vor dem Aufruf erzeugen):

```sh
dotnet build tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj -c Release
```

---

## 4. Aufruf & Optionen

```sh
# 1. Trockenlauf: Voraussetzungen, Matrix-Umfang und exakte Kommandos prüfen (startet kein Xvfb/dotnet)
scripts/ui/screenshot-matrix.sh --output artifacts/ui-render-check --dry-run

# 2. Voller Lauf mit gebauter Release-Assembly
scripts/ui/screenshot-matrix.sh \
  --assembly tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/ui-render-2026-12-05

# 3. Gezielte Teilmatrix (z. B. nur Einstellungen & Pluginseite, inkl. Review-Bundles)
scripts/ui/screenshot-matrix.sh \
  --output artifacts/ui-render-subset \
  --surfaces settings,plugins \
  --widths 800,1414,1920 \
  --languages de,en,ru \
  --themes light,dark \
  --review-artifacts
```

### Wichtige Parameter

| Option | Standard | Bedeutung |
|---|---|---|
| `--output DIR` | *(Pflicht)* | Neues Ausgabeverzeichnis (darf noch nicht existieren). |
| `--assembly PATH` | Auto (`Release`, dann `Debug`) | Pfad zur gebauten `MeowChan.DesktopSmoke.dll`. |
| `--surfaces LIST` | `plugins,details,watchers,settings,firstrun,booru-gallery` | Kommagetrennte Auswahl der Flächen. |
| `--widths LIST` | `800,1414,1920` | Kommagetrennte Fensterbreiten in DIP (`>= 640`). |
| `--height PX` | `920` | Fensterhöhe in DIP (`>= 480`). |
| `--languages LIST` | `de,en,ru` | Kommagetrennte Sprachcodes. |
| `--themes LIST` | `light,dark` | Kommagetrennte Themes (`light`, `dark`). |
| `--work-view MODE` | `Simple` | Arbeitsansicht für parametrierbare Szenen (`Barebones`, `Simple`, `Advanced`). |
| `--scale FACTOR` | `1` | Anzeigeskalierung (`1`, `1.5`, `2`), weitergeleitet an `run-desktop-smoke.py --scale`. |
| `--timeout SECONDS` | `240` | Zeitlimit je einzelnem Smoke-Lauf. |
| `--mode MODE` | `auto` | `auto`, `smoke-reuse` oder `direct-matrix` (siehe Abschnitt 5). |
| `--review-artifacts` | aus | Aktiviert `--review-artifacts` für `control-tree.json`, `state.json`, `grayscale.png`, `bundle.json`. |
| `--strict-matrix` | aus (an bei `direct-matrix`) | Exit-Code `1`, sobald mindestens eine angeforderte Matrix-Zelle fehlt oder nicht exakt abgedeckt ist. |
| `--no-html` | aus | Erzeugt nur JSON-Dateien ohne `index.html`. |
| `--dry-run` | aus | Druckt Plan und Kommandos ohne Prozessstart. |

---

## 5. Zwei Betriebsmodi & ehrliche Abdeckungsbilanz

### Modus `smoke-reuse` (funktioniert sofort mit Stand `df2b9bf0e`)

Im Modus `smoke-reuse` (automatisch gewählt, solange `MeowChan.DesktopSmoke.dll --list-scenarios` kein Szenario `ui-render-matrix` meldet) führt das Skript die vorhandenen, unveränderten `MeowChan.DesktopSmoke`-Szenarien aus:

| Fläche | Ausgeführte Bestandssmokes | Exakte Zielzellen (bei Standard-Matrix) | Referenz-Screenshots (abweichende Breite/Sprache/Theme) | Offene Lücken bis 108/108 |
|---|---|---|---|---|
| `plugins` | `--mode plugins` + `MEOWCHAN_PLUGIN_PAGE_CAPTURES_ONLY=1` (`PluginPageCaptureChecks.cs`) | 0 / 18 | `1440×920`, `900×760`, `860×760` × `de, en` × `light, dark` (Übersicht, Quelle, Filter, Neu, 1-Spalte, Liste) | Breiten `800/1414/1920`, Sprache `ru` |
| `details` | `MEOWCHAN_DOWNLOADS_INSPECTOR_ONLY=1` (`DownloadsInspectorChecks.cs`) | 0 / 18 | `1440×920` (`post`, `media`, `media-88`) × `en` × `light, dark`; `960×710` (`compact`, `en`) | Breiten `800/1414/1920`, Sprachen `de, ru`, Mehrfachauswahl-/Board-Zeile |
| `watchers` | `MEOWCHAN_DOWNLOADS_BOORU_WATCHERS_ONLY=1` (`DownloadsBooruWatcherChecks.cs`) | 0 / 18 | `1340×850` (`wide`) und `500×640` (`narrow`) in `en` (Standardtheme) | Breiten `800/1414/1920`, Sprachen `de, ru`, explizites `light`/`dark`-Paar |
| `settings` | `run-review-fixtures.py --scene settings-<W>-<theme>-<lang> --media 0` + `MEOWCHAN_RULES_SETTINGS_CAPTURES_ONLY=1` + `MEOWCHAN_PREVIEW_LANGUAGES_ONLY=1` | **12 / 18** (`800/1414/1920` × `de, en` × `light, dark` bei Skalierung 1×) | Alle 8 Kategorien (`1440/900`, `en/de`, `light/dark`) + `ru` in `light/dark` bei `1380×850` | `ru` bei exakten Breiten `800/1414/1920` (und alle Breiten bei `--scale != 1`) |
| `firstrun` | `MEOWCHAN_DIALOG_GALLERY_ONLY=1` mit `MEOWCHAN_DIALOG_GALLERY_SCENES=frame-shell` (`DialogFrameChecks.Shell.cs`) | 0 / 18 | `FirstRunSetupWindow` Standard-, Fehler- und Mindestgröße × `en, de` × `light, dark` | Sprache `ru`, Hauptfenster-Kontextbreiten `800/1414/1920` |
| `booru-gallery` | `MEOWCHAN_BOORU_WORKBENCH_ONLY=1` + `MEOWCHAN_BOORU_SHOTS=...` (`BooruWorkbenchChecks.Gallery.cs`) | 0 / 18 | `booru-gallery-toolbar-light.png` (`1380×850`, `en`, `light`), `booru-derpibooru-attribution-*`, `booru-search-{light,dark}.png`, `booru-watchers-dark.png` | Breiten `800/1414/1920`, Sprachen `de, ru`, `dark` für `BooruGalleryPanel` |

Wichtig: `matrix-manifest.json` und `index.html` weisen **jede nicht exakt getroffene Zelle** ausdrücklich als `uncovered_by_existing_smoke` aus (nie als künstliches Grün). Referenz-Screenshots werden separat unter jeder Fläche angezeigt und mit ihren echten PNG-Abmessungen aus dem IHDR-Header gelistet.

### Modus `direct-matrix` (Schnittstelle für das C#-Folgeszenario `ui-render-matrix`)

Der Selektor `MEOWCHAN_UI_RENDER_MATRIX_ONLY=1` ist als Root-Szenario `ui-render-matrix` registriert, bleibt ohne den dedizierten Renderer aber nicht ausführbar. `--mode auto` ignoriert übersprungene Einträge in `dotnet <assembly> --list-scenarios` und verwendet weiterhin `smoke-reuse`. Sobald ein Folgeschritt den Renderer ergänzt und den Eintrag freigibt, übergibt das Skript für `direct-matrix` diesen Vertrag:

| Umgebungsvariable | Beispielwert | Beschreibung |
|---|---|---|
| `MEOWCHAN_UI_RENDER_MATRIX_ONLY` | `1` | Aktiviert das Root-Szenario `ui-render-matrix`. |
| `MEOWCHAN_UI_MATRIX_SURFACES` | `plugins,details,watchers,settings,firstrun,booru-gallery` | Zu rendernde Flächen. |
| `MEOWCHAN_UI_MATRIX_WIDTHS` | `800,1414,1920` | Zielbreiten in DIP. |
| `MEOWCHAN_UI_MATRIX_HEIGHT` | `920` | Zielhöhe in DIP. |
| `MEOWCHAN_UI_MATRIX_LANGUAGES` | `de,en,ru` | Sprachcodes (`Texts.SetLanguage`). |
| `MEOWCHAN_UI_MATRIX_THEMES` | `light,dark` | Themes (`ThemeVariant.Light` / `ThemeVariant.Dark`). |
| `MEOWCHAN_UI_MATRIX_VIEW` | `Simple` | Arbeitsansicht (`Barebones`, `Simple`, `Advanced`). |
| `MEOWCHAN_UI_MATRIX_OUTPUT` | `<run-dir>/matrix-shots` | Zielverzeichnis für PNGs und optionales `manifest.json`. |

Erwarteter Dateiname je Zelle unter `$MEOWCHAN_UI_MATRIX_OUTPUT`:

```text
<surface>/<surface>-<width>x<height>-<lang>-<theme>.png
```

Optional darf `UiRenderMatrixChecks` eine Datei `$MEOWCHAN_UI_MATRIX_OUTPUT/manifest.json` mit `{"cells": [{"id": "firstrun-1414-de-dark", "is_modal": true}]}` schreiben; für modale Dialogfenster (`is_modal: true`, wie `FirstRunSetupWindow`) prüft der Indexer eine Mindestbreite (`>= 400 * scale` px) statt der exakten Hauptfensterbreite.

---

## 6. Ausgabestruktur

```text
<output>/
  matrix-plan.json        # Angeforderte Parameter, Modus, Assembly-SHA256, Git-HEAD, Tool-Pfade
  matrix-manifest.json    # Vollständige Bilanz aller Zellen (exact / uncovered / missing / failed) + alle PNGs mit SHA-256 & Maßen
  index.html              # Offline-Prüfansicht mit Filtern (Fläche, Theme, Sprache) und vollständiger Status-Tabelle
  runs/                   # Unveränderte Rohdaten und Logs der einzelnen run-desktop-smoke.py / run-review-fixtures.py Läufe
    ledger.jsonl
    ...
  screenshots/            # Nach Fläche sortierte Kopien für schnelles Durchsehen
    plugins/
    details/
    watchers/
    settings/
    firstrun/
    booru-gallery/
```

---

## 7. Abnahme-Checkliste für die Sichtprüfung

Beim Durchsehen von `<output>/index.html` je Fläche besonders prüfen:

1. **Pluginseite (`plugins`):** Kopfzeile ohne Überlappung bei 800 / 1414 / 1920 px; Schalter rechtsbündig und bei langen Namen/Statuswörtern (`Experimentell` / `Экспериментальный`) nie abgeschnitten; Einspaltigkeit unter 886 DIP mit erreichbarem Zurück-Knopf; „Braucht Aufmerksamkeit“-Karte lesbar in Hell und Dunkel.
2. **Details-Leiste (`details`):** `ActionLabelRow` blendet Labels in fester Reihenfolge von rechts nach links aus und holt „Export“ / „Fehlende Medien laden“ nur mit Label nach vorn; bei 800 px schaltet der Inspector sauber in das 320-px-Overlay um; russische/deutsche Labels brechen nicht um und werden nicht beschnitten.
3. **Watcher-Reiter (`watchers`):** Reiter zeigt Profil-Gesamtzahl `Booru-Watcher (n)`, Filter-Zeile und Details-Schalter bleiben ausgerichtet, Status-Pille (Punkt + Text) ist in Hell/Dunkel kontrastreich, Funde-Zeilen bleiben einzeilig mit sauberer Ellipse.
4. **Einstellungen (`settings`):** Kategorienavigation, Suchfeld, Eingaben und Speichern/Verwerfen-Fußleiste überlappen sich bei 800 / 1414 / 1920 px nicht; kyrillische Texte (`ru`) nutzen saubere Schriftdarstellung ohne abgeschnittene Beschriftungen.
5. **Erststart (`firstrun`):** `FirstRunSetupWindow` hält Kopf, Fehlerleiste und Fußzeile („Später“ / „Übernehmen“) außerhalb des Scrollbereichs; Ordnerprüfung, Limits (`MiB/s`, parallele Downloads) und lange Texte in `de`/`en`/`ru` sind vollständig lesbar.
6. **Booru-Galerie (`booru-gallery`):** Toolbar-Gruppen (Auswahl, Zurück/Zähler/Vor, Herunterladen, Post öffnen, Neues Fenster, Vollbild) stehen sauber ausgerichtet; Labels neben „Post öffnen“ und „Neues Fenster“ erscheinen bei Platz und weichen bei 800 px ohne Überlappung zurück; Statuszeile und Tag-Dock bleiben in Hell/Dunkel lesbar.
