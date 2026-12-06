# MeowChan-Themeformat 2 und Token-Katalog 1

Der Desktop von MeowChan 1.2.0 verwendet den Token-Katalog 1. `DesignTokens.axaml` definiert die eingebauten Werte für Hell und Dunkel. `DesignTokenRuntime` stellt den aufgelösten Stand in den Avalonia-Ressourcen und als typisierte C#-Werte bereit.

| Bedarf | Avalonia-Ressource | C# |
| --- | --- | --- |
| Fläche, Text und Schatten | `Workspace.Elevation.E0` bis `.E5`, `Workspace.TextRole.*`, `Workspace.Elevation.E4.Shadow`, `Workspace.Elevation.E5.Shadow` | `tokens.Elevation.Surface(level)`, `tokens.Elevation.TextPrimary` |
| Schriftgröße, Zeilenhöhe und Gewicht | `Workspace.Type.Caption.*` bis `Workspace.Type.Display.*` | `tokens.Typography.For(role)` |
| Dauer und Kurve | `Workspace.Motion.*`, zum Beispiel `Workspace.Motion.NormalDuration` und `.NormalExitDuration` als `TimeSpan` | `tokens.Motion.Effective(role, MotionPolicy.DecorationsOff, exit: …)` |
| Raster, Innenradius und Bandmaß | `Workspace.Layout.*`, `Workspace.Shape.*` | `tokens.Layout`, `tokens.Shape` |

XAML bindet veränderliche Werte mit `DynamicResource`. C# erhält `tokens` über `DesignTokenRuntime.Current(ActualThemeVariant)`. Wer Werte im Code hält, aktualisiert sie beim Wechsel der Variante oder Einstellungen. Resolver und Dateizugriffe laufen beim Laden sowie bei einem Theme- oder Einstellungswechsel.

Die sechs Flächenrollen beginnen bei der Leinwand E0 und reichen bis zum modalen Dialog E5. E2 liefert dieselbe Farbe für Material und deckende Darstellung. E4 und E5 sind die einzigen Höhenrollen mit Schatten. E5 hat einen Scrim mit gerundet 45 % Deckkraft. `DesignTokenContract.PhysicalHairlineDip` liefert die DIP-Breite für ein physisches Pixel am jeweiligen DPI-Faktor. Das Fenster folgt `WindowChrome`. Die native macOS-Titelleiste behält ihre Ampeln und Ecken.

## Einstellungen unter Oberfläche

| Einstellung | Standard | Minimum | Maximum |
| --- | --- | --- | --- |
| Schriftgröße der Oberfläche | 100 % | 90 % | 150 % |
| Animationsdauer | 100 % | 0 % | 150 %, höchstens 300 ms je Übergang |
| Schatten für Überlagerungen | Standard | Aus | Standard |

Dezent halbiert Versatz, Unschärfe und Alpha der E4-/E5-Schatten. Bei Hochkontrast entfallen diese Schatten. Die Bewegungstokens verwenden 0, 80, 150 und 240 ms als Basis. Der Faktor für Austritte ist 0,7. Die bestehende Animationsrichtlinie kann dekorative Bewegung jederzeit unterdrücken. Der Reader behält seine persönliche Schriftgröße.

## JSON-Dateivertrag

`format` ist `meowchan-theme`. `version` versioniert die Datei, `tokens` den Katalog und `meta.version` das Paket. `meta.id` bezeichnet das Paket unabhängig von der Profil-ID. Ein Dokument verwendet `base` für eine einzelne Variante oder enthält unter `variants` sowohl `Dark` als auch `Light`. Fehlende Rollen erben den eingebauten Wert ihrer Variante.

Der [JSON-Dateivertrag](theme-v2.schema.json) beschreibt die kanonischen Felder und Einheiten. Das [Beispiel](theme-v2.example.json) enthält beide Varianten. Ein Theme mit beiden Varianten folgt der Systemdarstellung. Fehlende Theme-Werte erben die eingebaute Variante. Danach gelten persönliche Einstellungen und zuletzt die Systemsignale. Die persönliche UI-Skalierung und die Theme-Skalierung werden multipliziert. Das Ergebnis ist auf 150 % begrenzt.

`palette` enthält benannte, deckende Farben. `colors`, `elevation` und die Farbhinweise in `reader` können eine Palette-Farbe über `{palette.name}` referenzieren. Ein Verweis führt in einer Stufe zu einem Farbwert. Der kanonische Export erhält die aufgelösten Farben und alle bekannten Theme-Einstellungen. Eigene Farbpaletten des Readers sind persönliche Einstellungen. Theme-Hinweise für Reader-Rollen werden beim Farbschema **App-Theme** sichtbar.

`surface.tintHint` nennt die geringste Tönung, die ein Theme beim Fenster-Material verlangt; der Wert liegt immer **über** dem Regler der Person. Ohne diesen Abschnitt sagt das Theme nichts aus und der Regler gilt unverändert. `1` verlangt eine vollständig deckende Fläche, `0,72` bis `0,99` eine entsprechend deckendere Tönung. Die Kontrastprüfung kann die Tönung weiter anheben.

Unter **Oberfläche** importiert die Theme-Bibliothek `*.meowtheme.json` und zeigt den Entwurf vor dem Speichern an. Der Export eines v2-Themes enthält Metadaten und beide Varianten, falls vorhanden. Alte v1-Farbdateien bleiben auf eine Variante und 32 KiB begrenzt und werden weiterhin in v1 exportiert. Datei- und Profileinträge verwenden getrennte Paket- und Profil-IDs.

Unter **Speicher und Grenzen** gelten folgende Werte.

| Grenze | Standard | Minimum | Maximum |
| --- | ---: | ---: | ---: |
| v2-Manifest | 64 KiB | 16 KiB | 256 KiB |
| Farb- und Höheneinträge | 256 | 64 | 1.024 |
| Entpacktes Theme-Paket | 8 MiB | 1 MiB | 32 MiB |
| Schriftdateien insgesamt | 4 MiB | 1 MiB | 32 MiB |
| Einzelne Schriftdatei | 1.024 KiB | 128 KiB | 8.192 KiB |
| Anzahl der Schriftdateien | 12 | 1 | 12 |

Manifest- und Eintragsgrenzen gelten für neue Dateiimporte. Bibliothekseinträge bleiben bei einer späteren Absenkung erhalten. Import und Export eines Theme-Pakets prüfen die unkomprimierten Inhalte gegen die eingestellten Grenzen.

Unbekannte v2-Felder werden mit einer Warnung übergangen. Doppelte Schlüssel, unzulässige Fensterfelder, Aliase ohne Ziel, Aliaszyklen und Werte mit falschem Typ oder außerhalb der Grenzen führen zu einem Fehler mit Tokenpfad. Die Laufzeit prüft beide Varianten auf Textkontrast, bevor sie Palette und Tokens gemeinsam veröffentlicht.

## Personal overrides (TS-11)

Shape, density, font and reader choices of the user are stored in the profile (`Config.PersonalAppearance`), never inside a theme. They
sit above the selected theme variant, so switching from theme A to theme B keeps them; `null` means "the theme decides". Each of the four
areas (shape, density, font, reader) resets on its own. Bounds: shape 0-150 %, density 80-125 %, reader size 11-24 DIP, reader line height
115-185 %. `CompactDensity` and `ReadingFontSize` (Small/Normal/Large = 13/15/18 DIP) stay as they are and keep their meaning; a personal
density scale or reader size outranks them. Font names are stored but only applied once the font runtime of a later package reads them.

## Theme-Pakete

Ein `.meowpack` ist ein ZIP-Archiv mit `manifest.json` und `theme.json` auf der obersten Ebene. `manifest.json` enthält `{"format":"meowchan-theme-pack","version":1}`. `theme.json` enthält ein Theme der Formatversion 2 mit Pflichtfeld `meta.license`. `meta.author` nennt den Urheber. Beispielsweise kann eine Lizenzdatei unter `LICENSE.txt` oder `LICENSE.md` beigelegt werden.

`pack:`-Referenzen beziehen sich auf Pfade ab der Wurzel des Archivs. Schriftreferenzen bezeichnen eine Datei, Symbol- und Maskottchenreferenzen eine Datei oder einen Ordner. `builtin:feather`, `builtin:mila` und `builtin:simba` bleiben im Export Referenzen auf die eingebauten Assets. Schrift-, Symbol- und Maskottchendateien bleiben im Paket für die jeweiligen Laufzeitpakete erhalten.

Zulässige Dateiendungen sind `.json`, `.png`, `.ttf`, `.otf`, `.txt` und `.md`. Das Archiv unterstützt gespeicherte und per Deflate komprimierte Einträge bis zu einem Verhältnis von 20:1 pro Eintrag. Relative Pfade verwenden ASCII-Buchstaben, Ziffern, Punkt, Unterstrich, Bindestrich und Schrägstrich. Verweise auf Elternordner, Links, kollidierende Pfade und unzulässige Dateitypen werden abgelehnt.

Unter **Oberfläche → Eigene Themes** öffnet **Theme importieren…** die Vorschau. **Übernehmen** installiert das Paket und wählt es aus. Im Profil liegt der unveränderte Paketinhalt unter `distribution/themes/<Paket-ID>/` und verwendet die Pfade aus dem ZIP. Die Bibliothek führt die lokal bearbeitete Theme-Variante. **Theme-Paket exportieren…** kombiniert deren Dokument mit den installierten Dateien. Für ein bislang eigenständiges Theme ohne Lizenzangabe fragt der Paketexport nach einer Lizenz. Mit **Theme exportieren…** lassen sich eigenständige Themes weiterhin als JSON weitergeben.

Der portable Einstellungsexport erhält Varianten, Metadaten und eingebaute Assets. Er entfernt lokale Paket-IDs und Verweise auf Symbole und Maskottchen aus dem Paket. Mitgelieferte Schriften werden zu lokalen Familienangaben mit den bisherigen Ausweichschriften. Beim Paketexport aus einem Profil, das mit einer älteren Einstellungsdatei eingerichtet wurde, gilt dieselbe Umwandlung für verbliebene Paketverweise ohne Paket-ID. Für die Übertragung der Originaldateien dient **Theme-Paket exportieren…** im Quellprofil.

## Theme-Studio

Unter **Oberfläche › Farben anpassen** öffnet das Theme-Studio. Es hat sieben Tabs: Farben, Form & Dichte, Schrift, Tiefe & Material, Bewegung, Icons & Maskottchen und Reader. Rechts zeigt eine Vorschaukarte den Entwurf mit Schaltfläche, Fokusring, Tabelle, Dialog, Reader-Beitrag und Overlay. Sie zeichnet aus dem Entwurf und nicht aus dem, was das Fenster gerade zeigt.

| Regel | Verhalten |
| --- | --- |
| Entwurf | Jeder Wert liegt immer in seinen Grenzen. Nur Farben kann das Kontrasttor ablehnen. |
| Ablehnung | Der Satz unter **Übernehmen** nennt Variante, Textrolle, Fläche, gemessenes Verhältnis und die geforderten 4,5 : 1. **Kontrast korrigieren** verschiebt nur Farben, die das Tor ablehnt, gerade so weit, dass es sie annimmt. |
| Ausprobieren im Fenster | Farben folgen höchstens alle 120 ms, strukturelle Werte (Form, Schrift, Tiefe, Bewegung, Reader) höchstens alle 250 ms. Die Dichte folgt erst, wenn der Regler losgelassen wird. Solange das Tor den Entwurf ablehnt, ändert sich das laufende Fenster nicht. |
| Zurücknehmen | Abbrechen, Esc, Schließen und das Schließen des Besitzerfensters stellen Farben, Maße, Schrift, Tiefe, Bewegung, Reader-Schema sowie Maskottchen- und Icon-Wahl wieder her. Nach **Übernehmen** gilt der Entwurf als gespeichert. |
| Reihenfolge | Eingebaute Basis, Theme, persönliche Werte, Systemsignale. Das Studio schreibt nur die persönliche Ebene und verändert keine Themefarben. |

Jeder Tab ist eine eigene Datei (`ThemeColorsDialog.Tab*.cs`). Ein Dimensionspaket (TS-20 Form, TS-21 Dichte, TS-22 Schrift, TS-25 Bewegung, TS-30 Maskottchen, TS-31 Icons) erweitert nur seine Datei und schaltet sein Steuerelement über `ThemeStudioCapabilities` frei. Bis dahin sind Rundung, Dichtefaktor, Maskottchen und Icon-Paket sichtbar, aber gesperrt und nennen den Grund. Das eingebaute Icon-Set und die eingebauten Katzen bleiben der Standard. Material (Transluzenz) bleibt eine Geräteeinstellung und gehört nicht zum Theme. Fensterrahmen, Titelleiste und Fensterknöpfe sind keine Tokens und bleiben eckig.
Shape, density, font and reader choices of the user are stored in the profile (`Config.PersonalAppearance`), never inside a theme. They
sit above the selected theme variant, so switching from theme A to theme B keeps them; `null` means "the theme decides". Each of the four
areas (shape, density, font, reader) resets on its own. Bounds: shape 0-150 %, density 80-125 %, reader size 11-24 DIP, reader line height
115-185 %. `CompactDensity` and `ReadingFontSize` (Small/Normal/Large = 13/15/18 DIP) stay as they are and keep their meaning; a personal
density scale or reader size outranks them. Personal font choices take precedence over the font for the same role in the theme.

## Theme-Pakete

Ein `.meowpack` ist ein ZIP-Archiv mit `manifest.json` und `theme.json` auf der obersten Ebene. `manifest.json` enthält `{"format":"meowchan-theme-pack","version":1}`. `theme.json` enthält ein Theme der Formatversion 2 mit Pflichtfeld `meta.license`. `meta.author` nennt den Urheber. Beispielsweise kann eine Lizenzdatei unter `LICENSE.txt` oder `LICENSE.md` beigelegt werden.

`pack:`-Referenzen beziehen sich auf Pfade ab der Wurzel des Archivs. Schriftreferenzen bezeichnen eine Datei, Symbol- und Maskottchenreferenzen eine Datei oder einen Ordner. `builtin:feather`, `builtin:mila` und `builtin:simba` bleiben im Export Referenzen auf die eingebauten Assets.

Zulässige Dateiendungen sind `.json`, `.png`, `.ttf`, `.otf`, `.txt` und `.md`. Das Archiv unterstützt gespeicherte und per Deflate komprimierte Einträge bis zu einem Verhältnis von 20:1 pro Eintrag. Relative Pfade verwenden ASCII-Buchstaben, Ziffern, Punkt, Unterstrich, Bindestrich und Schrägstrich. Verweise auf Elternordner, Links, kollidierende Pfade und unzulässige Dateitypen werden abgelehnt.

Unter **Oberfläche → Eigene Themes** öffnet **Theme importieren…** die Vorschau. **Übernehmen** installiert das Paket und wählt es aus. Im Profil liegt der unveränderte Paketinhalt unter `distribution/themes/<Paket-ID>/` und verwendet die Pfade aus dem ZIP. Die Bibliothek führt die lokal bearbeitete Theme-Variante. **Theme-Paket exportieren…** kombiniert deren Dokument mit den installierten Dateien. Für ein bislang eigenständiges Theme ohne Lizenzangabe fragt der Paketexport nach einer Lizenz. Mit **Theme exportieren…** lassen sich eigenständige Themes weiterhin als JSON weitergeben.

### Schriften in Theme-Paketen

Die drei Rollen unter `type` heißen `ui`, `reading` und `mono`. Eine Rolle mit `source: "bundled"` gibt den Familiennamen aus der Schriftdatei, die Datei und ihre eigene Lizenz an. `faces` ergänzt weitere Schnitte derselben Familie. Die Paketlizenz in `meta.license` gilt unabhängig davon.

```json
{
  "ui": {
    "source": "bundled",
    "family": "Example Sans",
    "asset": "pack:fonts/ExampleSans-Regular.ttf",
    "license": "fonts/OFL.txt",
    "faces": [
      {"asset": "pack:fonts/ExampleSans-SemiBold.ttf", "license": "fonts/OFL.txt"}
    ]
  }
}
```

Jede Schriftdatei muss unter `fonts/` liegen und im Theme deklariert sein. Als Lizenz dient eine SPDX-Kennung oder der relative Pfad zu einer UTF-8-Lizenzdatei im Paket (`.txt` oder `.md`). Die Prüfung akzeptiert TrueType-SFNT (`.ttf`) und OpenType-CFF/CFF2 (`.otf`) mit passendem Familiennamen. Proprietäre Systemschriftfamilien werden als Paketdateien abgelehnt. Die App wählt die Schnitte für 400 und 600. Sie greift bei einem fehlenden Gewicht auf den nächstliegenden verfügbaren Schnitt zurück.

Die Vorschau prüft die Schriftmetriken, Grundzeichen und eine Probe der Anzeigesprache. Bei einem fehlenden Glyphen verwendet MeowChan die Schrift-Fallbackkette und zeigt einen Hinweis. Fehlt eine Datei, verwendet die betroffene Rolle Ersatzschriften. Beschädigte Schriften werden bei der Paketvorschau abgewiesen. Wird eine installierte Datei später unlesbar oder überschreitet sie ein abgesenktes Limit, bleibt der Bibliothekseintrag erhalten und die betroffene Rolle verwendet eine verfügbare Alternative.

## Symbolpakete (TS-31)

Ein Theme-Paket kann unter `assets.icons` mit `pack:icons` auf den Ordner `icons/` oder mit `pack:icons/icons.json` direkt auf dessen Manifest zeigen. In **Oberfläche → Symbolsatz** lässt sich der Satz des aktuellen Themes, das integrierte Feather oder ein bereits installiertes Symbolpaket wählen. Die persönliche Wahl gilt auch nach einem Themewechsel. Änderungen greifen in geöffneten Fenstern und in den nativen Menüs einschließlich des Tray-Menüs. Unter **Über → Mitwirkende** stehen Name, Urheber und Lizenz des aktiven Pakets.

Beispiel für `icons/icons.json`:

```json
{
  "format": "meowchan-icon-pack",
  "version": 1,
  "meta": {"id": "paper", "name": "Paper", "author": "Example", "license": "CC0-1.0"},
  "icons": {
    "search": {"file": "masks/search.png"},
    "check": {"path": "M3,8.5 L6.5,12 L13,4.5", "viewBox": 16, "strokeWidth": 1.5}
  }
}
```

- Stabile Rollen stehen im [Symbolkatalog](../../Desktop/Theming/IconCatalog.cs). Beispiele sind `search`, `check`, `chevron-down`, `heart-filled` und `star-half`. Die vorhandenen Namen `close`, `refresh` und `more` sind Aliase für `x`, `refresh-cw` und `more-horizontal`. Fehlende Rollen verwenden die integrierte Darstellung.
- PNG-Dateien liegen relativ zum Manifest und enthalten eine statische Graustufenmaske mit Transparenz. Die Oberfläche färbt die Deckkraftmaske mit dem jeweiligen Vordergrund ein. Der Laufzeitcache nutzt eine normierte Größe von 48 × 48 px, native Menübilder 24 × 24 px.
- Pfade unterstützen explizite absolute Befehle `M`, `L`, `Q`, `C` und `Z`. Der quadratische `viewBox` liegt zwischen 1 und 256, die Koordinaten darin. Eine positive Strichbreite bis zu einem Viertel der Kantenlänge zeichnet einen Strich mit runden Kappen und Verbindungen. Ohne Strichbreite wird die Fläche gefüllt. Pro Rolle sind bis zu 2.048 Pfadzeichen zulässig.
- Die Prüfung berücksichtigt die Silhouetten und Füllzustände der Herzen für Favoriten und der Sterne für Bewertungen. Dateipfade, doppelte Rollen, ungültige Masken und unzulässige Pfade werden beim Import vor der Installation abgewiesen.
- Unter **Speicher und Grenzen** begrenzt die maximale Kantenlänge die PNG-Quelle (Standard 128 px, Bereich 32–256 px). Der Symbolcache ist auf standardmäßig 8 MiB begrenzt (Bereich 2–32 MiB). Die bestehenden Manifest- und Paketgrenzen gelten auch für eingebettete Symbolpakete.
