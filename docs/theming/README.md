# MeowChan-Themes erstellen und teilen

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

## Beispiele importieren

Öffne **Einstellungen → Oberfläche → Eigene Themes → Theme importieren…** und prüfe den Entwurf in der Vorschau. Die Bibliothek speichert den Eintrag beim Übernehmen. Der v2-Export enthält die Metadaten und bei System-Themes beide Varianten. Teile reine Themes als `*.meowtheme.json` und Themes mit Paketdateien als `*.meowpack`.

| Datei | Inhalt |
| --- | --- |
| [Mint Dark (v1)](examples/v1-dark.meowtheme.json) | Feste dunkle Basis und ein Farb-Seed |
| [Iris Light (v1)](examples/v1-light.meowtheme.json) | Feste helle Basis und ein Farb-Seed |
| [Iris Light (v2)](examples/v2-light.meowtheme.json) | Einzelvariante mit Palettenalias und dezenten Schatten |
| [Neutral (v2)](theme-v2.example.json) | Beide Systemvarianten mit expliziten E0-Flächen |
| [Square Compact](examples/square-compact.meowpack) | Beide Systemvarianten, eckige Controls, kompakte Tabellen, IBM Plex Sans und Square Cat |

## Farbdateien in Version 1

Eine v1-Datei ist ein UTF-8-JSON-Objekt bis 32 KiB einschließlich eines optionalen BOM. Genau fünf Felder gehören zum Vertrag.

| Feld | Wert |
| --- | --- |
| `format` | `"meowchan-theme"` |
| `version` | Ganzzahl `1` |
| `name` | 1–80 Zeichen nach dem Trimmen, einzeilig und ohne Steuerzeichen |
| `base` | `"Dark"` oder `"Light"` in dieser Schreibweise |
| `seeds` | Objekt mit bekannten Farb-Seeds wie `Workspace.Accent`. `{}` übernimmt alle Farben der Basis. |

Farb-Seeds sind deckend. Der Leser akzeptiert `#RRGGBB` und die alte Schreibweise `#FFRRGGBB`. Der Export normalisiert zu `#RRGGBB` mit Großbuchstaben. Unbekannte oder doppelte Felder, unbekannte Seeds, abgeleitete Ressourcen und nicht deckende Farben führen zur Ablehnung. MeowChan bildet v1 beim Lesen intern auf den aktuellen Vertrag ab und schreibt die Quelldatei dabei nicht um. Der JSON-Export eines v1-Bibliothekseintrags ergibt wieder eine v1-Datei.

## Theme-Dateien in Version 2

`format` ist `meowchan-theme`. `version: 2` versioniert die Datei, `tokens: 1` bezeichnet den Token-Katalog und `meta.version` die Fassung des einzelnen Themes. `meta.id` bezeichnet das Paket unabhängig von der lokalen Bibliotheks-ID. In `meta` sind `id`, `name` und `version` Pflicht. `author`, `license` und `minApp` beschreiben Herkunft, Rechte und die vorgesehene Mindestversion. Die Bibliothek vergibt separate lokale IDs für den Theme-Eintrag und ein installiertes Paket. Bei Paketreferenzen gehört die Lizenz ins Manifest.

- **Einzelvariante.** Das Wurzelobjekt enthält `"base": "Dark"` oder `"base": "Light"` sowie die optionalen Theme-Abschnitte.
- **Systemvarianten.** `variants` enthält **beide** Objekte `Dark` und `Light`, auch wenn eines leer bleibt. Die Theme-Abschnitte stehen im jeweiligen Variantenobjekt. `assets` steht einmal im Wurzelobjekt und gilt für beide Varianten.

Fehlende Werte erben die eingebaute Basis der jeweiligen Variante. Nach der Theme-Variante gelten persönliche Einstellungen und zuletzt die Systemsignale. Reader-Farben aus `reader` werden bei persönlichem Reader-Farbschema **App-Theme** sichtbar. Andere Reader-Presets behalten ihre Farben.

| Abschnitt | Inhalt |
| --- | --- |
| `palette`, `colors` | Benannte deckende Farben und semantische `Workspace.*`-Seeds. Semi-/Ursa-Spiegel und Farbvarianten werden daraus abgeleitet. |
| `elevation`, `components` | Flächen E0–E5, Textrollen, Schattenprofil und die im Schema aufgeführten Komponentenhebel. Schatten gehören auf eigene Menü-, Popup-, Tooltip-, Toast- und Dialogflächen. |
| `shape` | Innere Radien (Standardrollen 2/4/6/8 DIP und Pill). `scale` reicht von 0 bis 1,50, Standard 1. Der Radius ist auf die halbe Elementhöhe begrenzt. `overrides.pill: "keep"` behält Pill-Formen. |
| `density` | `compact`, `normal` und `comfortable` verwenden die Standardfaktoren 0,85, 1,00 und 1,15. `scale` reicht von 0,80 bis 1,25. Tabellenrollen basieren auf 28/32/40 DIP, Trefferflächen bleiben mindestens 28 DIP groß und Titelleiste/Fußleiste bleiben bei 40 DIP. |
| `type` | `ui`, `reading` und `mono` verwenden `builtin`, `system`, `family` oder `bundled`. `family` nennt eine installierte Familie, `bundled` braucht eine `pack:fonts/…`-Referenz auf TTF/OTF und eine Schriftlizenz. `ui.scale` liegt zwischen 0,90 und 1,30, Standard 1. Die Theme- und die persönliche UI-Skalierung werden multipliziert. Das Ergebnis ist auf 150 % begrenzt. |
| `motion`, `surface` | `motion.scale` reicht von 0 bis 1,50, Standard 1. Die Animationsrichtlinie kann Bewegung unterdrücken. Übergänge bleiben bei höchstens 300 ms. `surface.tintHint` liegt zwischen 0,72 und 1,00. Der Hinweis setzt bei aktiviertem Fenstermaterial eine Untergrenze für die Tönung. |
| `reader`, `assets` | Reader-Hinweise (`AppTheme` und optionale Palettenaliase), Symbol- und Maskottchenreferenzen. `builtin:feather` wählt das eingebaute Icon-Set. |

`{palette.name}` referenziert in einer Stufe eine deckende Farbe derselben Variante. `colors` und `elevation` akzeptieren auch Farbwerte direkt. `reader.colors` verwendet Aliase. Der Export verwendet die aufgelösten Farbwerte dort, wo das Format direkte Farben erlaubt.

`surface.tintHint` kann die Deckkraft über den eingestellten Reglerwert anheben. Ohne Angabe gilt der Reglerwert als Ausgangspunkt. `1` verlangt eine vollständig deckende Fläche. Die Kontrastprüfung kann die Deckkraft weiter anheben. Bei reduzierter Transparenz oder Hochkontrast gilt die deckende Darstellung.

Das [JSON Schema](theme-v2.schema.json) beschreibt den kanonischen Vertrag. Abmessungen sind in DIP, Dauern in ms und Faktoren einheitenlos. Der Importer meldet unbekannte optionale Felder als Warnung. Doppelte Schlüssel, fehlende Aliasziele, Aliaszyklen, falsche Typen und Werte sowie verbotene Fensterfelder führen zu Fehlern mit Tokenpfad. Der Import prüft auch die JSON-Tiefe von höchstens 8, Formatversion, Datei- und Eintragsgrenzen und Paketpfade. Die Anwendung der Palette verlangt mindestens 4,5:1 Textkontrast. Grafik unter 3:1 führt zu einer Warnung. Bei einem dualen Theme müssen beide Varianten die Textprüfung bestehen, bevor die Laufzeit Palette und Tokens gemeinsam übernimmt. Felder, deren Darstellung noch aussteht, bleiben für den Export erhalten. Die Vorschau zeigt einen Hinweis.

Themes gestalten den Fensterinhalt. Außenfenster bleiben eckig, Titelleiste und Caption-Buttons gehören zu `WindowChrome`. macOS verwendet seine native Titelleiste mit Ampeln. Linux behält bei Bedarf den Systemtitel.

## Persönliche Theme-Einstellungen (TS-11)

Das Profil speichert persönliche Werte für Form, Dichte, Schrift und Reader in `Config.PersonalAppearance`. Sie gelten auch nach einem Themewechsel und lassen sich je Bereich zurücksetzen. Mit `null` gilt die Theme-Vorgabe. Form reicht von 0 bis 150 %, Dichte von 80 bis 125 %, Reader-Schriftgröße von 11 bis 24 DIP und Reader-Zeilenhöhe von 115 bis 185 %. Ein persönlicher Dichtefaktor oder eine persönliche Reader-Schriftgröße hat Vorrang vor `CompactDensity` bzw. `ReadingFontSize` (Klein, Normal und Groß mit 13, 15 und 18 DIP). Die persönliche Schriftwahl hat Vorrang vor der Schrift derselben Rolle im Theme.

## Theme-Pakete

Ein `.meowpack` ist ein ZIP-Archiv mit `manifest.json` und `theme.json` auf der obersten Ebene. `manifest.json` enthält `{"format":"meowchan-theme-pack","version":1}`. `theme.json` enthält ein Theme der Formatversion 2 mit Pflichtfeld `meta.license`. `meta.author` nennt den Urheber. Eigene Assets führen ihre Lizenz im jeweiligen Manifest. Eine Lizenzdatei kann beispielsweise als `LICENSE.txt` oder `LICENSE.md` beiliegen.

`pack:`-Referenzen beziehen sich auf Pfade ab der Wurzel des Archivs. Schriftreferenzen bezeichnen eine Datei, Symbol- und Maskottchenreferenzen eine Datei oder einen Ordner. `builtin:feather`, `builtin:mila` und `builtin:simba` bleiben im Export Referenzen auf die eingebauten Assets.

Zulässige Dateiendungen sind `.json`, `.png`, `.ttf`, `.otf`, `.txt` und `.md`. Das Archiv unterstützt gespeicherte und per Deflate komprimierte Einträge bis zu einem Verhältnis von 20:1 pro Eintrag. Relative Pfade verwenden ASCII-Buchstaben, Ziffern, Punkt, Unterstrich, Bindestrich und Schrägstrich. Verweise auf Elternordner, Links, kollidierende Pfade und unzulässige Dateitypen werden abgelehnt.

Unter **Oberfläche → Eigene Themes** öffnet **Theme importieren…** die Vorschau. **Übernehmen** installiert das Paket und wählt es aus. Im Profil liegt der unveränderte Paketinhalt unter `distribution/themes/<Paket-ID>/` und verwendet die Pfade aus dem ZIP. Die Bibliothek führt die lokal bearbeitete Theme-Variante. **Theme-Paket exportieren…** kombiniert deren Dokument mit den installierten Dateien. Für ein bislang eigenständiges Theme ohne Lizenzangabe fragt der Paketexport nach einer Lizenz. Mit **Theme exportieren…** lassen sich eigenständige Themes weiterhin als JSON weitergeben.

Der portable Einstellungsexport erhält Varianten, Metadaten und eingebaute Assets. Er entfernt lokale Paket-IDs und Verweise auf Symbole und Maskottchen aus dem Paket. Mitgelieferte Schriften werden zu lokalen Familienangaben mit den bisherigen Ausweichschriften. Beim Paketexport aus einem Profil, das mit einer älteren Einstellungsdatei eingerichtet wurde, gilt dieselbe Umwandlung für verbliebene Paketverweise ohne Paket-ID. Für die Übertragung der Originaldateien dient **Theme-Paket exportieren…** im Quellprofil.

Der Dateiimport ist der Austauschweg in 1.2.0. Der Marketplace für Theme-Pakete ist für 1.4.0 vorgesehen.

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

## Theme-Studio

Unter **Oberfläche › Farben anpassen** öffnet das Theme-Studio. Es hat sieben Tabs: Farben, Form & Dichte, Schrift, Tiefe & Material, Bewegung, Icons & Maskottchen und Reader. Rechts zeigt eine Vorschaukarte den Entwurf mit Schaltfläche, Fokusring, Tabelle, Dialog, Reader-Beitrag und Overlay. Sie zeichnet aus dem Entwurf und nicht aus dem, was das Fenster gerade zeigt.

| Regel | Verhalten |
| --- | --- |
| Entwurf | Jeder Wert liegt immer in seinen Grenzen. Nur Farben kann das Kontrasttor ablehnen. |
| Ablehnung | Der Satz unter **Übernehmen** nennt Variante, Textrolle, Fläche, gemessenes Verhältnis und die geforderten 4,5 : 1. **Kontrast korrigieren** verschiebt nur Farben, die das Tor ablehnt, gerade so weit, dass es sie annimmt. |
| Ausprobieren im Fenster | Farben folgen höchstens alle 120 ms, strukturelle Werte (Form, Schrift, Tiefe, Bewegung, Reader) höchstens alle 250 ms. Die Dichte folgt erst, wenn der Regler losgelassen wird. Solange das Tor den Entwurf ablehnt, ändert sich das laufende Fenster nicht. |
| Zurücknehmen | Abbrechen, Esc, Schließen und das Schließen des Besitzerfensters stellen Farben, Maße, Schrift, Tiefe, Bewegung, Reader-Schema sowie Maskottchen- und Icon-Wahl wieder her. Nach **Übernehmen** gilt der Entwurf als gespeichert. |
| Reihenfolge | Eingebaute Basis, Theme, persönliche Werte, Systemsignale. Das Studio schreibt nur die persönliche Ebene und verändert keine Themefarben. |

Jeder Tab ist eine eigene Datei (`ThemeColorsDialog.Tab*.cs`). Ein Dimensionspaket (TS-20 Form, TS-21 Dichte, TS-22 Schrift, TS-25 Bewegung, TS-30 Maskottchen, TS-31 Icons) erweitert nur seine Datei und schaltet sein Steuerelement über `ThemeStudioCapabilities` frei. Bis dahin sind Rundung, Dichtefaktor, Maskottchen und Icon-Paket sichtbar, aber gesperrt und nennen den Grund. Das eingebaute Icon-Set und die eingebauten Katzen bleiben der Standard. Die Geräteeinstellung aktiviert das Fenstermaterial. Ein Theme kann bei aktiviertem Material über `surface.tintHint` eine Mindesttönung angeben. Fensterrahmen, Titelleiste und Fensterknöpfe sind keine Tokens und bleiben eckig.

## Farben aus anderen Anwendungen

MeowChan 1.2.0 importiert Farbpaletten aus Base16/24, KDE (`.colors` oder die aktive Palette aus `kdeglobals`), VS Code (JSON/JSONC), Windows Terminal sowie GTK/libadwaita. Der Importbericht zeigt direkt übernommene, abgeleitete, für Kontrast angepasste und ausgelassene Werte. Der Farbimport übernimmt Paletten aus Desktop-Themes, während MeowChan den Fensterrahmen und die Titelleiste selbst verwaltet. Der OS-Akzent ist standardmäßig aus und kann als persönliche Einstellung zugeschaltet werden.

Fremd-JSON hat standardmäßig 256 KiB (32–2.048 KiB), der GTK-Scan standardmäßig 1 MiB (16 KiB–1 MiB). Beide Einstellungen stehen unter **Speicher und Grenzen**. VS Code-`include` erscheint im Bericht. Die Farben werden aus der gewählten Datei gelesen. Installierte GTK-Themes werden erst auf Anfrage gesucht. Beim manuellen GTK-Dateiimport bleiben `@import`-Anweisungen unberücksichtigt.

## Square Compact abnehmen

Im [entpackten Paket](examples/square-compact/) stehen die Quelldateien neben den [Credits und Lizenzangaben](examples/square-compact/LICENSE.txt). Die einfarbigen Icons verwenden Feather. Das Maskottchen enthält eigene transparente PNGs für Fenster und Infobereich. Installiere für die Abnahme **IBM Plex Sans Regular und SemiBold** auf beiden Testinstallationen. Weitergegeben wird der Familienname. [IBM Plex bei IBM](https://www.ibm.com/design/language/typography/typeface/)

1. Öffne Hauptfenster, Tabelle und Reader in einem Testprofil. Stelle persönliche Overrides für Form, Dichte, UI-Schrift und Maskottchen auf die Theme-Vorgabe. Probiere das Paket in der Live-Vorschau. Prüfe eckige Controls, 28-DIP-Tabellenzeilen im Kompakt-Preset, IBM Plex Sans und Square Cat in Hell und Dunkel.
2. Brich die Vorschau ab und vergleiche Fensterinhalt und persönliches Reader-Preset mit dem Ausgangszustand. Wiederhole mit Esc und Schließen. Prüfe mit einem ungültigen Entwurf, dass die sichtbare gültige Fassung erhalten bleibt.
3. Übernimm das Original, exportiere es als `.meowpack` und importiere dieses Paket in einem frischen Testprofil. Vergleiche beide Varianten, die Fontreferenz, beide Maskottchen-PNGs und die Angaben zu Lizenz und Urheber. Prüfe, dass Außenfenster, Titelleiste, Caption-Buttons und macOS-Ampeln ihrer Plattform-Vorgabe folgen.
4. Prüfe Hell und Dunkel bei 860, 900 und 1.440 DIP und 150 % Skalierung. Vergleiche besonders lange Beschriftungen in Deutsch und Russisch, Buttons, Fokus, Tabelle, Dialog, Reader-Post und Overlay. Vergleiche den Galerie- und Reader-Scroll-p95 gegen das Standardtheme mit demselben Inhalt und derselben Hardware.
5. Importiere je ein Base16-, KDE-, VS-Code- und GTK-Beispiel und prüfe Bericht und Textkontrast in derselben Oberfläche.

Die kombinierte Live-Abnahme setzt die Laufzeitanbindung für Radien, Dichte, Schrift und Paket-Maskottchen voraus. Wenn die Vorschau eine aufgeschobene Darstellung meldet, kann Square Cat separat unter **Maskottchen → Ein Bild für beide** und für die Infobereich-Slots geprüft werden. Verwende dafür die PNGs aus dem Paket und die Lizenz `CC0-1.0`.
