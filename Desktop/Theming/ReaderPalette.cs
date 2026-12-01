using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Theming;

internal sealed record ReaderPalette(
    string Name, string Canvas, string Card, string Selected, string Hover, string Edge,
    string Text, string Muted, string Author, string Link, string Greentext,
    string Code, string Spoiler, string Border, string OnLink, string Warning, string Error)
{
    internal const string AppTheme = "AppTheme";

    internal static IReadOnlyList<ReaderPalette> Presets { get; } = Array.AsReadOnly(new ReaderPalette[]
    {
        new("Yotsuba", Canvas: "#FFFFEE", Card: "#F0E0D6", Selected: "#ECD1C3", Hover: "#F4DED4", Edge: "#8A695D",
            Text: "#49221C", Muted: "#64504A", Author: "#205634", Link: "#87251D", Greentext: "#455619",
            Code: "#F7E5D9", Spoiler: "#EED9C9", Border: "#806459", OnLink: "#FFFFEE", Warning: "#6A4400", Error: "#8B2439"),
        new("Yotsuba B", Canvas: "#EEF2FF", Card: "#D6DAF0", Selected: "#C3CEE9", Hover: "#CCD7F0", Edge: "#68789B",
            Text: "#182448", Muted: "#454C62", Author: "#235238", Link: "#283E82", Greentext: "#3D5319",
            Code: "#E2E6FA", Spoiler: "#C3CBE1", Border: "#5D6A8A", OnLink: "#F7F9FF", Warning: "#644200", Error: "#8A263B"),
        new("Futaba", Canvas: "#FFFFEE", Card: "#F5DBC8", Selected: "#EDD0AD", Hover: "#F3D6B8", Edge: "#8C6D59",
            Text: "#581A12", Muted: "#644B39", Author: "#226044", Link: "#76251B", Greentext: "#465512",
            Code: "#F9E6C9", Spoiler: "#E8CCAB", Border: "#805E48", OnLink: "#FFFFEE", Warning: "#694100", Error: "#842035"),
        new("Tomorrow", Canvas: "#1D1F21", Card: "#282A2E", Selected: "#353E4D", Hover: "#33363B", Edge: "#727980",
            Text: "#EAEAEA", Muted: "#B7BEC5", Author: "#99CF9A", Link: "#9CC6F1", Greentext: "#B5CD83",
            Code: "#212326", Spoiler: "#424951", Border: "#8E99A1", OnLink: "#1D1F21", Warning: "#F4CC78", Error: "#FFA599"),
        new("Photon", Canvas: "#EEEEEE", Card: "#DDDDDD", Selected: "#F1D4BD", Hover: "#E7DDD5", Edge: "#77706A",
            Text: "#292726", Muted: "#4F4A46", Author: "#245443", Link: "#8A3411", Greentext: "#41591B",
            Code: "#E7E5E2", Spoiler: "#D7CEC6", Border: "#6D665E", OnLink: "#FFFAF5", Warning: "#674400", Error: "#8F2638"),
    });

    internal static string Normalize(string? name) => Find(name)?.Name ?? AppTheme;

    internal static ReaderPalette? Find(string? name)
    {
        string? value = name?.Trim();
        foreach (ReaderPalette preset in Presets)
            if (string.Equals(preset.Name, value, StringComparison.OrdinalIgnoreCase)) return preset;
        return null;
    }

    internal static string Label(string preference) => preference == AppTheme ? Texts.T("settings.reader.palette.app") : preference;

    internal IReadOnlyDictionary<string, string> Colors() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Reader.Canvas"] = Canvas,
        ["Reader.Card"] = Card,
        ["Reader.Selected"] = Selected,
        ["Reader.Hover"] = Hover,
        ["Reader.HoverCard"] = Hover,
        ["Reader.Edge"] = Edge,
        ["Reader.Text"] = Text,
        ["Reader.Muted"] = Muted,
        ["Reader.Author"] = Author,
        ["Reader.Link"] = Link,
        ["Reader.Greentext"] = Greentext,
        ["Reader.Code"] = Code,
        ["Reader.Spoiler"] = Spoiler,
        ["Reader.Border"] = Border,
        ["Reader.OnLink"] = OnLink,
        ["Reader.Warning"] = Warning,
        ["Reader.Error"] = Error,
        ["Reader.Favorite"] = Error
    };

    internal ResourceDictionary CreateResources()
    {
        var resources = new ResourceDictionary();
        foreach (var (key, hex) in Colors()) resources[key] = new SolidColorBrush(Color.Parse(hex));
        return resources;
    }
}
