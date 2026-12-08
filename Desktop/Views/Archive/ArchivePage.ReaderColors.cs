using Avalonia.Controls;
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class ArchivePage
{
    private string _readerColorPreference = ReaderPalette.AppTheme;
    private ReaderPalette? _readerPalette;
    private ResourceDictionary? _postColors;
    private ResourceDictionary? _quoteColors;

    private void InitializeReaderColorScheme()
    {
        // Follow live palette applies, visual-tree reattachments (including detached reader windows)
        // and theme changes so OS High Contrast suspends fixed classic palettes and restores them afterward.
        ThemeRuntime.FollowApplied(ReaderPostSurface, RefreshReaderColorScheme);
        ReaderPostSurface.AttachedToVisualTree += (_, _) => RefreshReaderColorScheme();
        ReaderPostSurface.ActualThemeVariantChanged += (_, _) => RefreshReaderColorScheme();
    }

    internal void ApplyReaderColorScheme(string preference)
    {
        _readerColorPreference = ReaderPalette.Normalize(preference);
        RefreshReaderColorScheme();
    }

    private void RefreshReaderColorScheme()
    {
        ReaderPalette? next = IsReaderHighContrastActive() ? null : ReaderPalette.Find(_readerColorPreference);
        if (next == _readerPalette) return;
        _readerPalette = next;
        _postColors = ReplaceReaderColors(ReaderPostSurface, _postColors, next);
        _quoteColors = ReplaceReaderColors(QuotePreviewCard, _quoteColors, next);
        ArchivePosts.Classes.Set("reader-classic", next != null);
    }

    private bool IsReaderHighContrastActive() =>
        TopLevel.GetTopLevel(ReaderPostSurface)?.Classes.Contains("high-contrast") == true
        || TopLevel.GetTopLevel(this)?.Classes.Contains("high-contrast") == true
        || EffectsEnvironment.ReadHighContrast();

    private static ResourceDictionary? ReplaceReaderColors(Control owner, ResourceDictionary? previous, ReaderPalette? palette)
    {
        ResourceDictionary? next = palette?.CreateResources();
        if (next != null) owner.Resources.MergedDictionaries.Add(next);
        if (previous != null) owner.Resources.MergedDictionaries.Remove(previous);
        return next;
    }
}
