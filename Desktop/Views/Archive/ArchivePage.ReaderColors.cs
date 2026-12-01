using Avalonia.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class ArchivePage
{
    private ReaderPalette? _readerPalette;
    private ResourceDictionary? _postColors;
    private ResourceDictionary? _quoteColors;

    internal void ApplyReaderColorScheme(string preference)
    {
        ReaderPalette? next = ReaderPalette.Find(preference);
        if (next == _readerPalette) return;
        _readerPalette = next;
        _postColors = ReplaceReaderColors(ReaderPostSurface, _postColors, next);
        _quoteColors = ReplaceReaderColors(QuotePreviewCard, _quoteColors, next);
        ArchivePosts.Classes.Set("reader-classic", next != null);
    }

    private static ResourceDictionary? ReplaceReaderColors(Control owner, ResourceDictionary? previous, ReaderPalette? palette)
    {
        ResourceDictionary? next = palette?.CreateResources();
        if (next != null) owner.Resources.MergedDictionaries.Add(next);
        if (previous != null) owner.Resources.MergedDictionaries.Remove(previous);
        return next;
    }
}
