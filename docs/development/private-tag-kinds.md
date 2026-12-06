# Private Tag-Arten und Profilformat v5 (TA-04)

Private Arten sind eine Eigenschaft der Tag-Definition, keine Umbenennung und
keine Eigenschaft eines Quelltags, Modellvorschlags oder Performers. Die
gespeicherten Schlüssel `artist`, `character`, `copyright`, `general` und `meta`
sind sprachneutral. `unassigned` bezeichnet „nicht zugeordnet“; insbesondere
ist das **nicht** `general`. Eigene Arten verwenden profil-lokale GUIDs. Ihr
Anzeigename darf sich ändern, ohne Verweise auf die Art zu ändern.

## Speicherung und Wiederanlauf

- `ReadSnapshot` liest v1–v4 unverändert und interpretiert alle Definitionen als
  nicht zugeordnet. Ein No-op, eine abgelehnte Änderung oder gewöhnliche alte
  Tag-Funktionen allein erzeugen kein v5-Dokument. Ein einmal geschriebenes v5
  bleibt v5, auch wenn die letzte Zuordnung zu einer Art entfernt wird.
- v5 ergänzt die v4-Struktur um `CustomKinds` mit `{ "Id", "Name" }` und das
  optionale Feld `Kind` an Tag-Definitionen. `LastReview` ist in v5 ohne Beleg
  `null`; vorhandene Belege und `ReviewOwner`-Felder bleiben unverändert. Die
  bisherigen Felder für Threads, gebundene Medien, lokale Vorkommen und Aliase
  behalten ihre Bedeutung. Unbekannte oder nicht registrierte Arten werden
  abgewiesen. Der aktuelle Profilmanifest-Reader akzeptiert Versionsmarker bis
  v5 (v4/v5 benötigen mindestens 1.2.0).
- Gibt es beim ersten echten v5-Schreibvorgang bereits ein Dokument, sichert der
  Writer dessen exakte Bytes als `private-tags.before-v5.bak`, bevor er den
  Primärstand atomar veröffentlicht. Bis zum Commit darf ein abgebrochener
  Sicherungskandidat durch den tatsächlichen Vorgänger ersetzt werden. Nach dem
  Commit bleiben diese Bytes auch über die nächste normale `.bak`-Rotation
  hinaus erhalten. Der bisherige v1-Sicherungspfad bleibt bestehen. Kein
  Downgrade in derselben Datei; für einen früheren Host das unveränderte
  gesicherte Profil verwenden, keine v5-Datei mit einem früheren Writer öffnen.

## Auftrag an die Folgepakete

`DefineWithKind` legt neue Definitionen an, klassifiziert aber vorhandene Namen
oder Aliase nicht implizit um. `SetKind` ändert die Art bewusst über die Tag-ID
und kann mit der erwarteten Snapshot-Revision abgesichert werden. `CreateCustomKind`
und `RenameCustomKind` verwalten Namen getrennt von der ID. Der Desktop-Host
bietet entsprechende serialisierte Schreiboperationen; `PrivateTagKindCatalog`
liefert Beschriftung (auch als zugänglichen Namen), Icon und Theme-Ressource.
TA-05 baut seine atomare Übernahme auf der Store-Transaktion auf, nicht als
Folge einzelner öffentlicher Schreibaufrufe. TA-06 kann mit `ResolveId`,
`CustomKinds` und `TagsOfKind` auf einem unveränderlichen Snapshot arbeiten.
Hierarchie, gespeicherte Art-Filter und externe Abgleiche gehören nicht zu TA-04.

| Grenze | Default | Min | Max |
| --- | ---: | ---: | ---: |
| Private Tags | 1.024 | 256 | 20.000 |
| Tagdatei | 32 MiB | 8 MiB | 128 MiB |
| Archivfilter je Liste | 32 | 8 | 128 |
| Eigene Tag-Arten je Profil (`PrivateTagCustomKindLimit`) | 16 | 1 | 128 |

Eine Senkung des Artenlimits beschränkt nur das Anlegen neuer Arten. Sie entfernt
keine bestehenden Arten, Tag-Zuordnungen oder Filter. Der separate Dateideckel
gilt weiterhin für Wachstum.

## Performance-Abnahme

`TagsOfKind` erstellt den Art-Index erst beim ersten Bedarf auf einem v5-Snapshot,
einmal pro Snapshot und unabhängig von der Medienzahl. v1–v4 brauchen selbst
bei einer Art-Abfrage keinen Index. Der Standardpfad ruft `TagsOfKind` nicht auf;
die Migration erzeugt keinen Start-/Leerlaufjob und liest weder Medien noch das
Netz. `PrivateTagKindTests.KindLookupEvidenceOnTheSameVocabulary` protokolliert
kalte und warme Abfrage sowie Standard-ID-Suche mit und ohne typisiertes Dokument
auf 20.000 Definitionen (Zeit und Allokationen, keine Timing-Assertions). Werte
sind erst nach Ausführung im Integrationsslot belegt.
