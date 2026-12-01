using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Xml;
using System.Xml.Linq;

namespace MeowChan.Desktop.Theming;

/// <summary>Reads the fixed presets from WorkspaceStyles without an Application or a filesystem path.</summary>
internal static class ThemePresetColors
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";
    private static readonly XName Key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
    private static readonly FrozenDictionary<string, FrozenDictionary<string, string>> Presets = Read();

    internal static IReadOnlyDictionary<string, string> For(string preset) => Presets[preset];

    private static FrozenDictionary<string, FrozenDictionary<string, string>> Read()
    {
        using var stream = typeof(ThemePresetColors).Assembly.GetManifestResourceStream("MeowChan.WorkspaceStyles.axaml")
            ?? throw new InvalidOperationException("The embedded workspace styles are missing.");
        using var reader = XmlReader.Create(stream);
        while (reader.ReadToFollowing("ResourceDictionary", Avalonia.NamespaceName))
        {
            if (reader.GetAttribute(Key.LocalName, Key.NamespaceName) != "Workspace.PresetColors") continue;
            var presets = (XElement)XNode.ReadFrom(reader);
            return presets.Elements(Avalonia + "ResourceDictionary").ToFrozenDictionary(preset => (string)preset.Attribute(Key)!,
                preset => preset.Elements(Avalonia + "Color").ToFrozenDictionary(color => (string)color.Attribute(Key)!,
                    color => color.Value.Trim(), StringComparer.Ordinal), StringComparer.Ordinal);
        }
        throw new InvalidOperationException("Workspace.PresetColors is missing from the workspace styles.");
    }
}
