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

`format` ist `meowchan-theme`. `version` versioniert die Datei, `tokens` den Katalog und `meta.version` das Paket. `meta.id` bezeichnet das Paket unabhängig von der Profil-ID. Ein Dokument hat `base` für eine Variante oder `variants.Dark` und/oder `variants.Light`. Fehlende Rollen erben den eingebauten Wert ihrer Variante.

Der [JSON-Dateivertrag](theme-v2.schema.json) beschreibt die kanonischen Felder und Einheiten. Das [Beispiel](theme-v2.example.json) enthält beide Varianten. Ein Theme mit beiden Varianten folgt der Systemdarstellung. Fehlende Theme-Werte erben die eingebaute Variante. Danach gelten persönliche Einstellungen und zuletzt die Systemsignale. Die persönliche UI-Skalierung und die Theme-Skalierung werden multipliziert. Das Ergebnis ist auf 150 % begrenzt.

`palette` enthält benannte, deckende Farben. `colors`, `elevation` und die Farbhinweise in `reader` können eine Palette-Farbe über `{palette.name}` referenzieren. Ein Verweis führt in einer Stufe zu einem Farbwert. Der kanonische Export erhält die aufgelösten Farben und alle bekannten Theme-Einstellungen. Eigene Farbpaletten des Readers sind persönliche Einstellungen. Theme-Hinweise für Reader-Rollen werden beim Farbschema **App-Theme** sichtbar.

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

Manifest- und Eintragsgrenzen gelten für neue Dateiimporte. Bibliothekseinträge bleiben bei einer späteren Absenkung erhalten. Die Paket- und Schriftgrenzen stehen dem Paketimport zur Prüfung der unkomprimierten Inhalte zur Verfügung. Schrift-, Symbol- und Maskottchenreferenzen werden im Format gespeichert. Solange die entsprechende Laufzeit fehlt, zeigt die Importvorschau dafür einen Hinweis und die App verwendet die eingebaute Darstellung.

Unbekannte v2-Felder werden mit einer Warnung übergangen. Doppelte Schlüssel, unzulässige Fensterfelder, Aliase ohne Ziel, Aliaszyklen und Werte mit falschem Typ oder außerhalb der Grenzen führen zu einem Fehler mit Tokenpfad. Die Laufzeit prüft beide Varianten auf Textkontrast, bevor sie Palette und Tokens gemeinsam veröffentlicht.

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
