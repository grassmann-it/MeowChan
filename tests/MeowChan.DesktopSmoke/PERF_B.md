# PERF-B · Galerie und Booru-Vorschauen

## Messpfade

- **Rating und Undo.** `MediaScaleBenchmark` misst den Aufbau und Aktionen der Medienseite mit der bestehenden UI-Ping-Probe. `MediaRatingChecks` und `MediaRatingFixture` prüfen 20 lokale Rating-Schlüssel. `MediaStampScopeTests` und `GalleryRatingKeyTests` prüfen Inhaltsgrenze und Entscheidungen mit kleinen Fixtures. `perf-b-rating` wartet auf das geöffnete Tags-Panel, öffnet das anfangs geschlossene Dock über seinen Header und scrollt „Alle markieren“ in den sichtbaren Bereich. Vor dem Klick müssen der Button aktiviert und sein Mittelpunkt per Hit-Test erreichbar sein. Anschließend prüft die Probe alle 200 Markierungen in Reihenfolge, startet die Requests am produktiven Panel-Controller und prüft je Phase exakte Werte im Host und im Rating-Store. Die Fixture hat 200 unterschiedliche Booru-Identitäten mit lokalen Originalen und Manifesten, zuerst 100 General, dann 100 Questionable. Jeder Prozess beginnt mit einem frischen Profil.
- **Vorschauen.** `booru-workbench` mit `MEOWCHAN_BOORU_VIEWER_CHECKS=only` erreicht `BooruPreviewDecodeChecks`. Dort werden 40 MP auf 500×500 eingepasst, der Worker nachgewiesen und Navigation und Schließen im separaten Viewer geprüft. `perf-b-previews` lädt je eine 20er-Seite in einem nativen Fenster mit `BooruPage` im Raster und in der eingebetteten Galerie. Direkt vor jeder Freigabe wartet der Test auf die Anfrage für genau diesen Post. Für die Galerie wählt er den Zielpost zuerst aus. Vor der nächsten Freigabe wartet er auf das Bild im Visual Tree und einen Dispatcher-Durchlauf. Alle 20 Eingaben pro Ansicht verwenden dasselbe offline erzeugte PNG mit 1600×2400 Pixeln. Ein eigener Abbruch-Kontrollfall hält den gemeinsam genutzten Preview-Worker an, bricht ab und prüft die genau einmalige Freigabe des fertigen Bitmaps.

Die Rating-Reihe beginnt mit Galerieaufbau, Rating aller 200 Ziele und vollständigem Undo. Vor dem ersten Rating wartet die Probe außerhalb des Messfensters auf die gespeicherte Dock-Einstellung, damit deren verzögerter Schreibvorgang die Rating-Zeit nicht beeinflusst. Die Kontrollphasen brechen nach 100 bestätigten Writes ab, verschärfen nach 100 Writes die Inhaltsgrenze und korrigieren beim Undo nach 100 Writes das Provider-Rating des nächsten lokalen Ziels. Für die Änderung schreibt die Fixture unter der aktiven Profillease in den echten Store und löst den regulären Inhaltswechsel aus. Die nächste Zielprüfung muss den laufenden Befehl stoppen. Nach der erneuten Freigabe öffnet die Probe eine neue Markierung und prüft die zuvor gesperrten Ziele mit aktuellen Regeln. Der genaue Umschaltpunkt wird über einen instanzlokalen Beobachter am Entscheidungspfad gesteuert. Die Kontrollphasen enthalten den auslösenden Store-Schreibvorgang. Die anschließende Prüfung der aktualisierten sichtbaren Galerie und das Auslesen der gespeicherten Ratings erfolgen außerhalb der Befehlszeit.

## Vergleich in privaten Läufen

Sobald Build und GUI für die Messung freigegeben sind, für Basis und Kandidat denselben Harness und dieselbe Instrumentierung verwenden. Beide Varianten aus dem jeweiligen Git-Stand im freigegebenen Worker-Worktree mit identischer SDK-Version, Konfiguration und Abhängigkeiten bauen. Den Quellcommit je Variantenbuild festhalten. Pro Variantenbuild den Hash des Smoke-Binaries und der Produkt-DLLs einschließlich `libmeowchan` sichern. Die folgende Sequenz benötigt die bereits gebaute Assembly. Den Block mit den jeweiligen Werten für `perfb_source`, `perfb_assembly` und `perfb_output` für jede Variante ausführen. Läufe seriell durchführen, mit mindestens fünf frischen Prozessen pro Fall und Variante. Die Reihenfolge zwischen Basis und Kandidat wechseln. Display-Skalierung, WM, SDK, Maschine und Lastbedingungen konstant halten.

```bash
# Im freigegebenen Worker-Worktree. Ausgabepfade unter einem frischen Verzeichnis.
perfb_source='<Git-SHA des Builds>'
perfb_assembly='<absoluter Pfad zur gebauten MeowChan.DesktopSmoke.dll>'
perfb_output='<frisches Ausgabeverzeichnis im Worker-Worktree>'
mkdir "$perfb_output"
sha256sum "$perfb_assembly" "$(dirname "$perfb_assembly")/MeowChan.dll" \
  "$(dirname "$perfb_assembly")/libmeowchan.dll" > "$perfb_output/assemblies.sha256"
printf '%s\n' "$perfb_source" > "$perfb_output/source.txt"

for perfb_run in 1 2 3 4 5; do
  for perfb_case in RATING PREVIEWS; do
    perfb_selector="MEOWCHAN_PERF_B_${perfb_case}_ONLY"
    python3 scripts/with-private-null-audio.py \
      --report "$perfb_output/audio-$perfb_case-$perfb_run.json" -- \
      env "$perfb_selector=1" "MEOWCHAN_PERF_B_SOURCE=$perfb_source" \
      python3 scripts/run-desktop-smoke.py --assembly "$perfb_assembly" \
      --mode normal --window-manager openbox --scale 1 --timeout 180 \
      --expect-scenario "normal+$perfb_selector" --output "$perfb_output/$perfb_case-$perfb_run" || exit
  done
done

sed -n 's/^PERF_B //p' "$perfb_output"/*/normal/output.log > "$perfb_output/phases.jsonl"
```

In `phases.jsonl` pro Phase zuerst die Befunde zu Zielzahl, Status, Teilwrites und Undo vergleichen. Prüfen, ob `SourceHash` zum Build passt, `FixtureHash` für beide Varianten `perf-b-v2` lautet und die zehn Rating- sowie drei Preview-Phasen je Wiederholung vollständig sind. Die Probe verwirft Phasen mit verlorenen Diagnoseereignissen oder UI-Pings. Jeder Rating- und Undo-Befehl muss für jede bestätigte Schreiboperation genau ein `media.rating.store.set/end` liefern. `booru.content.parse` zählt tatsächliche Parse-Versuche, `catalog` zeigt Deltas der Host-Aufrufe, der vollständigen und der gecachten Reads sowie der Katalogwrites. `media.rating.store.set` misst die Store-Operation getrennt vom Gesamtbefehl. `ui` enthält Rohpings, P95 und maximale Wartelücke im Phasenfenster. `booru.results.rebuild` liefert Umbauten und die Zahl der neu aufgebauten Karten, `booru.preview.*` liefert Decode-Zeit, Thread sowie Publikation, Verwerfen und Abbruch. Der Abbruchfall verlangt ein verworfenes und abgebrochenes Ergebnis ohne Publikation. Die Werte der `end`-Ereignisse durch `Frequency` teilen, um Sekunden zu erhalten.

Für die Vorschau die geordneten `result.releases` (`PostId`, `Timestamp`) mit den `publications` der passenden Ansicht paaren. Die Probe verlangt je Ansicht 20 Decodes außerhalb des Dispatchers und 20 Publikationen auf dem Dispatcher, je eine zwischen der Freigabe des konkreten Posts und der nächsten Freigabe. Die Differenz in Stopwatch-Ticks geteilt durch `Frequency` misst Freigabe bis zur Übergabe an die Ansicht. Die Phasendauer enthält zusätzlich Navigation, Beobachtung der Bildzuweisung und Dispatcher-Durchläufe der Fixture. Im regulären Pfad signalisiert das eingesetzte Bitmap die Fertigstellung über eine Property-Änderung. Der Visual Tree wird erneut durchsucht, wenn ein Kartenaufbau den beobachteten Rahmen ersetzt. UI-Pings signalisieren den Start und das Nachlaufen direkt. Pufferkopie und Auswertung folgen nach dem Messfenster. Beide Zeitmaße getrennt berichten. Die Laufzeitdaten beschreiben die kontrollierte lokale Fixture und die UI-Übergabe unter Xvfb.

## Eingrenzung für einen Kandidaten

- **Rating.** Der Galerie-Controller prüft eine profilgebundene Inhaltsgeneration vor jedem Ziel. Der Snapshot lädt Regeln und Katalog bei Galerieöffnung beziehungsweise nach Invalidierung. Erst prüfen, ob im stabilen Fall trotzdem Reads auftreten und welchen Anteil `media.rating.store.set` und Dispatcher-Wartezeit haben. Gleichzeitige produktinterne Änderung von Inhaltsgrenze beziehungsweise korrigiertem Provider-Rating muss vor dem nächsten Ziel sichtbar werden. Erteilte Store-Freigaben bleiben an die aktive Lease gebunden. Bei einem Eingriff am Schreibpfad mit `profile-switch` zusätzlich eine markierte Aktion im alten Profil anhalten, das Profil wechseln und die beobachteten Rating-Store-Zustände in beiden Profilen prüfen. Beim Wiederöffnen je Profil die Inhaltsgrenze neu ermitteln. Die gezielten STAMP-Fälle in `MediaStampScopeTests` einschließlich des vollständig vorbelegten eingefrorenen Scopes müssen weiter gelten.
- **Vorschauen.** Raster und eingebettete Galerie nutzen bereits den gemeinsamen Decode-Slot außerhalb des Dispatchers. Vorschauänderungen allein lösen im aktuellen Renderpfad keinen Karten-Neubau aus. Wenn Decode oder Wartezeit dominieren, die Skalierung der langen Kante bei hohen Bildern im Raster und in der eingebetteten Galerie separat untersuchen. Bildqualität und Fit am vorgesehenen Anzeigeziel vergleichen. Den Slot, Abbruch, frische Inhaltsfreigabe und das Verwerfen bei geändertem Ziel mit einem kontrolliert laufenden Decode prüfen. Einen Eingriff am Kartenaufbau anhand tatsächlich gemessener Neubauten entscheiden.
