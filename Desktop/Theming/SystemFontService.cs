using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Event-driven coordinator for the opt-in system UI font (UIX-16). While <see cref="Config.UseSystemFont"/> is off it holds no
/// subscription and does no work (<see cref="ReaderFonts.SystemUiFamilies"/> stays null). On Linux the XDG portal supplies the desktop font
/// and its changes; Windows and macOS use the platform default. Reading text keeps Noto Sans; only the interface font changes.
/// </summary>
internal static class SystemFontService
{
    private static bool _enabled;
    private static LinuxAppearancePortal? _portal;
    private static string? _gnomeFont, _kdeFont;

    /// <summary>Test seam for the platform default family; production reads the font manager.</summary>
    internal static Func<string?>? PlatformDefaultForTests { get; set; }

    internal static bool IsEnabled => _enabled;

    /// <summary>Turns the option on or off; safe to call repeatedly on the UI thread.</summary>
    internal static void Configure(bool enabled)
    {
        if (!enabled)
        {
            Shutdown();
            return;
        }
        if (!_enabled)
        {
            _enabled = true;
            if (OperatingSystem.IsLinux() && PlatformDefaultForTests == null)
            {
                _portal = new LinuxAppearancePortal(readAccent: false, readFont: true, OnPortalUpdated);
                _portal.Start();
            }
        }
        Publish();
    }

    internal static void Shutdown()
    {
        bool hadState = _enabled || ReaderFonts.SystemUiFamilies != null;
        _enabled = false;
        _portal?.Dispose();
        _portal = null;
        _gnomeFont = _kdeFont = null;
        if (hadState) Publish();
    }

    private static void Publish()
    {
        string? families = _enabled
            ? SystemFontPolicy.Families(PlatformManners.CurrentDesktop, _gnomeFont, _kdeFont, PlatformDefaultForTests is { } probe ? probe() : DefaultFamily())
            : null;
        if (string.Equals(ReaderFonts.SystemUiFamilies, families, StringComparison.Ordinal)) return;
        ReaderFonts.SystemUiFamilies = families;
        if (Application.Current is { } application) ReaderFonts.Apply(application, Texts.Language);
    }

    private static string? DefaultFamily()
    {
        try { return FontManager.Current.DefaultFontFamily.Name; }
        catch (Exception) { return null; }
    }

    private static void OnPortalUpdated(LinuxPortalAppearance appearance)
    {
        void Update()
        {
            if (!_enabled) return;
            _gnomeFont = appearance.GnomeFontName;
            _kdeFont = appearance.KdeFontName;
            Publish();
        }
        if (Dispatcher.UIThread.CheckAccess()) Update();
        else Dispatcher.UIThread.Post(Update);
    }
}
