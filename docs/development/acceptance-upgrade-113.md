# Abnahme: Upgrade einer 1.1.3-Profilkopie auf MeowChan 1.2.0

Das Skript [`scripts/acceptance/upgrade-113.sh`](../../scripts/acceptance/upgrade-113.sh) (mit dem Python-Treiber [`scripts/acceptance/upgrade_113_runner.py`](../../scripts/acceptance/upgrade_113_runner.py)) macht die Endabnahme **„Upgrade einer 1.1.3-Profilkopie“** reproduzierbar, vollständig offline und fail-closed auf Linux ausführbar.

Das Skript baut **nichts** (`dotnet build` / `dotnet test` werden nicht aufgerufen) und fasst **niemals** persönliche Profile (`~/.oChan*`), `/home/tomka/Desktop/oChan`, `oChan-120-dogfood` oder Dateien innerhalb des Git-Worktrees als Laufzeit-Arbeitsverzeichnis an. Jeder GUI-Start läuft in einer eigenen, stummen Xvfb-+Openbox-+DBus-Sitzung (und optional mit `bwrap --unshare-net`).

---

## Voraussetzungen (Linux)

- Gebauter MeowChan-1.2.0-Stand (eines der folgenden Formate):
  - ausführbare Datei (`MeowChan` bzw. `AppRun`)
  - Build-/Publish-Verzeichnis (z. B. `bin/Release/net10.0`)
  - Linux-Release-Archiv (`.tar.gz` / `.tgz`) oder `.AppImage`
- Systemwerkzeuge: `python3` (>= 3.11), `dbus-run-session`, `xvfb-run`, `Xvfb`, `xauth`, `openbox`, `xprop`
- Empfohlen für sauberes Beenden (insbesondere bei `CloseToTray: true`) und Offline-Netzwerkisolation:
  - `python-dbus` + `PyGObject` (`gi.repository.GLib`) für den privaten DBus-`StatusNotifierWatcher`
  - `xdotool` zur Fenstererkennung und Xlib für die reguläre Schließanforderung an Openbox
  - `bwrap` (Bubblewrap für `--network-isolation=auto|require`)

---

## Aufruf

### 1. Vollständige Abnahme gegen einen gebauten 1.2.0-Stand

```bash
scripts/acceptance/upgrade-113.sh /pfad/zu/bin/Release/net10.0
```

Weitere gebräuchliche Optionen:

```bash
# Gegen ein Linux-Release-Archiv oder AppImage mit explizitem Belegpfad:
scripts/acceptance/upgrade-113.sh /pfad/zu/MeowChan-1.2.0-linux-x64.tar.gz \
  --output /tmp/mc120-abnahme-upgrade \
  --report /tmp/mc120-abnahme-upgrade/protocol.md

# Mit strenger Netzwerkisolation (bricht ab, falls bwrap --unshare-net fehlt):
scripts/acceptance/upgrade-113.sh /pfad/zu/MeowChan --network-isolation require

# Nur v1.1.3-Vollprofil oder nur frühes-1.2-Migrationsprofil:
scripts/acceptance/upgrade-113.sh /pfad/zu/MeowChan --mode v113
scripts/acceptance/upgrade-113.sh /pfad/zu/MeowChan --mode early12
```

### 2. Optional: Nutzung eines bereits lokal vorhandenen v1.1.3-Release-Pakets

Das Skript führt **niemals selbstständig** `gh release download v1.1.3` aus. Es nutzt ein echtes `v1.1.3`-Release-Paket **nur**, wenn es bereits lokal vorliegt:

1. explizit über `--v113-package /pfad/zu/MeowChan-1.1.3-linux-x64.tar.gz` (oder `.AppImage` / entpacktes Verzeichnis),
2. über die Umgebungsvariable `MEOWCHAN_V113_PACKAGE`, oder
3. im lokalen Cache `${XDG_CACHE_HOME:-$HOME/.cache}/meowchan-acceptance/v1.1.3/`.

Wer das v1.1.3-Paket vorher einmalig manuell in den lokalen Cache legen möchte, kann dies außerhalb des Skripts tun:

```bash
mkdir -p "${XDG_CACHE_HOME:-$HOME/.cache}/meowchan-acceptance/v1.1.3"
gh release download v1.1.3 -R grassmann-it/MeowChan \
  -p '*linux-x64*.tar.gz' \
  -D "${XDG_CACHE_HOME:-$HOME/.cache}/meowchan-acceptance/v1.1.3"
```

Ist kein lokales `v1.1.3`-Paket vorhanden, erzeugt das Skript die Testprofile vollständig offline aus den eingecheckten Fixtures unter `tests/MeowChan.DesktopTests/Fixtures/UpgradeProfiles/`, `tests/MeowChan.DesktopTests/Fixtures/Booru112/full.json` und `tests/MeowChan.DesktopTests/Fixtures/ru-v113.json.gz`.

### 3. Trockenlauf ohne 1.2.0-Binary (`--prepare-only`)

Materialisiert beide Testprofile (v1.1.3 und frühes 1.2) in einem privaten Verzeichnis unter `/tmp` und validiert alle erzeugten JSON-, SQLite-, WAL-, Manifest- und Plugin-Envelope-Artefakte statisch:

```bash
scripts/acceptance/upgrade-113.sh --prepare-only --output /tmp/mc120-upgrade-prep
```

Bereits vorbereitete Profile mit `"definitions":[]` in `plugin-state/state.json` aus einem früheren Trockenlauf in einem frischen Ausgabeverzeichnis neu erzeugen. Das Feld steht im Base64-kodierten Payload. Seit Einführung des Plugin-SDK und auch in `v1.2.0-alpha1` schreibt der Profilstore für leere Einstellungsschemata `"fields":[]` und für leere Einstellungswerte `"values":[]`. Die Schema-Version bleibt `"1"`.

Der Trockenlauf verwendet synthetische Plugin-Artefakte. Die vollständige frühe 1.2-Abnahme mit `--mode early12` übernimmt die ausgelieferten Deskriptoren aus dem Reference Probe und prüft Start und Neustart einschließlich Endchan und Magrathea.

---

## Ablauf & zwei abgedeckte Profilformen

Im Standardmodus `--mode all` führt das Skript nacheinander aus:

1. **Reference Probe (`00-reference-probe`):** Ein kurzer Start des geprüften 1.2.0-Stands auf einem frischen Wegwerf-Profil ermittelt die exakten ausgelieferten Plugin-Deskriptoren (`slotId`, `descriptionSha256`, `sdkFingerprint`, `compilerFingerprint`) und das Basisschema von `archive.db`.
2. **Durchlauf A (`v113-full`, 2 Starts):** Manifestlose `v1.1.3`-Profilkopie (entweder vom lokalen `v1.1.3`-Paket erzeugt oder aus den eingecheckten `v1.1.3`-Fixtures materialisiert) mit `settings.json` (Rev 2 ohne neue 1.2-Felder, `CloseToTray: true`), `saved_urls.json`, `archive.db` (`DELETE`, ohne `archive_watch_validators`), `work-state.sqlite` (Schema 1), eingerücktem V4-`.meowchan-manifest.json` + PNG, `booru-catalog.json` (Schema 1) + `booru-search-tabs.json` + Booru-Original, `private-tags.json` v1, `LanguagePacks/ru.json` und V1-`plugin-state/state.json` (`4chan` + `Endchan` SDK 1.1.0 vor `magrathea` + fremder lokaler Kandidat). Start 1 und Start 2 laufen mit `--profile <v113-profile> --accept-bundled-plugins`.
3. **Durchlauf B (`early12-migration`, 2 Starts):** Frühes-1.2-Übergangsprofil (`profile.json` mit `state: "ready"`, öffnet in-place) mit `early12-settings.json` (`PreferenceDefaultsRevision: 2`, `CompletedMediaVerificationHours: 24`, `DownloadRootBinding`, `SourceMediaIntegrityPermissions` auf `endchan`), uncheckpointeten `archive.db-wal` (`"Recovered WAL thread"`) und `work-state.sqlite-wal` (mit früher `verificationReceipt` ohne `AssetId`), Legacy-Relocation-Journal `storage-relocation.json` ohne Volumes, V2-`plugin-state/state.json` mit veraltetem fehlendem Bundle-Kandidaten (`install1`), `LastGood` (`install2`), fremdem lokalem Kandidaten (`foreignLocal`) und vor-`magrathea`-Endchan-1.2, sowie `booru-content.json` V1 und `booru-content-pending.json` (Bit 29).

---

## Die 7 Prüfpunkte (fail-closed)

| # | Gate-ID | Prüfpunkt | Kriterien |
|---|---|---|---|
| 1 | `profile-migrated` | **Profil migriert** | Quellprofil `v113-profile` byte-identisch unberührt; `<src>.1.2.0/before-upgrade/snapshot.json` + `data/archive.db` SHA-256 verifiziert; `<src>.1.2.0/profile/profile.json` `version=1`, `state="ready"`, `profileId == profile-identity.json.id`; alle GUI-Läufe mit Exit 0, `Application shutdown finished`, 0 Fatal-Logs; nach Beenden ist eine vorhandene `.meowchan-profile.lock` leer und erneut exklusiv sperrbar. Keine `archive.db-wal` oder `work-state.sqlite-wal`. |
| 2 | `journal-manifests-receipts-24-72h` | **Journal / Manifeste / Quittungen 24→72 h** | `storage-relocation.json` → `.meowchan-storage-relocation-v1.json` mit korrekten Linux-`profileVolume`/`targetVolume` (Altdatei unverändert); `archive.db` mit `archive_watch_validators` & `archive_thread_capture_order`; uncheckpointetes `archive.db-wal` wiederhergestellt (`"Recovered WAL thread"`); V4-Manifest & Original-PNG intakt; `CompletedMediaVerificationHours` von `24` auf `72` (Rev 2→4) migriert; Linux-Quittung in `work-state.sqlite` aktiv (`status=2`, `targetVolume`, bei lokalem statx-Bootstrap `provisionalUntil - verifiedAt` im 72-h-Fenster ≈ 51,76 h > 24 h). |
| 3 | `endchan-magrathea` | **Endchan + magrathea** | `meowchan.source.endchan` aktiv (`enabled=true`, `problem=null`) mit beiden getrennten Quellen `endchan` (`endchan.net`/`endchan.org`) und `magrathea` (`magrathea.endchan.net`) inkl. `sourceSettings` und `state.pre-reselection.json` (+ `.sha256`); bestehende `SourceMediaIntegrityPermission` bleibt strikt auf `endchan` begrenzt und wird niemals an `magrathea` vererbt. |
| 4 | `plugin-candidates-cleaned` | **Plugin-Kandidaten bereinigt** | V1→V2-Migration legt byte-identisches `state.pre-v2.json` (+ `.sha256`) an und bewahrt fremde lokale Kandidaten; V2-Inventarbereinigung entfernt den veralteten fehlenden Bundle-Kandidaten (`install1`), behält `LastGood` (`install2`) und den fremden lokalen Kandidaten (`foreignLocal`), legt genau eine `state.pre-inventory-<sha256>.json` an und bleibt bei Neustart 2 byte-stabil. |
| 5 | `booru-catalog` | **Booru-Katalog** | `booru-catalog.json` (Schema 1/2, `danbooru:42` `Linked` + Original 123 B, `danbooru:99` `Cancelled`, Watcher `watcher-v113` `Paused`), `booru-search-tabs.json` (v3 mit gleicher Auswahl, Reihenfolge, Modus und Zeilenanzahl), `booru-content.json` V1 und `booru-content-pending.json` (Bit 29, unverändert beim Lesen) bleiben über beide Neustarts intakt. |
| 6 | `settings-new-defaults` | **Einstellungen mit neuen Defaults** | Die geprüften 1.2.0-Defaults (`PreferenceDefaultsRevision: 4`, `CompletedMediaVerificationHours: 72`, `CompletedMediaVerificationsPerMinute: 60`, `CompletedMediaVerificationBacklog: 4096`, `CompletedMediaVerificationReadMiBPerMinute: 64`, `CompletedMediaVerificationStartDelaySeconds: 180`, `MediaVerificationHistoryLimit: 4096`, `WriterManifestCacheMiB: 8`, `JournalStartupCacheMiB: 32`, `ParallelDownloadsPerSource: 256`, `PluginSourcesPerWorker: 8`, `AdaptiveRecheckEnabled: true`, `CheckInactiveMediaOnlyOnChange: true`, `DirtyResourceBudget: 256`, `TrayHostProbeMinutes: 5`, `CompletionScanVisibleMilliseconds: 200`, `CompletionScanTrayMilliseconds: 5000`, `DownloadTrimAfterJobs: 32`, `BooruPreviewCacheMiB: 32`, `ImageTileDiskCacheMiB: 128`, `PixelBufferReleaseSeconds: 30`) sind nach dem ersten sauberen Beenden gesetzt, während alle übernommenen 1.1.3-Präferenzen erhalten bleiben. `before-upgrade/data/settings.json` ist bytegleich mit dem 1.1.3-Original. |
| 7 | `no-data-loss-file-count` | **Keine Datenverluste (Dateizählung vorher/nachher)** | Vollständige Dateizählung und SHA-256-Differenz vorher/nachher für Quellprofil (0 Abweichungen), Arbeitsprofil (0 verlorene Quelldateien, `LanguagePacks/ru.json` & `private-tags.json` unverändert), beide Download-/Medienordner (0 verlorene oder veränderte Dateien) sowie `early12-migration` (nur erwarteter WAL-Abbau). |

---

## Prüfprotokoll & Exit-Codes

- **Markdown-Protokoll:** `<output>/protocol.md` (oder `--report PATH`) – wird zugleich auf `stdout` ausgegeben.
- **Maschinenlesbares JSON-Protokoll:** `<report-stem>.json` neben dem Markdown-Protokoll.
- **Lauf-Logs:** `<output>/runs/<lauf>/app.log` und `run-result.json`.
- **Exit-Codes:**
  - `0`: alle 7 Prüfpunkte bestanden (`PASS`)
  - `1`: mindestens ein Prüfpunkt fehlgeschlagen (`FAIL`)
  - `2`: Aufruf-, Sicherheits- oder Umgebungsfehler (z. B. fehlendes Xvfb/Openbox, geschützter Profilpfad abgelehnt, fehlendes 1.2.0-Binary)

---

## Verifikation der Hilfsskripte ohne `dotnet`

```bash
bash -n scripts/acceptance/upgrade-113.sh
python3 -m unittest tests/test_acceptance_upgrade_113.py
scripts/acceptance/upgrade-113.sh --prepare-only --output /tmp/mc120-upgrade-prep
```
