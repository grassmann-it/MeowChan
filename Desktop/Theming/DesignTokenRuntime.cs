using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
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

    /// <summary>Edge-flush/split shape roles derived from the shape scale and the Semi mirror; window chrome is never written here.</summary>
    private static void WriteShapeRoles(ResourceDictionary resources, ShapeTokens shape)
    {
        double r = shape.ControlDip;
        resources[DesignTokenKeys.ShapeRadiusControlTop] = new CornerRadius(r, r, 0, 0);
        resources[DesignTokenKeys.ShapeRadiusControlBottom] = new CornerRadius(0, 0, r, r);
        (CornerRadius start, CornerRadius end) = shape.SplitControl;
        resources[DesignTokenKeys.ShapeRadiusControlStart] = start;
        resources[DesignTokenKeys.ShapeRadiusControlEnd] = end;
        (CornerRadius pillStart, CornerRadius pillEnd) = DesignTokenContract.SplitCorners(shape.PillDip);
        resources[DesignTokenKeys.ShapeRadiusPillStart] = pillStart;
        resources[DesignTokenKeys.ShapeRadiusPillEnd] = pillEnd;
        foreach (string key in SemiControlRadiusKeys) resources[key] = shape.Control;
        foreach (string key in SemiCardRadiusKeys) resources[key] = shape.Card;
        foreach (string key in SemiOverlayRadiusKeys) resources[key] = shape.Overlay;
    }

    internal static void WriteResources(ResourceDictionary resources, ResolvedDesignTokens tokens)
    {
        // Transitions validate against Avalonia's UI dispatcher. Check before writing any resources.
        Dispatcher.UIThread.VerifyAccess();
        WriteStructuralResources(resources, tokens);
        WriteMotionResources(resources, tokens.Motion);
    }

    internal static void WriteStructuralResources(ResourceDictionary resources, ResolvedDesignTokens tokens)
    {
        resources.VerifyAccess();
        tokens.WriteThemeResources(resources);
        tokens.WriteSharedResources(resources);

        resources["Workspace.Size.TagPill"] = tokens.Layout.ControlHeightCompact;
        WriteShapeRoles(resources, tokens.Shape);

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
        resources["Workspace.Inset.PageSide"] = new Thickness(layout.SpacePageInset, 0);
        resources[WorkspaceTokens.InsetPageHeader] = layout.PageHeaderInset;
        resources[WorkspaceTokens.InsetPageHeading] = layout.PageHeadingInset;
        resources[WorkspaceTokens.InsetPageTop] = new Thickness(0, layout.SpacePageInset, 0, 0);
        resources[WorkspaceTokens.InsetPageHeadingBelowDock] = WorkspacePageGrid.WithTop(layout.PageHeadingInset, 0);
        resources[WorkspaceTokens.InsetPageColumn] = WorkspacePageGrid.WithTop(layout.PageInset, 0);
        resources[WorkspaceTokens.InsetHostedPage] = WorkspacePageGrid.WithTop(layout.PageInset, layout.SpaceControlGap);
        resources["Workspace.Inset.SettingsHeading"] = new Thickness(layout.SpaceGroupGap, layout.SpacePageInset,
            layout.SpaceGroupGap, layout.SpaceControlGap);
        resources["Workspace.Inset.MediaCard"] = new Thickness(layout.SpaceControlGap);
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
        resources["Workspace.Text.HeaderTitle"] = type.Title.SizeDip;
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
        resources["Workspace.LineHeight.HeaderTitle"] = type.Title.LineHeightDip;
        resources["Workspace.LineHeight.Display"] = type.Display.LineHeightDip;
        resources["Workspace.LineHeight.HelpBulletInset"] = new Thickness(0, (type.Body.LineHeightDip - 4) / 2, 0, 0);
        resources[DesignTokenKeys.TypeTabularFontFeatures] = FontFeatureCollection.Parse(type.TabularFeatures);
        ReaderFonts.WriteThemeFamilies(resources, type, Localization.Texts.Language);
    }
}
