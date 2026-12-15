# Wo gehört welche Aktion hin? Aktions-Audit für MeowChan 1.2.0

**Entscheidung für r16:** Bei einem ausgewählten lokalen Medium stehen die Arbeitsaktion und **In den Papierkorb** direkt an der Auswahl. Bei mehreren Medien steht der Umfang daneben. Damit lässt sich Toms Fall aus `tom-143-media-marked.png` ohne Rechtsklick lösen. Im Archiv haben die alte permanente Thread-Löschung und die Aufräum-Vorschau Vorrang vor kosmetischen Änderungen. Auf den übrigen Seiten bringt die Trennung von Seitenverwaltung, Treffermenge und aktuellem Objekt am meisten Platz.

**Stand und Aussagekraft.** Geprüft wurde der Arbeitsstand von `z120-int-r16`, Ausgangs-HEAD `6a5dafc35`, einschließlich der bei der Prüfung vorhandenen uncommitteten Änderungen. Grundlage sind XAML, dynamisch aufgebautes UI, WorkView-Regeln, Befehlsrouting und die bereitgestellten Bilder. Die Breiten unten sind Ziel- und Abnahmeszenarien in logischen Pixeln bei 100 %. R14-Bilder belegen die damalige Darstellung. Aussagen über r16 stammen aus dem Code. Die Häufigkeit ist eine Priorisierung nach Arbeitsablauf, keine gemessene Nutzung. Es gab keinen neuen App-Lauf.

**Bildabgleich.** Tom 138/139 zeigen die früheren Reader-Such-/Tagzeilen. Heute existieren Suchoptionen, Verlauf, Tag-Arten und Rückgängig. Tom 140 zeigt den Export mit eigenem Ziel und Abschluss im Footer. Tom 141–143 zeigen die konkurrierenden Medienleisten, rechts markiert versus ausgewählt. Weitere verglichene Beispiele: `bottomdock/n800/01-downloads`, `w1280/07-reader`, `x1920/02-archive-thread`, `live/narrow-gal-ru-dark/03-gallery-tags-800`, `matrix/.../booru-search-layout-de-760`, `matrix/runs/plugins/.../0004` und `0005`, `targeted/tagging-mode` (Galerie im Tagging-Modus), `live/full-ru-light/06-performance`, `live/set-de-light/01-settings` und Erststart im Speicherfehlerzustand. Der Tagging-Seitenkopf wurde separat im Code geprüft. [Bildordner](/home/tomka/agy-runs/meowchan-worktrees-120/screens-r14/shots) · [Toms Originale](/home/tomka/agy-runs/meowchan-worktrees-120/screens-r14/input)

## Gemeinsame Regeln

1. **Ein Arbeitsziel pro Zustand.** Ohne Auswahl führt die Eingabe, der Inhalt oder ein leerer Zustand. Nach Auswahl darf eine Objektaktion führen. Beim Bearbeiten ist Speichern der Abschluss. Ein reiner Beobachtungsbildschirm darf ganz ohne Akzentbutton auskommen. Nebenaktionen können direkt sichtbar und neutral bleiben.
2. **Vier stabile Orte.** Titel und kontextbezogener Rückweg links, Seitenverwaltung rechts im UIX-11-Kopf. Suche und Filter links über den Ergebnissen, Ansicht und Sortierung am rechten Rand derselben Fläche. Objektaktionen beim Objekt oder in der Auswahlzeile. Der globale Fuß bleibt für Navigation, Arbeitsansicht und Status. Dialogfüße tragen Abbrechen/Schließen und Abschluss, ein Fortschrittsabbruch bleibt bei der laufenden Aktion. Hilfe behält den eigenen Kopf-Slot.
3. **Ziel vor Verb klären.** „Auswahl exportieren“, „Alle Treffer exportieren“, „Thread exportieren“ bleiben unterscheidbar, auch nach einem Filterwechsel. Bei 0 Auswahl verschwindet die Auswahlzeile, bei 1/2/vielen gelten die jeweils zulässigen Aktionen. Zähler und Aufheben rechts bleiben stabil. Bei Rechtsklick auf ein Mitglied gilt die angezeigte Auswahl für Sammelbefehle, außerhalb davon das neu fokussierte Objekt. Ein geöffnetes Menü neu binden oder schließen, wenn Ziel, Tab, Rechte oder Quelle wechseln.
4. **Eine Befehlsidentität für alle Wege.** Toolbar, Hauptmenü, Kontextmenü, Taste und VoiceOver verwenden denselben Handler, dieselbe Verfügbarkeit und das effektive Kürzel. Verschiedene Ziele dürfen denselben vertrauten Ort haben, müssen sich aber im Namen unterscheiden. Der sichtbare Fokus kehrt zum Auslöser bzw. zum nächsten gültigen Objekt zurück. Eine wichtige Aktion hat einen sichtbaren oder per Tab erreichbaren Menüweg. Hover ist eine Zusatzabkürzung.
5. **Ein Menü je Wirkungsbereich.** Seitenmenü, Treffermenü und Auswahlmenü erhalten entsprechende zugängliche Namen. Ein anwendungsweiter Menüknopf und ein „Mehr“ pro sichtbarer Untergruppe sind kein Selbstzweck. Spezialoptionen am auslösenden Feld mit fachlichem Namen kennzeichnen. Ein weiterer Klick auf den Auslöser oder Esc schließt die oberste Fläche. Kein zweites Popup über einem Überlauf-Popup für dieselbe Auswahl. Umfang, Fehler und aktiver Filter bleiben nach dem Schließen lesbar.
6. **Persönliche Leisten haben Vorrang bei der Platzierung.** R15 kennt Default/Leiste/Menü, Pin, Reihenfolge und Text/Icons. Pin bedeutet „weicht zuletzt“. Erst Arbeitsansicht und zulässige Aktionen bestimmen, dann Nutzerwahl anwenden, dann nach realer Breite überlaufen lassen. Menü bleibt erreichbar, auch wenn alles abgewählt ist. Ausgeblendete oder derzeit gesperrte Datenquellen lassen sich über Pin oder Taste nicht freischalten. Die acht vorhandenen Schlüssel bleiben lesbar: `WorkspaceListActions`, `ArchiveHeaderActions`, `ArchiveResultActions`, `ReaderToolbar`, `ReaderMediaTools`, `ReaderMediaActions`, `MediaToolbar`, `GalleryToolbar`. Seiten ohne bisherigen Schlüssel nur für tatsächlich konfigurierbare Werkzeugleisten anschließen. Formularabschlüsse und der Rückweg sind feste Bedienelemente.
7. **Nach verfügbarem Platz messen.** UIX-11 hat bereits Titel, Actions, Aside und Help, eine konfigurierbare Titelreserve und InlineOverflow. 800: Beschriftungen kürzen, Low-Priority ins Menü, bei Bedarf zwei kurze Gruppen untereinander. 1280: eine beschriftete Kerngruppe auch bei offenem Inspector prüfen. 1920: Platz für Inhalt, Labels und Vergleich verwenden. Die Zahl der Standardaktionen wächst dadurch nicht. Größenänderung hin und zurück ergibt dieselbe Anordnung. Eine 330-DIP-Liste in einem 1920er Fenster erhält das schmale Layout.
8. **macOS.** Den Seitenkopf unter der Fensterdekoration halten, den linken Platz für die Ampel respektieren. Nativer Menüeintrag und In-App-Aktion folgen demselben Command. Primary steht dort für ⌘, auf Windows/Linux für Strg. Sekundärklick und Ctrl-Klick öffnen genau ein Menü. ⌘-/Umschalt-Auswahl, Tab/VoiceOver, lange Menünamen und Rückfokus prüfen. Esc zuerst für das offene Menü, dann den lokalen Modus, zuletzt den Rückweg verwenden. ⌘⌫ nur im belegten Objektkontext auswerten. Textbearbeitung, Tagging-Undo, Medien-Fokus und natives Fenstervollbild jeweils separat prüfen.

| Aufgabe | Einheitlicher Ort, Name und Icon |
|---|---|
| Suche, Filter, Ansicht | Suchfeld links mit `search`; „Filter“ daneben mit Aktivzähler. „Spalten auswählen…“ bei der Tabellenansicht mit `columns`. Tagliste und Medienpanel getrennt benennen, auch bei reinen Icons. |
| Öffnen und lesen | Lokales Medium „In der Galerie öffnen“ (`gallery.open`, `image`), Thread „Posts lesen“ (`thread.read`, `eye`). Doppelklick und Enter richten sich nach dem fokussierten Objekttyp. „Im Browser öffnen“ trägt den externen Pfeil. |
| Favoriten und Tags | Herz am Objekt. „Threadfavorit“ und Medienfavorit haben verschiedene Ziele. „Thread-Tags…“ (`thread.tags`, `tag`), „Tags bearbeiten…“ (`media.tags.edit`, `edit-2`) und „Gemeinsam taggen…“ (`tagging.tag-together`, `tag`) bleiben unterscheidbar. |
| Überlauf und Aufheben | `more-horizontal` mit Namen wie „Aktionen für 3 ausgewählte Medien“. `x` am Auswahlzähler heißt „Auswahl aufheben“. Der Schließen-Knopf einer Fläche benennt die betreffende Fläche. |
| Papierkorb und andere Entfernungen | „In den Papierkorb“ (`trash-2`) am lokalen Medium, mit Undo und neutralem Gewicht. „Beobachtung beenden“ (`watch.remove`, `eye-off`) am Watch. „Aus der Warteschlange entfernen“ (`tagging.remove`, `x`) am Queue-Eintrag. „Verlauf leeren“ bei den Verlaufsdaten. Jede Aktion benennt ihr Objekt. |

## Zieltabelle je Seite

Die Skizzen lesen sich von oben nach unten. `*` markiert die einzige betonte Aktion im gezeigten Zustand, `[...]` ein benanntes Menü. Die Kürzel sind Beispiele für die Standardbelegung im jeweiligen Kontext. Nutzerbelegung und Plattformdarstellung kommen aus `EffectiveShortcutBindings`. Jede Paket-ID bezeichnet einen **vorgeschlagenen** Fix-Commit.

### 1 · Downloads

**Ist.** Der Einstieg ist die URL-Zeile mit Hinzufügen, Aufnahmeergebnis und Intake-Menü. Darunter liegen Threads, Boards und optional Booru-Beobachtungen, lokale Suche mit Statusfiltern, Listen-URLs kopieren, Spalten und Details. Der Inspector bietet Lesen, Galerie, Prüfung, Fehlmedien, Ordner, Browser, Export, Kopieren und Beenden, dazu Posts/Medien-Dock und dessen Optionen. Weitere Aktionen liegen im Zeilenmenü. Die Shell trägt Pause, Transfers, Leseverlauf und Footer-Navigation. Das Intake-Menü mischt Linkimport, Zwischenablage-Verhalten, Speicher und Prüfintervall.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Viel Platz für Listen-URLs und Spalten, während Lesen/Reparieren eine Auswahl und oft den Inspector braucht. Doppelte Kopierwege und breitflächiges Beenden im Inspector. **Hoch · A-DL** | URL + Hinzufügen, Bereich, Suche, Details. Beim lesbaren Thread „Posts lesen“, bei einem reparierbaren Fehler dessen konkreter nächster Schritt. Gruppenzähler bei Mehrfachaktionen. | Eingabeoptionen für Einfügen/Linkliste/Einmalarchivierung. Speicher/Prüfintervall in Seitenverwaltung. Treffer-URLs inkl. Anzahl ins Listenmenü. Spalten nur in Tabellenansicht. Letztes Aufnahmeergebnis bei der Eingabe. | Zeilenmenü: Prüfen, Fehlmedien laden, Galerie, Quelle/Ordner, Link kopieren, Beobachtung beenden. Im Thread Enter lesen, Primary+F lokale Suche. Board und Watcher erhalten ihre spezifischen Befehle. |

```text
[URL oder Board .........................] [*Hinzufügen] [Eingabe v]
[Threads | Boards | Beobachtungen] [Suche/Filter]     [Details] [...]
Liste                 | Thread: [Posts lesen] [Galerie] [Thread ...]
                      | Posts / Medien                       Status
```

**800 / 1280 / 1920.** Bei 800 Inspector auf Abruf, Suchfeld nach Öffnen in eigener Zeile. Bei 1280 Mini-Reader im Inspector und ein direkter Thread-Befehl. Bei 1920 mehr Platz für Post/Dateinamen. Das Kopieren der Treffer übernimmt weiterhin den tatsächlich gefilterten Tab.

### 2 · Archiv

**Ist.** Der UIX-11-Kopf enthält gespeicherten Postlink öffnen, Transfer-Vorschau, Transfer-Export, Aufräumen und Aktualisieren. In der Ergebnis-Spalte stehen Suche/Scope, Filter mit Sortierung, angewandte Chips, Liste/Tabelle, Galerie aller Treffer, Öffnen in Medien, Favoriten, gespeicherte Suchen, Gruppen, Export und ggf. Spalten. Pagination am Listenende. Thread-Menü und Mehrfachauswahl besitzen eigene Befehle. Das Reader-Pane ist eine separate Arbeitsfläche im selben XAML.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Zwei dauerhaft sichtbare Layoutsegmente beanspruchen die schmale Ergebnis-Spalte. Administrative Transfers stehen oben, „Alle Treffer“ und aktueller Thread liegen optisch nah. **Hoch · A-AR** | Suche, Filterzahl, Ansichtswähler, Trefferzahl. „Posts lesen“ am ausgewählten Thread, eigener Zähler bei Mehrfachwahl. | Seitenmenü: Postlink, Import/Vorschau, Transfer, Aktualisieren, Aufräum-Vorschau. Treffermenü: Alle Treffer in Galerie/Medien, alle Treffer exportieren, Suche speichern. Gruppen/Lesezeichen/Favoriten im Abschnitt „Gespeichert“. Datenfilter im vorhandenen Overlay. | Threadmenü: lesen, Galerie dieses Threads, Favorit, Tags, Quelle, Watch, Export dieses Threads. Primary+F suchen, Enter lesen, Tab bis zum Treffermenü. |
| `archive.delete-permanently` erreicht eine echte Dateilöschung über Menü und Taste. Aufräumen hat einen eigenen Löschpfad. **Kritisch · A-DEL** | „In den Papierkorb“ nur bei vollständig unterstütztem Ziel. | Aufräumen darf Kandidaten und Umfang weiter zeigen. Eine bestätigte Dateientfernung muss reversibel sein. | Alte Shift+Entf- und macOS-⌘⇧⌫-Route inkl. eigener Bindings sperren. Thread-Metadaten nur mit dokumentierter Wiederherstellbarkeit des ganzen Threads einbeziehen. |

```text
Archiv                                                   [Archiv ...]
[Scope | Suche ....] [Filter 2]           [Ansicht v] [Treffer ...]
[n Treffer]           | Threadtitel [Posts lesen] [Thread ...]
[< Seite n >]         | Reader / Medien
```

**800 / 1280 / 1920.** Bei 800 Liste → Thread mit Rückweg. Bei 1280 Split, Listenlayout zu einem Wähler zusammenziehen. Bei 1920 mit Reader/Medienpanel weiterhin die Restbreite der Ergebnis-Spalte messen. Beim Schließen der Filter zurück zum Filterknopf.

### 3 · Reader

**Ist.** Im gemeinsamen Reader für Archiv-Split und große Ansicht gibt es Rückwege nach Ursprung, Favorit, Lesen/Galerie, Finden, Tags, Export, Thread-Menü, Thread-Übersicht, Kalender, Schnelleinstellungen, Verlauf, Vollbild und Panel-Schalter. Posts/Medien/Verweise haben eigene Navigation. Im Medien-Tab liegen Bewertung, Sortierung, Versionsumfang, Layout, Vorschau und Auswahlaktionen. Posts und Anhänge haben Objektmenüs. Am Fuß stehen Thread-/Post-Navigation bzw. Auswahlaktionen. Suche und Tags sind schließbare Werkzeuge. Übersicht und Kalender besitzen inzwischen Commands.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Thread-Menü, Übersicht, Kalendertag, Export und Leseoptionen konkurrieren mit dem Lesen. In der Medienauswahl gibt es u. a. Taggen, Queue, Galerie, Export, Stempel und Ähnlichkeit. **Hoch · A-RD** | Rückweg mit Ursprungsname, Titel, „Im Thread suchen“, Galerie wenn verfügbar, Thread-Menü und aktive Panels. Beim Lesen bleibt der Text im Fokus. Im Medien-Tab Objektaktionen wie in der Bibliothek. | „Thread“ bündelt Übersicht, Zu Tag springen, Thread-Tags, Favorit, Export. „Leseansicht“ bündelt Darstellungsoptionen. Finden zeigt Eingabe, Vor/Zurück, Trefferstand, Schließen; Optionen/Verlauf darin. Tag-Verwaltung im Tag-Werkzeug. | Post: Link/Nummer kopieren, Lesezeichen, Antworten/Verweise. Anhang: Galerie, Medientags, Quelle und bei unterstützt lokalem Medium Papierkorb. Primary+F Finden, Primary+T Thread-Tags, Esc schließt erst das Werkzeug. |

```text
[< Zu Downloads] Threadtitel  [Suchen] [Galerie] [Thread v] [Panels]
[Suchtext ...................] [<] 2/8 [>] [Optionen] [x]
Posts | Medien | Verweise              unten: [< Post >] [< Thread >]
```

**800 / 1280 / 1920.** Bei 800 bleiben Rückweg und Suche direkt. Seltenes ins Thread-Menü; Panel auf Abruf. Bei 1280 beschriftete Kernaktionen. Bei 1920 dürfen aktive Medienliste, Lesespalte und Panel koexistieren. Fundstelle und Leseposition über Werkzeugwechsel, Detach und Rückkehr erhalten.

### 4 · Galerie

**Ist.** Bildfläche mit Rückweg, Favorit/Bewertung, Navigation und Position. Dock mit Filmstreifen, Ansehen/Taggen, Kontextpanel, Layout, Diashow und Galerie-Menü. Dort liegen u. a. Zoom, Drehung, Doppelseite, Bewertungen, Originalexport und Vollbild. Beim Video kommt der Transport mit Zeitachse und Videooptionen hinzu, im Queue-Durchgang die Entscheidungsleiste (zurück, überspringen, Favorit, Stempel, erledigt). Das Medienmenü kennt die Löschvormerkung für ein Ziel. Das Videooptionsmenü verwendet bereits `sliders`.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Bei schmalem Dock konkurrieren Bildnavigation, Modus, Layout und medienabhängige Werkzeuge. Der aktuelle Vormerkungsweg beantwortet Toms Löschfrage nicht. **Hoch · A-GA + r16-trash** | Ansehen: Rückweg, Vor/Zurück, Position, Kontext/Modus nach Platz, Papierkorb am zulässigen aktuellen Medium bei sichtbaren Werkzeugen. Taggen: „Erledigt und weiter“ führt, Überspringen und Rückgängig daneben. Video: Play/Pause, Zeit und Ton beim Transport. | Galerie-Menü gruppiert Ansicht, Diashow und Datei. Geschwindigkeit, Tonspur, Loop und Einzelbild unter „Videooptionen“. Post/Tags im Kontextpanel. Bei Auto-Hide bleibt das Dock per Tastatur erreichbar. | Am Bild Favorit, Bewertung, Tags, Original exportieren, Herkunft und Papierkorb. Links/Rechts navigieren; Entf bzw. ⌘⌫ zum Papierkorb, einfacher Rückschritt behält im Tagging-Durchgang seine Undo-Funktion. |

```text
[< Zum Ursprung]                 Bild                        [Favorit]
Video: [Play] [--------------- Zeit ---------------] [Ton] [Optionen]
[<] 5/28 [>]  [Ansehen/Taggen] [Post/Tags] [Papierkorb] [Galerie ...]
```

**800 / 1280 / 1920.** Bei 800 kompakte Dockgruppen, Tag-/Post-Panel temporär und per Esc schließbar. Bei 1280 Navigation und Videotransport unterscheidbar halten. Bei 1920 Filmstreifen/Panel auf Nutzerwunsch erweitern. Öffnen aus Downloads/Archiv/Medien und Rückkehr zum selben Objekt prüfen.

### 5 · Medienbibliothek – Abgleich mit dem beschlossenen Medien-Plan

**Ist im geprüften Stand.** `BuildToolbar` legt Sortierung in Spalte 3 und weitere Werkzeuge in Spalte 4. `MediaPage.ManagedImages` setzt noch `primary`, `FitSelectionLine` priorisiert über die passende Breite, `MediaPage.Sorting` beschriftet noch `ByThread` und `Captured`. Vorhanden sind außerdem Filter/Chips, Layout, Tag-/Medienpanel, Kachelmenü, Auswahlexport und Stapelaktionen, Dock und Ergebnisstatus. Q3-Vormerkung und eingeschränktes Parken einer vorhandenen Datei sind verschiedene Pfade. Das separate Umsetzungspaket ist benannt. Sein Ergebnis ist an diesem Stand nicht nachweisbar.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Tom 142 zeigt Sortierung vor weiteren Werkzeugen. Tom 143 zeigt den Markiert-Filter ohne direkte Löschaktion. Entf ist im Medienraster derzeit Queue-Entfernen. **Hoch · A-ME, Übergabe an r16-media-toolbar-impl und r16-trash** | Suche/Filter links, Panel-Schalter, Layout, Kriterium und Richtung rechts. 1 gewählt: Galerie + Papierkorb. Mehrere: zur Tagging-Warteschlange + Papierkorb. Bei Platz höchstens eine dritte Arbeitsaktion: Tags bzw. Auswahl als Galerie. | Seitenmenü: Sammlungen, Alben, Aktualisieren, verwaltete Bilder, alle Treffer und Papierkorb öffnen. Auswahlmenü: Export, Kontaktbogen, Album, Auswahlwerkzeuge, Stempel, Ähnlichkeit bei 1/Vergleich bei 2. Ergebnisstatistik beim Trefferumfang. | Kachelmenü: dieselben Objektbefehle, Bewertung, Favorit, Fundstellen und Papierkorb. Enter Galerie, Entf/⌘⌫ Papierkorb. Queue-Entfernen bleibt explizit benannt erreichbar. |

```text
Medien                                                  [Medien ...]
[Scope | Suche ......] [Filter]    [Tags][Panel] [Layout] [Erfasst][v]
[*Galerie] [Papierkorb] [ggf. Tags] [Auswahl ...]       [1 gewählt|x]
```

**800 / 1280 / 1920.** Bei 800 sind Arbeitsaktion und Papierkorb direkt, falls nötig mit Icon und in zwei Gruppen. Bei 1280 die verbleibende Rasterbreite mit Panel messen. Bei 1920 maximal drei direkte Auswahlaktionen. Bei 0 Auswahl die Ergebniszeile auf gleicher Höhe halten. Der verpflichtende Papierkorb belegt einen der drei Plätze aus dem Medien-Plan. Die frühere Filterempfehlung „Nur markierte“ wird durch die Papierkorb-Ansicht abgelöst. Altprofile für beide Sortierwerte und benutzerdefinierte Toolbars prüfen. [Medien-Plan](/home/tomka/Desktop/oChan/.architecture-sparring/media-toolbar-astra-2026-12-06.md)

### 6 · Tagging

**Ist.** Der Header kombiniert Start/Fortschritt, Hinzufügen/Hilfe, Stempel, Gruppe, Zustandsfilter, Verwaltungsmenü und Listen-/Raster-/Paneldarstellung. Die Auswahlzeile hat Taggen bzw. Gemeinsam taggen, Erledigt, ggf. Ähnlichkeit/Vorschläge, Mehr, Zähler und Aufheben. Kontextmenüs enthalten außerdem Fortsetzen ab hier, Status, Reihenfolge, Gruppen, Dateipfad und Queue-Entfernen. Inline-Bestätigung für Leeren, Vorschaupanel und eigene Leerzustände für offene, abgeschlossene oder gefilterte Queue.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Kopfaktionen für den Durchgang und Einzelaktionen treten gleichzeitig auf. Stempeldefinition, Vorschläge und Ähnlichkeit nehmen Platz bei der Kernentscheidung. **Mittel · A-TA** | Ohne Auswahl Start/Fortsetzen im gewählten Umfang + Fortschritt, Gruppe und Filter. Bei Auswahl Taggen/Gemeinsam taggen als Hauptaktion, „Als erledigt markieren“ neutral. Bei leerer Queue führt Medien hinzufügen. | Queue-Menü: Gruppe verwalten, Erledigte entfernen, Queue leeren. Stempel konfigurieren im eigenen Ausklapper; belegten Stempel als Auswahlaktion anheftbar machen. Ansicht/Spalten am Listenrand. | Zeile/Kachel: hier fortsetzen, Status, Gruppe/Reihenfolge, Vorschläge, Ähnlichkeit, Datei und Queue-Entfernen. D im Listenfokus markiert erledigt. Entf/⌘⌫ im Queue-Kontext entfernt den Eintrag. |

```text
Tagging [Fortsetzen] 12/40              [Gruppe][Filter][Ansicht][...]
[*Gemeinsam taggen] [Erledigt] [Auswahl ...]             [3 gewählt|x]
Queue / Raster                                      | Vorschau
```

Bei 800 Start/Fortschritt zusammenhalten, Filtergruppe darunter. Bei 1280 beide Filter mit Namen zeigen. Bei 1920 Vorschau vergrößern. Auswahl bleibt über Liste/Raster erhalten, „Entfernen“ lässt die Datei im Archiv.

### 7 · Booru

**Ist.** Such-Tabs, optional Quellenwähler, Eingabemodus/Tags, Suchen, alternative Suche in neuem Tab, Rating, Suche beobachten, Sammeldownload, Abbrechen und Browserlink. `BooruSearchOverflow` trägt bereits Schieberegler. `BooruMore` ist der Seitenüberlauf. Liste/Kachel, Galerie/Seitenpanel, Markierung je Tab, Seitenwechsel, Watcher mit Prüfung/Pause/Neustart/Entfernen sowie Konto-/Inhaltsdialoge bilden weitere Oberflächen. Trefferaktionen hängen von Zustand und erlaubter Quelle ab, Attribution hat ein eigenes Link-/Kopierziel.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Eine Suche, ein Treffer, eine Seite und „alle Treffer laden“ liegen nah beieinander. Markierung ist bei der Kachel erkennbar, sagt wenig über den nächsten Sammelbefehl. **Hoch · A-BO** | Quelle falls Wahl nötig, Suchtext, Suchen/Abbrechen, aktive Rating-/Inhaltsgrenze. Je Treffer zustandsabhängig Laden, Abbrechen, Wiederholen oder In Medien zeigen. Auswahlumfang sichtbar beim darauf wirkenden Werkzeug. | „Suchoptionen“ für Rating/Modus, neuer Tab, Suchverlauf. „Trefferaktionen“ für Suche beobachten, diese Seite/alle Treffer laden mit Anzahl soweit bekannt. Abbruch beim laufenden Vorgang. Seitenverwaltung für Konto und Inhalte. | Karte: Galerie/Quelle öffnen, Attribution/Link kopieren, im lokalen Bestand zeigen, Ähnlichkeit nur bei zulässigem gespeicherten Ziel. Watchermenü für Prüfung, Pause, Entfernen. Enter/Shift+Enter im Suchfeld folgen dem konfigurierten Tab-Verhalten. |

```text
[Tab A][Tab B][+]                                 [Booru ...]
[Quelle v] [Tags ................] [*Suchen] [Suchoptionen]
[Treffer / Auswahl n] [Trefferaktionen v]           [< Seite >]
```

**800 / 1280 / 1920.** Bei 800 Quelle/Modus bei Bedarf über dem Suchfeld. Bei 1280 aktive Einschränkung kurz bei der Suche. Bei 1920 mehr Treffer/Attribution, seltene Stapelaktionen weiter im Menü. Beim Tabwechsel Ziel binden oder Menü schließen. Remote-Treffer erhalten keine lokale Papierkorbaktion. Bei lokal gespeicherten Treffern führt der Weg über „In Medien zeigen“ und die dortige Berechtigungsprüfung.

### 8 · Plugins einschließlich Quellen

**Ist.** Der UIX-11-Kopf enthält Hinzufügen, Reparaturen prüfen, Aktualisieren, Plugin-Ordner, bedingt Marktplatz/lokalen Tagger, Mehr und Hilfe. Die Suche ist inzwischen eine SearchBox. Kategorie Quellen/Filter/Alle und Listenfilter bestimmen den Bestand. Der Auswahlmodus bietet Treffer auswählen, Aktivieren und Deaktivieren. Details zeigen Zustand, Kandidat, SDK-Freigabe, Wiederholung, Watches sowie Einstellungen, Information, Rechte, Entwicklerwerkzeuge und Editor. Der Detailfuß enthält Verwerfen/Speichern. Die Quellenansicht ergänzt Konto, Website, Regeln, Downloads, Diagnose, Watches und Pluginaktionen.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| „Plugin hinzufügen“ bleibt betont, während ein Entwurf, eine ausstehende Berechtigung oder Reparatur Aufmerksamkeit braucht. Aktionen für Inventar und gewähltes Plugin liegen nahe beieinander. **Hoch · A-PL** | Im Inventar Suche/Kategorie und Hinzufügen. In Details Status, Ein-/Ausschalten und bei Handlungsbedarf genau die passende Prüfung. Im Entwurf Speichern im Detailfuß, Hinzufügen neutral. Bei Bulk Auswahlzahl und gültige Zustandswechsel. | Seitenverwaltung: aktualisieren, Ordner, Marktplatz, lokale Werkzeuge. Rechte und Prüfung mit Begründung sichtbar, Technisches/Build/Probe/Rollback im Entwicklerabschnitt. Quellen-Konto beim Quellennamen. | Zeilen-/Objektmenü: Details, Zustand, verknüpfte Watches, ID kopieren. Änderungen mit erweiterten Rechten durch dieselbe Review führen. Primary+F für die Liste; Kontextmenü per Tastatur, Esc zurück zur Liste nach Behandlung des Entwurfs. |

```text
Plugins                             [*Plugin hinzufügen] [Seite ...] [?]
[Quellen/Filter/Alle] [Suchen ......] [Zustand] [Auswählen]
Liste | Quelle/Plugin: [Aktiviert] [ggf. Prüfung öffnen] [Objekt ...]
      | Entwurf                                      [Verwerfen] [Speichern]
```

**800 / 1280 / 1920.** Bei 800 Liste → Detail mit Zurück, höchstens eine Zustandsaktion und ein Objektmenü. Bei 1280 Split, bei 1920 längere Namen und Rechtebeschreibung. Auch bei breitem Fenster keine Reihe aus Hinzufügen, Reparatur und Speichern mit gleicher Betonung.

### 9 · Einstellungen

**Ist.** Kategorie-Navigation, Suche und Seitenmenü mit Export gespeicherter Werte, Import in Entwurf und Alles zurücksetzen. Abschnitts-/Gruppen-Resets, zahlreiche Unterdialoge und Theme-/Profilaktionen, Ausklapper für erweiterte Werte. Zeilenmenü bietet Standardwert und Einstellungs-ID kopieren. Unten sitzen Status/Validierung, laufende Pfadprüfung abbrechen, Entwurf verwerfen und Speichern. Kontextbezogene Reader-Rückkehr und separates Einstellungsfenster nutzen denselben Editor.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Mehrere Reset-Ebenen, Theme-Transfers und Abschnittsaktionen ziehen den Blick vom geänderten Feld weg. „Export“ kann gespeicherte Werte meinen, obwohl ein Entwurf sichtbar ist. **Mittel · A-SE** | Suche, Kategorie, Feldwert/Fehler; bei Änderung Verwerfen und Speichern fest unten. Bei Fehler „Zum Feld“; bei laufender Prüfung Abbruch bei deren Status. | Gespeicherte Einstellungen exportieren / in Entwurf importieren / alles zurücksetzen im Seitenmenü belassen. Themenverwaltung am Thema. Gruppenreset im Abschnittsmenü mit Gruppenname. | Feld: „Auf Standardwert zurücksetzen“, ID kopieren, gleichen Weg an der fokussierten Zeile anbieten. Primary+F durchsucht Einstellungen. Enter in Suche aktiviert den Treffer. Enter im Suchfeld darf nach dem Fokussprung keinen Feldbutton auslösen. |

```text
Einstellungen [Kategorie v] [Einstellungen durchsuchen ....] [Seite ...]
Abschnitt [Abschnitt v]         Feld [Wert] [ggf. Fehler / Zum Feld]
Entwurf geändert                                    [Verwerfen] [*Speichern]
```

**800 / 1280 / 1920.** Bei 800 Kategorien kompakt, editierbare Werte und Fehler untereinander, Fuß erreichbar. Bei 1280 Kategorie neben Formular; bei 1920 lesbare Formularbreite und Platz für Erklärungen. Öffnen aus Reader, Seitenwechsel, ungültigen Wert und Sprachwechsel mit offenem Entwurf prüfen.

### 10 · Status / Leistung einschließlich Statistik und Diagnose

**Ist.** Passiver Status im PageHeader, drei Segmente. Statistik hat Zurücksetzen mit Bestätigung und Zeilenmenü für Zeile/Quelle/Tabelle kopieren. Diagnose hat Filter, Übersicht/Plattform/Sitzungsmeldungen, Wiederholen für Ziel/Auswahl/Gefilterte, Details kopieren, Beobachtung und Logordner. Leistung zeigt Aufzeichnungsstatus, Graphen und Worker, TSV-Export als Primäraktion und Verlauf leeren daneben. `OnClearHistoryClick` ruft unmittelbar `ClearHistory()` und `hub.Clear()` auf.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Ein Klick neben Export leert die Leistungshistorie. Statistik bestätigt ihre Rücksetzung. Die drei Diagnose-Retry-Umfänge können verwechselt werden. **Hoch · A-ST** | Statistik: Zahlen. Diagnose: Filter, ausgewähltes Problem und ein passendes „Erneut versuchen“. Leistung: Aufzeichnungsstatus und TSV exportieren bei exportierbaren Messdaten (auch Teilminuten). Messwerte dürfen die Ansicht führen. | Leistung: „Leistungsverlauf leeren…“ im Segmentmenü mit Umfang und Bestätigung. Statistik-Reset ebenfalls im lokalen Menü. Diagnose: gefilterte Ziele wiederholen mit Anzahl, Logs und Plattformdetails. Meldungen lokal leeren. | Diagnosezeile: Ziel öffnen, kopieren, gezielt wiederholen. Statistikzeile: Zeile/Quelle kopieren, Tabelle separat. Primary+C am jeweiligen Fokus, Primary+F in Diagnose. Graphen brauchen kein Objektmenü. |

```text
Status  Aufzeichnung läuft                    [Statistik | Diagnose | Leistung]
Leistung:  erfasster Zeitraum                  [TSV exportieren] [Leistung ...]
CPU / Speicher / I/O / Worker                                  Exportstatus
```

**800 / 1280 / 1920.** Bei 800 Karten stapeln und die Segmentauswahl vollständig erreichbar halten. Bei 1280 zwei Spalten wie in den Referenzbildern; bei 1920 mehr Diagrammfläche. Reflow oder neue Messpunkte dürfen den Fokus beim geöffneten Menü nicht verschieben.

### 11 · Erststart

**Ist.** Eigener Dialog mit Downloadziel, Durchsuchen und Prüfen/Prüfung abbrechen, Bandbreite/Parallelität, optionalen Chan-/Booru-Quellen, Alle auswählen, Quellenauswahl überspringen, Inhalts-Einstellungen, technischen Details und einer weiteren Aktion zum Ordnerfeld im Leerzustand. Die feste Fußzeile enthält Status, Später und Übernehmen. Enter in einem Eingabefeld kann übernehmen. Esc bricht zuerst eine Prüfung ab. Bei erfolgreichem Schreiben und nachgelagertem Fehler wird die Übernahme ausgeblendet.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Der Ordner hat mehrere Einstiege; „Quellen überspringen“ und „Später“ betreffen verschiedene Entscheidungen. Beim ersten Start ist das schwer erkennbar. **Mittel · A-FR** | Pfad + Durchsuchen, Prüfen beim Pfad, effektives Limit und Feldfehler. Quellenentscheidung und Inhaltsgrenze direkt bei den Quellen. Ein Abschluss „Übernehmen“ mit „Beim nächsten Start erneut fragen“ daneben. | Normierter Pfad, Prüfverfahren und technische Grenzen in „Details“. „Alle Quellen auswählen“ lokal bei den Checkboxen, „Quellenauswahl überspringen“ mit erkennbarem Rückweg. Der leere Pfad erhält genau einen fokussierbaren Einstieg zum Ausfüllen. | Keine Objekt-/Auswahlleiste. Native Textbearbeitung am Pfad. Enter aus gültiger Eingabe übernimmt einmal, Esc zuerst Prüfung abbrechen, im Leerlauf vertagen. Während des Schreibens kein zweiter Commit. |

```text
Downloads einrichten
[Downloadziel ......................] [Durchsuchen] [Prüfen]
[Bandbreite] [Parallelität]   Quellen [Auswahl ...]     [Details v]
Status / Fehler                   [Beim nächsten Start fragen] [*Übernehmen]
```

**800 / 1280 / 1920.** Dialog an der verfügbaren Arbeitsfläche messen. Bei 800 darf der Inhalt scrollen, der Fuß bleibt erreichbar. Bei 1280 Eingaben paaren, bei 1920 behält der Dialog seine Lesebreite. Auf macOS zusätzlich Ordnerpicker abbrechen, Fokus wiederherstellen und Schließen während einer Prüfung prüfen.

### Ergänzung · Regeln als eigene Footer-Seite

**Ist.** Der Shell-Footer führt außerdem zu Regeln. Übersicht und Zeilenmenü, Erstellen/Vorlagen, Wizard mit Geltungsbereich → Einstellungen → Prüfung, Elternregel/Herkunft öffnen, Plugin-/Vorlagen-Ausklapper und Entwurfsfuß sind eigene Aktionsbereiche.

| Befund → Schwere → Fix | Sichtbar | Überlauf und Ausklapper | Kontext und Taste |
|---|---|---|---|
| Erstellen, Vorlage, Weiter und Speichern können bei wechselndem Zustand als konkurrierende Einstiege erscheinen. **Mittel · A-RU** | Übersicht „Regel erstellen“, im Wizard genau der aktuelle Schritt mit Weiter bzw. Speichern. Feldfehler beim Feld, „Zum Feld“ von der Prüfung. | Vorlagen bei Erstellen, gespeicherte Geltungsbereiche und Elternregel beim Scope, technische Pluginwerte im Abschnitt. | Zeile: bearbeiten/fortsetzen, aktivieren, Elternregel, Zusammenfassung kopieren und Regel entfernen. Entwurfsverwerfen betrifft die Bearbeitung. Tab/Enter am fokussierten Schritt, Kontextmenü über die Tastatur. |

```text
Regeln [*Regel erstellen] [...]   /   Entwurf [Bereich > Werte > Prüfung]
Felder / Herkunft                       [Zurück] [Verwerfen] [*Weiter]
```

Die Skizze zeigt zwei Ansichten. Bei 800 Schrittnamen kompakt, bei 1280 Herkunft neben dem Feld, bei 1920 die zusätzliche Breite für die Regelzusammenfassung nutzen.

## Papierkorb als eigener Zustand

| Ausgangspunkt | Wirkung und Abnahme |
|---|---|
| Bibliothek und Galerie | **In den Papierkorb** direkt und im Kontextmenü. Bei Mehrfachwahl vor Ausführung zulässige, eindeutige Ziele und tatsächliche Anzahl bestimmen. Bei gesperrtem oder gemeinsam referenziertem Original eine zutreffende Begründung anzeigen. Kein stiller Ersatz durch endgültiges Löschen. Undo-Hinweis nennt Umfang und bietet Wiederherstellen. |
| Archiv, Reader, Downloads, Tagging, Booru | Bei Thread-Medien „Im Papierkorb“ anzeigen und nach Wiederherstellung normal öffnen. Löschung eines ganzen Threads setzt eine reversible Repräsentation des Threads samt Metadaten voraus. Bis dahin den permanenten Befehl und die irreversible Ausführung der Aufräum-Vorschau an allen Eingängen sperren. Watch beenden, Queue-Eintrag entfernen und Remote-Treffer ausblenden behalten ihren eigenen Umfang. Keine Alias-Belegung eines alten permanenten Commands auf unterschiedliche Ziele. |
| Papierkorb-Ansicht | Ein sichtbarer Eingang „Papierkorb“ in Medien führt zu Liste/Raster mit Herkunft, Größe und Löschdatum. Bei Auswahl **Wiederherstellen** direkt, „Endgültig löschen…“ bei der Auswahl, „Papierkorb leeren…“ bei der gesamten Ansicht. Zweiter Schritt mit Anzahl und Größe, Abbrechen als sicherer Rückweg. Doppelklick, Enter beim Öffnen, Key-Repeat und eine inzwischen geänderte Auswahl dürfen keine Bestätigung auslösen. |
| Bestehende Bestände | `ManagedMediaDialog` besitzt bereits einen Papierkorb-Tab mit Restore/Purge/PurgeAll und verweist auf `LegacyTrashWindow`. `TrashExistingMediaAsync` prüft bereits Eigentum/Referenzen. In der gemeinsamen Ansicht diese vorhandenen Dienste verwenden. Bestehende Vormerkungen migrieren; erneuter Start erzeugt keine doppelten Einträge. Inhaltsgrenzen gelten für Vorschau, Herkunftspfade und Wiederherstellung. |
| Aufbewahrung | Default, Minimum, Maximum und Warnschwelle für Alter bzw. GiB kommen aus r16-trash und werden in den Einstellungen erklärt. Die dort vereinbarte automatische Bereinigung ist eine Aufbewahrungsregel. Nur die Papierkorb-Ansicht bietet manuelle endgültige Löschbefehle. |

```text
Medien > Papierkorb                                  [Papierkorb leeren ...]
Datei             Herkunft                  Größe             Gelöscht am
[*Wiederherstellen] [Endgültig löschen ...]                    [n gewählt|x]
```

## Fix-Commits und Dateibesitz

**Reihenfolge.** Bestehende Medien- und Papierkorbaufträge zuerst zusammenführen. Sie berühren voraussichtlich dieselbe Auswahlzeile, Menükomposition und Sprachdateien: Medien-Toolbar zuerst, Papierkorb danach auf diesem Stand. A-ME nimmt das gemeinsame Ergebnis ab. A-DEL schließt anschließend die Archiv-Altrouten. Die übrigen Seitenpakete dürfen mit **disjunkten Pfaden** parallel laufen, sobald die Basis mit den gemeinsamen Befehlen feststeht. Schnittstellenänderungen gehen an den genannten Eigentümer. Sammeldateien wie `ArchivePage.axaml` sind selbst bei verschiedenen XAML-Abschnitten nur einer Person zugeteilt.

Die Pfade sind relativ zum Worktree, die Klammernotation benennt explizite Dateien mit gemeinsamer Endung. Die ID ist zugleich der Commit-Präfix. „sol/mid/light“ ist die vorgeschlagene Worker-Klasse. Die Akzeptanz ist ein Auftrag an die Integration und beschreibt noch ausstehende Laufzeitprüfungen.

| ID · Modell · Fix-Commit | Exklusiver Schreibbereich | Konkrete Akzeptanz |
|---|---|---|
| **r16-media-toolbar-impl · mid als Aufwandseinstufung · Medienleisten gemäß Plan anordnen** (bereits an Sonnet vergeben) | Vor r16-trash: `Desktop/Views/Media/MediaPage.{ManagedImages,Toolbar,ToolbarAlignment,ToolbarLabels,Sorting,Selection,SelectionFit,WorkView,MatchContext,Layout}.cs`, `Desktop/Views/Media/MediaToolbarLayout.cs`, `Desktop/WorkViews/WorkViewPolicy.Media.cs`. Bestehenden Detailplan und dessen Abdeckung verwenden. | Sortierung am Rasterrand, klare Auswahlpriorität, Trefferumfang separat; individuelle Belegung und alte Sortierwerte erhalten. Übergibt freie direkte Position für Papierkorb an r16-trash. |
| **A-ME · light · Medien gegen Plan abnehmen** | Nach den beiden vorhandenen Paketen ausschließlich `tests/MeowChan.DesktopTests/MediaPageSelectionLayoutTests.cs` und `MediaSortToolbarContractTests.cs` im selben Ordner, soweit Abdeckung fehlt. Bei bereits passender Abdeckung reiner Abgleich. Medien-UI bleibt bei den vorhandenen Paketen. | 0/1/2/viele → 0, „Erfasst“ in beiden Altrichtungen, Richtung ganz rechts, Papierkorb direkt, höchstens 3 direkte Objektaktionen. Gepinnte Sammlungen bei 800, Auswahl- vs. Trefferexport und Wiederherstellen prüfen. |
| **r16-trash · sol · reversibles Löschen integrieren** (bestehender Auftrag) | Vor der Seitenwelle: `Desktop/Shell/MainWindow.{ExistingMediaTrash,LegacyTrash}.cs`, `Desktop/DesktopSessionHost.LegacyTrash.cs`, `Desktop/LegacyTrashSelection.cs`, `Desktop/Views/Media/{LegacyTrashWindow,ManagedMediaDialog,MediaPage.Rejects,MediaPage.Queue,MediaPage.Selection,MediaPage}.cs`, `Desktop/GalleryViewer.Reject.cs`, bestehende Trash-/Vormerkungsstores und zugehörige Commands, Einstellungen, Hilfe und Sprachpakete. Überschneidungen mit Medien-Toolbar oder späteren zentralen Dateien ausschließlich seriell. | Einzel-/Mehrfachwahl, Entf/⌘⌫, Undo, Migration, gemeinsam genutzte/gesperrte Datei, Wiederanlauf, Herkunft und Größe; nur Papierkorb erlaubt manuelles Purge. Reader-Manifest und Booru-Grenze nach Move/Restore prüfen. |
| **A-DEL · sol · irreversible Archiv-Eingänge schließen** | `Desktop/Views/Archive/ArchivePage.{Commands,Selection,Cleanup}.cs`, `Desktop/Shell/MainWindow.{ArchiveDeletion,Fullscreen}.cs`, `Desktop/ArchiveCleanupDialog.cs`. Zentrale Katalog-/Keymap-Änderungen ausschließlich A-CMD. | Archivkarte, Tabelle, Mehrfachwahl, alte individuelle Belegung, Shift+Entf, ⌘⇧⌫ und Cleanup-Ausführen können außerhalb des Papierkorbs keine Archivdatei endgültig löschen. Vorschau, Watch beenden und unterstützte Wiederherstellung bleiben erreichbar. |
| **A-CMD · sol · gemeinsame Befehle und Anpassung binden** | `Desktop/Commands/{CommandCatalog,EffectiveShortcutBindings,ShortcutMeaning,MacMenuModel}.cs`, `Desktop/WorkViews/{ToolbarCustomization,ToolbarCustomizer}.cs`, `Desktop/Shell/MainWindow.ToolbarLayouts.cs`, `tests/MeowChan.DesktopTests/ToolbarLayoutTests.cs`. Nach r16-trash. | Ein Handler je Ziel, alte permanente Kürzel unwirksam außerhalb Trash; macOS-Textfeld vs. lokales Medium vs. Queue/Watch getrennt. Bestehende acht BarKeys und IDs laden, Menü/Pin/Icons umstellen, Profil neu öffnen, Defaults und Rückfokus prüfen. |
| **A-DL · mid · Intake, Treffer und Inspector ordnen** | `Desktop/Shell/MainWindow.axaml`, `Desktop/Shell/MainWindow.{DownloadsHeader,DownloadsIntake,InspectorActions,DownloadsWatchers}.cs`, `Desktop/WorkViews/WorkViewPolicy.Downloads.cs`, `tests/MeowChan.DesktopTests/DownloadHeaderToggleTests.cs`. | URL aufnehmen, im gefilterten Board-Tab nur dessen Treffer kopieren, bei Fehler einen Reparaturweg; lesbaren Thread mit Enter öffnen. Mit Inspector bei 800 keine verdeckte Auswahlaktion. Watch beenden lässt Dateien bestehen. |
| **A-AR · mid · Treffer und Archivverwaltung trennen** | Alleiniger Eigentümer von `Desktop/Views/Archive/ArchivePage.axaml` (auch deklarative Reader-Anpassungen aus A-RD). Dazu `ArchivePage.{ActionToolBar,FilterSurface,WorkViews}.cs` im selben Ordner und `Desktop/WorkViews/WorkViewPolicy.Archive.cs`. | 330-DIP-Ergebnisliste und Vollbreite, Liste/Tabelle, gespeicherte Suche ohne Popup-Stapel, n Treffer vs. ein Thread beim Export. Ein Rückweg nach Filter-Apply/Abbruch. |
| **A-RD · mid · Lesewerkzeuge nach Aufgabe bündeln** | `Desktop/Views/Archive/ArchivePage.{ReaderWorkView,ThreadInfo,ThreadMenu,QuickSettings,MediaSelection,ToolIcons}.cs`, `Desktop/WorkViews/WorkViewPolicy.Reader.cs`, `tests/MeowChan.DesktopSmoke/ReaderToolbarChecks.cs`. Die festen XAML-Slots und benannten Controls liefert A-AR. | Split/großer Reader, Suche auf/zu, Cmd/Strg+F, Tags, Kalender, Anhang sowie Medien-Mehrfachauswahl. Rückkehr zu genauem Post nach Galerie und unveränderte Textauswahl beim Arbeiten im Suchfeld. |
| **A-GA · mid · Galerie- und Transportwerkzeuge ordnen** | `Desktop/{GalleryChromePlan,GalleryViewer.Chrome,GalleryViewer.Overflow,GalleryViewer.LayoutMenu,GalleryViewer.TaggingMode,GalleryVideoPlayer.Transport}.cs`, `Desktop/WorkViews/WorkViewPolicy.Gallery.cs`, `tests/MeowChan.DesktopTests/GalleryChromePlanTests.cs`. Trash-Handler aus r16-trash konsumieren. | Bild/Video/Taggen bei 800 und Auto-Hide; Esc schließt genau eine Fläche, einfacher Rückschritt undo, ⌘⌫ Papierkorb. Navigation/Play bleibt erreichbar, kein zweiter generischer Überlauf über dem Dock. |
| **A-TA · mid · Tagging-Auswahl vom Durchgang trennen** | `Desktop/Views/Tagging/{TaggingControlRow,TaggingPage,TaggingPage.Selection,TaggingPage.Commands,TaggingPage.Stamp,TaggingPage.WorkView}.cs`, `Desktop/WorkViews/WorkViewPolicy.Tagging.cs`, `tests/MeowChan.DesktopTests/TaggingResponsiveSelectionBarTests.cs`. | Queue leer/gefiltert, 1/viele, unbenutzbarer Stempel, Liste ↔ Raster mit bestehender Auswahl, Gruppe wechseln. Direkte Aktionen arbeiten auf der angezeigten Auswahl, Queue-Entfernen verändert keine Datei. |
| **A-BO · sol · Such-, Treffer- und Watcherumfang ausweisen** | `Desktop/Views/Booru/BooruWorkbenchView.cs` und dort `BooruWorkbenchView.{SearchToolbar,SearchTabs,WorkView,CardMenus,ListActions,Viewer,Pagination}.cs` und `Desktop/WorkViews/WorkViewPolicy.Booru.cs`. | Tab A markieren, auf Tab B wechseln, Menü/Kürzel auslösen: keine Aktion am alten Ziel. Diese Seite/alle Treffer/Auswahl klar getrennt, erlaubte Attribution erreichbar, gesperrte Vorschau und Remote-Papierkorb auch per Taste unerreichbar. |
| **A-PL · sol · Pluginzustand und nächste Entscheidung zeigen** | `Desktop/Views/Plugins/{PluginsPage.axaml,PluginsPage.axaml.cs,PluginHeaderActions.cs,PluginsPage.Actions.cs,PluginsPage.Bulk.cs,PluginsPage.Lists.cs,PluginsPage.WorkViews.cs,PluginsPage.Sources.cs}`, `Desktop/Views/Sources/{SourcesPage.axaml,SourcesPage.ContextMenus.cs,SourcesPage.WorkViews.cs}`, `Desktop/WorkViews/WorkViewPolicy.{Plugins,Sources}.cs`. | Quellen/Filter/Alle, deaktiviert, Freigabe offen, Reparatur, laufender Vorgang, Auswahl gemischter Zustände und Entwurf mit Abbruch. Bulk darf Freigabeprüfung nicht umgehen. Schmaler Rückweg erhält Listenauswahl. |
| **A-SE · mid · Reset-Ebenen und Entwurfsfuß ordnen** | `Desktop/Views/Settings/{SettingsEditor.axaml,SettingsEditor.axaml.cs,SettingsEditor.Reset.cs,SettingsEditor.Transfer.cs,SettingsEditor.Search.cs,SettingsRowMenu.cs}`, `Desktop/WorkViews/WorkViewPolicy.Settings.cs`, `tests/MeowChan.DesktopSmoke/SettingsFooterOverlapChecks.cs`. | Felder in kleinem Fenster suchen, ändern, zurücksetzen, verwerfen, speichern; Kategorie-/Gesamtreset benennt Umfang, Validierungsfehler ist fokussierbar. Export liest gespeicherten Stand, Import landet im Entwurf. |
| **A-ST · mid · Statusaktionen nach Segment und Ziel ordnen** | `Desktop/Views/Status/StatusPage.axaml`, `Desktop/Views/{Performance/PerformancePage,Diagnostics/DiagnosticsPage,Statistics/StatisticsPage}.axaml` und deren `.axaml.cs`, `Desktop/Views/Diagnostics/DiagnosticsPage.{BulkRetry,ContextMenus}.cs`, `Desktop/WorkViews/WorkViewPolicy.{Status,Diagnostics,Statistics}.cs`, `tests/MeowChan.DesktopTests/PerformancePageTests.cs`. | Ohne Messwerte kein Export/Leeren; Abbrechen der Leerung erhält Verlauf. Retry für Ziel/Auswahl/gefilterte Menge mit verschiedenen Mengen ausführen; Segmentwechsel und laufender Export behalten richtigen Status. |
| **A-FR · light · Erststart auf einen Abschluss reduzieren** | `Desktop/Views/Settings/{FirstRunSetupWindow.axaml,FirstRunSetupWindow.axaml.cs,FirstRunSetupWindow.Sources.cs}`, `tests/MeowChan.DesktopTests/FirstRunEmptyStateTests.cs`. | Leerer Pfad, ungültiger Pfad, abgebrochener Picker/Check, Quellen überspringen, Dialog vertagen, erfolgreicher Abschluss und Schreibfehler. Tab-Reihenfolge und Fokus nach Abbruch stimmen, Vertagen schließt ohne Übernahme. |
| **A-RU · light · Regelaktionen pro Schritt zeigen** | `Desktop/Views/Rules/{RulesPage.axaml,RulesPage.Wizard.cs,RulesPage.Overview.cs,RulesPage.RowMenu.cs,RulesPage.WorkViews.cs}`, `Desktop/WorkViews/WorkViewPolicy.Rules.cs`. | Übersicht, neuer Entwurf, bestehende Regel und Fehler im Review. Weiter/Speichern nur im passenden Schritt, Abbruch behält/entfernt den angekündigten Entwurf korrekt. |
| **A-L10N · mid · Einheitliche Bezeichnungen in allen Sprachen liefern** | Nach den Bestandsaufträgen einziger Eigentümer von `Desktop/Localization/*Catalog.cs`, `Desktop/Localization/Packs/{cs,es,fr,it,ja,ko,pl,pt-BR,ru,zh-Hans}.json` und erforderlichen sprachbezogenen Prüfdaten unter `tests/MeowChan.DesktopTests/LocalizationAudit/`. | EN/DE und alle zehn JSON-Pakete enthalten Namen, Umfang, Tooltips, Leerzustände, Sperrgründe und Bestätigungen. Zahlen/Plural bei 0/1/vielen. Keine neue „Vormerken“-Beschriftung. Toolbar, Menü und VoiceOver verwenden denselben lokalisierten Namen. |

**Übergabe zwischen Workern.** A-CMD veröffentlicht die ID-/Slotliste, A-L10N die zugehörigen Schlüssel. A-AR deklariert gemeinsam benötigte XAML-Elemente, A-RD bindet die Reader-Aktionen nach Bereitstellung. A-DL besitzt das Shell-XAML auch für den Footer; andere Pakete melden dort nötige Änderungen an A-DL. Bestehende Geschwisterpakete für Medien-Toolbar und Trash werden bei Überschneidung aufeinander aufgebaut. Für Bestandsdateien außerhalb der Tabelle übernimmt der jeweilige Eigentümer die Änderung seriell. Es gibt keinen Auftrag zur Überarbeitung gemeinsamer Styles oder der Storage-Engine durch die Seitenworker.

## Entscheidende Codebelege

| Frage für den Review | Stelle im geprüften Worktree |
|---|---|
| Was macht Entf heute im Medienraster? | [MediaPage.Queue.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Media/MediaPage.Queue.cs:253) beschreibt das Entfernen der ausgewählten Queue-Einträge. [EffectiveShortcutBindings.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Commands/EffectiveShortcutBindings.cs:495) enthält die Apple-Alternativen für Watch, Archiv und weiter unten Queue. |
| Welche irreversible Route muss verschwinden? | [ArchivePage.Selection.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Archive/ArchivePage.Selection.cs:350) wertet die Taste selbst aus. [ArchivePage.Commands.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Archive/ArchivePage.Commands.cs:215) führt den Menüweg. [ArchiveCleanupDialog.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/ArchiveCleanupDialog.cs:73) verdrahtet den separaten Aufräumexecutor. |
| Wie wird das Medien-Planergebnis erkannt? | [MediaPage.Toolbar.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Media/MediaPage.Toolbar.cs:137) setzt die Spalten. [MediaPage.ManagedImages.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Media/MediaPage.ManagedImages.cs:43) und [MediaPage.SelectionFit.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Media/MediaPage.SelectionFit.cs:28) bestimmen Akzent und Breitenverhalten. |
| Welche Gestaltung ist bereits vorhanden? | [ArchivePage.ThreadInfo.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Archive/ArchivePage.ThreadInfo.cs:347) zeigt Übersicht/Kalender. [GalleryVideoPlayer.Transport.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/GalleryVideoPlayer.Transport.cs:490) und [BooruWorkbenchView.SearchToolbar.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Booru/BooruWorkbenchView.SearchToolbar.cs:145) unterscheiden Spezialoptionen vom Seitenmenü. |
| Warum bekommt die Leistungshistorie eine Bestätigung? | [PerformancePage.axaml.cs](/home/tomka/agy-runs/meowchan-worktrees-120/int-r16/Desktop/Views/Performance/PerformancePage.axaml.cs:599) leert Hub und Graphen unmittelbar. |

## Abnahme durch die Integration

- Pro Seite dasselbe Fenster **800 → 1280 → 1920 → 800** fahren, jeweils mit offenem/geschlossenem Panel und langer Sprache. In Minimal, Einfach und Erweitert prüfen; bei identischer effektiver Breite gleiche Reihenfolge, vollständige klickbare Ziele und sichtbarer Fokus. Eine platzierte und eine ausdrücklich ins Menü verschobene Aktion über Resize, Sprachwechsel und Profilneustart verfolgen.
- Mit Maus, Tastatur und unter macOS mit Ctrl-Klick und VoiceOver dieselbe Objektaktion ausführen. Name, Ziel, Umfang und Wirkung müssen übereinstimmen. Zweiter Klick/Esc schließt zuerst die oberste Fläche. Eine gesperrte Aktion erklärt den Grund auch im Menü. Kein Dateibefehl bei Fokus im Textfeld.
- Papierkorb einmal Ende zu Ende mit Einzel- und Mehrfachwahl, geteiltem Original, fehlender Datei, gesperrter Booru-Quelle und altem Vormerkungsbestand prüfen. Undo, reguläres Restore, Abbruch des endgültigen Löschens und bestätigte Leerung einschließlich Anzahl/Größe getrennt prüfen. Archiveintrag und Reader zeigen nach jeder Operation denselben Zustand.
- Für bestehende Tests weiter die fachlichen Invarianten prüfen: Umfang, Zustandswechsel, vollständige Erreichbarkeit, Rückfokus und Platzierung im Default und im Nutzerlayout. Insbesondere `PageHeaderContractTests`, `PageHeaderToolbarTests`, `ToolbarLayoutTests` sowie die genannten Seitensmokes beim Integrationslauf berücksichtigen. Keine Testabschwächung.

**Referenzen.** [Designrichtung und UIX-11](/home/tomka/Desktop/oChan/.architecture-sparring/design-direction-fable-2026-12-06.md) · [Ausklapper-/Modal-Audit](/home/tomka/Desktop/oChan/.architecture-sparring/foldouts-modals-audit-neon-2026-12-06.md) · [Auftrag Papierkorb](/home/tomka/Desktop/oChan/.architecture-sparring/swarm-q/tom/r16-trash.md) · [Auftrag Medien-Toolbar](/home/tomka/Desktop/oChan/.architecture-sparring/swarm-q/tom/r16-media-toolbar-impl.md)

Der Audit liefert den Bericht. Die aufgeführten Fix-Commits sind Arbeitsaufträge. Build, Tests und native macOS-Abnahme liegen bei der Integration.
