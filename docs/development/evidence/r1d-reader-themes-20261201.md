# R1d · UI-Abnahme für Readerfarben, OLED und Sepia

Die App-Themen stehen unter **Einstellungen → Erscheinungsbild → Farbschema**.
Die fünf klassischen Schemata stehen unter **Lesen & Medien → Darstellung → Farbschema des Readers**.
Für die Abnahme denselben Fensteraufbau und dieselben Offline-Daten in beiden App-Themen verwenden.
Die Smokes laufen seriell im privaten, stummen Xvfb mit isoliertem Profil.

## Gemeinsame Verifikation

| Smoke-ID | Zustände | Geplante Bilddateien |
| --- | --- | --- |
| `theme-palettes` | Im Einstellungseditor OLED plus Yotsuba, danach Sepia plus Tomorrow speichern. In Downloads die echte Arbeitsfläche messen. Im Farbdialog die Hinweise messen, **Im Fenster ausprobieren** wählen und beim Schließen zum App-Thema zurückkehren. | `smoke-r1d-oled-downloads.png`, `smoke-r1d-sepia-downloads.png`, `smoke-r1d-oled-dialog.png`, `smoke-r1d-sepia-dialog.png` |
| `theme-palettes` | Dieselbe ausgewählte Beitragskarte erst im App- und dann im klassischen Schema zeigen. Tastaturfokus, Autor, klare Links, interne Zitate, Greentext, Code, aufgedeckten Spoiler, Textauswahl und Hintergrund der Zitatvorschau prüfen. Nach dem Schließen beide gespeicherten Werte aus dem isolierten Profil laden. | `smoke-r1d-oled-reader-app.png`, `smoke-r1d-oled-reader-classic.png`, `smoke-r1d-sepia-reader-app.png`, `smoke-r1d-sepia-reader-classic.png` |
| `hover-contrast` | Mit `MEOWCHAN_PALETTE_EVIDENCE=1` Footer-Auswahl und Hover, Arbeitsansicht, Spalten- und Werkzeugmenüs, Einstellungen und Schalter als gerenderte Pixel messen. | `smoke-hover-oled-*.png`, `smoke-hover-sepia-*.png` |
| `plugin-page-captures` | Mit `MEOWCHAN_PALETTE_EVIDENCE=1` Quellenübersicht, fokussierte Quellenzeile, verdichtete Pluginliste und Plugin-Details in Deutsch und Englisch abnehmen. Bei 860 DIP den Einspaltenzustand mit Zurück prüfen. Beschriftung der ausgewählten Zeile und Statuschip auf ihrem jeweiligen Hintergrund messen. | `smoke-sources-page-1440-de-{oled,sepia}-list-only.png`, `smoke-sources-page-900-source-de-{oled,sepia}.png`, `smoke-sources-page-860-list-de-{oled,sepia}.png` |
| `booru-workbench` | Mit `MEOWCHAN_PALETTE_EVIDENCE=1` Warteschlange, offline, 429 mit Retry, verweigerten Zugriff und Fehler prüfen. Meldungstext auf der gerenderten Fläche messen. | `booru-{queued,state-offline,state-429,state-restricted,state-error}-{oled,sepia}.png` |
| `gallery-theme` | Mit `MEOWCHAN_PALETTE_EVIDENCE=1` laufend umschalten und Bild, Zoom und Kontext behalten. Kontext, Werkzeugleiste, Status und geöffnete Beitragsauswahl messen. | `smoke-gallery-live-theme-return-{oled,sepia}.png`, `smoke-gallery-context-selector-{oled,sepia}-open.png` |

Die PNGs schreibt der Smoke-Runner in sein Ausgabeverzeichnis (`AppContext.BaseDirectory`).
Für Booru lässt sich das Ziel mit `MEOWCHAN_BOORU_SHOTS` setzen.
Mit `MEOWCHAN_REVIEW_ARTIFACTS` schreibt der Runner für die normalen Fensteraufnahmen zusätzlich
`<Ausgabe>/<Sequenz>-<Bildname>/screenshot.png` und den Kontrollbaum.
Native Popups liegen außerhalb der Fensteraufnahme.

## Gezielte Sichtprüfung im integrierten Stand

1. Ein privates, gespeichertes Testprofil mit einem kurzen Thread und Medien verwenden. In Downloads eine Zeile auswählen, eine zweite überfahren und per Tastatur fokussieren. Den Bereich in OLED und Sepia bei derselben Auflösung erfassen. Den ausgewählten, überfahrenen und fokussierten Zustand anhand von Füllung, Rand und Text unterscheiden. Diesen Durchgang bei erhöhter Benutzer- oder Anzeige-Skalierung wiederholen.
2. Im Reader **App-Farbschema** und alle fünf klassischen Schemata im selben Thread wählen. Eröffnungspost, unselektierte und ausgewählte Antwort, Hover und Tab-Fokus, Autor, interne Zitate, externen Link, Warnkante eines markierten Posts sowie Zitatvorschau ansehen. Im eingebetteten und im vergrößerten Reader bestätigen, dass Position, Auswahl und Leseschrift beim Speichern erhalten bleiben. Downloads, Galerie, Medienleiste und Link-Bestätigung sollen weiterhin das App-Farbschema zeigen.
3. Sepia und Tomorrow speichern und den Prozess regulär beenden. Im selben isolierten Profil neu starten und das gespeicherte Farbschema im Einstellungseditor, die Sepia-Hülle und das Tomorrow-Postschema am wieder geöffneten Thread prüfen. Danach **System** und **App-Farbschema** wählen. Sowohl Hell als auch Dunkel über die Systemwahl auslösen und einen zuvor gespeicherten eigenen Akzent sowie die Leseschrift prüfen.
4. Für den manuellen Vergleich `artifacts/r1d/manual/{oled,sepia}-{downloads,plugins,booru,reader}.png` verwenden. Eine sichtbare native Zitatvorschau als `artifacts/r1d/manual/{oled,sepia}-reader-quote-popup.png` und den Neustart als `artifacts/r1d/manual/sepia-reader-restart.png` erfassen.

Maßstab sind **4,5:1** für Text auf der tatsächlich sichtbaren Fläche und **3:1** für den sichtbaren Fokus- oder Auswahlrand.
Bei Galerie-Overlays den halbtransparenten Hintergrund über dem Bild berücksichtigen.
Die wiederverwendeten Tests für Hell/Dunkel und die bisherigen Lesefunktionen stehen in
`ThemePaletteTests`, `ThemeTokenMapTests`, `ThemeCustomizationTests`,
`HeaderThemeMenuTests`, `ReaderPostSurfaceTests` und `ReaderReplyCardStateRegressionTests`.
Die neuen Farbpaare prüft `ThemePresetContrastTests`, die portable Speicherung prüft
`SettingsTransferTests.ColorPreferencesSurviveCloneSettingsCopyAndPortableJson`.

Die Aufnahmen und Laufzeitnachweise stehen für dieses Paket noch aus.
