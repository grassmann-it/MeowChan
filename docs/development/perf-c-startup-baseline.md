# PERF-C · Startmessung auf einem isolierten Profil

Zuerst den unveränderten Produktstand des Integrationszweigs mit dem PERF-C-Harness messen. Die feste Basis sind drei serielle Runden mit je einem frischen DE-Profil ohne Zusatzpaket und einem frischen FR-Profil mit einem vollständigen synthetischen Nutzerpaket. Jedes Profil wird genau einmal nach erfolgreichem Schließen wieder geöffnet. Jede Zelle verwendet einen eigenen Prozess. Die Fixture hat keine autoritativen Watches und eine historische Anzeigezeile. Manifest, Einstellungen und Fixture werden vor dem Hoststart angelegt. Warm bleiben insbesondere Archiv, Plugin-Artefakte und Plugin-Zustand erhalten. Das misst frische und wiederverwendete **Anwendungsprofile** bei normalem OS-Dateicache.

## Ausführung im Integrations-Worktree

Ein vorhandenes Release-Artefakt von `MeowChan.DesktopSmoke` mit passendem Quellstand und vollständiger Ausgabe verwenden. Falls ein Build im Integrationsworker freigegeben ist, zuerst `uptime` ausführen und den freigegebenen Shim über `command -v dotnet` im dortigen PATH prüfen. Falls nötig die gezielte Restore-/Build-Folge seriell ausführen.

```bash
dotnet restore tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj -p:Configuration=Release --locked-mode -warnaserror:NU1900
dotnet build tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj --configuration Release --no-restore
```

Im Integrations-Worktree aus Bash ausführen. Der Runner benutzt pro Prozess privates Xvfb (3200×2000, Skalierung 1), Openbox und D-Bus. Der Audiowrapper prüft einen privaten stummen Sink. Die X11-Eingabe benötigt libXtst und XTEST. Das Nutzerpaket wird vor der Messreihe aus den versionierten FR-Übersetzungen erzeugt. Eine eindeutig veränderte Settings-Beschriftung belegt später die tatsächlich geladene Überschreibung.

```bash
set -euo pipefail
assembly="$PWD/tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll"
test -f "$assembly"
mkdir -p "$PWD/artifacts"
root=$(mktemp -d "$PWD/artifacts/perfc.XXXXXX")
source_commit=$(git --no-pager rev-parse HEAD)
printf '%s\n' "$source_commit" > "$root/source-commit.txt"
git --no-pager status --short --untracked-files=no > "$root/source-status.txt"
(
  cd "$(dirname "$assembly")"
  find . -type f -print0 | sort -z | xargs -0 sha256sum
) > "$root/build-sha256.txt"

python3 - "$root/fr.json" <<'PY'
import json
import sys
from pathlib import Path

pack = json.loads(Path("Desktop/Localization/Packs/fr.json").read_text(encoding="utf-8"))
assert pack["schemaVersion"] == 1 and pack["code"] == "fr"
assert pack["strings"]["command.navigation.settings"] == "Paramètres"
pack["strings"]["command.navigation.settings"] = "Paramètres PERF-C"
Path(sys.argv[1]).write_text(json.dumps(pack, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
PY
sha256sum "$root/fr.json" > "$root/user-pack-sha256.txt"
printf 'PERF-C %s\n' "$root"

LC_ALL=C.UTF-8 TZ=UTC python3 scripts/with-private-null-audio.py --report "$root/audio.json" -- \
  bash -s -- "$root" "$source_commit" "$assembly" <<'BASH'
set -euo pipefail
root=$1
source_commit=$2
assembly=$3
for round in 1 2 3; do
  languages=(de fr)
  if (( round == 2 )); then languages=(fr de); fi
  for language in "${languages[@]}"; do
    pair="$root/$round-$language"
    mkdir "$pair"
    for cell in fresh warm; do
      MEOWCHAN_STARTUP_FIRST_FRAME_ONLY=1 \
      MEOWCHAN_STARTUP_FIRST_FRAME_LANGUAGE="$language" \
      MEOWCHAN_STARTUP_FIRST_FRAME_USER_PACK="$root/fr.json" \
      MEOWCHAN_STARTUP_FIRST_FRAME_PROFILE="$pair/profile" \
      MEOWCHAN_STARTUP_FIRST_FRAME_REPORT="$pair/$cell.json" \
      MEOWCHAN_STARTUP_SOURCE_BINDING="$source_commit" \
      python3 scripts/run-desktop-smoke.py --assembly "$assembly" --output "$pair/$cell" \
        --mode normal --scale 1 --timeout 120 \
        --expect-scenario normal+MEOWCHAN_STARTUP_FIRST_FRAME_ONLY
    done
  done
done
BASH
```

## Abnahme und Auswertung

- Pro Zelle `{fresh,warm}.json`, die jeweiligen `results.json` und `normal/output.log` sichern. Nur `passed: true`, `actual_render_scaling: 1`, `status: "completed"`, `httpAttempts: 0`, leere Fehlerfelder sowie beobachtete Pflichtmarken und Navigation in die Mediane aufnehmen. Die drei vollständigen Runden und `audio.json` mit bestätigter Stummschaltung und erfolgreicher Bereinigung gehören zusammen. Bei Abbruch zuerst Logs und Teilreport sichern. Eine nötige Wiederholung mit einem neuen Profilpaar erfassen und den Grund ausweisen.
- `profile` bleibt pro Paar gleich. Frisch beginnt mit `warm: false`, `profileReuse.PriorPluginCache: false` und `PriorPluginState: false`. Warm beginnt mit `warm: true` und übernimmt vorhandene Artefakte und Zustand. `baseline.language.Code` und `SettingsLabel` müssen `de` / `Einstellungen` bzw. `fr` / `Paramètres PERF-C` bestätigen. Der Nutzerpakethash muss in beiden FR-Zellen dem Fixture-Hash entsprechen und ist in DE leer. Prüfsummen von Produkt, Harness und historischer Fixture müssen über die zwölf Zellen übereinstimmen.
- Für jede Kombination die drei Rohwerte, den Median und die Spannweite in Millisekunden festhalten. Den OS-Prozessstart bis Managed Entry (`processStartToManagedEntryMs`, UTC) und den Hostbeginn bis Ende des Fensterkonstruktors (`separationsMs.injectedHostBeginToWindowConstructorEnd`) separat ausweisen. Ab Managed Entry zählen die Marken `observed rendered shell composition batch`, `CatalogReadable observer`, `first observed published Ready projection` und `shell restore body completed` aus `milestones[].sinceManagedEntryMs`. Auch `shellBatchToCatalogReadable`, `shellBatchToReady` und `catalogReadableToReady` berichten. Vorzeichen behalten und fehlende Beobachtungen als fehlend ausweisen. UTC und Stopwatch getrennt auswerten.
- `baseline.firstNavigation.sinceManagedEntryMs` misst den ersten erfolgreichen nativen XTest-Klick von Downloads nach Einstellungen, bestätigt durch Auswahl und sichtbaren Seitenhost. `releaseToNavigationMs` misst ab Zustellung des Pointer-Release am Button. `HostStateAtRelease`, `HostState`, `RestoreCompleted` und die Reihenfolge gegenüber Ready zeigen, in welcher Startphase der Wechsel gelang. Der Klick wird nach dem beobachteten Shell-Batch angefordert und kann selbst Dispatcher-Arbeit auslösen. Der Abstand ab Managed Entry enthält die Eingabepausen des Helfers. `baseline.urlAndAddEnabledSinceManagedEntryMs` ist die erste beobachtete Aktivierung der beiden Controls. `urlTypingVerified: true` belegt nach Restore unter Downloads sichtbares, aktives Add und erfolgreiche native Eingabe ohne Absenden.
- Primär innerhalb derselben Sprache frisch gegen warm vergleichen. Für die Lokalisierung `startup.ctor.texts-init` (ein `begin`/ `end`-Paar in `diagnostics.Events`) als eigenen Anteil am kombinierten Intervall angeben. Die Dauer ist `end.Value * 1000 / diagnostics.Frequency`. Fehlende Paare ausweisen und `diagnostics.Dropped` sowie Hostlast aus `results.json` mitsichern. Die FR- und DE-Zellen unterscheiden Sprachwahl und zusätzliches Paket zugleich. Absolute Werte ab Managed Entry enthalten die Fixture-Vorbereitung einschließlich Kopie des FR-Pakets im frischen Profil.

Ein schnellerer `Texts.Initialize`-Pfad ist erst nach einem wiederholbaren, relevanten Anteil am kombinierten Host-/Fensterintervall ein Änderungskandidat. Für ein anschließendes A/B dieselben Fixture-Bytes, Profileigenschaften, Eingaberoute und Laufbedingungen verwenden. Bei einer offenen Ready-Lücke zuerst die vorhandenen Content-, Plugin- und Registry-Spans zuordnen. Der passive Metadatenaufbau hat im Ausgangsstand keinen eigenen Span. Eine spätere Zuordnung erfordert eine gezielte Messung dieses Abschnitts.
