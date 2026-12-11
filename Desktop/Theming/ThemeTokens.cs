using System;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace MeowChan.Desktop.Theming;

internal enum ThemeTokenTheme { Dark, Light }
internal enum ThemeTokenClassification { Unknown, Seed, Mirror, Variation, Shadow }

// These are findings, NOT seed aliases. Their derivation rules (TH1) live in ThemePalette.Rules, which keeps
// today's value pinned where a rule does not reproduce it and the source seeds are unchanged.
internal enum ThemeTokenVariation
{
    // Dark has its own disabled outline; Light currently reuses the decorative border.
    DisabledOutline,
    // Dark reuses Accent; Light has a separate, darker pressed tone with no Workspace seed.
    PressedAccent,
    PrimaryPressedAccent,
    SegmentPressed,
    ChipFill,
    ChipHoverFill,
    TagChipArtistBackground,
    TagChipCopyrightBackground,
    TagChipCharacterBackground,
    TagChipMetaBackground,
    LoadingShimmerHighlight,
    MediaOverlayScrim,
    MediaOverlayScrimHover,
    MediaOverlayScrimPressed,
    OnMediaOverlayScrim,
    MediaOverlayBorder,
    // Dark reuses AccentHover; Light uses the separate pressed tone, not AccentHover.
    PressedAccentBorder,
    // Breadcrumb/hyperlink text, not an outline: Dark uses AccentHover (breadcrumb only);
    // Light uses the unseeded pressed tone.
    PressedAccentText,
    // Both themes use the accent RGB with 40% alpha, not an opaque seed mirror.
    AccentPreview,
    ToolbarToggleSurface,
    ToolbarToggleForeground,
    CaptionCloseBackground,
    OnCaptionClose,
    MediaBarScrim,
    // Light-only thumb hover happens to equal Muted text; it is not a text role.
    ScrollBarHover,
    QuietChipFill,
    QuietChipHoverFill
}

/// <summary>
/// T1 inventory of WorkspaceStyles.axaml, not a theme loader or a palette replacement.
/// Only exact, semantically justified aliases are mirrors. Workspace colour roles remain
/// independent seeds even when their current values coincide (e.g. Overlay/Panel in Light,
/// ChipSurface/Raised and Progress/Accent in Dark). State variations are explicit findings;
/// <see cref="ThemePalette"/> gives each one an explicit derivation rule (TH1).
/// No resource dictionaries, brushes or application state are read or changed here.
/// </summary>
internal static class ThemeTokens
{
    internal static FrozenSet<string> Seeds { get; } = new[]
    {
        "Workspace.Background",
        "Workspace.Panel",
        "Workspace.Raised",
        "Workspace.Border",
        "Workspace.ControlBorder",
        "Workspace.Text",
        "Workspace.Muted",
        "Workspace.Accent",
        "Workspace.AccentSurface",
        "Workspace.Card",
        "Workspace.CardEdge",
        "Workspace.Overlay",
        "Workspace.Scrim",
        "Workspace.ReaderGreentext",
        "Workspace.ReaderCodeSurface",
        "Workspace.ReaderSpoiler",
        "Workspace.Hover",
        "Workspace.OnAccent",
        "Workspace.AccentHover",
        "Workspace.AccentHoverText",
        "Workspace.Error",
        "Workspace.ErrorSurface",
        "Workspace.Warning",
        "Workspace.WarningSurface",
        "Workspace.Success",
        "Workspace.SuccessSurface",
        "Workspace.Progress",
        "Workspace.ProgressTrack",
        "Workspace.Stats.Disk",
        "Workspace.Stats.DiskSurface",
        "Workspace.Stats.Read",
        "Workspace.Stats.ReadSurface",
        "Workspace.ChipSurface",
        "Workspace.ChipBorder",
        "Workspace.ChipSourceBorder",
        "Workspace.ChipExcludeBorder",
        "Workspace.ChipSelectedSurface",
        "Workspace.ChipSelectedBorder",
        "Workspace.TagCategory.Artist",
        "Workspace.TagCategory.Copyright",
        "Workspace.TagCategory.Character",
        "Workspace.TagCategory.Meta",
        "Workspace.TagCategory.General",
        "Workspace.CaptionCloseEdge",
        "Workspace.Favorite",
        "Workspace.Rating",
    }.ToFrozenSet(StringComparer.Ordinal);

    // BoxShadows are composite resources, NOT JSON colour seeds. Kept in the inventory
    // so dictionary coverage has no blanket ignore; their full shadow values are checked.
    internal const string ShadowSeed = "Workspace.Shadow.Overlay";
    internal static FrozenDictionary<string, string> ShadowMirrors { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["MenuFlyoutBorderBoxShadow"] = ShadowSeed,
            ["FlyoutBorderBoxShadow"] = ShadowSeed,
            ["ComboBoxPopupBoxShadow"] = ShadowSeed,
            ["AutoCompleteBoxPopupBoxShadow"] = ShadowSeed,
            ["NotificationCardBoxShadows"] = ShadowSeed,
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>FX-11 elevation shadow tokens (Dock, Popup, Dialog; Popup shares the Overlay elevation).</summary>
    internal static FrozenSet<string> ElevationShadowKeys { get; } = new[]
    {
        "Workspace.Shadow.Dock",
        "Workspace.Shadow.Popup",
        "Workspace.Shadow.Dialog",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>FX-11 focus/hover glow shadow tokens whose colour tracks <c>Workspace.Accent</c>.</summary>
    internal static FrozenSet<string> AccentGlowShadowKeys { get; } = new[]
    {
        "Workspace.Shadow.FocusGlow",
        "Workspace.Shadow.HoverGlow",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly ThemeTokenMap Dark = CreateMap(light: false);
    private static readonly ThemeTokenMap Light = CreateMap(light: true);

    internal static ThemeTokenMap ForTheme(ThemeTokenTheme theme) => theme switch
    {
        ThemeTokenTheme.Dark => Dark,
        ThemeTokenTheme.Light => Light,
        _ => throw new ArgumentOutOfRangeException(nameof(theme))
    };

    private static ThemeTokenMap CreateMap(bool light)
    {
        // Common keys exist in BOTH dictionaries. Mapping is by role, not a hex lookup:
        // popups -> Overlay, chip border -> ChipBorder, selected rows -> AccentSurface.
        // Semi progress fills intentionally follow Accent, NOT Workspace.Progress (Light differs).
        var mirrors = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Workspace.Elevated"] = "Workspace.Raised",
            // Semantic Light/Dark aliases for shared and area-package consumers (r36-lightmode-core).
            ["Workspace.ChipSelectedFill"] = "Workspace.ChipSelectedSurface",
            ["Workspace.ChipForeground"] = "Workspace.Text",
            ["Workspace.ChipMutedForeground"] = "Workspace.Muted",
            ["Workspace.TagCategory.Artist.ChipForeground"] = "Workspace.TagCategory.Artist",
            ["Workspace.TagCategory.Artist.ChipBorder"] = "Workspace.TagCategory.Artist",
            ["Workspace.TagCategory.Copyright.ChipForeground"] = "Workspace.TagCategory.Copyright",
            ["Workspace.TagCategory.Copyright.ChipBorder"] = "Workspace.TagCategory.Copyright",
            ["Workspace.TagCategory.Character.ChipForeground"] = "Workspace.TagCategory.Character",
            ["Workspace.TagCategory.Character.ChipBorder"] = "Workspace.TagCategory.Character",
            ["Workspace.TagCategory.Meta.ChipForeground"] = "Workspace.TagCategory.Meta",
            ["Workspace.TagCategory.Meta.ChipBorder"] = "Workspace.TagCategory.Meta",
            ["Workspace.TagCategory.General.ChipForeground"] = "Workspace.Text",
            ["Workspace.TagCategory.General.ChipBorder"] = "Workspace.ChipBorder",
            ["Workspace.OverlayScrim"] = "Workspace.Scrim",
            ["Workspace.AccentButtonBackground"] = "Workspace.Accent",
            ["Workspace.AccentButtonHoverBackground"] = "Workspace.AccentHover",
            ["Workspace.AccentButtonForeground"] = "Workspace.OnAccent",
            ["Workspace.AccentButtonBorder"] = "Workspace.Accent",
            ["Workspace.Divider"] = "Workspace.Border",
            ["Workspace.DividerStrong"] = "Workspace.ControlBorder",
            ["Workspace.SubtleText"] = "Workspace.Muted",
            ["Workspace.FocusRing"] = "Workspace.Accent",
            ["Workspace.SelectionSurface"] = "Workspace.AccentSurface",
            ["Workspace.SelectionBorder"] = "Workspace.Accent",
            ["Workspace.SelectionForeground"] = "Workspace.Text",
            ["Workspace.TextSelectionBackground"] = "Workspace.Accent",
            ["Workspace.TextSelectionForeground"] = "Workspace.OnAccent",
            ["Workspace.Status.Watching.Background"] = "Workspace.AccentSurface",
            ["Workspace.Status.Watching.Foreground"] = "Workspace.Accent",
            ["Workspace.Status.Watching.Border"] = "Workspace.Accent",
            ["Workspace.Status.Paused.Background"] = "Workspace.WarningSurface",
            ["Workspace.Status.Paused.Foreground"] = "Workspace.Warning",
            ["Workspace.Status.Paused.Border"] = "Workspace.Warning",
            ["Workspace.Status.Error.Background"] = "Workspace.ErrorSurface",
            ["Workspace.Status.Error.Foreground"] = "Workspace.Error",
            ["Workspace.Status.Error.Border"] = "Workspace.Error",
            ["Workspace.Status.Success.Background"] = "Workspace.SuccessSurface",
            ["Workspace.Status.Success.Foreground"] = "Workspace.Success",
            ["Workspace.Status.Success.Border"] = "Workspace.Success",
            ["Workspace.Status.Neutral.Foreground"] = "Workspace.Text",
            ["Workspace.Status.Neutral.Border"] = "Workspace.ChipBorder",
            ["Workspace.Stats.Network"] = "Workspace.Accent",
            ["Workspace.Stats.NetworkSurface"] = "Workspace.AccentSurface",
            ["Workspace.Stats.Warning"] = "Workspace.Warning",
            ["Workspace.Stats.Error"] = "Workspace.Error",
            ["Workspace.Stats.Success"] = "Workspace.Success",
            ["Workspace.Stats.Guide"] = "Workspace.Border",
            ["Workspace.Stats.Baseline"] = "Workspace.ControlBorder",
            ["Workspace.EmptyStateIcon"] = "Workspace.Muted",
            ["Workspace.EmptyStateText"] = "Workspace.Muted",
            ["Reader.Canvas"] = "Workspace.Background",
            ["Reader.Card"] = "Workspace.Card",
            ["Reader.Selected"] = "Workspace.AccentSurface",
            ["Reader.Hover"] = "Workspace.Hover",
            ["Reader.HoverCard"] = "Workspace.Card",
            ["Reader.Edge"] = "Workspace.CardEdge",
            ["Reader.Text"] = "Workspace.Text",
            ["Reader.Muted"] = "Workspace.Muted",
            ["Reader.Author"] = "Workspace.Muted",
            ["Reader.Link"] = "Workspace.Accent",
            ["Reader.Greentext"] = "Workspace.ReaderGreentext",
            ["Reader.Code"] = "Workspace.ReaderCodeSurface",
            ["Reader.Spoiler"] = "Workspace.ReaderSpoiler",
            ["Reader.Border"] = "Workspace.ControlBorder",
            ["Reader.OnLink"] = "Workspace.OnAccent",
            ["Reader.Warning"] = "Workspace.Warning",
            ["Reader.Error"] = "Workspace.Error",
            ["Reader.Favorite"] = "Workspace.Favorite",
            ["ButtonDefaultPrimaryForeground"] = "Workspace.Text",
            ["ButtonDefaultPointeroverBackground"] = "Workspace.Hover",
            ["ButtonDefaultPressedBackground"] = "Workspace.AccentSurface",
            ["ButtonDefaultDisabledForeground"] = "Workspace.Muted",
            ["ButtonDefaultPointeroverBorderBrush"] = "Workspace.ControlBorder",
            ["ButtonDefaultPressedBorderBrush"] = "Workspace.Accent",
            ["ButtonSolidForeground"] = "Workspace.OnAccent",
            ["ButtonSolidPrimaryBackground"] = "Workspace.Accent",
            ["ButtonSolidPrimaryBorderBrush"] = "Workspace.Accent",
            ["ButtonSolidPrimaryPointeroverBackground"] = "Workspace.AccentHover",
            ["ButtonSolidPrimaryPointeroverBorderBrush"] = "Workspace.AccentHover",
            ["ButtonSolidPrimaryPressedForeground"] = "Workspace.OnAccent",
            ["ButtonSolidDisabledBackground"] = "Workspace.Raised",
            ["ButtonSolidDisabledForeground"] = "Workspace.Muted",
            ["DataGridRowPointeroverBackground"] = "Workspace.Hover",
            ["DataGridRowSelectedBackground"] = "Workspace.SelectionSurface",
            ["DataGridRowSelectedPointeroverBackground"] = "Workspace.SelectionSurface",
            ["DataGridCellFocusBorderBrush"] = "Workspace.Accent",
            ["DataGridLineBrush"] = "Workspace.Border",
            ["TextBoxDefaultBorderBrush"] = "Workspace.ControlBorder",
            ["TextBoxPointeroverBorderBrush"] = "Workspace.ControlBorder",
            ["ComboBoxSelectorBorderBrush"] = "Workspace.ControlBorder",
            ["ComboBoxSelectorPointeroverBorderBrush"] = "Workspace.ControlBorder",
            ["ClosableTagForeground"] = "Workspace.Text",
            ["ClosableTagBorder"] = "Workspace.ChipBorder",
            ["ClosableTagCloseButtonForeground"] = "Workspace.Text",
            ["ClosableTagCloseButtonPointeroverForeground"] = "Workspace.Text",
            ["ClosableTagCloseButtonPressedForeground"] = "Workspace.Accent",
            ["MenuFlyoutBackground"] = "Workspace.Overlay",
            ["ComboBoxPopupBackground"] = "Workspace.Overlay",
            ["AutoCompleteBoxPopupBackground"] = "Workspace.Overlay",
            ["PopConfirmBackground"] = "Workspace.Overlay",
            ["NotificationCardBackground"] = "Workspace.Overlay",
            ["FlyoutBackground"] = "Workspace.Overlay",
            ["ToolTipBackground"] = "Workspace.Overlay",
            ["MenuFlyoutBorderBrush"] = "Workspace.ControlBorder",
            ["ComboBoxPopupBorderBrush"] = "Workspace.ControlBorder",
            ["AutoCompleteBoxPopupBorderBrush"] = "Workspace.ControlBorder",
            ["PopConfirmBorderBrush"] = "Workspace.ControlBorder",
            ["NotificationCardBorderBrush"] = "Workspace.ControlBorder",
            ["FlyoutBorderBrush"] = "Workspace.ControlBorder",
            ["ToolTipBorderBrush"] = "Workspace.ControlBorder",
            ["ToolTipForeground"] = "Workspace.Text",
            ["FlyoutForeground"] = "Workspace.Text",
            ["PopConfirmContentForeground"] = "Workspace.Muted",
            ["MenuItemPointeroverBackground"] = "Workspace.Hover",
            ["ComboBoxItemPointeroverBackground"] = "Workspace.Hover",
            ["ComboBoxItemFocusBackground"] = "Workspace.Hover",
            ["ListBoxItemPointeroverBackground"] = "Workspace.Hover",
            ["TabItemLineHeaderPointeroverBackground"] = "Workspace.Hover",
            ["ComboBoxSelectorPointeroverBackground"] = "Workspace.Hover",
            ["MenuItemPressedBackground"] = "Workspace.AccentSurface",
            ["ComboBoxItemPressedBackground"] = "Workspace.AccentSurface",
            ["ListBoxItemPressedBackground"] = "Workspace.AccentSurface",
            ["TabItemLineHeaderPressedBackground"] = "Workspace.AccentSurface",
            ["ComboBoxSelectorPressedBackground"] = "Workspace.AccentSurface",
            ["ComboBoxItemSelectedBackground"] = "Workspace.AccentSurface",
            ["ComboBoxItemSelectedPointeroverBackground"] = "Workspace.AccentSurface",
            ["ListBoxItemSelectedBackground"] = "Workspace.SelectionSurface",
            ["ListBoxItemSelectedPointeroverBackground"] = "Workspace.SelectionSurface",
            ["MenuItemForeground"] = "Workspace.Text",
            ["MenuItemPointeroverForeground"] = "Workspace.Text",
            ["ComboBoxItemForeground"] = "Workspace.Text",
            ["ComboBoxItemPointeroverForeground"] = "Workspace.Text",
            ["ComboBoxItemFocusForeground"] = "Workspace.Text",
            ["ComboBoxItemPressedForeground"] = "Workspace.Text",
            ["ComboBoxItemSelectedForeground"] = "Workspace.Text",
            ["ListBoxItemPointeroverForeground"] = "Workspace.Text",
            ["ListBoxItemPressedForeground"] = "Workspace.Text",
            ["ListBoxItemSelectedForeground"] = "Workspace.SelectionForeground",
            ["MenuItemInputGestureTextForeground"] = "Workspace.Muted",
            ["MenuItemDisabledForeground"] = "Workspace.Muted",
            ["MenuItemDisabledInputGestureTextForeground"] = "Workspace.Muted",
            ["ListBoxItemDisabledForeground"] = "Workspace.Muted",
            ["TabItemHeaderDisabledForeground"] = "Workspace.Muted",
            ["TextBlockDisabledForeground"] = "Workspace.Muted",
            ["TabItemLineHeaderForeground"] = "Workspace.Muted",
            ["TabItemLineHeaderPointeroverForeground"] = "Workspace.Text",
            ["TabItemLineHeaderSelectedForeground"] = "Workspace.Text",
            ["TabItemLinePipePointeroverBorderBrush"] = "Workspace.ControlBorder",
            ["TabItemLinePipePressedBorderBrush"] = "Workspace.Accent",
            ["TabItemLinePipeSelectedBackground"] = "Workspace.Accent",
            ["TabItemIconSelectedForeground"] = "Workspace.Accent",
            ["ComboBoxSelectorBackground"] = "Workspace.Raised",
            ["ComboBoxSelectorFocusBackground"] = "Workspace.Raised",
            ["ComboBoxSelectorFocusBorderBrush"] = "Workspace.Accent",
            ["ComboBoxSelectorPressedBorderBrush"] = "Workspace.Accent",
            ["TextBoxFocusBorderBrush"] = "Workspace.Accent",
            ["TextBoxBorderedPointeroverBorderBrush"] = "Workspace.ControlBorder",
            ["ComboBoxSelectorBorderedFocusBorderBrush"] = "Workspace.Accent",
            ["ComboBoxSelectorBorderedPointeroverBorderBrush"] = "Workspace.ControlBorder",
            ["ComboBoxSelectorBorderedPressedBorderBrush"] = "Workspace.Accent",
            ["TextBoxSelectionBackground"] = "Workspace.Accent",
            ["TextBoxSelectionForeground"] = "Workspace.OnAccent",
            ["TextBlockSelectionBackground"] = "Workspace.Accent",
            ["TextBlockSelectionForeground"] = "Workspace.OnAccent",
            ["AdornerLayerBorderBrush"] = "Workspace.Accent",
            ["ToggleButtonPrimaryIndeterminateBorderBrush"] = "Workspace.Accent",
            ["CheckBoxCheckedDefaultBackground"] = "Workspace.Accent",
            ["CheckBoxCheckedDefaultBorderBrush"] = "Workspace.Accent",
            ["CheckBoxCheckedPointeroverBackground"] = "Workspace.AccentHover",
            ["CheckBoxCheckedPointeroverBorderBrush"] = "Workspace.AccentHover",
            ["CheckBoxDefaultBorderBrush"] = "Workspace.ControlBorder",
            ["CheckBoxPointeroverBorderBrush"] = "Workspace.Accent",
            ["CheckBoxGlyphFill"] = "Workspace.OnAccent",
            ["CheckBoxCardCheckedBackground"] = "Workspace.AccentSurface",
            ["CheckBoxCardCheckedBorderBrush"] = "Workspace.Accent",
            ["CheckBoxCardCheckedPointeroverBorderBrush"] = "Workspace.AccentHover",
            ["RadioButtonCheckIconDefaultBackground"] = "Workspace.Accent",
            ["RadioButtonCheckIconDefaultBorderBrush"] = "Workspace.Accent",
            ["RadioButtonCheckIconPointeroverBackground"] = "Workspace.AccentHover",
            ["RadioButtonCheckIconPointeroverBorderBrush"] = "Workspace.AccentHover",
            ["RadioButtonUncheckIconDefaultBorderBrush"] = "Workspace.ControlBorder",
            ["RadioButtonUncheckIconPointeroverBorderBrush"] = "Workspace.Accent",
            ["RadioButtonCheckGlyphFill"] = "Workspace.OnAccent",
            ["RadioButtonButtonCheckedForeground"] = "Workspace.Accent",
            ["RadioButtonButtonCheckedBackground"] = "Workspace.AccentSurface",
            ["RadioButtonCardCheckedBackground"] = "Workspace.AccentSurface",
            ["RadioButtonCardCheckDefaultBorderBrush"] = "Workspace.Accent",
            ["RadioButtonCardCheckPointeroverBorderBrush"] = "Workspace.AccentHover",
            ["SliderTrackForeground"] = "Workspace.Accent",
            ["SliderThumbBorderBrush"] = "Workspace.Accent",
            ["SliderThumbPointeroverBorderBrush"] = "Workspace.AccentHover",
            // AX-02: ToggleSwitch tracks and knob (switch off = ControlBorder, on = Accent, knob = OnAccent; all 3:1 or better on the surfaces).
            ["ToggleSwitchContainerUnCheckedDefaultBackground"] = "Workspace.ControlBorder",
            ["ToggleSwitchContainerUnCheckedPointeroverBackground"] = "Workspace.ControlBorder",
            ["ToggleSwitchContainerUnCheckedPressedBackground"] = "Workspace.ControlBorder",
            ["ToggleSwitchContainerCheckedDefaultBackground"] = "Workspace.Accent",
            ["ToggleSwitchContainerCheckedPointeroverBackground"] = "Workspace.AccentHover",
            ["ToggleSwitchIndicatorBackground"] = "Workspace.OnAccent",
            ["ProgressBarIndicatorBrush"] = "Workspace.Accent",
            ["ProgressBarPrimaryForeground"] = "Workspace.Accent",
            ["PaginationButtonSelectedForeground"] = "Workspace.Accent",
            ["PaginationButtonSelectedBackground"] = "Workspace.AccentSurface",
            ["TabItemLineHeaderSelectedBackground"] = "Workspace.AccentSurface",
            ["TabItemButtonHeaderSelectedBackground"] = "Workspace.AccentSurface",
            ["TabItemButtonHeaderSelectedForeground"] = "Workspace.Accent",
            ["BreadcrumbItemPointeroverForeground"] = "Workspace.Accent",
            ["BannerInformationBackground"] = "Workspace.AccentSurface",
            ["BannerInformationBorderBrush"] = "Workspace.Accent",
            ["NotificationCardInformationIconForeground"] = "Workspace.Accent",
            ["NotificationCardLightInformationBackground"] = "Workspace.AccentSurface",
            ["NotificationCardLightInformationBorderBrush"] = "Workspace.Accent",
            ["LoadingIconForeground"] = "Workspace.Accent",
            ["BadgePrimaryBadgeBackground"] = "Workspace.Accent",
            ["BadgeForeground"] = "Workspace.OnAccent",
            ["BadgeInvertedPrimaryBadgeForeground"] = "Workspace.Accent",
            ["BadgeLightPrimaryBadgeBackground"] = "Workspace.AccentSurface",
            ["BadgeLightPrimaryBadgeForeground"] = "Workspace.Accent",
        };
        var variations = new Dictionary<string, ThemeTokenVariation>(StringComparer.Ordinal)
        {
            ["ButtonDefaultDisabledBorderBrush"] = ThemeTokenVariation.DisabledOutline,
            ["ButtonSolidDisabledBorderBrush"] = ThemeTokenVariation.DisabledOutline,
            ["CheckBoxCheckedDisabledBackground"] = ThemeTokenVariation.DisabledOutline,
            ["CheckBoxCheckedDisabledBorderBrush"] = ThemeTokenVariation.DisabledOutline,
            ["CheckBoxCardCheckedDisabledBorderBrush"] = ThemeTokenVariation.DisabledOutline,
            ["RadioButtonCheckIconDisabledBackground"] = ThemeTokenVariation.DisabledOutline,
            ["RadioButtonCheckIconDisabledBorderBrush"] = ThemeTokenVariation.DisabledOutline,
            ["SliderThumbDisabledBorderBrush"] = ThemeTokenVariation.DisabledOutline,
            ["ToggleSwitchContainerCheckedDisabledBackground"] = ThemeTokenVariation.DisabledOutline,
            ["ButtonSolidPrimaryPressedBackground"] = ThemeTokenVariation.PrimaryPressedAccent,
            ["ButtonSolidPrimaryPressedBorderBrush"] = ThemeTokenVariation.PrimaryPressedAccent,
            ["Workspace.AccentButtonPressedBackground"] = ThemeTokenVariation.PrimaryPressedAccent,
            ["Workspace.SegmentPressed"] = ThemeTokenVariation.SegmentPressed,
            ["Workspace.ChipFill"] = ThemeTokenVariation.ChipFill,
            ["ClosableTagBackground"] = ThemeTokenVariation.ChipFill,
            ["Workspace.TagCategory.General.ChipBackground"] = ThemeTokenVariation.ChipFill,
            ["Workspace.Status.Neutral.Background"] = ThemeTokenVariation.ChipFill,
            ["Workspace.LoadingPlaceholder"] = ThemeTokenVariation.ChipFill,
            ["Workspace.ChipHoverFill"] = ThemeTokenVariation.ChipHoverFill,
            ["Workspace.QuietChipFill"] = ThemeTokenVariation.QuietChipFill,
            ["Workspace.QuietChipHoverFill"] = ThemeTokenVariation.QuietChipHoverFill,
            ["Workspace.TagCategory.Artist.ChipBackground"] = ThemeTokenVariation.TagChipArtistBackground,
            ["Workspace.TagCategory.Copyright.ChipBackground"] = ThemeTokenVariation.TagChipCopyrightBackground,
            ["Workspace.TagCategory.Character.ChipBackground"] = ThemeTokenVariation.TagChipCharacterBackground,
            ["Workspace.TagCategory.Meta.ChipBackground"] = ThemeTokenVariation.TagChipMetaBackground,
            ["Workspace.LoadingShimmerHighlight"] = ThemeTokenVariation.LoadingShimmerHighlight,
            ["Workspace.MediaOverlayScrim"] = ThemeTokenVariation.MediaOverlayScrim,
            ["Workspace.MediaOverlayScrimHover"] = ThemeTokenVariation.MediaOverlayScrimHover,
            ["Workspace.MediaOverlayScrimPressed"] = ThemeTokenVariation.MediaOverlayScrimPressed,
            ["Workspace.OnMediaOverlayScrim"] = ThemeTokenVariation.OnMediaOverlayScrim,
            ["Workspace.MediaOverlayBorder"] = ThemeTokenVariation.MediaOverlayBorder,
            ["CheckBoxCheckedPressedBackground"] = ThemeTokenVariation.PressedAccent,
            ["CheckBoxCheckedPressedBorderBrush"] = ThemeTokenVariation.PressedAccent,
            ["RadioButtonCheckIconPressedBackground"] = ThemeTokenVariation.PressedAccent,
            ["RadioButtonCheckIconPressedBorderBrush"] = ThemeTokenVariation.PressedAccent,
            ["SliderThumbPressedBorderBrush"] = ThemeTokenVariation.PressedAccent,
            ["ToggleSwitchContainerCheckedPressedBackground"] = ThemeTokenVariation.PressedAccent,
            ["CheckBoxPressedBorderBrush"] = ThemeTokenVariation.PressedAccentBorder,
            ["CheckBoxCardCheckedPressedBorderBrush"] = ThemeTokenVariation.PressedAccentBorder,
            ["RadioButtonUncheckIconPressedBorderBrush"] = ThemeTokenVariation.PressedAccentBorder,
            ["RadioButtonCardCheckPressedBorderBrush"] = ThemeTokenVariation.PressedAccentBorder,
            ["BreadcrumbItemPressedForeground"] = ThemeTokenVariation.PressedAccentText,
            ["GridSplitterPreviewBackground"] = ThemeTokenVariation.AccentPreview,
            ["Workspace.ToolbarToggleSurface"] = ThemeTokenVariation.ToolbarToggleSurface,
            ["Workspace.ToolbarToggleForeground"] = ThemeTokenVariation.ToolbarToggleForeground,
            ["Workspace.CaptionCloseBackground"] = ThemeTokenVariation.CaptionCloseBackground,
            ["Workspace.OnCaptionClose"] = ThemeTokenVariation.OnCaptionClose,
            ["Workspace.MediaBarScrim"] = ThemeTokenVariation.MediaBarScrim,
            ["DataGridDropLocationIndicatorBackground"] = ThemeTokenVariation.AccentPreview,
        };

        mirrors.Add("ScrollBarThumbForeground", "Workspace.ControlBorder");
        if (!light)
            mirrors.Add("ScrollBarThumbPointeroverForeground", "Workspace.Muted");
        if (light)
        {
            // These overrides exist only in Light. Dark inherits Semi/Ursa defaults;
            // absence is NOT permission to invent the corresponding Dark overrides.
            mirrors.Add("TextBoxPlaceholderForeground", "Workspace.Muted");
            mirrors.Add("ComboBoxSelectorPlaceHolderForeground", "Workspace.Muted");
            mirrors.Add("CheckBoxDisabledForeground", "Workspace.Muted");
            mirrors.Add("RadioButtonDisabledForeground", "Workspace.Muted");
            mirrors.Add("ExpanderHeaderDisabledForeground", "Workspace.Muted");
            mirrors.Add("TextBoxDisabledForeground", "Workspace.Muted");
            mirrors.Add("ExpanderIconForeground", "Workspace.Muted");
            mirrors.Add("ExpanderContentForeground", "Workspace.Text");
            mirrors.Add("ExpanderHeaderForeground", "Workspace.Text");
            mirrors.Add("ExpanderSeparatorBorderBrush", "Workspace.Border");
            mirrors.Add("MenuItemSeparatorBackground", "Workspace.Border");
            mirrors.Add("CommandBarSeparatorBackground", "Workspace.Border");
            mirrors.Add("DateTimePickerSeparatorBackground", "Workspace.Border");
            // Empty slider/progress rails share the neutral track role; their fills do not.
            mirrors.Add("SliderTrackBackground", "Workspace.ProgressTrack");
            mirrors.Add("SliderTickForeground", "Workspace.Border");
            mirrors.Add("HyperlinkButtonForeground", "Workspace.Accent");
            mirrors.Add("HyperlinkButtonPointeroverForeground", "Workspace.AccentHoverText");
            variations.Add("HyperlinkButtonPressedForeground", ThemeTokenVariation.PressedAccentText);
            variations.Add("ScrollBarThumbPointeroverForeground", ThemeTokenVariation.ScrollBarHover);
        }
        return new ThemeTokenMap(mirrors.ToFrozenDictionary(StringComparer.Ordinal),
            variations.ToFrozenDictionary(StringComparer.Ordinal));
    }
}

/// <summary>Immutable, case-sensitive classification for one built-in theme's explicit resources.</summary>
internal sealed record ThemeTokenMap(
    FrozenDictionary<string, string> Mirrors,
    FrozenDictionary<string, ThemeTokenVariation> Variations)
{
    internal ThemeTokenClassification Classify(string key)
    {
        if (ThemeTokens.Seeds.Contains(key)) return ThemeTokenClassification.Seed;
        if (Mirrors.ContainsKey(key)) return ThemeTokenClassification.Mirror;
        if (Variations.ContainsKey(key)) return ThemeTokenClassification.Variation;
        if (key == ThemeTokens.ShadowSeed || ThemeTokens.ShadowMirrors.ContainsKey(key)
            || ThemeTokens.ElevationShadowKeys.Contains(key) || ThemeTokens.AccentGlowShadowKeys.Contains(key))
            return ThemeTokenClassification.Shadow;
        return ThemeTokenClassification.Unknown;
    }
}
