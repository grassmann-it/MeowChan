# Abnahme-Runbook MeowChan 1.2.0 — Native GUI-Abnahme (Stand INT-R10)

- **Stand:** INT-R10 (`c1857be69`, Integrationsbasis für INT-R11)
- **Vorgänger-Runbook:** `abnahme-runbook-neon-2026-12-04.md` (Stand P52 `ce668f65f`, vor den P53-/INT-R9-/INT-R10-Landungen)
- **Automatisierter Runner:** [`scripts/acceptance/run-native-acceptance.py`](../../scripts/acceptance/run-native-acceptance.py)
- **Geltungsbereich:** Native Abnahme der 29 Basisszenen (+ 4 `GALLERY_ERRORS` = 33 Szenen), 8 dedizierter Linux-GUI-Tasks, 15 bestehender 1.1/1.2-Feature-Registry-Szenen und **4 neuer INT-R10-DesktopSmoke-Szenen** (`details-action-row`, `storage-confirmation-surfaces`, `settings-groups-reset`, `plugin-page-v120`) sowie Abgleich der manuellen Restprüfpunkte.

> **Verbindliche Leitplanken (Tom)**
> - **Kein Downgrade-Pfad zu 1.1.3:** Alle reinen Rückkehr-Nachweise (`MEOWCHAN_113_WRITER`, `extract-linux-writer.py`, „Return to 1.1.3 → Restore a copy“) entfallen. Vorwärts-Upgrades (`0.9` / `1.0.x` / `1.1.x` → `1.2.0`) bleiben Pflicht (siehe `scripts/acceptance/upgrade-113.sh`).
> - **Isolation:** Nie `/home/tomka/Desktop/oChan`, `/home/tomka/Desktop/oChan-120-dogfood` oder Toms echtes Profil (`~/.oChan.1.2.0`) anfassen. Alle GUI-Läufe starten ausschließlich im privaten, stummen Xvfb (`xvfb-run` + `openbox` + privater `dbus-run-session` + frisches Kurzprofil + bei Audio-Szenen `scripts/with-private-null-audio.py`).
> - **Belegverzeichnis außerhalb des Checkouts:** `--output` muss zwingend außerhalb des Worktrees liegen (z. B. `/tmp/mc120-abnahme-*`), damit der Checkout für `verify-legacy102-*.py` sauber bleibt; `run-native-acceptance.py` bricht sonst fail-closed ab.
> - **Build-Regel:** Das Skript baut selbst nichts; es nimmt eine bereits gebaute `MeowChan.DesktopSmoke.dll` (Release-Build über `dotnet` aus `PATH` im Integrationslauf) entgegen.

---

## 1. Was sich seit dem Runbook vom 04.12.2026 (`ce668f65f`) geändert hat (INT-R10)

| # | INT-R10-Bereich | Stand in `c1857be69` | Neue DesktopSmoke- / Testdeckung |
|---|---|---|---|
| **1** | **Neue Pluginseite** (`z120-ns-pluginpage`, `3fde22511`) | Wahrheitsgetreue Statuskarte (aktiv/älter/deaktiviert/Marketplace/ausstehende Konfiguration ohne falsches Grün), `PluginOlderBuildsExpander` startet eingeklappt und setzt sich bei Wiedereinstieg zurück, konditionales `primary` auf `PluginsReviewRepairs` & `PluginSave`, kein redundanter `PluginSelectCandidate`-CTA bei deaktivierten Plugins, 820-dip-Lesemaß `.plugin-prose`, Leerzustand `Grid.ColumnSpan="2"`, Multi-Slot-Worker-Host (`SourceOverviewWorkersPanel`, `PluginOverviewPanel`, `PluginStatusWorker`, `SourcePluginWorker`). | Neu: **`plugin-page-v120`** (`PluginPageV120Checks.cs`) + `PluginPageUxGapsTests`, `PluginWorkerHostPresentationTests`, `SharedWorkerHostTests`. |
| **2** | **Details-Leiste** (`z120-details-actions`) | Neues Panel `ActionLabelRow` (`InspectorActionRow`, 8 dip Gap): Labels neben Icons in strenger Links-nach-Rechts-Reihenfolge, optionale Aktionen (`InspectorRetryAction`, `InspectorExportAction`) wandern ohne Duplikat zwischen Zeile und „⋯“-Menü, Kurzlabels `detail.folder` / `detail.browser`, zugänglicher Name `Read posts`, Mehrfachauswahl zieht „Fehlende Medien laden“ nach vorn, Boards zeigen 3 beschriftete Stammaktionen. | Neu: **`details-action-row`** (`DetailsActionRowChecks.cs`) + `ActionLabelPlanTests`, `GhostButtonStyleTests`. |
| **3** | **„…“-Menü-Bestätigung** (`z120-confirm-banner`, `eb45ce89b`) | `StorageConfirmationBar` und loser Knopf unter der URL-Leiste entfernt. Neuer letzter Eintrag `DownloadsConfirmStorage` im „…“-Menü neben „+ Add“ (`folder-check`-Icon, Zähler `(N)` oder deaktiviert mit Tooltip `work.storageNothing`), Thread-Kontextmenü zeigt `storage.confirm` direkt nach `watch.retry-media` (nur für betroffene Auswahl, Teilmengenzähler `x von y`), Fortschritt `x/y` in Fußzeile, Abbrechen im Menü + Toast nach 1,5 s, Ergebnis-Toast. | Neu: **`storage-confirmation-surfaces`** (`StorageConfirmationSurfaceChecks.cs`) + `DownloadsStorageConfirmationMenuTests`, `DownloadRoutingTests.StorageConfirmationCancel`. |
| **4** | **Diagnose-Knopf & Layout** (`z120-diag-layout`, `e954acdf1`) | `ConfirmStorageButton`, `CancelStorageButton` und `StorageConfirmationStatus` unter *Status → Diagnose* bleiben erhalten (Ergebnis-Toast dort unterdrückt). Rechte Übersichtsspalte (`DiagnosticDetailPane`) auf 360 dip begrenzt mit 2-Zeilen-Ellipsis + Volltext-Tooltip; linke Tabelle bleibt bei 800 / 1414 / 1920 dip oben verankert; gleichartige Einträge gruppiert (`Confirm storage location × N threads`, leere Medienfehler `Media error · No message provided × N`). | Neu: **`storage-confirmation-surfaces`** + bestehend `normal-diagnostics`, `compact-diagnostics`, `DiagnosticsKeyboardMenuTests`. |
| **5** | **2ch-Archiv & Vorschaubilder** (`z120-2ch-archive` `2ff5b7c36`; Nachzügler `z120-2ch-thumbs` für INT-R11) | **Bereits in INT-R10:** Archiv-Thread-URLs für 2ch (`/<board>/arch/<YYYY-MM-DD>/res/<id>.html`, `/<board>/arch/res/<id>.html` auf `2ch.su/.hk/.life/.org`), Wizchan (`/<board>/archive/res/<id>.html`) und LynxChan; automatisches Archive-once statt Dauer-Watch; identische Thread-ID-Zuordnung ohne Doppel-Download. **Offen bis INT-R11 (`z120-2ch-thumbs`):** 404 im Archiv endgültig ohne Retry-Spam, 429-Host-Backoff, Vorschaubild-Ersatz mit Badge „Vorschau“, dezenter Hinweis „Archivierter Thread – nur Vorschaubilder verfügbar“, Einstellung „Bei fehlenden Archiv-Originalen Vorschaubilder speichern“ (Default an). | INT-R10 automatisiert: **`storage-confirmation-surfaces`** (passive Routen- & Inline-Erkennung für 2ch/Wizchan) + `DvachPluginTests`, `WizchanPluginTests`, `ArchiveSourceContractTests`. INT-R11-Vorschaubild-Ersatz: manuell + nach Merge von `z120-2ch-thumbs` ergänzen. |
| **6** | **Quittungen & Abgleich-I/O** (`z120-reconcile-io`, `3ab6196b9` / `59a6a2b56` / `f1cac1ebf`) | Vorläufige Linux-Quittungen (`provisionalUntil`) beim ersten Restore aus `statx` ohne Medien-Hash bei passendem Manifest/Asset-ID/Größe, Fälligkeit über 72 h gestreut; gemeinsames Lesebudget 64 MiB/min (1–256 MiB/min) in 64-KiB-Blöcken; kurze SQLite-Chargen ≤ 16 + `busy_timeout=5000`; Hinzufügen, Einstellungen, Tagging-Queue, Retry und Pause bleiben während eines laufenden Abgleichs frei; Netzwerk/FUSE/macOS weiter Hash. | Teilweise in **`storage-confirmation-surfaces`** (Linux-Quittungs-Bootstrap mit 0 Hashes + Budget-Defaults) + `ProvisionalLinuxReceiptTests`, `CompletedMediaVerificationReadBudgetTests`, `TagQueueHostTests`, `WorkStateSqliteSessionTests`. |
| **7** | **Einstellungsgruppen** (`z120-settings-ux`, `1cd83ed43`) | Progressive Disclosure: `SettingsDownloadsPerformanceGroup` (Downloads) und `SettingsBackgroundPolicyGroup` (Speicher & Grenzen) starten in *Minimal*/*Einfach* zugeklappt, in *Erweitert* offen, und öffnen bei Änderung/Fehler (R6) sowie Suche automatisch. 10 Fachgruppen unter *Speicher & Grenzen* + 1 Performance-Gruppe unter *Downloads* (= 11 Gruppen-Resets mit Bestätigungs-Flyout, rein im Entwurf). Export-Dateinamenvorlage hochgezogen; Einheiten & mehrzeilige Tooltips ergänzt. | Neu: **`settings-groups-reset`** (`SettingsGroupsResetChecks.cs`) + `SettingsResetCoverageTests`, `SettingsResetContractTests`, `SettingsUniformLayoutTests`, `BackgroundPolicySettingsTests`. |

---

## 2. Ausführung der automatisierten nativen Abnahme (privates stummes Xvfb)

Voraussetzung: Release-Build der Integrationsspitze (`MeowChan.DesktopSmoke.dll` + verifizierte gebündelte Plugins via `scripts/package-plugins.py --verify`) liegt vor.

```bash
set -euo pipefail
export SHA="$(git --no-pager rev-parse HEAD)"
export E="/tmp/mc120-abnahme-${SHA:0:9}-$(date +%Y%m%d-%H%M%S)"
export SMOKE_DLL="$PWD/tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll"

# Kompletter automatisierter Lauf (Phase 1a: 33 Szenen + 1b: 8 dedizierte Tasks + 1c: 19 Registry-Szenen inkl. 4× INT-R10):
GITHUB_SHA="$SHA" python3 scripts/acceptance/run-native-acceptance.py \
  --assembly "$SMOKE_DLL" \
  --output "$E/native-all" \
  --phase all

# Einzelphasen bei gezielter Wiederholung:
# Nur die 4 neuen INT-R10-Szenen (~2–3 min):
python3 scripts/acceptance/run-native-acceptance.py \
  --assembly "$SMOKE_DLL" --output "$E/native-int-r10" --phase int-r10

# Nur die 29 Basisszenen ohne 4 GALLERY_ERRORS:
GITHUB_SHA="$SHA" python3 scripts/acceptance/run-native-acceptance.py \
  --assembly "$SMOKE_DLL" --output "$E/native-29" --phase scenes --scenes-29-only
```

**Harte Auswertung (automatisch in `run-native-acceptance.py` eingebaut):**
- Exit-Code `0` nur wenn jede ausgewählte Phase `passed=true`, `0` Fehler, `0` Skips und für alle 33/29 Basisszenen `cleanup_proven=true` nachweist.
- Ergebnisse landen als maschinenlesbares `native-acceptance-report.json` und lesbare Übersicht `native-acceptance-summary.md` in `$E/...`.

---

## 3. Vollständige Spezifikation der 29 (+4 = 33) nativen Basisszenen mit erwartetem Ergebnis

Jede Szene läuft in einem eigenen, frischen Xvfb-/Openbox-/DBus-/Kurzprofil-Prozess über `scripts/run-gui-ci-scenes.py`. Alle 33 Szenen verlangen `exit_code == 0`, `passed == true`, `cleanup_proven == true`, **0 Avalonia-Binding-Fehler** und freigegebenen Profil-Lease nach regulärem Schließen (Ausnahme: `locked-profile` erwartet Exit-Code `2`).

### 3.1 `NORMAL` (9 Szenen)

| # | Szenen-ID | Selektor | Prüfinhalt & INT-R10-Stand | Erwartetes Ergebnis (Abnahmekriterium) |
|---:|---|---|---|---|
| 1 | `normal-core` | `MEOWCHAN_NORMAL_CORE_ONLY` | Normal-Head (`MediaRetry`, `DownloadsFeedback`, `ComparisonCaptures`, `Clipboard`, `UrlDrop`, `Presentation`, `BrandNavigation`, `ReaderLive`, `ReaderReplies`, `PostBookmarks`), 1000er Dispatcher-Snapshot-Burst, Cooldown/Fehler-Projektion, Thread-/Board-Inspector, entsorgte Zeile, Vollbild-Footer-Roundtrip, Schließen über eigene Titelleiste. *INT-R10:* `PART_CheckBar` im `…`-Menü, `TargetVolume` in Fixtures, `ActionLabelRow` im Inspector bleibt konsistent. | `SMOKE PASS: normal head through rendered bindings, synthetic row disposal and fullscreen footer roundtrip; no binding errors.` Alle 1000 Bursts auf UI-Thread, Endwert sichtbar, entsorgte Zeile ignoriert Updates, Titelleisten-Close schließt sauber, Profil-Lease frei. |
| 2 | `normal-grid` | `MEOWCHAN_NORMAL_GRID_ONLY` | `GridChecks` + `DownloadSearchChecks`: Sortierung (`SourceBoard`, numerische `ThreadNumber` 2 vs. 10, `Completion`, `Queued`, `Active`), sichtbare `Active`-Spalte im Standardfenster, Thread-/Board-Kontextmenü mit Zeilenziel & Klick ins Leere, Kopier-Aktionen, 5/5-auf-100%-Suche (`TargetVolume="fixture:known"`). | Numerische Sortierung trennt 2 und 10 korrekt, `Active`-Spalte nicht außerhalb des Viewports, Kontextmenüs schließen auf Leerraum ohne Auswahlverlust, 5/5 gespeicherte Medien zeigen 100 % bei 5 ausgeschlossenen. |
| 3 | `normal-settings-page` | `MEOWCHAN_NORMAL_SETTINGS_PAGE_ONLY` | `SettingsAccessibilityChecks` + `SettingsPageChecks`: Kleinlayout-Prüfung, beibehaltener ungültiger Zahlenentwurf über Seitenwechsel/Sprachwechsel EN↔DE/Theme-Wechsel/View-Wechsel (Barebones↔Simple), fehlgeschlagener Footer-Write mit erneutem Versuch, Speichern/Abbrechen, ausstehende Save-/Picker-Gates. | Ungültiger Rohtext bleibt unverändert bis zur Korrektur, `settings.json` bleibt bei Fehler unangetastet, Theme-/View-Footer synchronisiert nur sein Feld, Abbrechen verwirft Entwurf ohne Seite zu schließen, Save persistiert gültigen Wert. |
| 4 | `normal-diagnostics` | `MEOWCHAN_NORMAL_DIAGNOSTICS_ONLY` | `FeedbackChecks` + `DiagnosticsFeedbackChecks` + `DiagnosticsChecks`: Light/Dark × Simple/Barebones/Advanced × EN/DE bei Mindestgröße (640×480 / 760×500), erhaltener Shell-Fehlerbanner, HTTP-429-Zeilenrealisierung, Aktionszeile (`Copy`/`Open`/`Retry`) bleibt im Segment über dem Footer, `Stale`-Retry deaktiviert Aktionen mit Tooltip `diagnostics.removed`. *INT-R10:* Gruppierte Übersicht & `ConfirmStorageButton` stören Mindestlayout nicht. | Alle 12 Matrixzellen ohne Clipping über dem Footer, `DiagnosticDetails` zeigt vollständigen HTTP-429-Text und erhält Tastaturfokus, entfernter Watch sperrt Retry/Open sauber mit lesbarem Grund. |
| 5 | `sources-page` | `MEOWCHAN_SOURCES_PAGE_ONLY` | `SourcesChecks`: Produktive `SourcesPage` (Lazy-Host nach Navigation geladen), kanonische Quellen-ID/Adresse/Status (`SourcePluginRowStatus`), Sprung in Regel-Editor mit kanonischer Quellen-ID, Handoff zu Downloads (leeres URL-Feld fokussiert, geteilter Zulassungsbericht), schmaler Breakpoint (`<=760` dip, Ein-Spalten-Modus, Zurück-Fokus, 2-zeilige Watch-Vorschau ohne DataGrid). | Produktive Quellen-Aktionen navigieren korrekt, Booru-Quellen bieten keinen Chan-Handoff, schmales Layout wechselt sauber zwischen Liste und Detail, Zurück stellt Zeilenfokus wieder her. |
| 6 | `normal-board-admission` | `MEOWCHAN_NORMAL_BOARD_ADMISSION_ONLY` | `BoardAdmissionChecks`: Mehrere eingefügte Board-URLs (`4chan`, `8kun`) in einem Dialog mit Reitern, lokale Regelprüfung/Ausnahmen, EN/DE-Sprachwechsel, Vorschau-Aufrufe ohne Duplikate. | Beide Boards erscheinen als Reiter in einem Modal, lokale Ausnahmen und Filterregeln werden exakt projiziert, Abbruch/Übernahme lassen keinen hängenden Dialog zurück. |
| 7 | `pause-controls` | `MEOWCHAN_PAUSE_CONTROLS_ONLY` | `PauseChecks` + `PowerUserCommandChecks`: Pause/Fortsetzen über Toolbar-Knopf und Menü in EN & DE, Statuszeile (`shell.paused`), Persistenz in `settings.json` (`DownloadsPaused`), Befehlspalette/Power-User-Befehle. | Pause und Fortsetzen aktualisieren Knopf, Menü, Statuszeile und `settings.json` konsistent in EN & DE; Befehlspalette führt Befehle fokus- und zustandsgetreu aus. |
| 8 | `rules-page` | `MEOWCHAN_RULES_PAGE_ONLY` | `RulesPageChecks`: Regel-Übersicht, Assistent/Editor, Geltungsbereiche (Global/Quelle/Board/Thread), Validierung, Speichern/Bearbeiten/Löschen, Layout bei kleinen Breiten. | Regeln lassen sich ohne Fehler anlegen, validieren, ändern und löschen; ungültige Eingaben werden klar markiert und nicht gespeichert. |
| 9 | `settings-core` | `MEOWCHAN_SETTINGS_CORE_ONLY` | `SettingsChecks` (inkl. `SettingsSectionChecks`): Abschnittsnavigation, Entwurfserhalt über Abschnittswechsel, Fokus-/Viewport-Stabilität bei passivem Sprachwechsel EN↔DE, Zahlen-/Pfad-/Grenzen-Validierung, Speichern/Verwerfen. | Abschnittswechsel verändert weder Entwurf noch Datei; Sprachwechsel behält Fokus und hält den sichtbaren Entwurfsteil im Viewport; Validierung blockt ungültige Werte sauber. |

### 3.2 `MODES` (5 Szenen)

| # | Szenen-ID | CLI-Modus | Prüfinhalt & INT-R10-Stand | Erwartetes Ergebnis (Abnahmekriterium) |
|---:|---|---|---|---|
| 10 | `locked-profile` | `--locked-profile` | Start gegen bereits gesperrtes Profil (gehaltener `ProfileLease`): muss an `StartupErrorWindow` stoppen, ohne `MainWindow` zu erzeugen oder Profildateien (SHA-256-Vergleich) zu verändern. | Exit-Code **2**, lesbare Meldung „This profile is already open in another window. Switch to that window.“, sichtbarer `Exit`-Knopf schließt sauber, bestehender Lease bleibt gehalten, Profildateien byte-identisch. |
| 11 | `no-tray` | `--no-tray` | Start ohne Tray-Fähigkeit (`MinimizeToTray=true`, `CloseToTray=true`, `NoTrayPlatform`): Minimieren, nativer Close und Titelleisten-Close dürfen das Fenster nicht ohne Taskleisten-Zugang verschwinden lassen; `ExitMenuItem` beendet regulär. | Fenster bleibt sichtbar in der Taskleiste (`ShowInTaskbar=true`, minimiert statt verloren), `Exit` beendet mit Exit-Code `0` und freiem Lease. |
| 12 | `tray-failure` | `--tray-failure` | Simulierte Tray-Erstellungsstörung (`NoTrayPlatform(..., fail: true)`): Start gelingt trotzdem, Close/Minimize fallen sicher auf Taskleiste zurück, `Exit` schließt regulär. | Kein Startabbruch, Fenster bleibt über Taskleiste erreichbar, regulärer Exit `0`, kein Binding-Fehler. |
| 13 | `download-session` | `--download-session` | Echte Sitzung mit Offline-HTTP-Transport (`DownloadSessionSmokeApp`): URL-Zulassung, echter 4chan-Fixture-Download, Alias-URL-Dedup, Umschalten Simple↔Barebones bei laufendem Transfer ohne Entwurfs-/Auswahlverlust, zugewiesener Speicherpfad, Schließen und Neustart-Wiederherstellung. *INT-R10:* Konsistent mit bestätigtem Speicherort, Manifest und WAL-Restore. | `SMOKE PASS: real session: URL admission, fixture media, assigned path, native close and restart restoration; no binding errors.` Datei landet exakt am zugewiesenen Pfad und bleibt über Neustart erhalten. |
| 14 | `selection` | `--selection` | `ShellPresentationChecks` + `SelectionChecks` + `BoardAdmissionChecks`: Mehrfachauswahl in Downloads & Archiv (Ctrl/Shift-Klick, Shift+Down, Ctrl+A, Rechtsklick auf Auswahl vs. Leerraum, `Shift+F10`-Kontextmenü), exakte geteilte Archiv-Menüreihenfolge mit ausgeblendeter lokaler Dateiprüfung, Batch-Export-Rückkehr, Watch-only-Löschen, F1-Kürzelhilfe. | Mehrfachauswahl bleibt bei Rechtsklick erhalten, Leerraum-Rechtsklick öffnet kein Menü, Menüreihenfolge stimmt exakt mit dem Kontrakt überein, `Delete` löscht im Watch-Tab nur Watches. |

### 3.3 `READER` (10 Szenen, alle unter `--reader-ux`)

| # | Szenen-ID | Selektor | Prüfinhalt | Erwartetes Ergebnis (Abnahmekriterium) |
|---:|---|---|---|---|
| 15 | `reader-navigation` | `MEOWCHAN_READER_NAVIGATION_ONLY` | Reader-Navigation innerhalb von Threads, Sprungziele, Post-Auswahl und Scroll-Verhalten. | `reader-ux scoped reader-navigation`: alle Navigationsschritte treffen den erwarteten Post ohne Fokusverlust. |
| 16 | `reader-owned-navigation` | `MEOWCHAN_READER_OWNED_NAVIGATION_ONLY` | Navigieren aus eigenständigem/geöffnetem Reader-Kontext inkl. Querverweisen und Eigentümerschaft. | `reader-ux scoped reader-owned-navigation`: Eigentümer- und Navigationszustand bleiben über alle Übergänge konsistent. |
| 17 | `reader-gallery-roundtrip` | `MEOWCHAN_READER_GALLERY_ROUNDTRIP_ONLY` | Übergang Reader → Galerie → zurück zum Reader (inkl. Light/Dark-Kontrast der angedockten Galerie-Infozeile gegen die echte Galeriefläche). | `reader-ux scoped reader-gallery-roundtrip`: Galerie öffnet exaktes Medium, Kontrast ≥ 4,5:1 in Light & Dark, Rückkehr stellt Post und Fokus wieder her. |
| 18 | `reader-list-gallery-return` | `MEOWCHAN_READER_LIST_GALLERY_RETURN_ONLY` | Rückweg von der Galerie in die Archiv-Liste/Kartenansicht inkl. Auswahl- und Fokuserhalt. | `reader-ux scoped reader-list-gallery-return`: Schließen der Galerie gibt den Fokus exakt an das auslösende Listen-/Kachelelement zurück. |
| 19 | `reader-returns` | `MEOWCHAN_READER_RETURNS_ONLY` | Rücksprungpfade aus Reader/Overlays in aufrufende Ansichten (Downloads/Archiv). | `reader-ux scoped reader-returns`: jeder Rücksprung landet auf der Ursprungsansicht mit erhaltener Auswahl. |
| 20 | `reader-stability` | `MEOWCHAN_READER_STABILITY_ONLY` | Stabilität des Readers unter wiederholten Updates, Größenänderungen und Moduswechseln. | `reader-ux scoped reader-stability`: keine Ausnahmen, keine verlorenen Bindings, stabiles Scroll-/Auswahlverhalten. |
| 21 | `reader-groups` | `MEOWCHAN_READER_GROUPS_ONLY` | Reader-Gruppen (Anlegen, Zuordnen, Öffnen, Wechseln, Entfernen). | `reader-ux scoped reader-groups`: Gruppenoperationen bleiben konsistent und sauber fokussiert. |
| 22 | `gallery-close` | `MEOWCHAN_GALLERY_CLOSE_ONLY` | Schließen der Galerie (Escape/Knopf/Fenster-Close mit `MinimizeToTray` im Advanced-Modus), sauberes Herunterfahren ohne hängende Decoder/Timer. | Galerie schließt deterministisch, Hauptfenster fährt sauber herunter, Lease freigegeben. |
| 23 | `video-lifecycle` | `MEOWCHAN_VIDEO_LIFECYCLE_ONLY` | Native Video-Player-Lebenszyklusprüfungen (Start, Pause, Stop, Freigabe, kein hängender Worker/Decoder). | `reader-ux scoped video-lifecycle`: alle Video-Lebenszyklen schließen ohne Leak oder Timeout ab. |
| 24 | `window-minimum` | `MEOWCHAN_WINDOW_MINIMUM_ONLY` | Fenster-Mindestmaße je Arbeitsansicht (Barebones 640×480, Simple/Advanced 760×500) im Reader-/Shell-Kontext. | `reader-ux scoped window-minimum`: keine Bedienelemente abgeschnitten, Mindestgrößen eingehalten. |

### 3.4 `GIF` (5 Szenen, Timeout 300 s, Video- + MP4-Fixtures)

| # | Szenen-ID | Selektor | Prüfinhalt | Erwartetes Ergebnis (Abnahmekriterium) |
|---:|---|---|---|---|
| 25 | `gif-playback-core` | `MEOWCHAN_GIF_PLAYBACK_CORE_ONLY` | Echte gerenderte GIF-Animation (Schleifen, Disposal, Pause/Weiter, Transport-Panel inkl. asynchroner Audio-Slider-Freigabe). | `GIF isolated playback-core`: Frames ändern sich nachweislich, Pause/Weiter und Transportkontrollen funktionieren deterministisch. |
| 26 | `gif-successors` | `MEOWCHAN_GIF_SUCCESSORS_ONLY` | Wechsel von GIF zu Nachfolge-Medien (Standbild/Video/GIF) ohne alte Frame-Reste oder hängende Timer. | `GIF isolated successors`: jeder Nachfolger rendert sauber, vorherige Animation stoppt sofort. |
| 27 | `gif-verified-failures` | `MEOWCHAN_GIF_VERIFIED_FAILURES_ONLY` | Defekte/abgebrochene GIF-Dateien und verifizierte Dekodierfehler in der nativen Galerie. | `GIF isolated verified-failures`: klare Fehleranzeige, kein Absturz, Weiterblättern funktioniert. |
| 28 | `gif-reader-association` | `MEOWCHAN_GIF_READER_ASSOCIATION_ONLY` | Reader-zugeordnete GIF-Wiedergabe und Rückkehr zum Reader. | `GIF isolated reader-association`: Zuordnung zwischen Reader-Post und Galerie-GIF bleibt stabil. |
| 29 | `gif-ownership` | `MEOWCHAN_GIF_OWNERSHIP_ONLY` | Kontrollierte Eigentümer-/Lifetime-Fehler auf gepinnter synthetischer GIF-Fixture (`SHA-256 07ab9ab2...`), Erholung auf Nachfolge-PNG. | `GIF isolated ownership`: Ownership-Fehler schädigt weder Viewer noch Nachfolge-Bild. |

### 3.5 `+ 4 GALLERY_ERRORS` (mit privatem Null-Audio auf Linux via `with-private-null-audio.py`, Timeout 300 s)

| # | Szenen-ID | Selektor | Prüfinhalt | Erwartetes Ergebnis (Abnahmekriterium) |
|---:|---|---|---|---|
| 30 | `gallery-errors-retirement-clip` | `MEOWCHAN_GALLERY_ERRORS_RETIREMENT_CLIP_ONLY` | Pausierte/beendete VP8+Vorbis-Video-Clips beim Schließen/Wechseln ohne ALSA-/PipeWire-Hänger. | `Gallery isolated retirement-clip` + `private-audio.json` (`status=passed`, `cleanup.complete=true`). |
| 31 | `gallery-errors-layout-roots` | `MEOWCHAN_GALLERY_ERRORS_LAYOUT_ROOTS_ONLY` | Galerie-Fehler-Overlays über Layout-Wurzeln hinweg ohne Fokus- oder Transport-Nebeneffekte. | `Gallery isolated layout-roots` + sauberes Audio-Cleanup. |
| 32 | `gallery-errors-notifications` | `MEOWCHAN_GALLERY_ERRORS_NOTIFICATIONS_ONLY` | Zentrale Quittierung von Galerie-Diagnosehinweisen ohne Autohide-/Fokus-Bruch. | `Gallery isolated notifications` + sauberes Audio-Cleanup. |
| 33 | `gallery-errors-failure-reader-return` | `MEOWCHAN_GALLERY_ERRORS_FAILURE_READER_RETURN_ONLY` | Echter Dekodierfehler in der Galerie und sicherer Rückweg in den Reader. | `Gallery isolated failure-reader-return` + sauberes Audio-Cleanup. |

---

## 4. Dedizierte Linux-GUI-Tasks (8 Läufe aus `validate`)

| # | Task-ID | Modus / Selektor | Erwartetes Ergebnis |
|---:|---|---|---|
| 1 | `smoke_plugins` | `--mode plugins` + `MEOWCHAN_PLUGIN_RESELECTION_ONLY=1` | Lazy `SourcesPageHost` wird vor Prüfung navigiert; `PluginsReviewRepairs` hat reale Bounds und führt Native-Repair-Wiederwahl sauber aus. |
| 2 | `first_run` | `--mode normal` + `MEOWCHAN_FIRST_RUN_SETUP_ONLY=1` | Erststart-Dialog in EN/DE/FR × Light/Dark bei Mindestbreite (576 dip seit `465dbd51c`): Footer-Aktionspaar bleibt in allen 12 Sprachen einzeilig, Later/X/Apply/Fehlerpfad bestehen. |
| 3 | `preference_startup` | `--mode normal` + `MEOWCHAN_PREFERENCE_STARTUP_ONLY=1` | Gehaltener Restore → Ready → native Spalteneingaben → Neustart erhalten Benutzereinstellungen exakt. |
| 4 | `scoped_diagnostics` | `--mode normal` + `MEOWCHAN_COMPACT_DIAGNOSTICS_ONLY=1` | Kompakte Statuszeile (`TargetVolume`-konsistent, 1/2 gespeichert, Pause-Hinweis) + eingefrorener Diagnose-Scope/Revalidierung/Kontextmenü/XTest-Klick auf Zeile & Leerraum bestehen. |
| 5 | `reader_media` | `--mode reader-ux` + `MEOWCHAN_READER_MEDIA_INPUT_ONLY=1` (+ VP8-Fixture) | Medien-Aktivierung im Reader (Bild & Video) reagiert sauber auf Tastatur-/Zeigereingaben. |
| 6 | `gallery_features` | `--mode normal` + `MEOWCHAN_GALLERY_PLAYBACK_FEATURES_ONLY=1` (+ Null-Audio + VP8-Fixture) | Gespeicherte Wiedergabewahl, Rand-Hover-Panels, gemischte Medienfolge, Replay, asynchron aktivierter Lautstärkeregler, Dekodierfehler und Kontrast bestehen. |
| 7 | `tray_lifecycle` | `--mode tray-lifecycle` | 16 schnelle native Fenster-/Tray-Lebenszyklen schließen sauber und geben Profil-Lease jedes Mal frei. |
| 8 | `tray_host` | `--mode tray-host` | Privater StatusNotifier-Host: unabhängige Tray-Einstellungen, Registrierung/Aktivierung, Hide/Restore und Host-/Watcher-Verlust bestehen. |

---

## 5. Feature-Registry-Szenen (15 bestehend + 4 neu für INT-R10 = 19 Läufe)

Alle 19 Szenen laufen über `scripts/run-desktop-smoke.py --registry --require-passed --only ...` (kein Skip erlaubt, 100 % `passed`).

### 5.1 Die 4 neuen INT-R10-DesktopSmoke-Szenen (`--phase int-r10`)

| # | Szenen-ID | Selektor | Abgedeckte INT-R10-Punkte | Erwartetes Ergebnis |
|---:|---|---|---|---|
| **N1** | `details-action-row` | `MEOWCHAN_DETAILS_ACTION_ROW_ONLY` | **Details-Leiste (`ActionLabelRow`)** | Bei 520 dip (EN/DE): mindestens 3 Stamm-Labels in streng monotoner Links-nach-Rechts-Reihenfolge, `Read`-A11y-Name = voller Befehlsname, `detail.folder`/`detail.browser`, Gap = 8 dip. Bei 288 dip: optionale Aktionen (`Export`, `Retry`) geparkt unter „⋯“, Stamm-Icons + Tooltips + A11y-Namen erhalten. Keine Duplizierung zwischen Zeile und „⋯“-Menü. Mehrfachauswahl mit retryfähigem Thread holt „Fehlende Medien laden“ nach vorn (ohne `Export`). Board-Auswahl zeigt alle 3 Labels (`Check`, `Folder`, `Browser`). |
| **N2** | `storage-confirmation-surfaces` | `MEOWCHAN_STORAGE_CONFIRMATION_SURFACES_ONLY` | **…-Menü-Bestätigung, Diagnose-Knopf & Layout, 2ch/Wizchan-Archiv-URLs, Linux-Quittungen** | 1) `StorageConfirmationBar` und loser `ConfirmStorageButton` in Downloads existieren nicht mehr; `DownloadsConfirmStorage` ist letzter Eintrag im „…“-Menü (`folder-check`-Icon, deaktiviert mit `work.storageNothing` bei 0, aktiv mit `(3)` bei 3 wartenden Threads, EN/DE). 2) Thread-Kontextmenü zeigt `storage.confirm` direkt nach `watch.retry-media` mit Teilmengenzähler `2 von 3`, einfachem Label bei 1 wartendem Thread und abwesend bei nicht wartendem Thread. 3) *Status → Diagnose* behält `ConfirmStorageButton`/`CancelStorageButton`/`StorageConfirmationStatus`, gruppiert 87 Speicherbestätigungen (`Confirm storage location × 87 threads`) + 354 leere + 19 lange 404-Fehler mit 2-Zeilen-Ellipsis & Volltext-Tooltip, hält linke Tabelle bei 1414/1920/800 dip stabil oben (360 dip rechts neben Tabelle bei 1414/1920, gestapelt bei 800). 4) Gebündelte Plugins erkennen `https://2ch.life/media/arch/2022-09-23/res/471209.html`, `https://2ch.org/media/arch/res/471209.html` (`2ch`, kanonisch `2ch.su`) und `https://wizchan.org/hob/archive/res/12345.html` (`wizchan`) passiv ohne Netz; Einfügen in `UrlInput` öffnet `DownloadsDisabledSourceBar` ohne `workspace-invalid`. 5) Defaults `CompletedMediaVerificationHours=72`, `CompletedMediaVerificationReadMiBPerMinute=64` (1–256); auf Linux-`statx`-FS erzeugt Restore eine vorläufige Quittung (`ProvisionalUntil` in `(0, 72 h]`) mit **0** Medien-Hashes. |
| **N3** | `settings-groups-reset` | `MEOWCHAN_SETTINGS_GROUPS_RESET_ONLY` | **Einstellungsgruppen & Gruppen-Resets** | Alle 11 `GroupResetButtonNames` vorhanden mit A11y-Name & Tooltip. `SettingsDownloadsPerformanceGroup` & `SettingsBackgroundPolicyGroup` starten in *Minimal*/*Einfach* zugeklappt, in *Erweitert* aufgeklappt, klappen beim Rückwechsel auf *Einfach* wieder zu. Änderung in `SettingsDownloadsPerformanceGroup` hält Expander unter R6 offen. Bestätigter Gruppen-Reset (`DownloadsPerformanceGroupResetButton`) setzt Stunden/Rate auf `72`/`60` zurück, zeigt `SettingsResetStatus`, lässt `DownloadPath` und `settings.json` unangetastet. Bestätigter Gruppen-Reset (`LimitsBackgroundPolicyGroupResetButton`) setzt `BackgroundProfileEnabled`/`CompletedMediaVerificationReadMiBPerMinute` zurück, lässt `MediaIndexCacheMiBInput` unangetastet. Suche nach `"Verification receipt validity"` (EN) / `"Gültigkeit von Prüfquittungen"` (DE) öffnet zugeklappten Expander unter Downloads. |
| **N4** | `plugin-page-v120` | `MEOWCHAN_PLUGIN_PAGE_V120_ONLY` | **Neue Pluginseite & Multi-Slot-Worker-Host** | Quellen-Übersicht zeigt im Leerlauf `idleShared(8)` und bei aktivem Multi-Slot-Worker (`PID 4821`, 1/8 Slots) die geteilte Zeile. In `AllPlugins` ohne Auswahl (1414 dip) ist `PluginDetailCard` geschlossen und `PluginOverviewPanel` füllt die rechte Spalte; `PluginsReviewRepairs` trägt ohne ausstehende Reparatur kein `primary`. Gefilterter Leerzustand setzt `Grid.ColumnSpan(PluginListPane) == 2`. Statuskarte zeigt wahrheitsgetreuen Zustand (aktiv mit `workspace-status-success` + `currentFacts` + `PluginStatusWorker`; älterer Build öffnet `PluginOlderBuildsExpander` beim Direkteinstieg ohne Grün; deaktivierter Build ohne Grün/Rot und ohne redundanten `PluginSelectCandidate`; ausstehende Konfigurationsänderung mit `DescribePending(Configuration)` ohne Grün). `PluginOlderBuildsExpander` startet eingeklappt und setzt sich nach Wechsel/Wiedereinstieg zurück. Bei 860 dip Ein-Spalten-Layout + nicht-leerer gesunder Quellen-Summary-Text. **0** verbotene Compiler-/Worker-/Probe-Aufrufe. |

### 5.2 Die 15 bestehenden 1.1/1.2-Feature-Registry-Szenen (in `--phase registry` / `--phase all` enthalten)

| # | Szenen-ID | Erwartetes Ergebnis |
|---:|---|---|
| 1 | `booru-workbench` | Booru-Suche, Trefferkarten, Paging, Offline-/429-/Restricted-/Leerzustände, Watcher-Aktionen, SDK-Mismatch-Reparaturweg in EN/DE/ES/FR/RU + Light/Dark ohne Netz. |
| 2 | `booru-composition` | Danbooru-Komposition über echte Session, In-Memory-Adapter, Vorschau-Pfad, Download-Queue und Watcher-Scheduler ohne Socket. |
| 3 | `booru-media` | Synthetischer Danbooru-Katalog und heruntergeladene Originale auf Medienseite, Details, Galerie, Favoriten über Neustart ohne Provider. |
| 4 | `downloads-booru-watchers` | Booru-Watcher-Reiter auf der Downloads-Seite (e926-Suche, Paging, Post-/Medienlinks, Pause/Retry/Check) breit & schmal. |
| 5 | `tagging-page` | Tagging-Seite (`tag-queue.json`, Fortschritt, Delete/Alt+Down, Kontextmenü, Stempel-Editor, Filter, 3 Arbeitsansichten bei 1440/1100/760 dip, EN/DE/RU/JA). |
| 6 | `tagging-mode` | Tagging-Modus in der Galerie (Stempeln & Weiter, Enter, Space, Backspace-Undo, Shift+Space, Fortsetzungspunkt). |
| 7 | `media-page` | Medienseite: verifizierte Thumbnails, schmale Auswahl-Warteschlange, gefilterter Galerie-Rückweg, X11-Tastatur. |
| 8 | `media-page-booru-captures` | Medienseite im Booru-Modus (1400/760 dip, Light/Dark) mit sichtbarer linker Seitenleiste und nutzbarem Raster. |
| 9 | `media-menu-surfaces` | Einheitliches Medien-Kontextmenü auf Medienseite, Archiv-Tabelle/-Kacheln/-Inline-Anhang und Galerie (Rechtsklick, Menu-Taste, Shift+F10) inkl. Ablehnung nach Rebuild/Navigation. |
| 10 | `settings-reader-display` | Reader-/Galerie-Anzeigeeinstellungen: Validierung, Speichern/Verwerfen/Fehler/Retry, Spracherhalt im Entwurf. |
| 11 | `plugin-page-scale` | Pluginseite mit 21/500 virtuellen Zeilen, passiven Inventar-Reads, Scroll-Frames und Revisionskonflikt. |
| 12 | `context-menu-layout` | Popup-Menüs (224–416 dip, keine abgeschnittenen Kürzel, gemeinsame Rechtskante ≥ 24 dip Abstand, Ellipsis + Tooltip) in Light/Dark × EN/DE. |
| 13 | `downloads-inspector` | Downloads-Inspector (Post-/Verlauf-/Medien-Reiter, Splitter 288–720 dip, Doppelklick 320/560, Vorschau-Overlay, Tastaturnavigation, Retry während Projektion). |
| 14 | `downloads-intake` | Inline-Warnung, On-Demand-Zulassungsbericht + Fokus-Rückweg, Zwischenablage-Einfügemodus (`PART_CheckBar`), URL-Drop, Inline-Aktivierung deaktivierter Quellen. |
| 15 | `settings-search` | Einstellungssuche: Tippfehler-Ranking, Pfeiltasten, Enter in zugeklappte Abschnitte, Leerzustand, Escape-Stufen, Header-Ausrichtung bei 640–1600 dip. |

---

## 6. Gesamtliste: Automatisiert vs. Manuell (INT-R10 / Ziel INT-R11)

| Bereich / Szene | Status | Nachweis / Skript / Test | Manuelle Restprüfung / Bedingung |
|---|---|---|---|
| **29 Basisszenen (`NORMAL` 9 + `MODES` 5 + `READER` 10 + `GIF` 5)** | **Automatisiert (Xvfb + CI)** | `scripts/acceptance/run-native-acceptance.py --phase scenes` (`scripts/run-gui-ci-scenes.py`) | Kein manueller Ersatz auf Linux nötig; auf Windows/macOS über CI `mode=validate` (5 Plattformen). |
| **4 `GALLERY_ERRORS`-Szenen (Null-Audio)** | **Automatisiert (Xvfb + CI)** | `scripts/acceptance/run-native-acceptance.py --phase scenes` (`with-private-null-audio.py`) | Echte Hörprobe mit physischer Soundkarte nur in Toms Windows-/macOS-Checkliste. |
| **8 dedizierte Linux-GUI-Tasks** | **Automatisiert (Xvfb + CI)** | `scripts/acceptance/run-native-acceptance.py --phase dedicated` | — |
| **15 bestehende 1.1/1.2-Feature-Registry-Szenen** | **Automatisiert (Xvfb)** | `scripts/acceptance/run-native-acceptance.py --phase registry` | Laufen in `mode=validate` nicht automatisch mit → lokal am Integrations-SHA Pflicht. |
| **Neue Pluginseite (Statuskarte, ältere Builds, Primäraktion, Leerzustand, Multi-Slot-Host)** | **Automatisiert (Xvfb + Unit)** | Neu: `plugin-page-v120` (`--phase int-r10`) + `PluginPageUxGapsTests` + `PluginWorkerHostPresentationTests` + `SharedWorkerHostTests` | **Manuell (Sichtung):** Visuelle Kontrolle der generierten PNGs (`smoke-plugin-v120-*.png` + UI-Matrix bei 1920/1414/860 px in DE/EN/RU/JA, Light/Dark) auf Lesemaß und Umbruch. |
| **Details-Leiste (`ActionLabelRow`, 520/288 dip, Mehrfachauswahl, Boards, kein „⋯“-Duplikat)** | **Automatisiert (Xvfb + Unit)** | Neu: `details-action-row` (`--phase int-r10`) + `ActionLabelPlanTests` + `GhostButtonStyleTests` | **Manuell (Sichtung + Interaktion):** Live-Ziehen am `WorkspaceInspectorSplitter` (kein Flackern/Layout-Loop) sowie visuelle Sichtung der PNGs in EN/DE/RU/JA bei 288/320/520 px. |
| **„…“-Menü-Bestätigung & Thread-Kontextmenü (Downloads)** | **Automatisiert (Xvfb + Unit)** | Neu: `storage-confirmation-surfaces` (`--phase int-r10`) + `DownloadsStorageConfirmationMenuTests` + `DownloadRoutingTests.StorageConfirmationCancel` | **Manuell (End-to-End-UX):** Echter Lauf > 1,5 s gegen größeres Testprofil: Fußzeilen-Fortschritt `x/y`, Abbrechen-Toast nach 1,5 s, Ergebnis-Toast (und Unterdrückung bei deaktivierten Info-Toasts). |
| **Diagnose-Knopf & gruppiertes Diagnose-Layout (800/1414/1920 dip)** | **Automatisiert (Xvfb + Unit)** | Neu: `storage-confirmation-surfaces` + `normal-diagnostics` + `compact-diagnostics` + `DiagnosticsKeyboardMenuTests` | **Manuell (Sichtung):** Visuelle Sichtung `smoke-diagnostics-grouped-1414.png` sowie Prüfung, dass Ergebnis-Toast bei offener Diagnose-Seite unterdrückt wird und das Ergebnis in `StorageConfirmationStatus` erscheint. |
| **2ch-Archiv-URLs (2ch, Wizchan, LynxChan, Archive-once, ID-Zuordnung)** | **Automatisiert (Xvfb + Unit/Adapter)** | Neu: `storage-confirmation-surfaces` (passive URL- & Inline-Bar-Erkennung) + `DvachPluginTests` + `WizchanPluginTests` + `ArchiveSourceContractTests` | **Manuell (Live-Stichprobe, optional auf Testprofil):** Ein echter archivierter 2ch-Link (`https://2ch.life/media/arch/…`) nach Aktivierung von `2ch` auf einem Wegwerf-Testprofil gegen das Live-Board. |
| **2ch-Vorschaubild-Ersatz bei Archiv-404 (`z120-2ch-thumbs`)** | **Manuell / offen bis INT-R11** *(noch nicht in `c1857be69` gemergt)* | Nach Merge von `z120-2ch-thumbs`: Unit-/Adaptertests für 404 endgültig + 429-Backoff + Vorschaubild-Flag + Einstellung; Smoke-Erweiterung folgt auf INT-R11. | **Manuell nach INT-R11-Merge:** 1) Archivierter 2ch-Thread mit 404-Originalen lädt Vorschaubilder herunter, kein Retry-Zyklus, kein Diagnose-Spam. 2) Medienansicht zeigt Badge „Vorschau“ (nie als Original ausgewiesen). 3) Dezenter Hinweis „Archivierter Thread – nur Vorschaubilder verfügbar“ im Reader-Kopf / Downloads-Status / Details. 4) Einstellung „Bei fehlenden Archiv-Originalen Vorschaubilder speichern“ (Default an) schaltbar; später verfügbares Original ersetzt Vorschau. |
| **Vorläufige Linux-Quittungen (`provisionalUntil`), 64 MiB/min Lesebudget, Add/Settings/Tagging während Abgleich** | **Automatisiert (Xvfb + Core/Host-Tests)** | `storage-confirmation-surfaces` (Linux-`statx`-Bootstrap mit 0 Hashes + Config-Bounds) + `ProvisionalLinuxReceiptTests` + `CompletedMediaVerificationReadBudgetTests` + `TagQueueHostTests` + `WorkStateSqliteSessionTests` | **Manuell (Perf-Messlauf Phase 2):** Im 150-Thread-Testprofil nach Kaltstart und Neustart per `measure_proc.py` prüfen: Disk-Read/min im Rahmen (≤ 64 MiB/min bei aktiver Nachprüfung, ≈ 0 MiB/min im Ruhe-Warmstart), und während laufender Bestätigung in der App manuell Thread hinzufügen + Einstellungen speichern + Tagging öffnen ohne „Busy“/SQLite-Lock. |
| **Einstellungsgruppen (Progressive Disclosure, 11 Gruppen-Resets, Suche in Technikgruppen)** | **Automatisiert (Xvfb + Unit)** | Neu: `settings-groups-reset` (`--phase int-r10`) + `SettingsResetCoverageTests` + `SettingsResetContractTests` + `SettingsUniformLayoutTests` + `BackgroundPolicySettingsTests` | **Manuell (Sichtung):** Stichprobe der deutschen/russischen/japanischen Labels, Einheiten (`Stunden`, `Dateien/Min.`, `MiB`, `GiB`) und mehrzeiligen Tooltips (`MaxWidth=360`) in der UI-Matrix. |
| **UI-Feinschliff (`z120-opus-polish`) & Fable-§4-Screenshot-Matrix (`ru`, `ja`/`zh-Hans`, 1920/1414/800)** | **Teilautomatisiert + Manuelle Sichtung** | `dialog-gallery`, `ui-catalog`, `work-views`, `preview-languages`, `hover-contrast`, `gallery-narrow` | **Manuell:** Visuelle Endabnahme gegen Fables 9 Prüfpunkte (inkl. `ru` und `ja`/`zh-Hans` bei 1414×900 sowie 1920×1080 Leerflächenregel). |
| **Perf-Messlauf Z1–Z6 (CPU-s/s, RSS inkl. Worker, Disk-Read/min, 304-Quote)** | **Skriptgestützt (lokal Linux)** | `MediaScaleBenchmark` (`Tier M` = Z6) + `$E/perf/measure_proc.py` auf isoliertem 150-Thread-Testprofil (Z1–Z5) | **Manuell auswerten** gegen Fables Zielwerte (Z1/Z2 ≤ 1 % CPU; Z3 Tray/150 Watcher ≤ 5 % CPU, ≤ 450 MiB RSS, ≈ 0 Disk-Read/min; Z4 ≤ 15 % / ≤ 600 MiB; Z5 ≤ 25 % / ≤ 700 MiB; Z6 ≤ 1,2 GiB). |
| **Windows- & macOS-Plattformabnahme (Hardware-Video, physischer Laufwerkswechsel A→B→A, Windows-ACLs/`.bak`, macOS-DMG/Ampeln/`⌘`/Keychain)** | **Manuell (Tom)** | Ergänzt durch CI `mode=validate` (`windows-2022`, `macos-15`, `macos-15-intel`) + `scripts/acceptance/` | Zwingend manuell durch Tom an den ausgelieferten Release-Paketen (Win-ZIP & macOS-DMG), siehe Phase 6 des Vorgänger-Runbooks. |

---

## 7. Einordnung in den Gesamtablauf bis Release `v1.2.0`

1. **Voraussetzung:** Sol liefert grünen INT-R11-Release-Build (inkl. `MeowChan.DesktopSmoke.dll`, `z120-2ch-thumbs`, `z120-opus-polish`, `z120-acc-native`).
2. **Phase 1 (dieses Runbook):** `python3 scripts/acceptance/run-native-acceptance.py --assembly "$SMOKE_DLL" --output "$E/native" --phase all` → muss **33/33** Basisszenen + **8/8** dedizierte Tasks + **19/19** Registry-Szenen (inkl. **4/4** neue INT-R10-Szenen) grün melden.
3. **Phase 2–4:** Perf-Messlauf Z1–Z6 (`measure_proc.py` + `MediaScaleBenchmark`), UI-Matrix-Sichtung (Fable § 4), Endabnahmen (`scripts/acceptance/upgrade-113.sh` + Laufwerkswechsel/Altplugins/Booru-Widerruf aus `acc-misc`).
4. **Phase 5:** Genau ein Voll-CI-Lauf `mode=validate` (`platform=all`, `scenario=all`, `portable_shards=5`, `macos_shards=9`, `macos_playback=true`) auf demselben Integrations-SHA.
5. **Phase 6:** Toms Windows-/macOS-Checkliste inkl. manueller Sichtprobe für `z120-2ch-thumbs` (Vorschaubild-Badge + Hinweis + Einstellung) und anschließend Dogfood-Befehl für genau diese SHA.
