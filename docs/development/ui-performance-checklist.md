## Perf-Checkliste für neue UI-Pakete

1. Einen realen Einstieg, eine große Datenmenge und den Auslöser je Hotpath angeben.
2. Fit in physischen Pixeln anfordern. Quelldimensionen, Eingabebytes und gleichzeitig belegte Decoder separat begrenzen.
3. Datei-, Profil-, Manifest- und DB-Prüfungen inklusive warmer Cachetreffer außerhalb des Dispatchers ausführen.
4. Sichtbare Bilder vor Postern und Prefetch bedienen. I/O-Wartezeit und native Bereinigung beim Slotbudget berücksichtigen.
5. Scroll-out, Recycling, Panelwechsel, Hide und Dispose prüfen. Alte Ergebnisse verwerfen und jede Lease zurückgeben.
6. Caches nach Bytes und Einträgen begrenzen und in die Idle-/Tray-Freigabe aufnehmen.
7. Wachsende Sammlungen mit endlichem Viewport und Recycling anzeigen. Einen Scroll-Owner pro Achse vorsehen.
8. Pro Frame und Layout nur realisierte oder tatsächlich geänderte Elemente bearbeiten. Fokus und Scrollanker bewahren.
9. Natürliche Breiten nach Sprache, Schrift, Dichte, Skalierung und Inhaltsänderungen invalidieren. Pläne und Puffer wiederverwenden.
10. Brush, Pen und Geometrie aus Ressourcen oder vorhandenen Caches beziehen. Diagrammpunkte nach Anzeigebreite begrenzen.
11. Timer an Verbraucher koppeln. Im Tray notwendige Datenerfassung und UI-Zustellung getrennt zählen.
12. Abos langlebiger Publisher bei Detach/Dispose lösen. Nie eingehängte und mehrfach eingehängte Controls berücksichtigen.
13. Sichtlimit, Überlaufbestand und Ablauf getrennt begrenzen. Fokus, Undo und Fristen beim Auslagern erhalten.
14. Quittungs-I/O im bestehenden Budget validieren. Original-, Poster-, Metadaten- und Prozessreads getrennt erfassen.
15. Für Vorher/Nachher dasselbe Profil, dieselbe Last und Konfiguration verwenden. UI-Latenz, Decode-Anzahl, belegte Bytes und Tray-CPU dokumentieren.

