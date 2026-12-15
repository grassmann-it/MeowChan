using System;
using MeowChan.Desktop.Theming;

namespace MeowChan;

// TS-40: the theme studio shows a reader colour scheme in the open reader while it is tried, and puts the saved one back on cancel.
public partial class MainWindow
{
    private Action<string?>? _studioReaderScheme;

    private void AttachThemeStudioLive()
    {
        _studioReaderScheme = scheme => _archivePage?.ApplyReaderColorScheme(scheme ?? _config.ReaderColorScheme);
        ThemeStudioLive.ReaderScheme += _studioReaderScheme;
    }

    private void DetachThemeStudioLive()
    {
        if (_studioReaderScheme != null) ThemeStudioLive.ReaderScheme -= _studioReaderScheme;
        _studioReaderScheme = null;
    }
}
