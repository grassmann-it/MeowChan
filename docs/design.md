# Medien-Seitenpanels

Gilt ab MeowChan 1.1.2 für Galerie, Tagging-Galerie, Reader und Media-Detailpanel. Grundlage sind Toms Entscheidungen vom 23. November 2026 und der gleichentags erstellte UX-Audit.

- Der 32-DIP-Kopf hat links die Tabs, danach die gemeinsame Positions-Pill und rechts den Schließen-Knopf. Die Abstände betragen 8 DIP. Die Pill verwendet „No. n / m“, bei weiterer Auflösung mit „+“. Tagging zeigt die Position in der gesamten Queue. Tooltip und zugänglicher Name verwenden die Langform.
- Die Detailabschnitte folgen in der Reihenfolge Bewertung, Tags, Infos und Aktionen. Zwischen sichtbaren Abschnitten steht je eine Haarlinie. Aktionen sind 32 DIP hoch, links beschriftet und füllen die Inhaltsbreite.
- Das Bewertungsraster legt Entfernen rechts neben die Sterne, Favorit unter den ersten Stern und den Bewertungswert unter Entfernen. Das Popover verwendet dieselben Achsen mit größeren Sternen. Reader und Media arbeiten mit der Bewertung und den Tags des angezeigten Mediums.
- Das Faktenraster trennt Labels und Werte typografisch. Die Labelspalte bleibt bei höchstens 120 DIP und 40 Prozent der Rasterbreite. Unter 260 DIP Inhaltsbreite stehen Label und Wert untereinander. Dateinamen kürzen mittig. Tooltip sowie „Kopieren“ geben den vollständigen Namen aus.
- Der Schließen-Knopf verwendet in allen Panels dieselbe quadratische Darstellung und bleibt auch im Reader ohne Hover sichtbar. Die Tastaturbefehle richten sich nach dem jeweiligen Host.
- Booru hat ein eigenes laufendes Paket. Hashes und rohe Anbieterwerte bleiben in der Galerie in den explizit geöffneten Mediendetails.

## Wiederholbare Design-Stories

Die kleinen Komponenten-Stories laufen im vorhandenen Desktop-Testharness. Einstieg aus dem Repository-Wurzelverzeichnis mit dem vorgesehenen .NET-SDK:

```sh
dotnet test tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj \
  --filter 'FullyQualifiedName~DesignStoryTests|FullyQualifiedName~ActionToolBarRenderedStretchTests|FullyQualifiedName~DesignLintTests'
```

| Story | Produktionsbausteine | Prüfbarer Zustand |
| --- | --- | --- |
| Dialogaktionen | `DialogFooter` | Bei 420 DIP steht der Status über den umgebrochenen Aktionen. Bei 760 DIP passt er daneben. Die Primäraktion bleibt die letzte Aktion. Tatsächliche Bounds belegen Abstand und Platz. |
| Destruktive Bestätigung | `DialogPrompt`, `DialogEscape` | Beim Öffnen hat „Cancel“ den Fokus. Eine über die Headless-Eingabe gesendete Escape-Taste beendet das Modal ohne Bestätigung und gibt das Besitzerfenster frei. |
| Filter-Overlay | `OverlayReveal`, `WorkspaceStyles.axaml` | Bei reduzierter Bewegung wird der sichtbare Inhalt sofort mit voller Deckkraft angeordnet und ist fokussierbar. Der Stil weist keine Transition zu. |
| Archivaktionen | `ActionToolBar` und die installierte Ursa-Vorlage | Die vorhandenen Geometrietests prüfen gekoppelte Aktionen, Überlauf, Abstände und stabile Bounds beim Wechsel zwischen schmalen und breiten Ansichten. |

Die neuen Stories verwenden `BooruReviewTestPlatform` mit Headless-Avalonia, Skia, HarfBuzz, Semi, Ursa und den Workspace-Ressourcen. Für die reduzierte Bewegung setzen sie die produktive Klasse `motion-off` am Fenster. Die Quellregeln und ihre Baseline bleiben im bestehenden DesignLint. Dessen statische Prüfung ergänzt die tatsächliche Headless-Anordnung.

Für die visuelle Nachprobe im privaten Linux-Display nach Freigabe des seriellen Slots die bestehenden Szenen `dialog-frame` und `action-dynamic` einer passenden Release-Smoke-Assembly verwenden:

```sh
python3 scripts/run-desktop-smoke.py \
  --assembly tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/design-stories-native --review-artifacts \
  --registry --only dialog-frame --only action-dynamic --require-passed
```

Bei der Sichtprüfung den sichtbaren Fokus, die Gruppierung im schmalen und breiten Fenster und gegebenenfalls den Bewegungsverlauf als eigene Beobachtungen festhalten. Headless-Fokus und Geometrie sind getrennte Belege von betriebssystemseitiger Eingabe, Animation und Screenreader.
