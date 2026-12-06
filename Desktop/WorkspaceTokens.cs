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
    internal const string RadiusBadge = "Workspace.Radius.Badge";
    internal const string RadiusControl = "Workspace.Radius.Control";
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
    internal const string IconTextGap = DesignTokenKeys.LayoutSpaceIconText;
    internal const string IconTextGapCompact = "Workspace.Layout.Space.IconText.Compact";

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

    /// <summary>Badge corners (Workspace.Radius.Badge) for a mark under 20 dip high.</summary>
    internal static Border BadgeCorners(this Border border)
    {
        border[!Border.CornerRadiusProperty] = new DynamicResourceExtension(RadiusBadge);
        return border;
    }

    /// <summary>
    /// The size of a button for a passive mark that stands beside buttons (Workspace.Size.Control, 32): at least a square of that size, exactly that high,
    /// with the control corners (Workspace.Radius.Control). The mark then lines up with the buttons next to it instead of being a smaller badge.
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
