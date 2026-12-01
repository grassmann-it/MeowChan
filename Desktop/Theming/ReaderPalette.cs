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
        Read("Yotsuba"), Read("Yotsuba B"), Read("Futaba"), Read("Tomorrow"), Read("Photon")
    });

    private static ReaderPalette Read(string name)
    {
        var colors = ThemePresetColors.For(name);
        return new(name, Canvas: colors[nameof(Canvas)], Card: colors[nameof(Card)], Selected: colors[nameof(Selected)],
            Hover: colors[nameof(Hover)], Edge: colors[nameof(Edge)], Text: colors[nameof(Text)], Muted: colors[nameof(Muted)],
            Author: colors[nameof(Author)], Link: colors[nameof(Link)], Greentext: colors[nameof(Greentext)],
            Code: colors[nameof(Code)], Spoiler: colors[nameof(Spoiler)], Border: colors[nameof(Border)],
            OnLink: colors[nameof(OnLink)], Warning: colors[nameof(Warning)], Error: colors[nameof(Error)]);
    }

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
        foreach (var (key, hex) in Colors()) resources[key] = new SolidColorBrush(ThemeCustomization.ParseHex(hex));
        return resources;
    }
}
