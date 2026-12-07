using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop.Theming;

/// <summary>Publishes the same resolved snapshot to C# and DynamicResource consumers.</summary>
internal static class DesignTokenRuntime
{
    internal static bool PersonalMotionOff => ThemeRuntime.PersonalMotionOff;

    internal static ResolvedDesignTokens Current(ThemeVariant? variant)
    {
        if (variant is null || variant == ThemeVariant.Default)
            variant = Application.Current?.ActualThemeVariant is { } actual && actual != ThemeVariant.Default ? actual : ThemeVariant.Light;
        ThemeTokenTheme theme = ThemeRuntime.Base(variant);
        return ThemeRuntime.CurrentTokens(theme) ?? DesignTokenCatalog.BuiltIn(theme);
    }

    /// <summary>Semi radius keys mirrored from the shape roles for controls that have no own UIX-14 ControlTheme (THX-05).</summary>
    internal static readonly string[] SemiControlRadiusKeys =
    {
        "TextBoxDefaultCornerRadius", "NumericUpDownCornerRadius", "CheckBoxBoxCornerRadius", "CalendarDatePickerCornerRadius",
        "CalendarItemCalendarButtonCornerRadius", "CalendarItemCalendarDayButtonCornerRadius", "TreeViewItemDefaultCornerRadius"
    };

    internal static readonly string[] SemiCardRadiusKeys = { "ExpanderCornerRadius", "TableViewCornerRadius", "CalendarCornerRadius" };

    internal static readonly string[] SemiOverlayRadiusKeys =
    {
        "MenuFlyoutCornerRadius", "FlyoutCornerRadius", "ToolTipCornerRadius", "NotificationCardCornerRadius",
        "ComboBoxPopupBoxCornerRadius", "AutoCompleteBoxPopupCornerRadius", "DateTimePickerPopupCornerRadius"
    };

    /// <summary>Page-side role keys (tab top, bottom dock edge, card) and the Semi mirror; window chrome is never written here.</summary>
    private static void WriteShapeRoles(ResourceDictionary resources, ShapeTokens shape)
    {
        double r = shape.ControlDip;
        resources[DesignTokenKeys.RadiusCard] = shape.Card;
        resources[DesignTokenKeys.RadiusTabTop] = new CornerRadius(r, r, 0, 0);
        resources[DesignTokenKeys.RadiusControlBottom] = new CornerRadius(0, 0, r, r);
        resources[DesignTokenKeys.RadiusMicro] = shape.Micro;
        foreach (string key in SemiControlRadiusKeys) resources[key] = shape.Control;
        foreach (string key in SemiCardRadiusKeys) resources[key] = shape.Card;
        foreach (string key in SemiOverlayRadiusKeys) resources[key] = shape.Overlay;
    }

    internal static void WriteResources(ResourceDictionary resources, ResolvedDesignTokens tokens)
    {
        WriteStructuralResources(resources, tokens);
        WriteMotionResources(resources, tokens.Motion);
    }

    internal static void WriteStructuralResources(ResourceDictionary resources, ResolvedDesignTokens tokens)
    {
        tokens.WriteThemeResources(resources);
        tokens.WriteSharedResources(resources);

        ShapeTokens shape = tokens.Shape;
        // Keep the existing dynamic geometry consumers on the same appearance as the control themes.
        resources["Workspace.Radius.Control"] = shape.Control;
        resources["Workspace.Radius.Badge"] = shape.Micro;
        resources["Workspace.Radius.Group"] = shape.Overlay;
        (CornerRadius start, CornerRadius end) = shape.SplitControl;
        resources["Workspace.Radius.ControlStart"] = start;
        resources["Workspace.Radius.ControlEnd"] = end;
        double tagHeight = tokens.Layout.ControlHeightCompact;
        double pillRadius = shape.Scale == 0 ? 0 : shape.PillDip;
        resources["Workspace.Radius.Chip"] = shape.ForElement(pillRadius, 24);
        resources["Workspace.Radius.ChipCompact"] = shape.ForElement(pillRadius, 18);
        CornerRadius tagRadius = shape.ForElement(pillRadius, tagHeight);
        resources["Workspace.Radius.TagPill"] = tagRadius;
        (start, end) = DesignTokenContract.SplitCorners(tagRadius.TopLeft);
        resources["Workspace.Radius.TagPillStart"] = start;
        resources["Workspace.Radius.TagPillEnd"] = end;
        resources["Workspace.Size.TagPill"] = tagHeight;
        WriteShapeRoles(resources, shape);

        WriteLayoutRoles(resources, tokens);
        WriteTypography(resources, tokens.Typography);
    }

    private static void WriteMotionResources(ResourceDictionary resources, MotionTokens motion)
    {
        var curve = motion.Easing;
        var easing = new SplineEasing { X1 = curve.X1, Y1 = curve.Y1, X2 = curve.X2, Y2 = curve.Y2 };
        resources[DesignTokenKeys.MotionEnterEasing] = easing;
        resources[DesignTokenKeys.MotionFastDuration] = motion.Fast;
        resources[DesignTokenKeys.MotionNormalDuration] = motion.Normal;
        resources[DesignTokenKeys.MotionSlowDuration] = motion.Slow;
        resources[DesignTokenKeys.MotionFastExitDuration] = motion.Exit(MotionRole.Fast);
        resources[DesignTokenKeys.MotionNormalExitDuration] = motion.Exit(MotionRole.Normal);
        resources[DesignTokenKeys.MotionSlowExitDuration] = motion.Exit(MotionRole.Slow);
        resources[DesignTokenKeys.MotionBrushTransitions] = new Transitions
        {
            new BrushTransition { Property = ContentPresenter.BackgroundProperty, Duration = motion.Fast, Easing = easing },
            new BrushTransition { Property = ContentPresenter.BorderBrushProperty, Duration = motion.Fast, Easing = easing },
            new BrushTransition { Property = ContentPresenter.ForegroundProperty, Duration = motion.Fast, Easing = easing }
        };
        resources[DesignTokenKeys.MotionChipTransitions] = new Transitions
        {
            new BrushTransition { Property = TemplatedControl.BackgroundProperty, Duration = motion.Fast, Easing = easing },
            new BrushTransition { Property = TemplatedControl.BorderBrushProperty, Duration = motion.Fast, Easing = easing }
        };
        resources[DesignTokenKeys.MotionFastOpacity] = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = motion.Fast, Easing = easing }
        };
        resources[DesignTokenKeys.MotionNormalOpacity] = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = motion.Normal, Easing = easing }
        };
    }

    private static void WriteLayoutRoles(ResourceDictionary resources, ResolvedDesignTokens tokens)
    {
        LayoutTokens layout = tokens.Layout;
        TypographyTokens type = tokens.Typography;
        resources[WorkspaceTokens.SizeControl] = layout.ActiveControlHeight;
        resources[WorkspaceTokens.SizeInput] = Math.Max(layout.ActiveControlHeight,
            Math.Ceiling(type.Body.LineHeightDip + 2 * layout.Inset(3) + 2));
        resources["Workspace.Size.TableHeader"] = layout.TableHeaderHeight(type);
        double tableRow = layout.TableRowHeight(layout.ActiveRowHeight, type);
        resources["Workspace.Size.TableRow"] = tableRow;
        // Downloads includes a progress indicator under the text. Restore its 44 DIP standard row.
        double downloadsRow = layout.Preset switch
        {
            DensityPreset.Compact => WorkspaceMetrics.CompactRowHeight,
            DensityPreset.Comfortable => 52,
            _ => 44
        };
        resources["Workspace.Size.DownloadsTableRow"] = layout.TableRowHeight(layout.Target(downloadsRow), type);
        bool compact = layout.Preset == DensityPreset.Compact;
        resources["Workspace.Layout.IsCompact"] = compact;
        resources["Workspace.Size.TaggingRowPreview"] = compact
            ? tableRow
            : Math.Max(WorkspaceMetrics.TwoLineRowHeight, Math.Max(
                layout.Target(layout.Preset == DensityPreset.Comfortable ? 64 : WorkspaceMetrics.TwoLineRowHeight),
                Math.Ceiling(2 * type.Body.LineHeightDip + 1)));
        double listPadding = Math.Max(0, (layout.ActiveRowHeight - WorkspaceMetrics.Space24) / 2);
        double listLeft = Math.Max(0, WorkspaceMetrics.Space12 - tokens.AccentRole.SelectionBarWidthDip);
        resources["Workspace.Inset.ListItem"] = new Thickness(listLeft, listPadding, WorkspaceMetrics.Space12, listPadding);
        resources["Workspace.Layout.ListRowHeightAdjustment"] =
            layout.ActiveRowHeight - DesignTokenCatalog.BuiltIn(tokens.Theme).Layout.RowHeightNormal;
        resources[WorkspaceTokens.InsetPage] = layout.PageInset;
        resources[WorkspaceTokens.InsetPageHeader] = layout.PageHeaderInset;
        resources[WorkspaceTokens.InsetPageHeading] = layout.PageHeadingInset;
        resources["Workspace.Inset.SettingsHeading"] = new Thickness(layout.SpaceGroupGap, layout.SpacePageInset);
        resources["Workspace.Inset.MediaCard"] = new Thickness(layout.SpaceControlGap);
        resources["Workspace.Size.ArchiveThreadCard"] =
            Math.Max(96, type.Body.LineHeightDip + 4 * (type.Small.LineHeightDip + WorkspaceMetrics.Space2));
        resources["Workspace.Inset.Section"] = layout.SectionInset;
        resources["Workspace.Inset.DialogBody"] = layout.DialogBodyInset;
        resources["Workspace.Inset.DialogHeader"] = layout.DialogHeaderInset;
        resources["Workspace.Inset.DialogTop"] = layout.DialogTopInset;
        resources["Workspace.Inset.DialogError"] = layout.DialogErrorInset;
        resources["Workspace.Inset.Footer"] = layout.DialogFooterInset;
        resources["Workspace.Inset.Button"] = new Thickness(layout.Inset(10), layout.Inset(5));
        resources["Workspace.Inset.TableHeading"] = layout.TableHeadingInset(type);
    }

    private static void WriteTypography(ResourceDictionary resources, TypographyTokens type)
    {
        // The UIX-04 role names used by older views mirror the resolved catalog in the same dictionary.
        resources["Workspace.Text.Caption"] = type.Caption.SizeDip;
        resources["Workspace.Text.Small"] = resources["Workspace.Text.Meta"] = type.Small.SizeDip;
        resources["Workspace.Text.Body"] = type.Body.SizeDip;
        resources["Workspace.Text.BodyStrong"] = type.BodyStrong.SizeDip;
        resources["Workspace.Text.Subtitle"] = type.Subtitle.SizeDip;
        resources["Workspace.Text.Title"] = type.Title.SizeDip;
        resources["Workspace.Text.Display"] = type.Display.SizeDip;
        resources["Workspace.Text.Section"] = type.SectionDip;
        resources["Workspace.Text.HeaderMetricTitle"] = type.HeaderMetricTitleDip;
        resources["Workspace.LineHeight.Caption"] = type.Caption.LineHeightDip;
        resources["Workspace.LineHeight.Small"] = type.Small.LineHeightDip;
        resources["Workspace.LineHeight.Body"] = type.Body.LineHeightDip;
        resources["Workspace.LineHeight.SmallTwoLines"] = 2 * type.Small.LineHeightDip;
        resources["Workspace.LineHeight.BodyTwoLines"] = 2 * type.Body.LineHeightDip;
        resources["Workspace.LineHeight.Subtitle"] = type.Subtitle.LineHeightDip;
        resources["Workspace.LineHeight.Title"] = type.Title.LineHeightDip;
        resources["Workspace.LineHeight.Display"] = type.Display.LineHeightDip;
        resources["Workspace.LineHeight.HelpBulletInset"] = new Thickness(0, (type.Body.LineHeightDip - 4) / 2, 0, 0);
        resources[DesignTokenKeys.TypeTabularFontFeatures] = FontFeatureCollection.Parse(type.TabularFeatures);
        ReaderFonts.WriteThemeFamilies(resources, type, Localization.Texts.Language);
    }
}
