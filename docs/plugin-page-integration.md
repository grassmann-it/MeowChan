# Integration der Pluginseite nach INT-3

Vergleichsbasis ist `15ddc8465117e211ec4b3d55a43b87b720c0ddcb` (`origin/1.2.0` beim Paketstart). Vergleich und Abnahme verwenden getrennte, frische Testprofile, den gleichen Offline-Datenbestand, dieselbe Skalierung und dieselbe Fenstergröße. GUI-Läufe erfolgen seriell im privaten, stummen Xvfb. Vor einem Build `uptime` und `command -v dotnet` prüfen und den Build über den vereinbarten PATH-Shim im jeweiligen Integrations-Worktree starten.

## Gezielte Abnahme

`tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj` mit folgendem VSTest-Filter ausführen. Bei bereits gebautem Projekt im Integrationslauf `--no-build --no-restore` verwenden.

```text
FullyQualifiedName~SourcesPluginsMergeTests|FullyQualifiedName~PluginManagementTests|FullyQualifiedName~WorkViewRulesSourcesPluginsTests|FullyQualifiedName~BundledLanguagePackCompletenessTests|FullyQualifiedName~SourcesPluginsDesktopContractTests|FullyQualifiedName~SourcesItemEnterTests|FullyQualifiedName~SourcesPluginsInsetContractTests|FullyQualifiedName~PageGridStyleTests
```

Das GUI-Projekt ist `tests/MeowChan.DesktopSmoke/MeowChan.DesktopSmoke.csproj`. Dem Runner die bereits gebaute DLL desselben Integrationsstands geben. Jeder Registry-Eintrag erhält ein eigenes Testprofil. Die übrigen Szenarien bleiben außerhalb dieses Aufrufs.

```sh
python3 scripts/with-private-null-audio.py --report artifacts/plugin-page-integration-audio.json -- \
  python3 scripts/run-desktop-smoke.py \
  --assembly tests/MeowChan.DesktopSmoke/bin/Debug/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/plugin-page-integration --timeout 300 \
  --registry --require-passed \
  --only plugin-page-scale --only sources-page --only plugin-page-captures \
  --only plugin-draft-footer --only plugin-reselection \
  --only source-integrity-gui --only startup-plugin-repair \
  --only plugin-shortcut-target --only source-family-confirmation \
  --only plugin-discard-snapshot
```

`plugin-page-scale` prüft die realisierten Container beider Listen bei je 21 und 500 Einträgen, den sichtbaren Leerlauf, Suche, Rückkehr zur selben Zeile in der schmalen Ansicht, Sprachwechsel ohne Inventarscan, Profilwechsel, Invalidierung, Refresh und einen Revisionskonflikt nach dem ersten geschriebenen Sammelziel. `plugin-draft-footer` deckt die zwölf Sprachen, einen ungültigen Rohwert, Fehlerfokus, Speichern und Verwerfen ab. `plugin-reselection`, `startup-plugin-repair` und `source-integrity-gui` decken die bestehenden zustimmungsgebundenen Wege ab.

`plugin-shortcut-target` prüft den Shell-Shortcut nach nativem Pfeiltastenwechsel, mit Detailfokus sowie auf Gruppenkopf und gefilterten Treffern. `source-family-confirmation` prüft Abbruch und beide bestätigten Schaltrichtungen für dieselbe Familie ohne eigene Site-Schalter. `plugin-discard-snapshot` prüft einen inzwischen gespeicherten Wert bei gleicher Kandidaten-ID, beide Listenprojektionen sowie den Erhalt des Drafts bei Abbruch, Auswahlwechsel und älterer Revision.

## Gezielte Folgeabnahme ab `0dbf99b85`

Für den Desktop-Test im bereits gebauten Integrationsstand dieses Projekt und diesen Filter verwenden.

```sh
dotnet test tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj --no-build --no-restore \
  --filter 'FullyQualifiedName=MeowChan.DesktopTests.SettingsUniformLayoutTests.EveryRowIsTheUniformRowWithLabelCellAndAFixedControlColumn|FullyQualifiedName~DesktopFeatureFlagsTests'
```

Im privaten, stummen Xvfb den obigen Registry-Runner seriell mit `--only source-family-confirmation --only plugin-catalog-watch` und einem frischen Ausgabeordner starten.

- `source-family-confirmation` nutzt eine aktive Familie mit X und Y sowie einem vorgemerkten Build mit X. Unter „Alle Plugins“ nur die Familie markieren und „Deaktivieren“ klicken. Der Dialog nennt ein Plugin sowie X und Y jeweils einmal mit Name und ID. Abbrechen und Escape lassen Markierung, Aktivierung und gespeicherte Profildatei unverändert. Bestätigen schreibt genau einmal über den Plugin-Schalter mit der beim Öffnen erfassten Profilrevision.
- `plugin-catalog-watch` öffnet „Alle Plugins“ vor Anlage des Pluginverzeichnisses. Die erste Anlage mit vier Dateien verursacht einen Inventarlesevorgang. Eine weitere Datei, das Wegverschieben und die Neuanlage aktualisieren die offene Seite. Nach dem Profilwechsel werden Ereignisse im aktuellen Verzeichnis verarbeitet. Änderungen im alten Profil und nach Dispose lassen den Inventarzähler unverändert.

`startup-plugin-repair` viermal mit `--only startup-plugin-repair`, je einem frischen Ausgabeordner und diesen Prozessvariablen ausführen. In jeder Zelle prüft der Smoke beide Plugin-Schaltflächen, die aktiven Settings-Kontrollen unter Speicherlimits und die beiden lokalisierten Suchtreffer.

| Marketplace | Local Tagger | `MEOWCHAN_ENABLE_MARKETPLACE` und `MEOWCHAN_REPAIR_UX_EXPECT_MARKETPLACE` | `MEOWCHAN_ENABLE_LOCAL_TAGGER` und `MEOWCHAN_REPAIR_UX_EXPECT_LOCAL_TAGGER` |
|---|---|---|---|
| aus | aus | 0 | 0 |
| an | aus | 1 | 0 |
| aus | an | 0 | 1 |
| an | an | 1 | 1 |

## Messung und Vergleich

- Für beide Größen bei 1440 × 920 DIP und Skalierung 1 jeweils Quellen und Alle Plugins messen. Die Skalierungsfixture behält bei 21 und 500 Einträgen dieselben beiden bekannten Plugins. Zusätzliche Plugin- bzw. Site-Zeilen stammen aus der lokalen Fixture. Für den Vorher-Vergleich dieselben Eingaben und Messpunkte im Basisstand verwenden. Der Basisstand hat keine Registry-ID `plugin-page-scale`. Dort den Messadapter an die vorhandene `SelectionList` und ihren ScrollViewer hängen. Die Listenanzahl schließt Gruppenköpfe aus, die Zahl der realisierten Container schließt sie ein.
- Kaltes Öffnen vom Aufruf von `ActivateAsync` bis zur ersten Animationsframe-Rückmeldung nach Abschluss messen. Warm erneut öffnen, während derselbe Seiten- und Katalogstand im Speicher liegt. Für Alle Plugins zusätzlich den ersten Wechsel aus Quellen bis zum nächsten Frame erfassen. Werte `PLUGIN_PAGE_OPEN` und `PLUGIN_PAGE_SCALE` aus dem Szenariolog sichern. Für vergleichbare Latenzen je drei frische Prozesse pro Stand verwenden und den Median der Öffnungszeiten berichten. Die Frame-Rückmeldung ist ein Anwendungszeitpunkt.
- Die Liste über 30 gleichmäßige Scrollschritte bei 21 Einträgen und über 100 Schritte bei 500 Einträgen von oben nach unten bewegen, je einen Schritt vor der nächsten Animationsframe-Rückmeldung. Anzahl realisierter Container, Viewporthöhe und Scrollausdehnung in DIP sowie p50, p95 und Maximum der Frameintervalle erfassen. Im Basisstand zusätzlich die Zahl der dauerhaft angelegten `SelectionListItem`-Karten notieren. Der neue Smoke setzt die Obergrenze auf `ceil(Viewporthöhe / 40) + 10` Container.
- Nach Erstladung je Ansicht und Größe 30 Sekunden ohne Eingabe warten. Im Smoke `PLUGIN_PAGE_IDLE` und den Inventarzähler vor und nach dem Fenster prüfen. Sollwert nach der Änderung ist 0 zusätzliche Vollscans. Für den Basisstand den Inventaraufruf am selben Testdienst zählen. Optional im Projekt-Performance-Trace `ui.plugins.catalog.read`, `ui.plugins.profile.read` und `ui.plugins.inventory.scan` zeitlich abgleichen. `Aktualisieren` und eine Katalogänderung danach jeweils getrennt auslösen und im Log markieren.

## Bildbelege

Die Bilddateien für den Vergleich stehen noch aus. `plugin-page-captures` erzeugt nach der Integration die Standard-Quellenliste unter `smoke-sources-page-<Breite>-<Sprache>-<Theme>-list-only.png` sowie ausgewählte Details und Rückwege. Die Matrix umfasst 1440 × 920, 900 × 760 und 860 × 760 DIP, Hell und Dunkel sowie Deutsch und Englisch. Im Basisstand dieselben zwölf Zellen unmittelbar nach Öffnen von Quellen erfassen. Dieselbe Fensterfläche bei Skalierung 1 exportieren. Für Detailvergleiche dieselbe Quelle wählen und zum oberen Rand des Details scrollen.

Für den schmalen Booru-Kontosprung sind zusätzlich bei 860 × 760 DIP je Sprache und Theme folgende Aufnahmen offen.

1. In der Quellenliste `Boorus` aufklappen, die Zeile Danbooru mit den Pfeiltasten fokussieren und die sichtbare Fokusanzeige aufnehmen. Danbooru ist optional und darf im Filter „Konto nötig“ nicht erscheinen.
2. Mit Enter das Detail öffnen, `Konto verwalten` per Tab fokussieren und aufnehmen. Eine installierte, aktive Danbooru-Fixture mit einem verwaltbaren Scope verwenden. Keine Zugangsdaten eingeben.
3. Mit der Tastatur nach `settings.booru-accounts` springen und die vorgewählte Danbooru-Quelle im Feld `BooruAccountSource` aufnehmen. Im alten Stand denselben Scope direkt in der Kontoverwaltung auswählen und aufnehmen.
4. Zu Quellen zurückkehren, das Detail öffnen und Esc drücken. Dieselbe Zeile mit sichtbarem Fokus aufnehmen. Zusätzlich eine inaktive Kontoquelle ohne Scope prüfen und den Aktivierungshinweis aufnehmen, sofern sie im Testprofil vorhanden ist.
