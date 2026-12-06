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

Der [JSON-Dateivertrag](theme-v2.schema.json) beschreibt die kanonischen Felder und Einheiten. Das [Beispiel](theme-v2.example.json) zeigt eine gemeinsame Paket-ID mit zwei Varianten. `palette` kann benannte Farben und Verweise wie `{palette.canvas}` enthalten. `elevation` und `colors` können dieselben Verweise nutzen. Der Parser löst sie einmalig auf. Der kanonische Export erhält die aufgelösten Werte.

`ThemeTokenDocumentFile` liest und schreibt dieses v2-Format für Desktop-Pakete und ordnet v1-Farbdateien im Speicher zu. Der vorhandene Dateidialog für Farbthemes verwendet weiterhin seinen v1-Vertrag. Familien-, Reader- und Asset-Hinweise bleiben deklarative Daten für die zugehörigen Theming-Pakete.

Dateigröße und Anzahl der Farb- und Flächentokens sind begrenzt. Die Vorgaben sind 64 KiB und 256 Einträge. Aufrufer können 16–256 KiB und 64–1024 Einträge vorgeben. Doppelte Schlüssel, unzulässige Fensterfelder, Aliase ohne Ziel, Aliaszyklen und Werte mit falschem Typ oder außerhalb der Grenzen führen zu einem Fehler mit Tokenpfad. Kontrastprüfungen folgen im Resolver. Ein fehlgeschlagener Variantenwechsel veröffentlicht keine Teilwerte. Alte Farbdateien behalten ihre bisherige 32-KiB-Grenze.
