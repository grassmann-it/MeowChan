using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop;

/// <summary>
/// Binds controls built in code to the design tokens of WorkspaceStyles.axaml (D0) instead of literals.
/// The binding is dynamic, so a control resolves its token when it enters the tree and follows theme changes.
/// </summary>
internal static class WorkspaceTokens
{
    internal const string TextCaption = DesignTokenKeys.TypeCaptionSize;
    internal const string TextMeta = DesignTokenKeys.TypeSmallSize;
    internal const string TextSubtitle = DesignTokenKeys.TypeSubtitleSize;
    internal const string TextTitle = DesignTokenKeys.TypeTitleSize;
    internal const string RadiusBadge = DesignTokenKeys.ShapeRadiusMicro;
    internal const string RadiusControl = DesignTokenKeys.ShapeRadiusControl;
    internal const string SizeControl = "Workspace.Size.Control";
    internal const string ShadowDock = "Workspace.Shadow.Dock";
    internal const string ShadowPopup = "Workspace.Shadow.Popup";
    internal const string ShadowDialog = "Workspace.Shadow.Dialog";
    internal const string ShadowFocusGlow = "Workspace.Shadow.FocusGlow";
    internal const string ShadowHoverGlow = "Workspace.Shadow.HoverGlow";
    internal const string SizeInput = "Workspace.Size.Input";
    internal const string InsetPage = "Workspace.Inset.Page";
    internal const string InsetPageHeader = "Workspace.Inset.PageHeader";
    internal const string InsetPageHeading = "Workspace.Inset.PageHeading";
    internal const string InsetPageTop = "Workspace.Inset.PageTop";
    internal const string InsetPageHeadingBelowDock = "Workspace.Inset.PageHeadingBelowDock";
    internal const string InsetPageColumn = "Workspace.Inset.PageColumn";
    internal const string InsetHostedPage = "Workspace.Inset.HostedPage";
    internal const string IconTextGap = DesignTokenKeys.LayoutSpaceIconText;
    internal const string IconTextGapCompact = "Workspace.Layout.Space.IconText.Compact";

    // Semantic Light/Dark brush keys for shared and area-package consumers (r36-lightmode-core).
    internal const string ChipFill = "Workspace.ChipFill";
    internal const string ChipHoverFill = "Workspace.ChipHoverFill";
    internal const string ChipSelectedFill = "Workspace.ChipSelectedFill";
    internal const string ChipForeground = "Workspace.ChipForeground";
    internal const string ChipMutedForeground = "Workspace.ChipMutedForeground";
    internal const string OverlayScrim = "Workspace.OverlayScrim";
    internal const string MediaOverlayScrim = "Workspace.MediaOverlayScrim";
    internal const string MediaOverlayScrimHover = "Workspace.MediaOverlayScrimHover";
    internal const string MediaOverlayScrimPressed = "Workspace.MediaOverlayScrimPressed";
    internal const string OnMediaOverlayScrim = "Workspace.OnMediaOverlayScrim";
    internal const string MediaOverlayBorder = "Workspace.MediaOverlayBorder";
    internal const string AccentButtonBackground = "Workspace.AccentButtonBackground";
    internal const string AccentButtonHoverBackground = "Workspace.AccentButtonHoverBackground";
    internal const string AccentButtonPressedBackground = "Workspace.AccentButtonPressedBackground";
    internal const string AccentButtonForeground = "Workspace.AccentButtonForeground";
    internal const string AccentButtonBorder = "Workspace.AccentButtonBorder";
    internal const string Divider = "Workspace.Divider";
    internal const string DividerStrong = "Workspace.DividerStrong";
    internal const string SubtleText = "Workspace.SubtleText";
    internal const string FocusRing = "Workspace.FocusRing";
    internal const string SelectionSurface = "Workspace.SelectionSurface";
    internal const string SelectionBorder = "Workspace.SelectionBorder";
    internal const string SelectionForeground = "Workspace.SelectionForeground";
    internal const string TextSelectionBackground = "Workspace.TextSelectionBackground";
    internal const string TextSelectionForeground = "Workspace.TextSelectionForeground";
    internal const string StatusWatchingBackground = "Workspace.Status.Watching.Background";
    internal const string StatusWatchingForeground = "Workspace.Status.Watching.Foreground";
    internal const string StatusWatchingBorder = "Workspace.Status.Watching.Border";
    internal const string StatusPausedBackground = "Workspace.Status.Paused.Background";
    internal const string StatusPausedForeground = "Workspace.Status.Paused.Foreground";
    internal const string StatusPausedBorder = "Workspace.Status.Paused.Border";
    internal const string StatusErrorBackground = "Workspace.Status.Error.Background";
    internal const string StatusErrorForeground = "Workspace.Status.Error.Foreground";
    internal const string StatusErrorBorder = "Workspace.Status.Error.Border";
    internal const string StatusSuccessBackground = "Workspace.Status.Success.Background";
    internal const string StatusSuccessForeground = "Workspace.Status.Success.Foreground";
    internal const string StatusSuccessBorder = "Workspace.Status.Success.Border";
    internal const string StatusNeutralBackground = "Workspace.Status.Neutral.Background";
    internal const string StatusNeutralForeground = "Workspace.Status.Neutral.Foreground";
    internal const string StatusNeutralBorder = "Workspace.Status.Neutral.Border";
    internal const string LoadingPlaceholder = "Workspace.LoadingPlaceholder";
    internal const string LoadingShimmerHighlight = "Workspace.LoadingShimmerHighlight";
    internal const string EmptyStateIcon = "Workspace.EmptyStateIcon";
    internal const string EmptyStateText = "Workspace.EmptyStateText";
    internal const string StatsNetwork = "Workspace.Stats.Network";
    internal const string StatsNetworkSurface = "Workspace.Stats.NetworkSurface";
    internal const string StatsWarning = "Workspace.Stats.Warning";
    internal const string StatsError = "Workspace.Stats.Error";
    internal const string StatsSuccess = "Workspace.Stats.Success";
    internal const string StatsGuide = "Workspace.Stats.Guide";
    internal const string StatsBaseline = "Workspace.Stats.Baseline";

    internal static double Space(int dip) =>
        Application.Current?.TryGetResource("Workspace.Space." + dip, null, out object? value) == true && value is double spacing
            ? spacing
            : dip;

    /// <summary>Caption size for a text block or a button.</summary>
    internal static T CaptionText<T>(this T control) where T : Control
    {
        control[!TextElement.FontSizeProperty] = new DynamicResourceExtension(TextCaption);
        return control;
    }

    /// <summary>Small size for a text block or a button.</summary>
    internal static T MetaText<T>(this T control) where T : Control => control.TextSize(TextMeta);

    /// <summary>Subtitle size for a text block or a button.</summary>
    internal static T SubtitleText<T>(this T control) where T : Control => control.TextSize(TextSubtitle);

    /// <summary>Title size for a text block or a button.</summary>
    internal static T TitleText<T>(this T control) where T : Control => control.TextSize(TextTitle);

    private static T TextSize<T>(this T control, string token) where T : Control
    {
        control[!TextElement.FontSizeProperty] = new DynamicResourceExtension(token);
        return control;
    }

    /// <summary>Micro corners (Workspace.Shape.Radius.Micro) for a mark under 20 dip high.</summary>
    internal static Border BadgeCorners(this Border border)
    {
        border[!Border.CornerRadiusProperty] = new DynamicResourceExtension(RadiusBadge);
        return border;
    }

    /// <summary>
    /// The size of a button for a passive mark that stands beside buttons (Workspace.Size.Control, 32): at least a square of that size, exactly that high,
    /// with the control corners (Workspace.Shape.Radius.Control). The mark then lines up with the buttons next to it instead of being a smaller badge.
    /// </summary>
    internal static Border ControlSized(this Border border)
    {
        border[!Layoutable.HeightProperty] = new DynamicResourceExtension(SizeControl);
        border[!Layoutable.MinWidthProperty] = new DynamicResourceExtension(SizeControl);
        border[!Border.CornerRadiusProperty] = new DynamicResourceExtension(RadiusControl);
        return border;
    }

    /// <summary>The same size for a button that stands beside buttons (the gallery's favourite badge): control height, at least a square of it, control corners.</summary>
    internal static T ControlSized<T>(this T control) where T : Avalonia.Controls.Primitives.TemplatedControl
    {
        control[!Layoutable.HeightProperty] = new DynamicResourceExtension(SizeControl);
        control[!Layoutable.MinWidthProperty] = new DynamicResourceExtension(SizeControl);
        control[!Avalonia.Controls.Primitives.TemplatedControl.CornerRadiusProperty] = new DynamicResourceExtension(RadiusControl);
        return control;
    }
}

/// <summary>Standard-density values for the shared page inset, input row and content gap.</summary>
internal static class WorkspacePageGrid
{
    internal const double TopInset = WorkspaceMetrics.Space12;
    internal const double RowHeight = WorkspaceMetrics.InputHeight;
    internal const double Gap = WorkspaceMetrics.Space8;

    internal static Thickness WithTop(Thickness inset, double top) =>
        new(inset.Left, top, inset.Right, inset.Bottom);
}
