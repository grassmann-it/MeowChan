# Release-Check für MeowChan 1.2.0

`scripts/release/check-1.2.0.sh` prüft vor dem Erstellen und Freigeben des
1.2.0-Release-Drafts offline die Vertrags- und Konsistenzregeln im Repository
(und optional im lokalen Staging- oder Kandidatenverzeichnis).

Das Skript arbeitet rein lesend, benötigt weder Netzwerkzugriff noch `dotnet`
und verändert weder Arbeitskopie noch Benutzerprofile. Es ersetzt weder
`scripts/assemble-stable-release.py` noch CI-/Plattformabnahmen aus dem
[Release-Runbook 1.2.0](release-runbook-1.2.0.md), fängt aber typische
Veröffentlichungsfehler vor dem Taggen und Hochladen ab.

## Voraussetzungen

- Linux oder macOS mit Bash
- Python ≥ 3.11 (Standardbibliothek, keine Zusatzpakete)

## Prüfungen im Überblick

| Prüfung (`--check`) | Quelle / Regel | Geprüfte Artefakte |
| --- | --- | --- |
| `asset-names` | `scripts/assemble-video-sources.py::public_names(version)` + `SHA256SUMS` (11 Assets, keine numerischen `01-`..`09-`-Präfixe) sowie die erlaubten zusätzlichen Release-Medien-Assets (`meowchan-1.2.0-walkthrough.mp4`, `meowchan-1.2.0-teaser.mp4`, nicht in `SHA256SUMS`-Pflicht) | `docs/releases/v1.2.0.md`, `README.md`, `docs/releases/release-runbook-1.2.0.md`, `.github/workflows/upload-verified-release.yml`, optional `--staged-dir` und `--candidate-dir` |
| `readme-badges` | Abschnitt `## Downloads` als erster H2-Abschnitt mit Tabelle (Windows/macOS/Linux), allen 5 Primärpaketen als `v1.2.0`-Download-Links (inkl. Plattform-/Architekturabgleich) und `SHA256SUMS`, im Repository vorhandenes Video-Poster (im README-Kopf vor `## Downloads` oder danach erlaubt, relativer Pfad ohne HTTPS-Pflicht), Projekt-Badges auf `grassmann-it/MeowChan`, Tag-Link `v1.2.0`, Link `docs/releases/v1.2.0.md` sowie lokale Links, Bildpfade und Markdown-Anker | `README.md` und verlinkte lokale Zieldateien |
| `release-notes` | Titel `# MeowChan 1.2.0`, `## Downloads` als erster H2-Abschnitt („Downloads zuerst“), `## English` und `## Deutsch` nicht leer, keine offenen Platzhalter/HTML-Kommentare/Alpha-Vorabhinweise, gültige `blob/v1.2.0/…`-Ziele | `docs/releases/v1.2.0.md` (oder `--release-notes DATEI`) |
| `binary-units` | Größen- und Ratenangaben ausschließlich in binären IEC-Einheiten (`KiB`, `MiB`, `GiB`, `TiB`); keine dezimalen Byte-Einheiten (`KB`/`kB`/`MB`/`GB`/`TB` oder ausgeschriebene Varianten) | `README.md`, Release-Notes, Runbook, Abschnitt `## 1.2.0` in `CHANGELOG.md`, `docs/Help.md`, `docs/Downloader.md`, `docs/marketplace/README.md`, `docs/user-guide/*.md`, `docs/help/*.md`, Sprachpakete in `Desktop/Localization/Packs/*.json` und Anzeige-Literale in `Desktop/Localization/*.cs` |
| `versions` | Zentrales `<Version>1.2.0</Version>` in `Directory.Build.props`, keine abweichenden Überschreibungen in ausgelieferten `.csproj`- oder verschachtelten `Directory.Build.props`-Dateien, NuGet-`<PackageId>`s, `SdkContract.cs`, `PublicAPI.Shipped.txt`, `ProfileManifest.cs`, `ProfileUpgrade.cs`, `docs/marketplace/index.json`, `docs/releases/public-plugin-inventory.md`, optional `.nupkg`/`.nuspec` | Projekt-, Vertrags- und Metadatendateien sowie optional `--packages-dir` / `--candidate-dir` |
| `changelog` | Einziger, oberster `## 1.2.0`-Abschnitt (Token-Regel exakt wie `Desktop/Views/About/AboutReleaseNotes.cs`), nicht leer mit `- `-Einträgen, ohne Entwurfs-/Platzhaltermarker, eingebettet via `MeowChan.csproj`, gültige lokale Links | `CHANGELOG.md`, `MeowChan.csproj` |

### Bewusste Abgrenzungen und Ausnahmen

- **Zusätzliche Release-Medien-Assets und lokales Video-Poster:** Die
  Video-Assets `meowchan-1.2.0-walkthrough.mp4` und `meowchan-1.2.0-teaser.mp4`
  werden beim Release zusätzlich zu den 10 Paketen und `SHA256SUMS` hochgeladen
  und sind als eigene Medien-Asset-Liste in Download-Links erlaubt, ohne in die
  `SHA256SUMS`- oder `--staged-dir`-Pflicht aufgenommen zu werden. Das
  Video-Poster (`Assets/screenshots/1.2.0/video-poster.png`) wird bewusst über
  einen relativen Repository-Pfad eingebunden und auf Existenz im Repository
  geprüft (ohne HTTPS-Zwang).
- **Dynamische Projekt-Badges im README:** Badges wie `releases/latest` oder
  `github/v/release/grassmann-it/MeowChan` bleiben absichtlich dynamisch und
  werden erst nach Veröffentlichung auf 1.2.0 umgestellt; sie lösen keinen Fehler
  aus, solange sie auf `grassmann-it/MeowChan` zeigen und keine veraltete
  Versionsnummer fest verdrahten.
- **Historische Vergleichs- und Migrationsangaben:** In den Release-Notes bleibt
  eine Vergleichsbasis wie `` `1.2.0-alpha1` / P52 `` im Fließtext zulässig;
  gesperrt werden dagegen vorläufige Statushinweise (`Status: Alpha2`,
  `Stand: Alpha2`, `preliminary figures`, `vorläufige Werte`) sowie
  HTML-Redaktionskommentare (`<!-- EDITOR NOTES … -->`). In `CHANGELOG.md`
  werden für `binary-units` und Platzhalter ausschließlich der Zielabschnitt
  `## 1.2.0` geprüft, nicht ältere 1.0.x-/1.1.x-Einträge.
- **Sprachkatalog-Schlüssel und Einheiten:** Punktgetrennte interne
  Ressourcenschlüssel in `Desktop/Localization/*.cs` (etwa `"rules.megabytes"`),
  Code-Kommentare, URLs, Megapixel-Angaben (`MP`) sowie französische
  IEC-Kürzel (`Kio`, `Mio`) sind keine Verstöße gegen die KiB/MiB/GiB-Regel.
- **Historische Kompatibilitäts- und Packaging-Artefakte:** `app.manifest`
  (`1.0.0.0`), die experimentelle Vorschau-Formula unter
  `packaging/homebrew/Formula/meowchan.rb` (`0.9.0-preview.3`),
  `samples/MeowChan.PluginSdk.Legacy102Probe/` sowie `tests/fixtures/` sind
  bewusst von der 1.2.0-Versionsbindung ausgenommen.

## Aufruf

Vollständiger Offline-Check im Repository-Wurzelverzeichnis:

```bash
scripts/release/check-1.2.0.sh
```

Zusätzlich gegen lokales Staging (`$W/staged`) oder den heruntergeladenen
Kandidaten (`$W/candidate`) aus dem [Release-Runbook](release-runbook-1.2.0.md):

```bash
scripts/release/check-1.2.0.sh --staged-dir "$W/staged"
scripts/release/check-1.2.0.sh --candidate-dir "$W/candidate"
```

Einzelne Prüfungen, eigener Release-Notes-Pfad oder maschinenlesbares JSON:

```bash
scripts/release/check-1.2.0.sh --check versions --check changelog --check binary-units
scripts/release/check-1.2.0.sh --release-notes "$W/body.md" --json
```

### Optionen

| Option | Bedeutung |
| --- | --- |
| `--root DIR` | Zu prüfendes Repository-Verzeichnis (Standard: Repository des Skripts) |
| `--version VERSION` | Zielversion (Standard: `1.2.0`) |
| `--sdk-version VERSION` | Erwartete `MeowChan.PluginSdk`-Vertragsversion (Standard: `<major>.<minor>.0`) |
| `--release-notes DATEI` | Abweichender Pfad zu den Release-Notes (Standard: `<root>/docs/releases/v<VERSION>.md`) |
| `--staged-dir DIR` | Prüft Dateiliste gegen `public_names(version)` + `SHA256SUMS` sowie SHA-256-Prüfsummen |
| `--candidate-dir DIR` | Prüft Desktop-Assets, `candidate-inventory.json`, `SHA256SUMS` und die drei NuGet-`.nupkg`-Archive |
| `--packages-dir DIR` | Prüft `libmeowchan`, `MeowChan.PluginSdk` und `MeowChan.PluginHost` (`.nupkg`/`.nuspec`) |
| `--no-verify-hashes` | Überspringt das SHA-256-Hashing großer Dateien in `--staged-dir` / `--candidate-dir` (Dateiliste und `SHA256SUMS`-Format bleiben aktiv) |
| `--check NAME` | Führt nur die genannte Prüfung aus (mehrfach angebbar) |
| `--json` | Gibt das Ergebnis als strukturiertes JSON (`meowchan.release-check.v1`) auf `stdout` aus |

### Exit-Codes

- `0`: Alle ausgewählten Prüfungen bestanden.
- `1`: Mindestens eine Prüfung meldet Abweichungen.
- `2`: Ungültiger Aufruf, fehlendes `python3` oder ungültiges Zielverzeichnis.

## Automatisierte Tests

Die Vertragstests prüfen sowohl positive Szenarien als auch gezielte Mutationen
für alle sechs Prüfbereiche auf isolierten temporären Fixtures:

```bash
python3 -m unittest -v tests/test_release_check_1_2_0.py
```
