using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// TH3: the sentences of the colour dialog built from a model state, in the language shown. The contrast is always written out
/// ("4.8 : 1 – good", "3.1 : 1 – too weak for text"), never left to a colour; the ratio is cut to one decimal
/// (<see cref="ThemeColorMath.DisplayRatio"/>), so a pair the gate refuses never reads as 4.5. Pure apart from <see cref="Texts"/>.
/// </summary>
internal static class ThemeColorsText
{
    /// <summary>The name of Light or Dark, as the tabs and the preview title say it.</summary>
    internal static string VariantName(ThemeTokenTheme theme) => Texts.T(theme == ThemeTokenTheme.Light ? "theme.light" : "theme.dark");

    /// <summary>The name of a role (<c>theme.color.&lt;id&gt;</c>).</summary>
    internal static string RoleName(string roleId) => Texts.T("theme.color." + roleId);

    /// <summary>The name of an accent preset (<c>theme.accent.&lt;id&gt;</c>).</summary>
    internal static string PresetName(string presetId) => Texts.T("theme.accent." + presetId);

    /// <summary>"4.8 : 1 – good", "3.1 : 1 – too weak for text" or "2.4 : 1 – too weak for borders and marks": the displayed pair of a role.</summary>
    internal static string Contrast(ThemeRoleView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        string key = view.PairPasses ? "theme.colors.contrast.good" : view.IsTextPair ? "theme.colors.contrast.weakText" : "theme.colors.contrast.weakMark";
        return Texts.T(key, Ratio(view.Ratio));
    }

    /// <summary>The ratio cut to one decimal, in the language's number format ("4.8", German "4,8"; always one decimal).</summary>
    internal static string Ratio(double ratio) => ThemeColorMath.DisplayRatio(ratio).ToString("0.0", Texts.Culture);

    /// <summary>"Measured against: Surface": what the displayed ratio of a role is taken against.</summary>
    internal static string Against(ThemeRoleView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return Texts.T("theme.colors.contrast.against", RoleName(view.CounterpartRoleId));
    }

    /// <summary>
    /// The second line of a role: other text pairs of the role below 4.5 : 1 (they block Apply), else contrast warnings
    /// for the role; empty when there is nothing more to say.
    /// </summary>
    internal static string Extra(ThemeRoleView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        // A failing displayed text pair is one of the role's errors and is already said by <see cref="Contrast"/>.
        int others = view.PairPasses ? view.Errors : Math.Max(0, view.Errors - (view.IsTextPair ? 1 : 0));
        if (others > 0) return Texts.T("theme.colors.contrast.otherErrors", others);
        return view.Warnings > 0 && view.PairPasses ? Texts.T("theme.colors.contrast.warnings", view.Warnings) : string.Empty;
    }

    /// <summary>"Default" or "Changed".</summary>
    internal static string State(ThemeRoleView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return Texts.T(view.IsCustom ? "theme.colors.state.custom" : "theme.colors.state.default");
    }

    /// <summary>
    /// The sentence under Apply while the gate refuses the draft, or null. TS-40: with a failing pair at hand it names the variant, the
    /// text role, the surface it sits on, the measured ratio and the required one ("in Dark, Text on Surface has 2.1 : 1, needs 4.5 : 1").
    /// </summary>
    internal static string? BlockText(ThemeApplyBlock? block)
    {
        if (block == null) return null;
        if (block.Issue is { Ratio: { } ratio } issue)
            return Texts.T("theme.colors.blockedDetail", VariantName(block.Theme), KeyName(block.Theme, issue.Foreground),
                KeyName(block.Theme, issue.Background), Ratio(ratio), Ratio(issue.Required));
        return block.RoleId is { } role ? Texts.T("theme.colors.blocked", VariantName(block.Theme), RoleName(role))
            : Texts.T("theme.colors.blockedGeneric", VariantName(block.Theme));
    }

    /// <summary>The role name a resource key belongs to (a seed, a mirror or a derived key); the bare key when no role offers it.</summary>
    internal static string KeyName(ThemeTokenTheme theme, string key)
    {
        foreach (string seed in ThemeCustomization.SeedsOf(theme, key))
            if (ThemeUserColors.OwnerOf(seed) is { } owner) return RoleName(owner.Id);
        return key.StartsWith("Workspace.", StringComparison.Ordinal) ? key["Workspace.".Length..] : key;
    }

    /// <summary>WCAG contrast sentence shown inside the color picker.</summary>
    internal static string PickerContrast(ThemeRoleView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return PickerContrast(view.Ratio, view.Minimum, view.IsTextPair);
    }

    /// <summary>WCAG contrast sentence for a ratio against a required minimum (4.5 : 1 for text, 3.0 : 1 for borders and marks).</summary>
    internal static string PickerContrast(double ratio, double minimum, bool isTextPair)
    {
        string key = ThemeColorMath.WcagLevel(ratio, minimum) switch
        {
            WcagContrastLevel.Aaa => "theme.colors.picker.contrastAaa",
            WcagContrastLevel.Aa => "theme.colors.picker.contrastAa",
            _ => isTextPair ? "theme.colors.picker.contrastFailText" : "theme.colors.picker.contrastFailMark"
        };
        return Texts.T(key, Ratio(ratio));
    }

    /// <summary>"Measured against: Surface (#EFECE6)" — counterpart role name and its hex value.</summary>
    internal static string PickerAgainst(string counterpartName, Color counterpartColor) =>
        Texts.T("theme.colors.picker.against", counterpartName, ThemeColorMath.Format(counterpartColor));

    /// <summary>Compact RGB and HSV readout shown in the color picker header.</summary>
    internal static string PickerComponents(Color color)
    {
        (int hue, int saturation, int value) = ThemeColorMath.RoundHsv(color);
        return $"{ThemeColorMath.FormatRgb(color)} · HSV {Texts.T("theme.colors.picker.degrees", hue)}, {Texts.T("theme.colors.picker.percent", saturation)}, {Texts.T("theme.colors.picker.percent", value)}";
    }

    /// <summary>Catalog key for the format-specific import notice shown in the color dialog, or null for native themes.</summary>
    internal static string? ImportOriginNoticeKey(ThemeImportOrigin? origin) => origin switch
    {
        ThemeImportOrigin.Kde => "settings.userThemes.importKdeNotice",
        ThemeImportOrigin.Gtk => "settings.userThemes.importGtkNotice",
        ThemeImportOrigin.Base16 => "settings.userThemes.importBase16Notice",
        ThemeImportOrigin.Base16Inferred => "settings.userThemes.importBase16InferredNotice",
        ThemeImportOrigin.Base24 => "settings.userThemes.importBase24Notice",
        ThemeImportOrigin.Base24Inferred => "settings.userThemes.importBase24InferredNotice",
        ThemeImportOrigin.VsCode => "settings.userThemes.importVsCodeNotice",
        ThemeImportOrigin.VsCodeInferred => "settings.userThemes.importVsCodeInferredNotice",
        ThemeImportOrigin.WindowsTerminal => "settings.userThemes.importWindowsTerminalNotice",
        _ => null
    };

    /// <summary>Explains why a separate Reader palette preset stays active instead of following the edited App theme.</summary>
    internal static string? ReaderSeparateNotice(string? readerPaletteName)
    {
        if (string.IsNullOrWhiteSpace(readerPaletteName)
            || string.Equals(readerPaletteName, ReaderPalette.AppTheme, StringComparison.OrdinalIgnoreCase))
            return null;
        return Texts.T("settings.userThemes.readerSeparateNotice", readerPaletteName, Texts.T("settings.reader.palette.app"));
    }

    /// <summary>Localized display name for a Workspace seed: the curated role name when primary, else the short token suffix.</summary>
    internal static string SeedDisplayName(string seed)
    {
        foreach (ThemeUserColor role in ThemeUserColors.All)
            if (string.Equals(role.Seed, seed, StringComparison.Ordinal))
                return RoleName(role.Id);
        const string prefix = "Workspace.";
        return seed.StartsWith(prefix, StringComparison.Ordinal) ? seed[prefix.Length..] : seed;
    }

    /// <summary>Single-line summary of the four import report categories for the dialog expander header.</summary>
    internal static string ImportReportSummary(ThemeImportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return string.Join(" · ",
            Texts.T("settings.userThemes.importReport.title"),
            Texts.T("settings.userThemes.importReport.direct", report.DirectCount),
            Texts.T("settings.userThemes.importReport.derived", report.DerivedCount),
            Texts.T("settings.userThemes.importReport.adjusted", report.AdjustedCount),
            Texts.T("settings.userThemes.importReport.omitted", report.OmittedCount));
    }

    /// <summary>Per-role breakdown grouped into the four report categories.</summary>
    internal static string ImportReportDetails(ThemeImportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return string.Join(Environment.NewLine,
            FormatCategory("settings.userThemes.importReport.direct", report.ByOutcome(ThemeImportOutcome.Direct)),
            FormatCategory("settings.userThemes.importReport.derived", report.ByOutcome(ThemeImportOutcome.Derived)),
            FormatCategory("settings.userThemes.importReport.adjusted", report.ByOutcome(ThemeImportOutcome.AdjustedForContrast)),
            FormatCategory("settings.userThemes.importReport.omitted", report.ByOutcome(ThemeImportOutcome.Omitted)));
    }

    private static string FormatCategory(string key, IReadOnlyList<ThemeImportEntry> entries)
    {
        string list = entries.Count == 0
            ? Texts.T("settings.userThemes.importReport.none")
            : string.Join(", ", entries.Select(FormatEntry));
        return Texts.T(key, list);
    }

    private static string FormatEntry(ThemeImportEntry entry)
    {
        string label = entry.TargetSeed != null
            ? (entry.SourceKey != null ? $"{SeedDisplayName(entry.TargetSeed)} ({entry.SourceKey})" : SeedDisplayName(entry.TargetSeed))
            : (entry.SourceKey ?? string.Empty);
        if (entry.Outcome == ThemeImportOutcome.AdjustedForContrast && entry.OriginalHex != null && entry.FinalHex != null)
            return $"{label}: {entry.OriginalHex} → {entry.FinalHex}";
        return label;
    }
}
