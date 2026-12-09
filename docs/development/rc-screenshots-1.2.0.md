# Werbe-Screenshots für MeowChan 1.2.0

Die Aufnahme beginnt mit dem **finalen Linux-RC der Integration**. Der Runner verwendet dessen mitgelieferte Oberfläche und ein eigens aufgebautes, kuratiertes Wegwerfprofil. Die vorhandene [Render-Matrix](ui-render-matrix.md) und die [Release-Galerie mit Demo-Daten](release-gallery.md) bleiben eigene Läufe.

## Motive

| Nr. | Szene | Sprache | App-Fenster |
| --- | --- | --- | --- |
| 01 | /kot/ in Downloads, geöffnetes Foto mit aufgeklappter Inline-Antwort | EN | 1920 × 1080 |
| 02 | Danbooru-Galerie mit Info, Quell-Tags und Beitragskacheln | EN | 1920 × 1080 |
| 02-ko | Dieselbe Danbooru-Szene auf Koreanisch | KO | 1920 × 1080 |
| 03 | RPT-Nachtfoto aus Media in der Galerie mit Filmstreifen | EN | 1920 × 1080 |
| 04 | RPT in Downloads mit unterem Dock, Posts neben Medien und Inline-Antwort | DE | 900 × 920 |
| 05 | Download-Details mit dem Katzenbilderraster | EN | 1920 × 1080 |
| 06 | Lokales Album „Cats and cameras“, eine RPT-Kachel markiert | EN | 1920 × 1080 |
| 07 | Katzenporträt im Tag-Modus mit lokalen Tags, Favorit und Bewertung | RU | 1920 × 1080 |
| 08 | Plugins, Booru-Quellen mit Gelbooru.com ausgewählt | EN | 1920 × 1080 |
| 09 | e926-Raster mit Danbooru-Reiter daneben und gewähltem Treffer in Details | EN | 1920 × 1080 |
| 10 | RPT im vollständigen Archiv-Reader mit aktivem Suchtreffer | EN | 1920 × 1080 |
| 11 | Pausierter AIBooru-Watcher mit lokal gespeichertem Fund | EN | 1920 × 1080 |
| 12 | Vergleich des Katzenfotos mit einer halb so großen JPEG-Fassung | EN | 1920 × 1080 |

Alle Bilder sind **Dark Mode, 1×**. Die Auswahl `--tier 4`, `--tier 8` oder `--tier 12` enthält die jeweiligen ersten 4, 8 oder 12 nummerierten Motive und jeweils die koreanische Variante `02-ko`. Die Variante ist zusätzlich zum englischen Motiv 02 und kann separat aufgenommen werden. `--list` zeigt Reihenfolge, Maße, Sprachen und beide Captions ohne Start und ohne Schreibzugriff.

## Arbeitsbestand am finalen RC einfrieren

Der Runner erwartet das entpackte Linux-Bundle mit dem ausführbaren `MeowChan` unter `artifacts/` im eigenen Checkout. Auf Linux braucht er Bubblewrap mit verfügbaren User-/Netzwerk-Namespaces, Xvfb und xauth, Openbox, D-Bus, AT-SPI 2 mit GObject-Introspection, Xlib, `xdotool`, ImageMagick `import`, Fontconfig, Noto Sans CJK KR und Python 3 mit PyGObject und Pillow. Für die Vorbereitung kommen TigerVNC `x0vncserver` und ein VNC-Viewer mit Unix-Socket-Unterstützung hinzu.

```sh
scripts/ui/rc-screenshots.py --list --tier 4

scripts/ui/rc-screenshots.py --prepare --confirm-final-rc \
  --rc artifacts/rc-final/MeowChan --rc-id 'KENNUNG-DER-INTEGRATION' \
  --seed artifacts/rc-sfw-seed
```

Der zweite Aufruf wartet auf das reguläre Schließen von MeowChan. Er gibt den Befehl für den Viewer aus. Der Viewer verbindet sich über einen privaten Unix-Socket. Innerhalb der Sitzung liegt der Arbeitsbestand unter `/capture`. Wenn für Motiv 12 eine lokale JPEG-Kopie zu erstellen oder ein geprüftes Medium bereitzustellen ist, lässt sich die Datei auf dem Host im temporären Verzeichnis neben `runtime/` unter `media/` ablegen. In der App hat dieses Verzeichnis den Pfad `/capture/media`. Nach sauberem Beenden legt der Runner `profile/`, `downloads/`, `media/`, `cache/` und einen zum RC gehörenden Marker unter dem Seed-Pfad ab.

1. In der privaten App-Sitzung nur öffentliche, freigegebene Motive und neutrale lokale Daten verwenden. Für /kot/ das Board `/an/` und für Recent Photo Thread `/p/` wählen. Die Kandidaten aus dem Plan waren /an/ 5176115 mit Foto 5179475 und Antwort 5179555 sowie /p/ 4538649 mit Foto 4541923 und Antwort 4541943. Wenn der Katalog inzwischen eine andere Ausgabe enthält oder die Sichtung gegen eine Veröffentlichung spricht, den freigegebenen Ersatz samt Postpaar und Reader-Suchwort erfassen. Für die Inline-Ansichten müssen die Bildposts in den jüngsten 24 erfassten Beiträgen liegen.
2. Beide Threadzeilen in Downloads behalten, Post-Erfassung einschalten, Threadtext mit Antwortbezügen archivieren und die sichtbaren Originale speichern. Prüfen, ob Bild, Ausgangstext und direkte Antwort zusammenpassen. Die RPT-Nachtaufnahme im vollständigen Reader über das freigegebene Suchwort finden, ursprünglich `compression`.
3. Bilder beider Threads in „Cats and cameras“ aufnehmen. Für Motiv 07 beim Foto aus Motiv 01 zwei eigene lokale Tags anlegen, etwa „Кошка“ und „Портрет“, das Bild favorisieren und bewerten. Für Motiv 12 eine JPEG-Kopie mit halber Kantenlänge in einer eigenen lokalen Ordnerquelle unter `/capture/media` speichern, den Fotoindex füllen und den tatsächlichen Vergleichstreffer öffnen.
4. Vor der ersten Booru-Suche ausdrücklich **General only** bestätigen. Für Danbooru und AIBooru `cat rating:g` verwenden, für e926 `cat rating:s`. Die Oberfläche kann e926 Safe als normalisiertes **General** anzeigen. In Danbooru Seite 2 mit 20 Ergebnissen und Position 13/20 anstreben. Wenn das Motiv oder die Nachbarkacheln ungeeignet sind, die freigegebene Seite, Post-ID, Position und tatsächliche Trefferzahl erfassen. Sichtbare Quell-Tags, Großbild und sämtliche Kacheln prüfen.
5. Danbooru, e926 und AIBooru in eigenen Such-Tabs behalten. **Restore Booru searches on startup**, mindestens 20 gespeicherte Ergebnisse pro Tab und ein ausreichendes Vorschaubudget für den aktiven und die übrigen Tabs einstellen. Einen AIBooru-Watcher bis zum bestätigten General-Fund laufen lassen, den Fund tatsächlich speichern und den Watcher anschließend pausieren. Die Thread-Watches ebenfalls pausieren. In Plugins Gelbooru.com ausgeschaltet lassen.
6. Im finalen RC dieselbe Danbooru-Szene auch mit `ko` einstellen und vor der Aufnahme von einer koreanischsprachigen Person im UI-Kontext gegenlesen lassen. Navigations- und Bedienbegriffe, 정보, 등급, 일반, 출처 태그 und 게시물 sowie den Vorschauschutz prüfen. Erwartet sind vollständige Labels und korrekt gerenderte Hangul-Zeichen. Anbieternamen, Suchsyntax und Original-Tags dürfen ihre eigene Schreibweise behalten. Die interne Freigabereferenz in `koreanReview` eintragen. Prüfen, welche koreanischen Formulierungen die Integration tatsächlich in den RC aufgenommen hat.
7. Vor dem Einfrieren auf Veröffentlichungsrechte und SFW-Inhalte prüfen, einschließlich OP, sichtbarer Nachbarzeilen, Bildunterschriften, Filmstreifen und Kacheln. Bei der Auswahl personenbezogene Dateinamen, Gesichter, Handles, Tripcodes, Künstlernamen mit Personenbezug, GPS- und Kontodaten vermeiden. Archiv, Mediendateien und erhaltene Vorschauen zusammen einfrieren.

## Eingaben pro Szene

Das interne Aufnahmeprotokoll liegt standardmäßig als `artifacts/rc-sfw-seed/scenes.json`. Es enthält `schema: 1`, die gleiche `rc`-Kennung, `curatedSfw: true`, für 02-ko eine `koreanReview`-Freigabereferenz und das Objekt `scenes`. Der Runner liest nur die angewählten Rezepte. Dieses Beispiel zeigt die Form am historischen /kot/-Kandidaten. Titel, Auszug, Bildposition und SHA-256 müssen am RC aus dem freigegebenen Bestand übernommen werden.

```json
{
  "schema": 1,
  "rc": "KENNUNG-DER-INTEGRATION",
  "curatedSfw": true,
  "koreanReview": "Interne Freigabereferenz",
  "scenes": {
    "01": {
      "source": {
        "board": "an",
        "thread": "5176115",
        "title": "Eindeutiger Titel der sichtbaren /kot/-Zeile",
        "post": "5179475",
        "reply": "5179555",
        "replyText": "Eindeutiger sichtbarer Auszug der aufgeklappten Antwort"
      },
      "images": [
        {
          "key": "stage",
          "file": "downloads/kot/freigegebenes-foto.jpg",
          "sha256": "SHA-256-DES-BILDES",
          "rect": [1300, 360, 460, 310]
        }
      ]
    }
  }
}
```

IDs als Dezimalstrings angeben. Positions- und Maßangaben sind Zahlen. `source` landet im Manifest. Für Media-Szenen dort die Boards, Thread- und Post-IDs der sichtbaren Motive dokumentieren. Weitere Pflichtfelder und Bildprüfungen stehen hier.

| Szene | Felder in `source` | Weitere Eingaben und Referenzbilder |
| --- | --- | --- |
| 01, 04 | `board`, `thread`, `title`, `post`, `reply`, `replyText` | Das Foto als `stage`. |
| 02 | `label: Danbooru`, `query: cat rating:g`, `tab` (eindeutig sichtbarer Titel), `post`, `page`, `position`, `total` | `stage` und mindestens vier `hit…`-Kacheln aus mindestens zwei Reihen. `target` für Treffer beispielsweise `"BooruGalleryHit:POST-ID"`. |
| 02-ko | Quelle aus 02 | Optional pro Bildschlüssel `imageTargets` mit koreanischem `target` oder `rect`. Dateien und Prüfsummen kommen aus 02. |
| 03 | `label` und RPT-Identitäten | `fileLabel` für die gewählte Media-Kachel. `stage` und mindestens zwei Bilder aus dem Filmstreifen. |
| 05 | `board`, `thread`, `title`, `post` | `fileLabel` für die ausgewählte Katzenkachel. Mindestens vier `tile…`-Referenzen über zwei Reihen. |
| 06 | `label`, `album` | `fileLabel` für das ausgewählte RPT-Foto. Mindestens vier `tile…`-Referenzen aus beiden Threads über zwei Reihen. |
| 07 | `label` und /kot/-Identitäten | `fileLabel`, `tags` (bewusst angelegte Tags als Liste), `ratingLabel` (sichtbarer Text) und das Foto als `stage`. |
| 08 | `label`, `visibleSources` mit „Danbooru“, „Gelbooru.com“, „e621“, „e926“, „Konachan“, „yande.re“ | Die sechs Quellen müssen gemeinsam sichtbar sein. Fehlen Zeilen am RC, listet der Runner das Motiv zur Wiederholung. |
| 09 | `label: e926`, `query: cat rating:s`, `tab`, `alternateTab` (Danbooru), `post`, `page` | Gewählter Treffer als `stage`. |
| 10 | `board`, `thread`, `title`, `post`, `reply`, `replyText`, `search` | Suchtreffer muss auf den angegebenen Ausgangspost verweisen. |
| 11 | `label: AIBooru`, `query: cat rating:g`, `post`, `status` (gespeicherter Fund) | Mindestens ein Bild des gespeicherten Funds. |
| 12 | `label`, /kot/-Identitäten | `fileLabel`, `comparisonFileLabel`, `dimensions` als `[[Breite, Höhe], [halbeBreite, halbeHöhe]]`. Bilder müssen als `original` und `smaller` hinterlegt sein. |

Jedes Referenzbild bekommt einen eindeutigen `key`, seinen relativen Pfad im Seed und `sha256`. Ein über `target` bestimmter zugänglicher Bereich wird standardmäßig proportional eingepasst. Für bildfüllend beschnittene quadratische Kacheln `"fit": "cover"` verwenden. Wenn das Bild im Accessibility-Baum fehlt, `rect: [x, y, Breite, Höhe]` relativ zur oberen linken Kante des **App-Fensters** eintragen. `rect` umfasst die sichtbare Bildfläche inklusive ihres tatsächlichen Zuschnitts. Der Farbvergleich prüft das gerenderte Bild gegen die Referenz. Die SHA-256 bindet die Eingabedatei, die voll aufgelöste Lesbarkeit wird anschließend am PNG geprüft.

Szenen steuern die UI über AT-SPI und X11. Bei geänderten Selektoren lassen sich die benannten Schritte je Szene unter `selectors` auf die RC-Steuerelemente abbilden. Zum Beispiel adressiert `"replyButton": {"name": "Antwort 4541943 anzeigen", "role": "push button"}` die öffnende Aktion in Motiv 04. Unterstützt sind `id`, exakter `name`, `contains`, AT-SPI-`role` und `within` (ID oder Name eines Vorfahren). Mehrere Alternativen lassen sich als Liste angeben. Bei Abweichungen liefern `NN-controls.json` und die Schrittbezeichnung im Manifest die tatsächlich sichtbaren IDs, Texte und Bounds. Den korrigierten Schritt aus dem gleichen Seed erneut ausführen.

## Aufnahme und Freigabe

```sh
scripts/ui/rc-screenshots.py --confirm-final-rc \
  --rc artifacts/rc-final/MeowChan --rc-id 'KENNUNG-DER-INTEGRATION' \
  --seed artifacts/rc-sfw-seed --tier 12

scripts/ui/rc-screenshots.py --confirm-final-rc \
  --rc artifacts/rc-final/MeowChan --rc-id 'KENNUNG-DER-INTEGRATION' \
  --seed artifacts/rc-sfw-seed --scene 04 \
  --output artifacts/screenshots-1.2.0/retry-04
```

Standardausgabe ist `artifacts/screenshots-1.2.0/`. Für die Wiederholung ein frisches Ziel wählen, beispielsweise das oben gezeigte Unterverzeichnis. Mehrfaches `--scene` wählt mehrere Einzelmotive. Die App bekommt pro Motiv eine frische Kopie und explizit `--profile /capture/profile`. HOME, XDG-Verzeichnisse, Xvfb, Openbox und der Session- und Accessibility-Bus sind privat. Der Aufnahmeprozess läuft ohne Zugang zum Host-Netzwerk.

Der Runner wartet auf Szenenidentität, Fenstermaße und sichtbare Steuerelemente. In 01 und 04 muss der erwartete Text **innerhalb** der über die Antwort-ID geöffneten Karte erscheinen. 04 prüft zusätzlich die Lage der sichtbaren Downloadzeile oberhalb des Docks und des Mediums neben den Posts. In 02 prüft er das geladene Bild, die Infoleiste, die Quell-Tags und zwei Reihen geladene Kacheln. Die Booru-Galerie hält größere Samples nur im Arbeitsspeicher. Wenn nach dem Offline-Neustart ein zu kleines Vorschaubild, ein Warnhinweis oder ein Platzhalter zu sehen ist, erneut einen offline brauchbaren freigegebenen Treffer vorbereiten. In Motiv 12 prüft der Runner beide PNG-Bildbereiche gegen die zwei JPEG-Referenzen und die angezeigten Pixelmaße.

Ein erfolgreicher Schritt schreibt das stabil gerenderte App-Fenster als PNG. `manifest.json` führt RC-Kennung, Sprache, Theme, Maßstab, Maße, Quellen, die SHA-256 des kopierten Seed-Bestands und der Referenzmedien, beide Captions und den Szenenstatus. In Motiv 04 steht dort die tatsächliche Seite des Fotos. Die Basis `z120-int-r35` platziert das Split-Medium links, der finale RC gibt die Anordnung vor. Fehlgeschlagene Szenen stehen in `needsRepeat`, der Lauf liefert in diesem Fall Exitcode 1. Erfolgreich geschriebene Szenen stehen zunächst in `needsVisualReview`. Manifest, Logs und Accessibility-Bäume bleiben interne Evidenz.

Vor der Veröffentlichung jedes PNG bei 100 % auf Bildschärfe, lesbare und vollständige Beschriftungen, private Daten und sichtbare Bildnachbarn prüfen. In 02 und 02-ko besonders Tags, Auswahlrahmen und zwei Kachelreihen kontrollieren, in 04 die verschachtelte Antwortkarte und die Downloadzeile, in 07 die kyrillischen Labels und in 02-ko vollständige Hangul-Glyphen und die koreanischsprachige Freigabe. Die EN-/DE-Captions stehen außerhalb des App-Fensters.
