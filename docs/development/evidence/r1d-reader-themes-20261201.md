# R1d · UI-Abnahme für Readerfarben, OLED und Sepia

Die App-Themen stehen unter **Einstellungen → Oberfläche → Farbschema**.
Die fünf klassischen Schemata stehen unter **Lesen & Medien → Darstellung → Farbschema des Readers**.
Für die Abnahme denselben Fensteraufbau und dieselben Offline-Daten in beiden App-Themen verwenden.
Die Smokes laufen seriell im privaten, stummen Xvfb mit isoliertem Profil.

## Gemeinsame Verifikation

| Smoke-ID | Zustände | Geplante Bilddateien |
| --- | --- | --- |
| `theme-palettes` | Im Einstellungseditor OLED plus Yotsuba, danach Sepia plus Tomorrow speichern. Die Reader-Palette im Workspace und in Downloads die Arbeitsfläche prüfen. Im Farbdialog **Im Fenster ausprobieren** an- und ausschalten, zwischen Hell und Dunkel wechseln, dann **Abbrechen → Änderungen verwerfen**. App-Variante und gespeicherte Akzente prüfen. Nach dem Schließen beide gespeicherten Einstellungen aus dem isolierten Profil laden. | `smoke-r1d-{oled,sepia}-downloads.png`, `smoke-r1d-{oled,sepia}-dialog{,-trial,-cancel}.png` |
| `theme-palettes` | Auswahl und Tastaturfokus auf der Beitragskarte, verdeckten Spoiler samt Rahmen und 80-%-Balken der Antwortkarte prüfen. Zusätzliche Aufnahmen für aufgedeckten Spoiler mit echter Textauswahl, Warnkante am unselektierten Beitrag mit leerem Herz, gefülltes Herz mit Hover sowie separat gerenderte Zitatvorschau. | `smoke-r1d-{oled,sepia}-reader-{app,classic}-{selection,favorite-off,favorite-hover,quote-popup}.png` |
| `theme-palettes` | OLED ↔ Sepia bei offenem Reader. Die klassische Karte behält ihre Palette, im App-Farbschema folgen Karte und Textauswahl dem App-Thema. Dieselbe Auswahl und Leseposition bleiben sichtbar. | `smoke-r1d-{oled,sepia}-reader-{classic,app}-live.png` |
| `reader-ideas`, `reader-post-star` | Spoiler mit Enter aufdecken, Renderzustände und Screenreader-Name prüfen. Favoritenherz auf dem Beitrag mit echtem Zeiger und Tastatur auslösen und persistierten Favoriten prüfen. | `smoke-reader-i13-formatting-{hidden,shown}.png` |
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
2. Einen Offline-Thread öffnen. Im Reader **App-Farbschema** und alle fünf klassischen Schemata im selben Thread wählen. Eröffnungspost, unselektierte und ausgewählte Antwort, Hover und Tab-Fokus, Warnkante, beide Herzzustände, interne Zitate und externe Links, Spoilerrahmen und Antwortbalken sowie Zitatvorschau ansehen. Im eingebetteten und im vergrößerten Reader bestätigen, dass Position, Auswahl und Leseschrift beim Speichern erhalten bleiben. Downloads, Galerie, Medienleiste und Link-Bestätigung sollen weiterhin das App-Farbschema zeigen.
3. Nach der Neustartprüfung unten **System** und **App-Farbschema** wählen. Sowohl Hell als auch Dunkel über die Systemwahl auslösen und einen zuvor gespeicherten eigenen Akzent sowie die Leseschrift prüfen.
4. Für den manuellen Vergleich `artifacts/r1d/manual/{oled,sepia}-{downloads,plugins,booru,reader}.png` verwenden. Eine sichtbare native Zitatvorschau als `artifacts/r1d/manual/{oled,sepia}-reader-quote-popup.png` erfassen.

Maßstab sind **4,5:1** für Text auf der sichtbaren Fläche und **3:1** für Fokus, Auswahlrand, Warnkante, Spoilerrahmen und Herz.
Den 80-%-Antwortbalken mit dem Hintergrund verrechnen, der direkt unter ihm liegt.
Bei Galerie-Overlays den halbtransparenten Hintergrund über dem Bild berücksichtigen.
Die wiederverwendeten Tests für Hell/Dunkel und die bisherigen Lesefunktionen stehen in
`ThemePaletteTests`, `ThemeTokenMapTests`, `ThemeCustomizationTests`,
`HeaderThemeMenuTests`, `ReaderPostSurfaceTests` und `ReaderReplyCardStateRegressionTests`.
Die neuen Farbpaare prüft `ThemePresetContrastTests`, die portable Speicherung prüft
`SettingsTransferTests.ColorPreferencesSurviveCloneSettingsCopyAndPortableJson`.
Für die Nachprüfung gezielt `ReaderSpoilerOutlineTests`, `PaletteContrastTests`,
`ThemeTrialSessionTests` und `ThemeConfiguratorTests` einbeziehen.

Die Aufnahmen und Laufzeitnachweise stehen für dieses Paket noch aus.

## Prozessneustart mit Sepia und Tomorrow

`theme-palettes` öffnet und schließt sein eigenes Testprofil. Der After-Close-Check lädt mit neu erworbener Profilsperre die gespeicherte Konfiguration, danach entfernt der Smoke das Profil. Als Farbvergleich dienen `smoke-r1d-sepia-downloads.png` und `smoke-r1d-sepia-reader-classic.png`. Für die Neustartabnahme die reguläre App zweimal starten.

1. Im privaten, stummen Xvfb mit isolierter Sitzung arbeiten. Ein separates, beschreibbares Testprofil mit einem bereits erfassten Offline-Thread (Eröffnungspost und Antwort) vorbereiten. Im folgenden Aufruf `r1d_app` und `r1d_profile` auf die absoluten Pfade der vorhandenen MeowChan-Programmdatei und dieses Testprofils setzen. In einem Terminal der privaten Sitzung aus dem Worker-Worktree starten.

   ```sh
   mkdir -p artifacts/r1d/manual
   r1d_start() {
       env -u MEOWCHAN_PROFILE -u OCHAN_PROFILE MEOWCHAN_DISABLE_UPDATE_CHECK=1 \
           "$r1d_app" --profile "$r1d_profile" &
       r1d_pid=$!
       ps -p "$r1d_pid" -o pid=,lstart= >> artifacts/r1d/manual/sepia-restart-processes.txt
       r1d_exit=0
       wait "$r1d_pid" || r1d_exit=$?
       printf 'PID %s exit %s\n' "$r1d_pid" "$r1d_exit" | tee -a artifacts/r1d/manual/sepia-restart-processes.txt
       return "$r1d_exit"
   }
   r1d_start
   ```

2. Unter **Einstellungen → Oberfläche → Farbschema** **Sepia** und unter **Lesen & Medien → Darstellung → Farbschema des Readers** **Tomorrow** wählen. **Speichern** klicken und die Übernahme abwarten. Unter **Archiv** den erfassten Thread per Doppelklick öffnen. Eine helle Sepia-Fläche und eine unselektierte dunkle Beitragskarte gemeinsam als `sepia-reader-before-restart.png` aufnehmen.
3. Im App-Menü **Beenden** wählen und auf Exitcode `0` im Terminal warten. Im selben Terminal `r1d_start` erneut aufrufen. Das Protokoll muss einen zweiten Prozessstart nach dem Ende des ersten Prozesses zeigen. Nach der Profilwiederherstellung die beiden Einstellungen ablesen, ohne erneut zu speichern. Die sichtbaren Auswahlen als `sepia-theme-restart.png` und `tomorrow-reader-setting-restart.png` erfassen.
4. Denselben Thread erneut über **Archiv** öffnen und mit gleichem Fensterausschnitt als `sepia-reader-restart.png` aufnehmen. Den Zeiger bei beiden Aufnahmen außerhalb der Beitragsfläche halten. Auf freien Flächen den Sepia-Arbeitsbereich (`#EBD8AE`) und die Tomorrow-Beitragsfläche (`#1D1F21` im Reader-Hintergrund, `#282A2E` auf der unselektierten Antwort) mit dem Bild vor dem Beenden vergleichen. Die vier PNGs zusammen mit `sepia-restart-processes.txt` unter `artifacts/r1d/manual/` ablegen.

## Übertrag auf R1bc

Basis ist der native R1bc-Stand `9f840c65d`.

| Ursprung | Semantischer Diff |
| --- | --- |
| `ec987be10` | OLED, Sepia, fünf Reader-Paletten, Einstellungsübernahme und lokale Ressourcen für Beitragsfläche und Zitatvorschau übernommen. Interne Zitate verwenden den normalen Linkfarbton. Lesestatusabhängige Ressourcen, Zustände, Ansagen und Smoke-Erwartungen entfallen. Die bereits vorhandene Markierung zwischen Beiträgen behält App-Akzent und App-Hintergrund. |
| `5fb252ec3` | Live-Vorschau mit Wiederherstellung, Spoiler-, Herz- und Kontrastprüfungen übernommen. Der Farb-Smoke öffnet eine gewöhnliche Offline-Fixture und prüft beim Umschalten Auswahl, Beitragsvisual und Scrolloffset. Einstiegs-, Verlaufs- und Ankeränderungen samt zugehöriger Tests entfallen. |
| `5c9cb178f` | Unveränderter Patch für den Ressourcen-Geltungsbereich im Smoke sowie die sichtbaren Farben des Probedialogs. |

Der Produktionsdiff lässt Thread-Laden, Reader-Einstieg, Resume, explizite
Sprungziele, Navigationshistorie und Berechnung der vorhandenen Markierung
auf dem R1bc-Stand. Die Paletten werden ausschließlich über Ressourcen und
CSS-ähnliche Avalonia-Stile aufgetragen. R1e und `909c44415` gehören nicht
zur Abstammung dieses Pakets.
