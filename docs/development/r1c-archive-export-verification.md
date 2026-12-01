# Statisches Webarchiv auf 36380d879

Die Extraktion beginnt auf `36380d879343c25afc5e7e5f8fc310dbb077664d`. Der Exportkern liegt in `7ce181781`, der Desktop-Teil in `14172daee`. Beide verwenden das Exportdelta zwischen der Basis und `a3b9f3e31`. Die Anleitung für Einzelthread, Sammlung und öffentliche Kopie stammt abschnittsweise aus dem geprüften Hilfestand `0a9273a2d`. [Bedienung](../Help.md#portable-html-export)

## Bedienpfade und Unterschiede zur Basis

| Öffentlicher Einstieg | Verhalten der Basis | Verhalten des Kandidaten und zugehörige Pfade |
| --- | --- | --- |
| **Exportieren** in der Reader-Werkzeugleiste oder im Kontextmenü eines Archivthreads | Öffnet den Exportdialog mit einem Thread. Der Startknopf veröffentlicht einen eigenständigen Ordner. | Dieselbe Aktion zeigt im HTML-Format die kopierbaren Dateien. Die erzeugte Seite verlinkt ausgelassene Anhänge nach Grund und Post. `ArchivePage.axaml` → `OnExportClick` oder `ArchivePage.Commands.cs` → `OpenExportCoreAsync` → `OnExportStart` → `ArchiveHtmlExporter.ExportAsync`. |
| **Exportieren (N Threads)** im Kontextmenü der Archivauswahl | Fixiert die geordnete Auswahl. Index, Threadseiten, Zitate und Medien haben relative Pfade. | Der Index erhält Sprungziele für Auslassungen. Die Mitglieder stammen aus einer lokalen Lesetransaktion. `OpenExportForThreadsAsync` → `FreezeExportMembers` → `StartCollectionExportAsync` → `ArchiveCollectionHtmlExporter.ExportAsync`. Die Erfassungszeit bleibt threadspezifisch. |
| **Gewählten Export aktualisieren** | Inspiziert Ziel, Identität, Generation und Inhalt. Schreibt die neue Generation im Staging-Ordner. | Die Medienwahl folgt dem inspizierten Beleg. Eine ausdrückliche Änderung im Dialog gilt beim Start. Fehlt die historische Wahl oder wurde ein Alt-Export zugeordnet, startet das Update ohne Medien. Beide `UpdateAsync`-APIs übernehmen bei weggelassenen Optionen die gelesene Medienwahl. |
| Sprache wechseln, starten oder abbrechen | Format, Umfang, Start-/Schließaktion und Status verwenden die vorhandene Dialoglokalisierung. | `ArchivePage.Export.Choice.cs` steuert die Sichtbarkeit der Webkopie-Hilfe, `LocalizeExport` ihre Sprache. Der Dialog verwendet weiter die Sprache beim Start für den Export. Der Layout-Smoke prüft die gewählte Aktion und die erhaltenen Eingaben beim Sprachwechsel. |

`ArchiveReader.ReadExportSnapshot` liest Posts und ursprüngliche Regelentscheidungen. Nur bei Bedarf ermittelt es die Eigentümer der registrierten Medienordner anhand der physischen Verzeichnisidentität. Einzelthread und Sammlung benutzen denselben Renderer. Dieser verifiziert die zu kopierenden Bytes, berücksichtigt Bindungen an den gewählten Thread und verwendet den Anzeigenamen aus dessen Bindung. Ein erfasster passender SHA-256 kann auch Legacy-Bytes mit ausschließlich fremder Bindung identifizieren. Eine fremde Galerie-Beschriftung gelangt dabei nicht in die Ausgabe. Die einzige Änderung am gemeinsamen `MediaAttachmentResolver` öffnet die vorhandene `LegacyMatches`-Überladung innerhalb der Assembly.

Der Ordneraustausch verwendet die bereits vorhandenen Ziel-Sperren, Journale, Umbenennungen und Wiederherstellung in `ArchiveExportReplacement` und `ArchiveCollectionExportReplacement`. Ein vorhandenes Neuziel wird abgewiesen. Vor dem Austausch werden die Inspektionsdaten erneut geprüft. Bei Reduktion, zusätzlichen oder geänderten Dateien muss die Sicherung bestätigt sein. Geprüft wird die lokale Veröffentlichung. Das Kopieren auf einen Webserver ist eine eigene Benutzeraktion.

## Vergleich der Produkt- und Testquellen

Die neun geänderten Bibliotheksdateien und die drei geänderten Dialogdateien sind bytegleich mit `e6fe32c44` und `a3b9f3e31`. Auch die Austauschpfade, die Historien und die Abbildung der GUI-Auswahl auf die Export-APIs sind auf der Basis vorhanden. Die Projektdateien benötigen keine zusätzlichen Referenzen, Testregistrierungen oder Berechtigungen.

| Originaler Prüfpfad | Enthaltene Prüfung |
| --- | --- |
| `ArchiveCollectionHtmlExportTests.WebCopy.cs` | `SingleAndCollectionWebCopiesResolveOnlyStaticAssetsBeforeAndAfterRelocation` folgt öffentlichen Links und Fragmenten über Loopback vor und nach einem Umzug. Prüft Bildbytes, CSS, Logo, Auslassungen, privaten Querywert und HTTP 404 für beide Belegnamen. `MediaOnlyThreadCannotPublishAnotherThreadsOriginalFromSharedRoot` prüft die geschlossene Mediengrenze. |
| `ArchiveCollectionHtmlExportTests.Selection.cs` | `SharedFolderPublishesOnlySelectedLegacyOriginalsAndRechecksOnUpdate` mit `same`, `leaf`, `ancestor`, `case`, einschließlich abgelehntem Update, Bytevergleich, bestätigter Sicherung und Generation 2. Hinzu kommen `LegacyPostExportsSharedBytesWithMatchingSha256AndOnlyAnotherThreadsBinding`, `SharedMediaOnlyGalleryKeepsOriginalBoundToItsThreadWithoutCapturedPosts` und `MediaOnlyWebExportUsesSelectedBindingNamesOnCreateAndUpdate`. |
| `ArchiveHtmlExportTests.cs`, `ArchiveCollectionHtmlExportTests.cs` | Die ursprünglichen Fälle für Marker und Neustart, explizite Sammlungshistorie und Alt-Export-Zuordnung enthalten die R1-Prüfungen zur Medienwahl. Die übrigen Fälle einschließlich Schreibfehler, Zielkollision, Abbruch, konkurrierendem Update und Wiederherstellung sind enthalten. |
| `ArchiveExportMediaSelectionTests.cs` | `ReopenedDialogUsesTheSelectedExportsMediaChoice(false/true)` startet den echten Einzel- bzw. Sammlungsdialog, prüft widersprechende Verlaufshinweise und fehlende Belegfelder, ändert die Checkbox und vergleicht veröffentlichte Bytes und Generationen. |
| Desktop-Smoke-Registry | `html-export-action-layout` entspricht `2701aab42`. Im privaten Xvfb prüft er bei 640 × 480 DIP beide Umfänge, DE/EN, hell/dunkel, native Tab-/Leertasteneingaben und die aktivierte Startaktion. `html-export-language` prüft die Sprache beim Start und im Ergebnis, `export-status-language` prüft unter anderem Erfolg, Fehler und Abbruch. Beide Registry-Pfade stammen aus der Basis. |

Der Vergleich des **gesamten Core-Testprojekts** gegen den grünen `00ad31af2` unterscheidet nur den R1-Test für Lesefortschritt und den R1-Test für die Originalnamen-Vorschau. Beide gehören zu separat behandelten Funktionen. Sämtliche Webarchiv-Testquellen und ihre Assertions stimmen mit diesem Prüfstand überein. Ein zusätzlicher Vergleich der beiden bestehenden Testdateien mit `36380d879` bestätigt alle 14 ursprünglichen asynchronen Testmethoden in `ArchiveCollectionHtmlExportTests.cs` und alle 27 in `ArchiveHtmlExportTests.cs`. Die neuen Teilklassen ergänzen sie. Der Vergleich lässt sich auf dem Paketstand wiederholen.

```sh
git --no-pager diff --name-status 00ad31af2 14172daee -- tests/MeowChan.Tests
git --no-pager diff --exit-code e6fe32c44 14172daee -- 'Desktop/Views/Archive/ArchivePage.Export*.cs'
git --no-pager diff --exit-code 2701aab42 14172daee -- tests/MeowChan.DesktopSmoke/HtmlExportActionLayoutChecks.cs
```

## Sprachinventar

Die einzige neue Desktop-ID ist `export.webCopy` im EN/DE-Katalog und in jedem der zehn JSON-Pakete. Der englische Katalog wächst von 6.020 auf 6.021 eindeutige Schlüssel. Die HTML-Rahmentexte haben separat `HtmlExportText.AttachmentOmissions` und `HtmlExportText.WarningMediaOwnership` in allen zwölf Ausgabesprachen erhalten.

| Paket | Einträge | Wortgleiche englische Texte im Digest |
| --- | ---: | ---: |
| cs | 6081 | 110 |
| es | 6019 | 102 |
| fr | 6019 | 138 |
| it | 6025 | 147 |
| ja | 5899 | 76 |
| ko | 5899 | 73 |
| pl | 6082 | 114 |
| pt-BR | 6025 | 160 |
| ru | 6059 | 78 |
| zh-Hans | 5899 | 67 |

Der statische Abgleich hat alle JSON-Einträge auf doppelte Schlüssel geprüft, die englischen Werte einschließlich Pluralrückfall mit den zehn Freigabelisten verglichen und die zehn SHA-256-Werte über die sortierten Schlüssel-/Wertpaare neu berechnet. Die vollständigen Digests entsprechen der Basis. [Erwartete Inventare und Auditverfahren](../../tests/MeowChan.DesktopTests/IdenticalLocalizationStringsAuditTests.cs)

## Nachweise und Grenzen

- **Auf diesem Zweig ausgeführt** wurden Quell- und Blobvergleiche, der statische Sprachabgleich und `git diff --check`.
- **Historisch nativ belegt** sind laut Trennbarkeitsanalyse vom 1. Dezember 2026 auf `e6fe32c44` alle vier Aktualisierungen von Generation 1 auf 2. Post 125 war erreichbar, beide Textvarianten blieben medienfrei. Auf zehn aktualisierten Seiten lösten 81 lokale Verweise einschließlich 41 Fragmentzielen auf. Chromium folgte der Webkopie vor und nach dem Umzug. Beide lokalen JSON-Belege ergaben auf dem Webserver 404. Der gezielte Core-Lauf auf `00ad31af2` meldete 14/14, der Dialog-Smoke auf `2701aab42` bestand.
- **Für die Integration offen** sind der unabhängige kombinierte Review, der serielle native Build und die gezielten Läufe am gebauten Kandidaten. Der historische TRX-Lauf heißt `r1c-core.trx`. Die für diesen Worker freigegebene Analyse nennt die Gesamtzahl und die vier früheren Fehlerfälle. Der vollständige Namensabgleich der 14 entdeckten Zeilen erfordert das TRX-Inventar.
- **Mittel, Produkt** – Eine postlose Galerie meldet beim Textexport die Medienabwahl und zählt null ausgelassene Anhänge. Das entspricht dem freigegebenen R1-Verhalten in `ArchiveHtmlExporter.cs`. Private Inhalte im erfassten Posttext oder den ausgewählten Medien können weiterhin sichtbar sein. Die Webkopie umfasst die erzeugten HTML-Seiten, CSS, Logo und exportierte Medien. Belege mit Quell-URLs, Verlauf und Sicherungen bleiben lokal.
- **Mittel, Testabdeckung** – Der Sicherungsvergleich in `ArchiveCollectionHtmlExportTests.Selection.cs` prüft Dateinamen und Bytes im Medienverzeichnis. Fehlendes HTML, CSS oder ein fehlender Beleg im Backup würden durch diesen Vergleich allein nicht auffallen.
- **Niedrig, Testabdeckung** – Derselbe Negativfall akzeptiert eine `IOException` und grenzt deren Ursache durch den bestätigten Wiederholungsversuch ein. Der ursprüngliche `case`-Fall braucht ein Volume mit Groß-/Kleinschreibungsalias. Unter Windows hängen die Symlink-Fälle von den vorhandenen Rechten ab. Unter Linux sind die drei historisch ausgeübten Varianten `same`, `leaf` und `ancestor`. Der genaue Exception-Zweig beim Stoppen des Loopback-Listeners ist zeitabhängig.
