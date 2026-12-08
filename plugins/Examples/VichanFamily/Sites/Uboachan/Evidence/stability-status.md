# Uboachan · Stand der Stabilitätsabnahme

Quelle `uboachan` im Paket `meowchan.source.vichan`, Host `uboachan.net`.

Die frühere Einzelplugin-Prüfung belegt gemischte MD5-/SHA-1-Metadaten
auf `/yn/`, zwei direkte Originalvergleiche und einen Katalogabruf auf
`/ot/`. [Historische Beobachtungen](../README.md#evidence-and-limits)

Beide paketgebundenen Läufe sind offen. Für den Laufplan zu `/yn/`
und `/ot/` ein drittes öffentliches Board bestätigen. Je Original die
gelieferte Größe und den tatsächlich deklarierten Digest prüfen, bei
20 Bytes im Base64-kodierten Providerfeld SHA-1, bei 16 Bytes MD5.
Archiv, Reader/Galerie und Offline-Wiederöffnung nach Prozessneustart belegen.

Für den zweiten Lauf mindestens sieben Tage Abstand und denselben Parser
einhalten. Die ausgelieferte Assembly per SHA-256 binden und jeden Lauf
als `stability-<YYYYMMDD>.json` in diesem Ordner ablegen.
[Stabilitätsvertrag](../../../../../../docs/plugins/source-stability.md)
[Lauftreiber](../../../../../../docs/plugins/source-stability-harness.md)
