# Endspurt in der Threadbeobachtung

Ein 4chan- oder 8kun-Board-Watch liefert den Endspurt für die eigenen beobachteten Threads, einschließlich bereits manuell hinzugefügter Watches. Auf der letzten nummerierten Seite eines vollständigen Katalogs zeigt Downloads den Endspurt samt Uhrzeit. Tooltip und Inspector zeigen die Seite und den vollständigen Zeitpunkt. Fehlende, mehrdeutige oder aufgegebene Katalogbelege blenden ihn aus. Die Aufnahmeregeln für neu entdeckte Threads gelten weiterhin.

Das adaptive Mindestintervall gilt für erfolgreiche Prüfungen (standardmäßig 10 Sekunden, bei 4chan mindestens 10 Sekunden). Bei einem neuen Katalogbeleg wird die bereits verstrichene Wartezeit angerechnet. Fehler, Retry-After und das gemeinsame Hostlimit behalten ihre Wartezeiten. Der Board-Abruf und seine bedingten Requests laufen regulär. Eine echte HTTP-304-Antwort bestätigt die Seitenbeobachtung nur für denselben bedingten Livekatalog. Der Nachweis lebt im aktiven Profil und wird beim Beenden der Boardbeobachtung verworfen.

Fällige Medien teilen sich die vorhandene höhere Prioritätsgruppe. Ausdrücklich hohe Nutzerpriorität hat darin Vorrang. Ein ausdrücklich auf Normal gestellter Thread bleibt in der normalen Gruppe. Solange beide Gruppen fällige Medien haben, erhält Normal mindestens jede vierte Reservierung. Laufende Transfers behalten ihre Slots.

## Native Abnahme

Mit einer frischen, isolierten Testprofil-Sitzung die offiziellen 4chan- und 8kun-Quelladapter jeweils mit kontrollierten HTTP-Antworten prüfen. Die vorhandene Boardbeobachtung liefert einen vollständigen zweitseitigen Katalog mit einem bereits manuell beobachteten Thread auf der letzten Seite und einem Vergleichsthread auf der ersten Seite. Für beide nacheinander auch HTTP 304 und eine neue HTTP-200-Antwort mit geänderter Position liefern. Ein gleich nummerierter Thread auf einem zweiten Board eignet sich als Vergleich. Für Sprachwechsel die Oberfläche jeweils in Deutsch und Englisch prüfen.

1. Downloads zeigt im Status und in der kompakten Spalte den Zusatz samt Uhrzeit. Seite und Datum stehen auch im Tooltip und im Inspector. Pause, Wiederaufnahme und das Entfernen der Boardbeobachtung prüfen.
2. Transport mitzählen. Die Boardbeobachtung ruft weiterhin einmal je regulärem Katalogcheck ab. Der letzte Thread verwendet das konfigurierte Mindestintervall. HTTP 304 bestätigt die bekannte Position. Eine zurückgeschobene Position oder ein ausgelassener Thread erhält wieder den normalen adaptiven Takt. Ein serverseitiges Retry-After bleibt im Transportprotokoll wirksam.
3. Mit einem blockierten Download-Slot mehrere fällige Medien in beiden Gruppen bereitstellen, dann den Slot freigeben. Automatische und explizite Priorität, vierte Normal-Reservierung, unveränderte aktive Transfers und die globale Pause prüfen.
4. Einen vollständigen einseitigen Katalog einspeisen. Downloads zeigt Endspurt, und im Tooltip steht Seite 1/1. Anschließend getrennt eine fehlende oder doppelte Seitennummer, ausgeschaltete adaptive Beobachtung und einen Neustart ohne Boardbeobachtung prüfen. Bei diesen drei Gegenproben verschwindet die Endspurt-Anzeige.
