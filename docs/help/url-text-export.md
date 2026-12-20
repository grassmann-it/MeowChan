# Seiten-URL als Text exportieren / Export a page URL as text

## Deutsch

Dieser Export speichert **eine Seiten-URL eines einzelnen gespeicherten
4chan- oder 8kun-Archivthreads**, nicht dessen Inhalte.

1. Wähle im Archiv genau einen sichtbaren gespeicherten Thread und öffne im
   Auswahl-/Kontextmenü den Export der Seiten-URL als Text. Bei Mehrfachauswahl
   oder während einer anderen sperrenden Archivoperation ist der Einstieg nicht verfügbar.
2. Prüfe im Bestätigungsdialog Quelle, Board, Thread-ID und die angezeigte URL
   sowie Umfang und Datenschutzhinweise. Erst deine ausdrückliche Bestätigung
   zum Speichern öffnet die Dateiauswahl. Die ausgewählte Threadidentität und
   der daraus geprüfte gespeicherte Link bleiben für diesen Vorgang fest;
   eine spätere Auswahländerung exportiert keinen anderen Thread.
3. Wähle einen **neuen lokalen Dateipfad** in einem vorhandenen zulässigen Ordner.
   Vorgeschlagen wird `page-links.txt`. Die Textdatei enthält nur die geprüfte
   gespeicherte URL als eine UTF-8-Zeile ohne BOM mit abschließendem Zeilenumbruch.
   Bestehende Dateien werden **nicht überschrieben**, auch nicht nach einer
   Überschreibbestätigung des Betriebssystemdialogs. Wähle dann einen anderen Namen
   und starte den Export erneut.

**Nur ein Link:** Keine Medien oder Offlineinhalte, keine privaten Tags,
Favoriten, Notizen, Jobs oder Zugangsdaten werden mitgegeben. Die URL selbst kann
Leseinteressen offenlegen; teile die Datei nur bewusst mit vertrauenswürdigen Empfängern.
Fehlt die gespeicherte Threadübersicht oder ist der Link ungültig, nicht unterstützt
oder nicht exakt der Quelle, dem Board und dem Thread zuzuordnen, wird nichts
exportiert. MeowChan rekonstruiert oder repariert den Link nicht. Dieser Export
umfasst keine Boards, einzelnen Postanker, Mehrfachauswahl oder gesamte Ergebnislisten.

**Abbruch und unklare Ergebnisse:** Schließen/Abbrechen vor der Bestätigung oder
Abbruch der Dateiauswahl startet keinen Schreibvorgang. Nach Schreibbeginn kann
bei Abbruch oder unbestätigter Dateierstellung eine unvollständige Datei
zurückbleiben. MeowChan löscht sie nicht automatisch. Prüfe vor einem neuen
Versuch das Ziel und seinen Inhalt. Lösche eine Datei nicht allein aufgrund
einer Fehler- oder Abbruchmeldung.

Der Export prüft die Erreichbarkeit der Seite nicht. Er startet kein anderes
Programm und lädt nichts herunter. Die Dateiauswahl und eingebundene
Netzlaufwerke können Netzwerkzugriffe des Betriebssystems auslösen.

## English

This export saves **one page URL from one saved 4chan or 8kun archive thread**,
not the thread's contents.

1. In the archive, select exactly one visible saved thread and open the page-URL
   text export from its selection/context menu. It is unavailable for multiple
   selections or while another blocking archive operation is active.
2. Review the source, board, thread ID, displayed URL, scope and privacy notices
   in the confirmation dialog. Only your explicit confirmation to save opens
   the file picker. The selected thread identity and its validated stored link
   stay fixed for this operation; a later selection change does not export a
   different thread.
3. Choose a **new local file path** in an existing permitted folder.
   The suggested name is `page-links.txt`. The text file contains only the validated
   stored URL as one UTF-8 line without a BOM, with a final newline.
   Existing files are **never overwritten**, even after an operating-system
   overwrite confirmation. Use a different name and start the export again.

**A link only:** No media or offline content, private tags, favorites, notes,
jobs or credentials are included. The URL itself may reveal your reading interests;
share the file deliberately and only with trusted recipients. If the saved thread
summary is missing, or its link is invalid, unsupported or does not exactly match
the source, board and thread, nothing is exported. MeowChan does not reconstruct
or repair the link. This export does not cover boards, individual post anchors,
multiple selections or whole result lists.

**Cancellation and uncertain outcomes:** Closing/canceling before confirmation,
or canceling the file picker, starts no write. After writing starts, cancellation
or unconfirmed file creation can leave a partial file. MeowChan does not
automatically delete it. Check the destination and its contents before trying
again. Do not delete a file solely because of an error or cancellation message.

The export does not check page availability, launch another program or download
anything. The file picker and mapped drives may trigger network access by the
operating system.
