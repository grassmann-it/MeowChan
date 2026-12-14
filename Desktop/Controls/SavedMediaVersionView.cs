using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

internal sealed class SavedMediaIntegrityBadge : Border
{
    private readonly string _defaultForeground;
    private IDisposable? _foregroundBinding;

    internal SavedMediaIntegrityBadge(string name, string foreground = "Workspace.Muted")
    {
        _defaultForeground = foreground;
        Name = name;
        Background = Brushes.Transparent;
        VerticalAlignment = VerticalAlignment.Center;
        IsVisible = false;
        Child = CommandBindings.IconFromKey("shield", size: 12, deferMask: true);
        BindForeground(foreground);
    }

    internal void SetOverlayInk(bool overlay) => BindForeground(overlay ? "Workspace.OnMediaOverlayScrim" : _defaultForeground);

    private void BindForeground(string resourceKey)
    {
        _foregroundBinding?.Dispose();
        _foregroundBinding = this.Bind(TextElement.ForegroundProperty, new DynamicResourceExtension(resourceKey));
    }

    internal void Describe(bool differentVersion, string? providerWarning = null)
    {
        string? warning = differentVersion ? Texts.T("archive.savedVersionMismatch") : providerWarning;
        IsVisible = warning != null;
        ToolTip.SetTip(this, warning);
        AutomationProperties.SetName(this, warning);
    }
}

internal static class SavedMediaVersionSelector
{
    internal static ComboBox? Create(GalleryEntry? entry, Action<GalleryEntry> select)
    {
        if (entry?.AttachmentResolution?.SavedVersions is not { Count: > 1 } versions) return null;
        string title = Texts.T("archive.savedVersionSelect");
        ComboBox picker = new()
        {
            Name = "SavedMediaVersionSelector",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = title,
            ItemsSource = versions.Select(version =>
                $"{Path.GetFileName(version.Asset.Path)} · {SizeText.Format(version.Asset.Length)} · {version.Asset.Sha256[..Math.Min(8, version.Asset.Sha256.Length)]}").ToArray(),
            SelectedIndex = versions.ToList().FindIndex(version =>
                version.Snapshot.Directory == entry.Key.Directory && version.Asset.AssetId == entry.Key.AssetId)
        };
        AutomationProperties.SetName(picker, title);
        ToolTip.SetTip(picker, title);
        picker.SelectionChanged += (_, _) =>
        {
            int index = picker.SelectedIndex;
            if (index >= 0 && index < versions.Count) select(entry.WithSavedVersion(versions[index]));
        };
        return picker;
    }
}
