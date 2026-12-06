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

Öffne **Einstellungen → Oberfläche → Eigene Themes → Theme importieren…** und prüfe den Entwurf in der Vorschau. Die Bibliothek speichert den Eintrag beim Übernehmen. Teile reine Themes als `*.meowtheme.json` und Themes mit Paketdateien als `*.meowpack`.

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

`format` ist `meowchan-theme`. `version: 2` versioniert die Datei, `tokens: 1` bezeichnet den Token-Katalog und `meta.version` die Fassung des einzelnen Themes. `meta.id` bezeichnet das Paket unabhängig von der lokalen Bibliotheks-ID. In `meta` sind `id`, `name` und `version` Pflicht. `author`, `license` und `minApp` beschreiben Herkunft, Rechte und die vorgesehene Mindestversion. Bei Paketreferenzen gehört die Lizenz ins Manifest.

- **Einzelvariante.** Das Wurzelobjekt enthält `"base": "Dark"` oder `"base": "Light"` sowie die optionalen Theme-Abschnitte.
- **Systemvarianten.** `variants` enthält **beide** Objekte `Dark` und `Light`, auch wenn eines leer bleibt. Die Theme-Abschnitte stehen im jeweiligen Variantenobjekt. `assets` steht einmal im Wurzelobjekt und gilt für beide Varianten.

Fehlende Werte erben die eingebaute Basis der jeweiligen Variante. Nach der Theme-Variante gelten persönliche Einstellungen und zuletzt die Systemsignale. Reader-Farben aus `reader` werden bei persönlichem Reader-Farbschema **App-Theme** sichtbar. Andere Reader-Presets behalten ihre Farben.

| Abschnitt | Inhalt |
| --- | --- |
| `palette`, `colors` | Benannte deckende Farben und semantische `Workspace.*`-Seeds. Semi-/Ursa-Spiegel und Farbvarianten werden daraus abgeleitet. |
| `elevation`, `components` | Flächen E0–E5, Textrollen, Schattenprofil und die im Schema aufgeführten Komponentenhebel. Schatten gehören auf eigene Menü-, Popup-, Tooltip-, Toast- und Dialogflächen. |
| `shape` | Innere Radien (Standardrollen 2/4/6/8 DIP und Pill). `scale` reicht von 0 bis 1,50, Standard 1. Der Radius ist auf die halbe Elementhöhe begrenzt. `overrides.pill: "keep"` behält Pill-Formen. |
| `density` | `compact`, `normal` und `comfortable` verwenden die Standardfaktoren 0,85, 1,00 und 1,15. `scale` reicht von 0,80 bis 1,25. Tabellenrollen basieren auf 28/32/40 DIP, Trefferflächen bleiben mindestens 28 DIP groß und Titelleiste/Fußleiste bleiben bei 40 DIP. |
| `type` | `ui`, `reading` und `mono` verwenden `builtin`, `system`, `family` oder `bundled`. `family` nennt eine installierte Familie, `bundled` braucht zusätzlich eine `pack:`-Referenz auf TTF/OTF. `ui.scale` liegt zwischen 0,90 und 1,30, Standard 1. Zusammen mit der persönlichen Textgröße ergibt sich höchstens 150 %. |
| `motion`, `surface` | `motion.scale` reicht von 0 bis 1,50, Standard 1. Die Animationsrichtlinie kann Bewegung unterdrücken. Übergänge bleiben bei höchstens 300 ms. `surface.tintHint` liegt zwischen 0,72 und 1,00. Der Hinweis wirkt bei aktiviertem Material unter der Kontrastprüfung. |
| `reader`, `assets` | Reader-Hinweise (`AppTheme` und optionale Palettenaliase), Symbol- und Maskottchenreferenzen. `builtin:feather` wählt das eingebaute Icon-Set. |

`{palette.name}` referenziert in einer Stufe eine deckende Farbe derselben Variante. `colors` und `elevation` akzeptieren auch Farbwerte direkt. `reader.colors` verwendet Aliase. Der Export verwendet die aufgelösten Farbwerte dort, wo das Format direkte Farben erlaubt.

Das [JSON Schema](theme-v2.schema.json) beschreibt den kanonischen Vertrag. Abmessungen sind in DIP, Dauern in ms und Faktoren einheitenlos. Der Importer meldet unbekannte optionale Felder als Warnung und prüft zusätzlich doppelte Schlüssel, Aliasziele und -zyklen, die JSON-Tiefe von höchstens 8, Datei- und Eintragsgrenzen, Paketpfade und Kontrast. Falsche Typen und Werte, verbotene Fensterfelder und höhere Formatversionen führen zur Ablehnung. Die Anwendung der Palette verlangt mindestens 4,5:1 Textkontrast. Grafik unter 3:1 führt zu einer Warnung. Bei einem dualen Theme müssen beide Varianten die Textprüfung bestehen. Felder, deren Darstellung noch aussteht, bleiben für den Export erhalten. Die Vorschau zeigt einen Hinweis.

Themes gestalten den Fensterinhalt. Außenfenster bleiben eckig, Titelleiste und Caption-Buttons gehören zu `WindowChrome`. macOS verwendet seine native Titelleiste mit Ampeln. Linux behält bei Bedarf den Systemtitel.

## Paketdateien

Ein `.meowpack` ist ein ZIP mit `manifest.json` (`format: "meowchan-theme-pack"`, `version: 1`) und `theme.json` (Themeformat 2) an der Wurzel. Die Nutzdateien liegen unter denselben relativen Pfaden im ZIP und im entpackten Profilordner. Die Endungen `.json`, `.png`, `.ttf`, `.otf`, `.txt` und `.md` sind zulässig. Verwende reguläre Dateien, relative Pfade und höchstens 20:1 Kompression je Eintrag. Der Import lehnt Pfadausbrüche und Symlinks ab. Gib die Lizenz in `theme.json` sowie bei eigenen Assets in deren Manifest an. Eingebaute Katzen werden beim Teilen referenziert, ihre Fotos bleiben in der App.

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

Manifest- und Eintragsgrenzen gelten für neue Dateiimporte. Bibliothekseinträge bleiben bei einer späteren Absenkung erhalten. Die Paket- und Schriftgrenzen gelten für den unkomprimierten Inhalt.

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
