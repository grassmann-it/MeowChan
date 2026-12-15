using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private const string FitWidthCommand = "gallery.fit-width";
    private const string FitHeightCommand = "gallery.fit-height";
    private const string FitFillCommand = "gallery.fit-fill";
    private static readonly (GalleryFitMode Mode, string CommandId)[] FitCommands =
    {
        (GalleryFitMode.Fit, "gallery.fit"),
        (GalleryFitMode.Width, FitWidthCommand),
        (GalleryFitMode.Height, FitHeightCommand),
        (GalleryFitMode.Fill, FitFillCommand)
    };

    private GalleryFitPreferences _fitPreferences = new();
    private double _fitScrollPosition;

    internal event Action<GalleryFitMode>? FitModeChanged;
    internal event Action<bool, int>? FitEnlargementChanged;

    private void SelectFitEnlargement(bool limited, int percent)
    {
        if (!CanSelectImageFitMode || EffectiveFitMode == GalleryFitMode.Fill) return;
        GalleryFitPreferences next = _fitPreferences with { Limit = limited, MaxUpscalePercent = percent };
        if (next == _fitPreferences) return;
        ConfigureFit(next);
        if (!_manualZoom) AnnounceView(zoom: true);
        FitEnlargementChanged?.Invoke(limited, _fitPreferences.MaxUpscalePercent);
    }

    /// <summary>Applies the saved image fit mode and enlargement limit.</summary>
    internal void ConfigureFit(GalleryFitPreferences preferences)
    {
        preferences = preferences with { MaxUpscalePercent = GalleryFitPreferences.ClampPercent(preferences.MaxUpscalePercent) };
        if (_fitPreferences == preferences) return;
        bool modeChanged = _fitPreferences.Mode != preferences.Mode;
        _fitPreferences = preferences;
        RefreshFitModeRows();
        if (_info == null) return;
        if (modeChanged)
        {
            _fitScrollPosition = 0;
            Fit(retry: false);
        }
        else FitIfAutomatic();
    }

    private GalleryFitMode EffectiveFitMode => _entry?.Kind == SavedMediaKind.Video ? GalleryFitMode.Fit : _fitPreferences.Mode;
    private double? FitUpscaleCap => _fitPreferences.MaxUpscale(DisplayScale);
    private bool CanSelectImageFitMode => _info != null && _entry?.Kind != SavedMediaKind.Video && !_mediaFailed;

    private void SelectFitMode(GalleryFitMode mode)
    {
        bool hasGeometry = CurrentGeometry != null;
        if (mode != GalleryFitMode.Fit && (!hasGeometry || !CanSelectImageFitMode))
        {
            RefreshFitModeRows();
            return;
        }
        bool changed = _fitPreferences.Mode != mode;
        if (changed) _fitPreferences = _fitPreferences with { Mode = mode };
        _fitScrollPosition = 0;
        if (hasGeometry)
        {
            Fit(retry: true);
            AnnounceView(zoom: true);
        }
        RefreshFitModeRows();
        if (changed) FitModeChanged?.Invoke(mode);
    }

    private bool RouteFitModeKey(KeyEventArgs e)
    {
        foreach (var (mode, commandId) in FitCommands)
        {
            if (!CommandBindings.Matches(e, commandId)) continue;
            SelectFitMode(mode);
            e.Handled = true;
            return true;
        }
        return false;
    }

    private static string FitModeLabel(GalleryFitMode mode) => mode switch
    {
        GalleryFitMode.Width => CommandCatalog.Label(FitWidthCommand),
        GalleryFitMode.Height => CommandCatalog.Label(FitHeightCommand),
        GalleryFitMode.Fill => CommandCatalog.Label(FitFillCommand),
        _ => Texts.T("gallery.fit")
    };

    /// <summary>Preloading uses a viewport-sized buffer to budget the unknown neighbors.</summary>
    internal GalleryDecodeRequest.Fit PreloadFitRequest
    {
        get
        {
            Size available = GetFitViewport();
            return new(available.Width * DisplayScale, available.Height * DisplayScale);
        }
    }

    private Size GetFitViewport()
    {
        Size available = _viewport.Bounds.Size;
        if (available.Width <= 0 || available.Height <= 0)
            available = TopLevel.GetTopLevel(this)?.ClientSize ?? new Size(1280, 720);
        return available;
    }

    private GalleryDecodeRequest.Fit CurrentFitRequest(int? initialRotation = null)
    {
        Size available = GetFitViewport();
        double scale = DisplayScale;
        // The decoder also limits Fit buffers to the source size and pixel budget.
        (double width, double height) = GalleryViewGeometry.FitBounds(
            available.Width * scale, available.Height * scale, _fitPreferences.Mode);
        bool fill = _fitPreferences.Mode == GalleryFitMode.Fill;
        return GalleryRotation.IsQuarterTurn(initialRotation ?? _rotation) ? new(height, width, fill) : new(width, height, fill);
    }

    private bool RouteFitScrollKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || CurrentGeometry is not { } geometry) return false;
        double pages = e.Key switch
        {
            Key.PageUp => -1,
            Key.PageDown => 1,
            Key.Left when geometry.ScrollsHorizontally => -0.1,
            Key.Right when geometry.ScrollsHorizontally => 0.1,
            Key.Up when !geometry.ScrollsHorizontally => -0.1,
            Key.Down when !geometry.ScrollsHorizontally => 0.1,
            _ => 0
        };
        if (pages == 0 || !ScrollFitImage(geometry, pages)) return false;
        e.Handled = true;
        return true;
    }

    private void MoveOrScrollFit(KeyEventArgs e, string commandId, int direction)
    {
        // The default arrows scroll along the fitted axis when it overflows.
        // A saved navigation shortcut keeps its assigned action.
        bool assigned = ShortcutService.CurrentSection is { IsEditable: true } bindings && bindings.HasOverride(commandId);
        if (assigned || _filmstrip.IsKeyboardFocusWithin || _spreadStage.IsVisible || !RouteFitScrollKey(e))
            Move(ReadingKeyDirection(e, direction));
    }

    private bool ScrollFitImage(GalleryViewGeometry geometry, double pages)
    {
        double limit = geometry.FitScrollLimit(_zoom);
        if (_manualZoom || !CanSelectImageFitMode || !double.IsFinite(pages) || limit <= 0) return false;
        double length = geometry.ScrollsHorizontally ? geometry.ViewportWidth : geometry.ViewportHeight;
        double current = geometry.FitScrollPan(Placement);
        double pan = Math.Clamp(current - pages * length, -limit, limit);
        if (pan == current) return false;
        Adopt(geometry.WithFitScrollPan(Placement, pan));
        ApplyPan();
        return true;
    }

    /// <summary>
    /// P-065: back at an automatic fit, the full-resolution detail decode is no longer drawn at more than the fit buffer's sharpness,
    /// so it is given back (to the shared cache or disposed) once the fit buffer covers the current fit target. Zooming in again
    /// decodes the detail anew. A manual zoom, an animation or a fit buffer that does not cover the target keeps the detail.
    /// </summary>
    private void ReleaseDetailAtFit()
    {
        if (_manualZoom || _highBitmap is not { } high || _fitBitmap is not { } fit || _info is not { } info || _gif != null) return;
        if (!GalleryFitTarget.Covers(fit.PixelSize, GalleryFitTarget.Calculate(info, CurrentFitRequest()))) return;
        _highBitmap = null;
        // Once the detail is gone, the next manual zoom must be able to request Original again.
        // A sufficient fit buffer can leave the last requested decode unchanged.
        if (_desiredDecode is GalleryDecodeRequest.Original) _desiredDecode = null;
        // ApplyTransform may already have shown the spread using the detail bitmap. Switch both consumers before release.
        _image.Source = fit;
        PresentSpreadStage();
        DisposeBitmap(high, _entry?.Key, _navigationId, AssociationRevision, published: true);
    }
}
