using System;
using Avalonia;
using Avalonia.Input;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>Workspace views that host a bottom dock in 1.2.0 (Reader follows in 1.3).</summary>
internal enum BottomDockViewKind { Downloads, Archive, Media, Gallery }

/// <summary>
/// Configurable bounds of the bottom dock (default, minimum and maximum share of content height).
/// Persisted settings (BD-02) supply instances of this type instead of hardcoding pixel ceilings.
/// </summary>
internal readonly record struct BottomDockLimits(double DefaultHeight, double MinHeight, int MaxHeightPercent)
{
    internal const double DefaultHeightDefault = 280;
    internal const double DefaultHeightMin = 160;
    internal const double DefaultHeightMax = 600;

    internal const double MinHeightDefault = 120;
    internal const double MinHeightMin = 96;
    internal const double MinHeightMax = 240;

    internal const int MaxHeightPercentDefault = 70;
    internal const int MaxHeightPercentMin = 40;
    internal const int MaxHeightPercentMax = 85;

    internal static BottomDockLimits Default { get; } =
        new(DefaultHeightDefault, MinHeightDefault, MaxHeightPercentDefault);

    internal BottomDockLimits Normalize()
    {
        double minHeight = double.IsFinite(MinHeight)
            ? Math.Clamp(MinHeight, MinHeightMin, MinHeightMax)
            : MinHeightDefault;
        double defaultHeight = double.IsFinite(DefaultHeight)
            ? Math.Clamp(DefaultHeight, DefaultHeightMin, DefaultHeightMax)
            : DefaultHeightDefault;
        if (defaultHeight < minHeight) defaultHeight = minHeight;
        int maxPercent = Math.Clamp(MaxHeightPercent, MaxHeightPercentMin, MaxHeightPercentMax);
        return new(defaultHeight, minHeight, maxPercent);
    }

    internal double MaxHeightFor(double contentHeight) =>
        double.IsFinite(contentHeight) && contentHeight > 0
            ? Math.Floor(contentHeight * MaxHeightPercent / 100.0)
            : 0;
}

/// <summary>Per-view remembered bottom dock state: mode, height wish and active tab identifier.</summary>
internal readonly record struct BottomDockViewState(DockMode Mode, double Height, string? ActiveTabId)
{
    internal DockWish ToWish(BottomDockLimits limits) =>
        new(BottomDockPlan.NormalizeWishMode(Mode), BottomDockPlan.NormalizeExtent(Height, limits));
}

/// <summary>Gallery dimensions inside the host, plus the gallery width before subtracting the inspector.</summary>
internal readonly record struct BottomDockFitContext(
    double GalleryWidth, double MinPictureHeight, double ReservedChromeHeight, bool NativeVideo);

/// <summary>
/// Effective bottom-dock geometry derived from viewport height, user wish and configured limits.
/// Fitting a viewport never mutates the user's remembered <see cref="DockWish"/>.
/// </summary>
internal readonly record struct BottomDockPlan(
    DockPlacement Placement,
    double ReservedHeight,
    double MainHeight,
    double OverlayExtent,
    bool CanPinHalf,
    BottomDockLimits Limits)
{
    internal const double RailHeight = WorkspaceMetrics.InputHeight;
    internal const double MinMainHeight = 240;
    internal const double GripHeight = WorkspaceMetrics.Space8;
    internal const double KeyboardStep = WorkspaceMetrics.Space8;
    internal const double MaxStoredExtent = 4096;

    // Fenstergrößen-Tabelle: 800×600 ruht auf der Schiene und öffnet als Overlay, 1280 und 1920 heften an.
    // Unterhalb der Kompaktbreite (Medienbibliothek blendet ihr Panel < 1000 px aus) passt „halb" nicht,
    // auch wenn die Höhe allein es erlauben würde. Integratoren können mit ForceOverlay zusätzlich erzwingen.
    internal const double MinPinWidth = 1000;

    internal bool IsVisible => Placement.Mode != DockMode.Hidden;
    internal bool IsBodyOpen => Placement.Mode is DockMode.Pinned or DockMode.Full or DockMode.AutoHide;
    internal bool IsOverlay => Placement.Mode == DockMode.AutoHide;
    internal bool IsRail => Placement.Mode == DockMode.Rail;
    internal bool IsPinned => Placement.Mode == DockMode.Pinned;
    internal bool IsFull => Placement.Mode == DockMode.Full;
    internal bool ShowsGrip => Placement.Mode == DockMode.Pinned;
    internal bool UsesOverlayWhenOpened => !CanPinHalf;

    /// <summary>Downloads starts half-open because Posts/Media moved out of its right panel; every other view starts on the rail.</summary>
    internal static DockMode DefaultMode(BottomDockViewKind view) =>
        view == BottomDockViewKind.Downloads ? DockMode.Pinned : DockMode.Rail;

    internal static DockWish DefaultWish(BottomDockViewKind view, BottomDockLimits limits) =>
        new(DefaultMode(view), limits.Normalize().DefaultHeight);

    internal static DockMode NormalizeWishMode(DockMode mode) => mode switch
    {
        DockMode.Hidden or DockMode.Rail or DockMode.Pinned or DockMode.Full or DockMode.AutoHide => mode,
        _ => DockMode.Rail
    };

    internal static double NormalizeExtent(double extent, BottomDockLimits limits)
    {
        BottomDockLimits normalized = limits.Normalize();
        return double.IsFinite(extent) && extent > 0
            ? Math.Clamp(extent, normalized.MinHeight, MaxStoredExtent)
            : normalized.DefaultHeight;
    }

    /// <summary>Dragging below half of the minimum height snaps the bottom dock onto its 32 DIP rail.</summary>
    internal static double RailSnapThreshold(BottomDockLimits limits) => limits.Normalize().MinHeight / 2.0;

    internal static bool ShouldSnapToRail(double rawHeight, BottomDockLimits limits) =>
        double.IsFinite(rawHeight) && rawHeight < RailSnapThreshold(limits);

    internal static BottomDockPlan Fit(
        Size viewport,
        DockWish wish,
        BottomDockLimits limits,
        bool overlayOpen = false,
        bool forceOverlay = false,
        double minPinWidth = MinPinWidth,
        BottomDockFitContext? context = null)
    {
        BottomDockLimits normalized = limits.Normalize();
        double width = Dimension(context?.GalleryWidth ?? viewport.Width);
        double height = Dimension(viewport.Height);
        DockMode mode = NormalizeWishMode(wish.Mode);
        double desired = NormalizeExtent(wish.Extent, normalized);

        double netHeight = Math.Max(0, height - Dimension(context?.ReservedChromeHeight ?? 0));
        double mainBudget = Math.Max(0, netHeight - (context?.MinPictureHeight ?? MinMainHeight));
        double percentCap = normalized.MaxHeightFor(netHeight);
        if (context is { NativeVideo: true })
            mainBudget = Math.Min(mainBudget, Math.Max(0, netHeight - GalleryVideoPlayer.NativeMinimumHeight));
        double maxDocked = Math.Min(mainBudget, percentCap);
        bool canPinHalf = !forceOverlay && width >= minPinWidth && maxDocked >= normalized.MinHeight;

        double overlayCap = Math.Min(netHeight, Math.Max(normalized.MinHeight, percentCap));
        bool separateOverlayRow = context is { NativeVideo: true };
        if (separateOverlayRow)
            overlayCap = Math.Min(overlayCap, Math.Max(0, netHeight - GalleryVideoPlayer.NativeMinimumHeight));
        double overlayExtent = height < RailHeight
            ? 0
            : Math.Clamp(desired, Math.Min(RailHeight, height), Math.Max(RailHeight, overlayCap));

        if (mode == DockMode.Hidden || height < RailHeight)
        {
            return new(
                new DockPlacement(DockMode.Hidden, 0),
                ReservedHeight: 0,
                MainHeight: height,
                OverlayExtent: 0,
                CanPinHalf: mode == DockMode.Hidden && canPinHalf,
                Limits: normalized);
        }

        if (mode == DockMode.Full)
        {
            return new(
                new DockPlacement(DockMode.Full, height),
                ReservedHeight: height,
                MainHeight: 0,
                OverlayExtent: overlayExtent,
                CanPinHalf: canPinHalf,
                Limits: normalized);
        }

        if (mode == DockMode.Pinned && canPinHalf)
        {
            double docked = Math.Clamp(desired, normalized.MinHeight, maxDocked);
            return new(
                new DockPlacement(DockMode.Pinned, docked, ResizeMaximum: maxDocked),
                ReservedHeight: docked,
                MainHeight: Math.Max(0, height - docked),
                OverlayExtent: overlayExtent,
                CanPinHalf: true,
                Limits: normalized);
        }

        // Either the user chose Rail/AutoHide, or Pinned does not fit alongside the 240 DIP main floor:
        // rest on the 32 DIP rail without shifting the main area, and open as an overlay on demand.
        if (overlayOpen && (!separateOverlayRow || overlayCap >= normalized.MinHeight))
        {
            double reserved = separateOverlayRow ? overlayExtent : RailHeight;
            return new(
                new DockPlacement(DockMode.AutoHide, overlayExtent),
                ReservedHeight: reserved,
                MainHeight: Math.Max(0, height - reserved),
                OverlayExtent: overlayExtent,
                CanPinHalf: canPinHalf,
                Limits: normalized);
        }

        return new(
            new DockPlacement(DockMode.Rail, RailHeight),
            ReservedHeight: RailHeight,
            MainHeight: Math.Max(0, height - RailHeight),
            OverlayExtent: overlayExtent,
            CanPinHalf: canPinHalf,
            Limits: normalized);
    }

    private static double Dimension(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}

/// <summary>Platform-aware shortcut matching and display for the bottom dock (respecting headless macOS test overrides).</summary>
internal static class BottomDockPlatform
{
    internal static bool IsMacOS => ContextClick.MacOSForTests ?? OperatingSystem.IsMacOS();

    internal static ShortcutPlatform CurrentShortcutPlatform =>
        IsMacOS ? ShortcutPlatform.MacOS
        : OperatingSystem.IsWindows() ? ShortcutPlatform.Windows
        : ShortcutPlatform.Linux;

    internal static bool Matches(KeyEventArgs e, string commandId)
    {
        EffectiveShortcutBindings bindings = ShortcutService.Current;
        if (bindings.Platform != CurrentShortcutPlatform)
            bindings = EffectiveShortcutBindings.Build(ShortcutService.CurrentSection, CurrentShortcutPlatform);
        return bindings.Matches(e, commandId);
    }

    internal static bool IsTabCycleShortcut(KeyEventArgs e, out bool backward)
    {
        backward = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        return e.Key == Key.Tab
            && (e.KeyModifiers & KeyModifiers.Control) != 0
            && (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
    }
}
