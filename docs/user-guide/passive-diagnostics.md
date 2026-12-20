# Passive Diagnose

**Stand:** MeowChan 1.2.0.

## Einen Eintrag verstehen

Öffne **Status → Diagnose** und wähle unter **Aktuelle
Anfragen und Probleme** einen Eintrag. Die Ansicht zeigt den aktuellen Zustand,
keine vollständige Anfragehistorie. In der Übersicht fasst MeowChan gleichartige
Einträge – einschließlich bekannter klassifizierter Fehlerursachen wie HTTP 429
oder 404 – unter lokalisierten Kurzformen zusammen, während Einzeldetails und
Textfilter erhalten bleiben. Die Details trennen:

- **Vorgang:** etwa Threadprüfung, Board-Katalogprüfung, Mediendownload,
  Beitragsspeicherung oder Medienauswahl/Filter.
- **Beobachtetes Ergebnis:** vorhandene Fehlerfakten, HTTP-Status und gegebenenfalls
  Diagnosecode oder gemeldeter Wiederholungszeitpunkt.
- **Nächster Schritt:** ein Hinweis, beispielsweise auf Quellenprüfung, Speicherziel
  oder eine vorhandene Wiederholungsaktion.

**Beobachtete URL (nicht unbedingt der fehlgeschlagene Endpunkt)** bezeichnet den
beobachteten Thread-/Boardkontext. Sie ist nicht zwingend die Adresse des
fehlgeschlagenen Medienabrufs oder dessen CDN-Servers.

## Meldungen richtig einordnen

| Anzeige | Bedeutung und Grenze |
| --- | --- |
| **HTTP 403** | Der Server hat die Anfrage abgelehnt. Prüfe vor dem nächsten Versuch die Quelleinstellungen und den gemeldeten Status. |
| **HTTP 404 bei einer Mediendatei** | Diese Datei wurde nicht gefunden. Daraus folgt nicht, dass der Thread verschwunden ist. |
| **HTTP 429** | Der Server drosselt Anfragen. |
| **Browser-Prüfung** | Markierte Cloudflare- oder Browser-Prüfungen (einschließlich CAPTCHA-Seiten) werden ausdrücklich getrennt gemeldet; `Retry-After` und Hostsperren gelten weiterhin. |
| **DNS-, Verbindungs- oder TLS-Fehler** | MeowChan erkennt den fehlgeschlagenen Schritt an strukturierten Fehlerdaten. |
| **Abbruch oder Zeitüberschreitung** | Der Vorgang wurde abgebrochen oder die Frist ist abgelaufen. |
| **Unbekannte Ursache** | Die verfügbaren Daten reichen nicht aus. |

Prüfe bei Speicherfehlern das Speicherziel und den freien Platz.

## Warten anzeigen und erneut versuchen

Bei aktiviertem **Nur Probleme** ergänzt **Auch wartende Vorgänge anzeigen** die
Liste um Anfragezeilen und ausstehende Arbeit. Die Zusatzoption ist zunächst aus;
Quellen- und Textfilter gelten weiter. Ohne **Nur Probleme** sind diese Zeilen
bereits enthalten. Die Anzeige ändert die Auswahl für Sammelwiederholungen nicht.

**Wartet auf Anfragefreigabe** und **Anfragepause** zeigen Wartezeiten an,
**Wird geprüft** einen laufenden Abruf. **Gemeldeter Wiederholungszeitpunkt**
zeigt die Zeitangabe der Quelle.

Für Wiederholungen gelten Warteschlange, Pause und Quellenlimits.
Sammelaktionen betreffen die beim Start erfassten Threads und Boards.
Medienwiederholungen betreffen fehlende Dateien dieser Threads.

## Details vorsichtig teilen

**Details kopieren** bestätigt den Kopiervorgang und kann unveränderte URLs, lokale Pfade und rohe Fehlermeldungen
in die Zwischenablage übernehmen. Entferne private Angaben vor dem Teilen.

Die passive Diagnose fügt keine automatische Telemetrie oder aktiven
Verbindungsproben hinzu. Anzeigen, Aktualisieren und Kopieren starten keine
zusätzlichen Netzabfragen; normale Downloads können im Hintergrund weiterlaufen.

MeowChan erfasst für die Diagnose ausgewählte Vorgangs- und Fehlerdetails ohne
Prozessspeicher. Bei kontogebundenen Booru-HTTP-Anfragen protokolliert der Host
Dienstfehler mit einer festen Meldung. Vollständige Prozessdumps aus externen
Werkzeugen oder vom Betriebssystem können Booru-Zugangsdaten einschließlich
des reversibel kodierten HTTP-Basic-Headers enthalten.
