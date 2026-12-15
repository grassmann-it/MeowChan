# Abnahmen für MeowChan 1.2.0 (Laufwerkswechsel, Alte Plugins, Booru-Widerruf)

Dieses Dokument beschreibt die reproduzierbaren End-to-End-Abnahmeskripte unter `scripts/acceptance/` für MeowChan 1.2.0 sowie das zugehörige Prüfprotokoll-Format und die ausfüllbare Freigabevorlage.

Die hier dokumentierten drei Suiten decken gezielt die Abnahmen **Laufwerkswechsel**, **Alte Plugins** und **Booru-Widerruf** gegen einen bereits gebauten 1.2.0-Stand ab. Weitere 1.2.0-Abnahmen (1.1.3-Profil-Upgrade, native DesktopSmoke-Szenen und physische Windows-/macOS-Plattformprüfungen) ergänzen diese Suiten und bleiben sauber getrennt.

---

## 1. Übersicht der Skripte

| Skript | Zweck | Prüfpunkte | Standardmodus |
| --- | --- | --- | --- |
| `scripts/acceptance/drive-switch.sh` | Laufwerkswechsel per Bind-Mount/zweiter Volume-ID, Umzug, Wiederanlauf nach Abbruch | `DS-01` .. `DS-08` | `unshare -r -m` + 3 getrennte `tmpfs`-Mounts (`volA`, `volB`, `volC`) |
| `scripts/acceptance/legacy-plugins.sh` | Laden alter 1.1.x-Plugins aus eingecheckten Fixtures, Kandidaten, V1→V2-Migration & Reparatur | `LP-01` .. `LP-08` | Eingecheckte `1.0.0`/`1.1.0`/`pre-account`-Fixtures + privates Xvfb |
| `scripts/acceptance/booru-revocation.sh` | Verschärfung der Booru-Rating-Grenze & Blacklist; sofortige Sperre für Medien, Tabs, Vorschauen & Export | `BR-01` .. `BR-06` | Isoliertes Testprofil mit `g`/`s`/`e`-Daten + privates Xvfb |
| `scripts/acceptance/run-misc-acceptance.sh` | Sammel-Runner über alle drei Suiten mit konsolidiertem `summary.md` und `summary.json` | alle (`DS-*`, `LP-*`, `BR-*`) | sequenziell gegen denselben gebauten Stand |
| `scripts/acceptance/test_acceptance_scripts.py` | Skript-Selbsttest ohne `dotnet build`/`dotnet test` (Syntax, Schutzgitter, `unshare`, Fixtures, Xvfb) | Unit-/Integrations-Checks | `python3 -m unittest -v scripts/acceptance/test_acceptance_scripts.py` |

Gemeinsame Hilfsmodule:
- `scripts/acceptance/_common.sh` — CLI-Validierung, Werkzeugprüfung, Stand-Auflösung, Auto-Erkennung einer optional bereits gebauten `MeowChan.DesktopSmoke.dll`.
- `scripts/acceptance/_helpers.py` — Pfadschutz, Linux-`DownloadVolumeIdentity`- und `RelocationToken`-Berechnung, Media-v4-/SQLite-/Plugin-Envelope-Generatoren, privates stummes Xvfb mit PGID-Bereinigung, Protokollschreiber.

---

## 2. Verbindliche Isolations- und Sicherheitsgarantien

1. **Kein impliziter Build:** Keines der Skripte ruft `dotnet build` oder `dotnet test` auf. Der zu prüfende, bereits gebaute 1.2.0-Stand wird zwingend als Argument übergeben (Verzeichnis mit `MeowChan`, `plugins/` und `plugin-worker/MeowChan.PluginWorker` oder direkter Pfad zur `MeowChan`-Binärdatei).
2. **Harter Profilschutz (`assert_safe_path`):** Ausgabe- und Arbeitsverzeichnisse unter `~/.oChan*`, produktiven oder Dogfood-Arbeitsverzeichnissen (`Desktop/oChan`, `oChan-120-dogfood`) sowie innerhalb des Git-Checkouts werden vor dem ersten Schreibzugriff abgelehnt. Alle temporären Testprofile entstehen unter `/tmp/mc120-*` mit Modus `0700`.
3. **Privates, stummes Xvfb:** Jede GUI-Ausführung startet in einer eigenen `dbus-run-session` mit privatem `xvfb-run` (`1414x900x24`, `-nolisten tcp`) und isoliertem Openbox-Fenstermanager (`scripts/with-isolated-window-manager.py`).
   - Audio bleibt vollständig stumm: temporäre ALSA-Nullkonfiguration (`ALSA_CONFIG_PATH`), deaktiviertes PulseAudio/PipeWire (`PULSE_SERVER=unix:<workdir>/runtime/disabled-pulse`, `PIPEWIRE_REMOTE=disabled-private-no-server`, `SDL_AUDIODRIVER=dummy`, privates `XDG_RUNTIME_DIR`).
   - Host-Wayland- und Desktop-Sitzungsvariablen (`WAYLAND_DISPLAY`, `XDG_SESSION_TYPE`, `DBUS_SESSION_BUS_ADDRESS`, `SESSION_MANAGER`) werden bereinigt.
   - `MEOWCHAN_DISABLE_UPDATE_CHECK=1`, `MEOWCHAN_MOTION=off` sowie isolierte `XDG_STATE_HOME`/`XDG_CONFIG_HOME`/`XDG_CACHE_HOME` stellen sicher, dass `DesktopLog` und Caches niemals außerhalb des Testlaufs schreiben.
4. **Deterministisches Prozess-Cleanup:** Jeder Xvfb-Lauf startet in einer eigenen Prozessgruppe (`start_new_session=True`), schließt MeowChan regulär über `xdotool windowclose` (`WM_DELETE_WINDOW`) und räumt beim Beenden ausschließlich die eigene PGID über `os.killpg` ab. Danach beweist eine `ps -A -o pid=,pgid=`-Prüfung, dass kein Kindprozess (einschließlich `MeowChan`, `MeowChan.PluginWorker`, `openbox`, `Xvfb`, `dbus-daemon`) übrig bleibt. Es wird niemals `pkill -f` verwendet.

---

## 3. Voraussetzungen (Linux x64)

Benötigte Systemwerkzeuge:
- `bash`, `python3` (3.10+), `sqlite3`
- `xvfb-run`, `Xvfb`, `openbox`, `xprop`, `xdotool`, `import` (ImageMagick), `dbus-run-session`
- `unshare` (util-linux mit unprivilegierten User-/Mount-Namespaces für den Standardmodus von `drive-switch.sh`; ohne `unshare` steht `--vol-a-dir`/`--vol-b-dir` als Fallback für zwei getrennte Dateisysteme bereit)

Optional:
- `--smoke-assembly <pfad/zu/MeowChan.DesktopSmoke.dll>`: Aktiviert in `legacy-plugins.sh` (`LP-08`) und `booru-revocation.sh` (`BR-06`) die ergänzenden Live-GUI-Szenen über `scripts/run-desktop-smoke.py`, sofern die Assembly bereits gebaut vorliegt. Ohne vorhandene Assembly werden `LP-08` und `BR-06` transparent als `SKIP` protokolliert, während die Hauptabnahme gegen den gebauten Stand vollständig läuft.

### Schnellstart (alle drei Suiten)

```bash
scripts/acceptance/run-misc-acceptance.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acceptance-run
```

Mit bereits gebauter `MeowChan.DesktopSmoke.dll` für die optionalen Live-Dialog-Nachweise (`LP-08`, `BR-06`):

```bash
scripts/acceptance/run-misc-acceptance.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acceptance-run \
  --smoke-assembly /pfad/zur/MeowChan.DesktopSmoke.dll
```

---

## 4. Suite 1: Laufwerkswechsel (`scripts/acceptance/drive-switch.sh`)

### Ziel und Simulation

Prüft die Laufwerksbindung (`DownloadVolumeIdentity` / `DownloadRootBinding`) und die Umzugswiederherstellung (`StorageRelocationService` / `.meowchan-storage-relocation-v1.json`) gegen echte Dateisystemwechsel auf Linux:
- Im Standardmodus (`unshare -r -m`) legt das Skript drei getrennte Kernel-`tmpfs`-Instanzen (`volA`, `volB`, `volC`) an. Jede `tmpfs`-Instanz besitzt eine eigene zufällige `statfs.f_fsid` und damit eine eindeutige `linux:<f_type>:<f_fsid>`-Volume-ID, die identisch zu `libmeowchan/Downloader/DownloadVolumeIdentity.cs` berechnet wird.
- Per `mount --bind` werden `volA`, `volB` und `volC` nacheinander am **selben Mountpfad** eingehängt, um das Umstecken zweier externer Laufwerke unter demselben Einhängepunkt realistisch nachzubilden. Beim Rückstecken von `volA` bzw. `volB` bleiben sowohl `f_fsid` als auch das Verzeichnis-`RelocationToken` (`dev-ino-btime-btime_nsec` aus `statx`) erhalten.

### Aufruf

```bash
# Standardmodus (empfohlen, volle Same-Path-Bind-Mount-Simulation)
scripts/acceptance/drive-switch.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acc-drive-switch

# Fallback ohne User-/Mount-Namespaces (zwei getrennte Dateisysteme/Mounts)
scripts/acceptance/drive-switch.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acc-drive-switch \
  --vol-a-dir /mnt/volume-a/tmp-test \
  --vol-b-dir /mnt/volume-b/tmp-test
```

Optionen: `--output <dir>`, `--timeout <sek>` (Standard: `90`), `--vol-a-dir <dir>`, `--vol-b-dir <dir>`, `--keep-work`.

### Prüfpunkte

| ID | Phase | Geprüftes Verhalten | Erfolgskriterium |
| --- | --- | --- | --- |
| `DS-01` | Vorbereitung | Erzeugung getrennter Linux-Volume-IDs | `volA`, `volB`, `volC` (bzw. `volA`, `volB` im Fallback) sind nicht-leer und paarweise verschieden. |
| `DS-02` | Phase 1 (Swap) | Initialisierung eines 1.2.0-Testprofils auf `volA` | Sauberer Start/Exit, `profile.json` vorhanden, `DownloadRootBinding` an `volA` gebunden, PGID-Cleanup belegt. |
| `DS-03` | Phase 1 (Swap) | Fremdvolume `volB` am selben Mountpfad (`A → B`) mit fälliger Retry-Arbeit | `0` Dateien auf `volB` angelegt, `work_media.targetVolume` bleibt `volA`, PGID-Cleanup belegt. |
| `DS-04` | Phase 1 (Swap) | Rückkehr zu Originalvolume `volA` am selben Mountpfad (`B → A`) | Original-`volA` erkannt, SHA-256 der archivierten Datei intakt, sauberer Wiederanlauf ohne Session-Fehler. |
| `DS-05` | Phase 2 (Abbruch `Copying`) | Abgebrochener Umzug (`Copying`, Pre-Volume-Journal ohne Volume-IDs, `A → B`) | Beim Start Übergang `Copying (0) → Paused (3)`, atomare Übernahme von `profileVolume` und `targetVolume = volB`, unverändertes `.pre-volume-*`-Backup, `archive.db` und Quelldatei auf `volA` unverändert. |
| `DS-06` | Phase 3a (Abbruch `Switching`, falsches Ziel) | Abgebrochener Switch (`Switching=true`) bei Fremdvolume `volC` am Ziel-Mountpfad | Fail-closed-Abbruch beim Start (`StorageRelocationTargetRecoveryException` / `DeviceChanged`), `0` Dateien auf `volC`, `current.switching` bleibt `true`, `archive.db` zeigt weiter auf `volA`. |
| `DS-07` | Phase 3b (Abbruch `Switching`, Rückkehr `volB`) | Original-Zielvolume `volB` wieder am Ziel-Mountpfad eingehängt | Start schließt `FinishSwitch` automatisch ab: `current == null`, `completed` enthält den Schritt (`WaitingForTransfers`/`Completed`), `archive.db` (`archive_threads`, `archive_media_directories`, `archive_attachments`) und `work-state.sqlite` zeigen auf `volB` mit `targetVolume = volB`, SHA-256 auf `volB` und Originalquelle auf `volA` beide intakt (nicht-destruktiv). |
| `DS-08` | Phase 3c (Stabilität) | Zweiter regulärer Start nach abgeschlossener Wiederherstellung | Exit-Code `0`, kein Session-Fehler, Journal bleibt abgeschlossen (`current == null`), `archive.db` unverändert auf `volB`. |

---

## 5. Suite 2: Alte Plugins (`scripts/acceptance/legacy-plugins.sh`)

### Ziel und Fixtures

Prüft die Rückwärtskompatibilität, Kandidatenerkennung, V1→V2-Migration, Reparatur/Neuwahl und Integritätsprüfung alter 1.1.x-Plugins gegen die eingecheckten Referenz-Fixtures unter `tests/MeowChan.PluginRuntime.Tests/Fixtures/LegacyCompatibility/` (gesichert durch `releases.lock.json`):
- `1.1.0/plugins/MeowChan.Plugin.FourChan` (`sdkVersion = 1.1.0`)
- `1.1.0/plugins/MeowChan.Plugin.Danbooru` (`sdkVersion = 1.1.0`)
- `pre-account/plugins/MeowChan.Plugin.FourChan` (`sdkVersion = 1.1.0`)

### Aufruf

```bash
scripts/acceptance/legacy-plugins.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acc-legacy-plugins

# Optional mit bereits gebauter MeowChan.DesktopSmoke.dll (aktiviert LP-08)
scripts/acceptance/legacy-plugins.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acc-legacy-plugins \
  --smoke-assembly /pfad/zur/MeowChan.DesktopSmoke.dll
```

Optionen: `--output <dir>`, `--fixtures-dir <dir>`, `--smoke-assembly <dll>`, `--timeout <sek>` (Standard: `120`), `--keep-work`.

### Prüfpunkte

| ID | Phase | Geprüftes Verhalten | Erfolgskriterium |
| --- | --- | --- | --- |
| `LP-01` | Vorbereitung | Integrität der eingecheckten 1.0.0/1.1.0/pre-account-Plugin-Fixtures | Alle `plugins/*`-Dateien stimmen per SHA-256 exakt mit `releases.lock.json` überein. |
| `LP-02` | Phase 1a | Laden realer `1.1.0`-Fixtures (FourChan & Danbooru) in `<profile>/plugins` nach gebündeltem Bootstrap | `state.json` ist V2; beide `1.1.0`-Builds werden vom 1.2.0-`MeowChan.PluginWorker` ohne Fehler (`isPresent=true`, `problem=null`, `sdkVersion="1.1.0"`) neben dem aktiven gebündelten `1.2.0`-Build gelistet; Screenshot der Plugin-Seite (`Ctrl+Shift+X`) erfasst. |
| `LP-03` | Phase 1b | Laden der `pre-account`-1.1.x-Fixture (FourChan) in separatem Profil | Worker beschreibt das Alt-Plugin ohne Problem (`isPresent=true`, `problem=null`, `sdkVersion="1.1.0"`). |
| `LP-04` | Phase 2a | Realistisches 1.1.x-V1-Profil (verschwundener Alt-Installationspfad + zweiter lokaler Fremdkandidat) **ohne** `--accept-bundled-plugins` | Quell-V1-Datei bleibt byte-identisch unberührt; `state.pre-v2.json` (+ `.sha256`) entspricht exakt dem V1-Original; `state.json` ist V2; `active == null` (kein stilles Umschalten); verschwundener Alt-Kandidat und Fremdkandidat bleiben als `isPresent=false` mit Diagnose erhalten; Reparatur-Banner im Screenshot sichtbar. |
| `LP-05` | Phase 2b | Bestätigte Reparatur/Neuwahl über `--accept-bundled-plugins` | `state.pre-reselection.json` angelegt, Annahme von `meowchan.official.4chan` im Log bestätigt, aktiver Kandidat hat `sdkVersion="1.2.0"`, `problem == null`. |
| `LP-06` | Phase 2c | Folge-Neustart **ohne** `--accept-bundled-plugins` | Derselbe `1.2.0`-Kandidat bleibt dauerhaft aktiv (`problem == null`) und revisionsstabil (`revision` unverändert). |
| `LP-07` | Phase 3 | Manipulierte `1.1.0`-Plugin-DLL (angehängte Bytes bei unverändertem Manifest-Hash) | Manipulierter Kandidat wird fail-closed abgewiesen (`active != tampered_id`, kein geladenes Artefakt), gebündeltes `1.2.0`-FourChan bleibt gesund aktiv. |
| `LP-08` | Phase 4 (optional) | Native GUI-Reparatur- & Reselection-Modals (`startup-plugin-repair`, `plugin-reselection`) | Bei übergebener/vorhandener `MeowChan.DesktopSmoke.dll`: beide Szenen Exit-Code `0`; sonst `SKIP`. |

---

## 6. Suite 3: Booru-Widerruf (`scripts/acceptance/booru-revocation.sh`)

### Ziel und Testdaten

Prüft, dass das Verschärfen der Booru-Rating-Grenze (`explicit` → `general`, Vorschau `show` → `hide`) sowie einer globalen Tag-Blacklist sofort auf alle vier Ebenen greift: **Tabs**, **Vorschauen**, **Medienansicht** und **Export** — ohne bereits lokal gespeicherte Originaldateien destruktiv zu löschen.

Testprofil-Inhalt:
- Verknüpfte Danbooru-Posts mit unverwechselbaren PNG-Farben (`240x180`) und `v4`-Manifesten:
  - `danbooru:123` (`General`, `g`, Tags: `cat_ears`, `blue_sky`)
  - `danbooru:124` (`Sensitive`, `s`, Tags: `cat_ears`, `evening_light`)
  - `danbooru:125` (`Explicit`, `e`, Tags: `cat_ears`, `explicit_fixture`)
- Ausstehender Download-Auftrag `danbooru:126` (`Explicit`, `e`, `originalIntent = Requested`)
- Nicht-Booru-Kontrollthread `4chan/g/900` in `archive.db`
- `booru-catalog.json` (Schema 2), `media-favorites.json` (Version 2, Favoriten auf `123` und `125`), `booru-search-tabs.json` (Version 3 mit 2 Tabs und eingebetteten Base64-PNG-Vorschauen für `123`, `124`, `125`), `booru-content.json` (Schema 2 mit `Default`-Profil `explicit/show` und strengem Profil `general/hide`).

### Aufruf

```bash
scripts/acceptance/booru-revocation.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acc-booru-revocation

# Optional mit bereits gebauter MeowChan.DesktopSmoke.dll (aktiviert BR-06)
scripts/acceptance/booru-revocation.sh /pfad/zum/gebauten-1.2.0-stand \
  --output /tmp/mc120-acc-booru-revocation \
  --smoke-assembly /pfad/zur/MeowChan.DesktopSmoke.dll
```

Optionen: `--output <dir>`, `--smoke-assembly <dll>`, `--timeout <sek>` (Standard: `120`), `--keep-work`.

### Prüfpunkte

| ID | Phase | Geprüftes Verhalten | Erfolgskriterium |
| --- | --- | --- | --- |
| `BR-01` | Phase 1 (Baseline `explicit`) | Start mit `maximumRating = "explicit"`, `sensitivePreviewTreatment = "show"` | Alle Tab-Zeilen (`tab0:123`, `tab0:124`, `tab0:125`, `tab1:125`) behalten `fields != 0` und ihre eingebetteten Vorschauen; PGID-Cleanup belegt. |
| `BR-02` | Phase 1 (Baseline `explicit`) | Öffnen von Booru- (`Ctrl+Shift+B`) und Medienansicht (`Ctrl+Shift+E`) im privaten Xvfb | Beide Referenz-Screenshots (`01-booru-explicit.png`, `02-media-explicit.png`) erfolgreich erzeugt. |
| `BR-03` | Phase 2 (`explicit → general`) | Sofortige Tab- & Vorschauredaktion beim Start (`TryRedactSavedTabsAdmitted`) | In `booru-search-tabs.json` werden `tab0:124`, `tab0:125` und `tab1:125` sofort auf `fields=0`, `preview=null`, ohne Tags/Media redigiert; `tab0:123` (`General`) bleibt intakt. |
| `BR-04` | Phase 2 (`explicit → general`) | Medienansicht, Vorschauen, Dateischutz & Pending-Download-Sperre | Sowohl Booru- als auch Medien-Screenshot weichen sichtbar von Phase 1 ab (`03-booru-general.png` ≠ `01`, `04-media-general.png` ≠ `02`); lokale Originale `123`/`124`/`125` bleiben per SHA-256 unberührt; ausstehender Explicit-Post `126` erzeugt keine Datei und bleibt unverknüpft. |
| `BR-05` | Phase 3 (Blacklist `cat_ears`) | Zusätzliche Verschärfung über `globalBlacklist = "cat_ears"` & Export-Grenze | Auch Post `123` wird sofort redigiert (alle Tab-Zeilen `fields=0`, `preview=null`, 0 verbleibende Vorschauen); Zielverzeichnis für Exporte enthält `0` gesperrte Dateien. |
| `BR-06` | Phase 4 (optional, Live-Widerruf) | Live-Widerruf im laufenden Prozess (`media-comparison-content`, `booru-media` via `MeowChan.DesktopSmoke`) | Bei vorhandener Assembly: Rating-Verschärfung im laufenden Fenster schließt offenen Medienvergleich und Kontaktbogen-Export sofort (`0` exportierte Bytes), beide Szenen Exit-Code `0`; sonst `SKIP`. |

---

## 7. Selbsttest der Abnahmeskripte (ohne `dotnet`)

Vor dem Lauf gegen einen neuen Release-Build (oder bei Änderungen an den Skripten) prüft der eingebaute Selbsttest alle Hilfsfunktionen, JSON-Schemas, die `unshare`/`tmpfs`/`mount --bind`-Volume-Simulation, die eingecheckten 1.1.x-Fixtures und das private stumme Xvfb inkl. PGID-Cleanup — vollständig ohne `dotnet build` oder `dotnet test`:

```bash
python3 -m unittest -v scripts/acceptance/test_acceptance_scripts.py
```

---

## 8. Prüfprotokoll-Ausgabe und Release-Vorlage

Jede Suite erzeugt im gewählten `--output`-Verzeichnis automatisch:
- `protocol.json` — maschinenlesbares Protokoll (Zeitstempel, Host/Kernel, SHA-256 des geprüften `MeowChan`-Binaries, alle Check-IDs mit `PASS`/`FAIL`/`SKIP` und Details, Artefaktliste).
- `protocol.md` — menschenlesbares deutsches Prüfprotokoll.
- `logs/` — vollständige Prozess-, Xvfb- und `DesktopLog`-Ausgaben je Phase.
- `screenshots/` — PNG-Nachweise der jeweiligen UI-Zustände aus dem privaten Xvfb.

Der Sammel-Runner `run-misc-acceptance.sh` fasst zusätzlich alle drei Suiten in `summary.json` und `summary.md` zusammen.

### Ausfüllbare Prüfprotokoll-Vorlage für Release-Kandidaten (1.2.0)

```markdown
# Abnahmeprotokoll MeowChan 1.2.0 (RC / Integrationsstand)

- **Datum / Uhrzeit (UTC):** YYYY-MM-DD HH:MM UTC
- **Prüfer:** <Name>
- **Build-Kennung / Git-Commit:** <z. B. INT-R11 / Commit-SHA>
- **Geprüfter Stand (Pfad & SHA-256 `MeowChan`):** `<pfad>` / `<sha256>`
- **Optional `MeowChan.DesktopSmoke.dll`:** `<pfad oder nicht verwendet>`
- **Host / OS / Kernel:** `<uname -sr>`, `<Distro>`
- **Ausgabeverzeichnis der Rohartefakte:** `/tmp/mc120-acceptance-<datum>`

## 1. Automatisierte Linux-Abnahmen (`run-misc-acceptance.sh`)

| Suite | Skript | Gesamtstatus | Fehlgeschlagene / Übersprungene IDs | Protokoll-Link |
| --- | --- | --- | --- | --- |
| Laufwerkswechsel | `scripts/acceptance/drive-switch.sh` | PASS / FAIL | `<keine / DS-xx>` | `drive-switch/protocol.md` |
| Alte Plugins | `scripts/acceptance/legacy-plugins.sh` | PASS / FAIL | `<keine / LP-08 SKIP>` | `legacy-plugins/protocol.md` |
| Booru-Widerruf | `scripts/acceptance/booru-revocation.sh` | PASS / FAIL | `<keine / BR-06 SKIP>` | `booru-revocation/protocol.md` |

## 2. Stichproben-Sichtung der Screenshots & Logs

- [ ] `drive-switch/screenshots/p1-foreign-vol-b.png` & `p3-switching-recovered-vol-b.png` gesichtet
- [ ] `legacy-plugins/screenshots/01-legacy-110-candidates.png`, `02-v11x-repair-banner.png`, `03-v11x-repaired.png` gesichtet
- [ ] `booru-revocation/screenshots/01-booru-explicit.png` vs. `03-booru-general.png` und `02-media-explicit.png` vs. `04-media-general.png` gesichtet
- [ ] Keine verwaisten Prozesse, keine Schreibzugriffe außerhalb `/tmp/mc120-*`

## 3. Ergänzende Abnahmen (außerhalb `acc-misc`)

- [ ] 1.1.3-Profil-Upgrade (`scripts/acceptance/upgrade-113.sh`) — Ergebnis: `<PASS / offen>`
- [ ] Native DesktopSmoke-Vollmatrix (`scripts/run-desktop-smoke.py`) — Ergebnis: `<PASS / offen>`
- [ ] Physischer Plattform-Nachweis Windows (Laufwerksbuchstabe/Volume-GUID-Wechsel, NTFS-Umzug, Paketstart) — Ergebnis: `<PASS / offen>`
- [ ] Physischer Plattform-Nachweis macOS (APFS/externes Volume-Umstecken, App-Bundle-Start) — Ergebnis: `<PASS / offen>`

## 4. Befunde & Freigabevotum

- **Offene Befunde / Abweichungen:** `<keine oder Ticket-IDs>`
- **Freigabevotum (`acc-misc`):** FREIGEGEBEN / NACHARBEIT ERFORDERLICH
```
