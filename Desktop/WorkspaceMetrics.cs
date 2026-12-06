using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop;

/// <summary>Size steps of a dialog window (modals plan MD1). Every secondary window picks one step instead of its own literals.</summary>
public enum DialogSize
{
    /// <summary>Prompt or confirmation: 480 × 360, minimum 360 × 300.</summary>
    S,
    /// <summary>Form: 640 × 520, minimum 420 × 360.</summary>
    M,
    /// <summary>List with details: 760 × 640, minimum 480 × 400.</summary>
    L,
    /// <summary>Assistant or workbench: 980 × 720, minimum 640 × 560.</summary>
    XL
}

/// <summary>Existing workspace table sizes, shared by XAML and preference application.</summary>
public static class WorkspaceMetrics
{
    public const double CompactRowHeight = 32;
    internal const double InputHeight = 32;
    internal const double SplitMenuWidth = InputHeight;
    internal const double IconSmall = 10, IconCompact = 14, IconNormal = 16, IconLarge = 18, IconTitle = 20;
    internal const double ChevronCompact = 12, ChevronNormal = 14;
    internal const double IconTextGap = 6, IconTextGapCompact = 4;
    internal const double FilterChipHeight = 28;
    // Code mirrors of the Workspace.Space tokens for geometry computed before controls enter the visual tree.
    internal const double Space2 = 2, Space4 = 4, Space8 = 8, Space12 = 12, Space16 = 16, Space24 = 24;
    /// <summary>Shared outer margin and gap between gallery picture, docked/overlaid side panel, and bottom dock/footer.</summary>
    internal const double GalleryChromeGap = Space8;
    /// <summary>Floating corner margin for picture-overlay controls (way back, badges, help panel, confirm card, top filmstrip).</summary>
    internal const double GalleryFloatingInset = Space12;
    /// <summary>Outer inset for the translucent bottom and right edge reveal handles.</summary>
    internal const double GalleryEdgeHandleInset = Space4;
    internal const double MediaFirstInset = 8;
    internal const double MediaPanelSectionGap = 12;
    internal const double MediaFactLabelWidth = 120;
    internal const double FormFieldMinWidth = 160;
    internal const double MediaFactStackWidth = 260;
    internal const double MediaPanelPositionMinWidth = 48;
    internal const double RatingStarMinWidth = 24;
    internal const double RatingPopoverStarSize = 40;
    /// <summary>Code mirror of Workspace.Inset.Section for code-built side panels whose host may override individual edges.</summary>
    public const double SectionInset = 16;
    internal const double PanelScrollGutter = 12;
    /// <summary>A list row with a title and a meta line (16 dip padding above and below them together, on the 8 dip grid).</summary>
    public const double TwoLineRowHeight = 56;

    /// <summary>Height of the app-owned title bar in every window. Code mirror of the Workspace.Size.TitleBar
    /// resource; a test keeps both equal.</summary>
    public const double TitleBarHeight = 40;

    /// <summary>Minimum width of popup menus in dip (28 steps of 8). Code mirror of the MenuFlyoutMinWidth
    /// resource in WorkspaceStyles.axaml; a test keeps both equal.</summary>
    public const double MenuFlyoutMinWidth = 224;

    /// <summary>Maximum width of popup menus in dip (60 steps of 8). Code mirror of the MenuFlyoutMaxWidth
    /// resource in WorkspaceStyles.axaml; a test keeps both equal.</summary>
    public const double MenuFlyoutMaxWidth = 480;

    /// <summary>Maximum share of the host window's height a popup menu may occupy (UI-Ne1).</summary>
    public const double MenuFlyoutMaxWindowHeightRatio = 0.70;

    /// <summary>Maximum popup menu height in dip for a host window of <paramref name="windowHeight"/> dip (at most 70 %).</summary>
    public static double MenuFlyoutMaxHeight(double windowHeight) =>
        windowHeight > 0 && !double.IsNaN(windowHeight) && !double.IsInfinity(windowHeight)
            ? Math.Floor(windowHeight * MenuFlyoutMaxWindowHeightRatio)
            : double.PositiveInfinity;

    /// <summary>
    /// Top offset of a window-level notice: the title bar plus the page-header block the notice has to stay under
    /// (page header, section navigation and search row — the settings layout at its narrowest, where the section
    /// navigation still spans the window, and with the optional return row above the title). The notice therefore
    /// only ever lands on scrollable content and never on fixed page chrome such as the "Abschnitte" expander chevron.
    /// </summary>
    public const double NoticeTopOffset = TitleBarHeight + TwoLineRowHeight * 4;

    /// <summary>The title bar as a grid row, for <c>RowDefinition Height="{x:Static desktop:WorkspaceMetrics.TitleBarRow}"</c>.</summary>
    public static readonly GridLength TitleBarRow = new(TitleBarHeight);

    /// <summary>
    /// Height of the unified Resolve-style bottom band (status + navigation + view switcher).
    /// Code mirror of the Workspace.Size.FooterBand resource; a test keeps both equal.
    /// </summary>
    public const double FooterBandHeight = 40;

    /// <summary>The unified bottom band as a grid row, for <c>RowDefinition Height="{x:Static desktop:WorkspaceMetrics.FooterBandRow}"</c>.</summary>
    public static readonly GridLength FooterBandRow = new(FooterBandHeight);

    /// <summary>Row definitions for a window grid: the title bar row, then the given rows (for example "*" or "*,Auto").</summary>
    public static RowDefinitions TitleBarRows(string followingRows) =>
        new(TitleBarHeight.ToString(CultureInfo.InvariantCulture) + "," + followingRows);

    /// <summary>Opening client size of a dialog step (dip). <see cref="DialogFit"/> still shrinks it on a small or scaled screen.</summary>
    public static Size DialogPreferredSize(DialogSize size) => size switch
    {
        DialogSize.S => new(480, 360),
        DialogSize.M => new(640, 520),
        DialogSize.L => new(760, 640),
        DialogSize.XL => new(980, 720),
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, null)
    };

    /// <summary>Smallest client size a dialog step may be resized to (dip): room for title bar, a usable body and the footer.</summary>
    public static Size DialogMinimumSize(DialogSize size) => size switch
    {
        DialogSize.S => new(360, 300),
        DialogSize.M => new(420, 360),
        DialogSize.L => new(480, 400),
        DialogSize.XL => new(640, 560),
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, null)
    };

    /// <summary>Minimum height of a dialog whose height follows its content (a short confirmation): title bar, one line, footer.</summary>
    public const double DialogContentMinimumHeight = 200;
}
