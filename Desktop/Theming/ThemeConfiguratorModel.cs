using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// One row of the colour dialog: a role in one variant as the preview shows it. <paramref name="Ratio"/> is the contrast of the
/// role's displayed pair (<see cref="ThemeUserColor.Counterpart"/>), unrounded; <paramref name="PairPasses"/> says whether it meets
/// <paramref name="Minimum"/>. <paramref name="Errors"/> and <paramref name="Warnings"/> count every failing pair of the whole gate
/// that involves the role (<see cref="ThemeCustomization.ForRole"/>), so a weak derived colour is named at its role.
/// </summary>
internal sealed record ThemeRoleView(ThemeUserColor Role, ThemeTokenTheme Theme, Color Color, string Hex, bool IsCustom, string CounterpartRoleId,
    double Ratio, double Minimum, bool PairPasses, int Errors, int Warnings, Color CounterpartColor = default)
{
    internal string RoleId => Role.Id;
    /// <summary>A pair that must reach 4.5 : 1 (text) rather than 3 : 1 (a border or mark).</summary>
    internal bool IsTextPair => Minimum >= ContrastGate.TextMinimum;
    /// <summary>Whether the edited role itself serves as the background surface of its displayed contrast pair.</summary>
    internal bool IsSurfaceRole => Role.Id is ThemeUserColors.Background or ThemeUserColors.Surface;
    /// <summary>WCAG 2.1 contrast classification of the displayed pair.</summary>
    internal WcagContrastLevel WcagLevel => ThemeColorMath.WcagLevel(Ratio, Minimum);
}

/// <summary>Why Apply is refused: the first variant (Light, then Dark) with a text pair below 4.5 : 1 and, when one role owns it, that role.</summary>
/// <param name="Issue">The first failing pair of the refused variant (foreground, background surface, measured and required ratio), for the sentence under Apply.</param>
internal sealed record ThemeApplyBlock(ThemeTokenTheme Theme, string? RoleId, int ErrorCount, ThemeContrastIssue? Issue = null);

/// <summary>How a typed colour was taken.</summary>
internal enum ThemeHexResult { Changed, Unchanged, Invalid }

/// <summary>
/// Keeps the saved overrides, the draft and a preview for each editable base. Every edit builds a new immutable draft.
/// A role set to its built-in colour is reset. A draft can be committed once every editable base passes the contrast gate.
/// </summary>
internal sealed partial class ThemeConfiguratorModel
{
    private static readonly ThemeTokenTheme[] BothVariants = { ThemeTokenTheme.Light, ThemeTokenTheme.Dark };
    private readonly Func<ThemeTokenTheme, ThemePaletteBase> _baseOf;
    private readonly IReadOnlyList<ThemeTokenTheme> _variants;
    private readonly Dictionary<ThemeTokenTheme, ThemePreview> _previews = new();
    private ThemeColorOverrides _draft;
    private PersonalAppearance _appearance;

    internal ThemeConfiguratorModel(ThemeColorOverrides saved, Func<ThemeTokenTheme, ThemePaletteBase> baseOf, ThemeTokenTheme? fixedVariant = null,
        PersonalAppearance? appearance = null)
    {
        SavedAppearance = _appearance = (appearance ?? PersonalAppearance.Default).Normalize();
        Saved = saved ?? throw new ArgumentNullException(nameof(saved));
        _baseOf = baseOf ?? throw new ArgumentNullException(nameof(baseOf));
        _variants = fixedVariant is { } variant ? new[] { variant } : BothVariants;
        _draft = saved;
    }

    /// <summary>Raised after every change of <see cref="Draft"/>.</summary>
    internal event EventHandler? Changed;

    /// <summary>What the profile has now.</summary>
    internal ThemeColorOverrides Saved { get; private set; }

    /// <summary>What the dialog shows and would apply.</summary>
    internal ThemeColorOverrides Draft => _draft;

    internal bool IsDirty => !_draft.Equals(Saved) || AppearanceIsDirty;

    /// <summary>TS-11: the personal shape/density/font/reader choices of the profile. They belong to the user, not to a theme.</summary>
    internal PersonalAppearance SavedAppearance { get; private set; }

    /// <summary>The personal choices the dialog shows; a different selected theme never changes them.</summary>
    internal PersonalAppearance Appearance => _appearance;

    internal bool AppearanceIsDirty => !_appearance.Equals(SavedAppearance);

    /// <summary>Takes a personal choice into the draft (normalized into its bounds). False when nothing changed.</summary>
    internal bool SetAppearance(PersonalAppearance appearance) => ReplaceAppearance((appearance ?? throw new ArgumentNullException(nameof(appearance))).Normalize());

    /// <summary>Resets one area to "the theme decides"; the other areas and all colours stay.</summary>
    internal bool ResetAppearance(PersonalAppearanceArea area) => ReplaceAppearance(_appearance.Reset(area));

    /// <summary>The personal choices of the draft as overrides for the resolver, on top of <paramref name="overrides"/>.</summary>
    internal PersonalDesignOverrides PersonalOverrides(PersonalDesignOverrides? overrides = null) =>
        ThemeCustomization.WithAppearance(overrides ?? PersonalDesignOverrides.Empty, _appearance);

    /// <summary>The built-in colour of a role's primary seed in a variant (what "reset" returns to).</summary>
    internal Color BuiltIn(ThemeTokenTheme theme, string roleId) => _baseOf(theme).Colors[ThemeUserColors.Require(roleId).Seed];

    internal Color BuiltInAccent(ThemeTokenTheme theme) => BuiltIn(theme, ThemeUserColors.Accent);

    /// <summary>The palette and gate report the draft gives in a variant (cached until the draft changes).</summary>
    internal ThemePreview Preview(ThemeTokenTheme theme)
    {
        if (!_previews.TryGetValue(theme, out ThemePreview? preview))
            _previews[theme] = preview = ThemeCustomization.Preview(_baseOf(theme), _draft.ColorsFor(theme));
        return preview;
    }

    /// <summary>The eight roles of a variant in dialog order.</summary>
    internal IReadOnlyList<ThemeRoleView> Roles(ThemeTokenTheme theme) => ThemeUserColors.All.Select(role => Role(theme, role.Id)).ToArray();

    internal ThemeRoleView Role(ThemeTokenTheme theme, string roleId)
    {
        ThemeUserColor role = ThemeUserColors.Require(roleId);
        ThemePreview preview = Preview(theme);
        Color color = preview.Palette.Colors[role.Seed];
        (string measured, double minimum) = Measured(theme, role);
        Color counterpart = preview.Palette.Colors[role.Counterpart];
        double ratio = ContrastRules.Contrast(ThemeColorMath.Format(preview.Palette.Colors[measured]), ThemeColorMath.Format(counterpart));
        IReadOnlyList<ThemeContrastIssue> findings = ThemeCustomization.ForRole(preview.Contrast, theme, roleId);
        IReadOnlyDictionary<string, string> explicitSeeds = _draft.For(theme);
        return new ThemeRoleView(role, theme, color, ThemeColorMath.Format(color), role.Seeds.Any(explicitSeeds.ContainsKey),
            ThemeUserColors.OwnerOf(role.Counterpart)?.Id ?? roleId, ratio, minimum,
            ThemeColorMath.DisplayRatio(ratio) >= minimum, findings.Count(issue => issue.Severity == ThemeContrastSeverity.Error),
            findings.Count(issue => issue.Severity == ThemeContrastSeverity.Warning), counterpart);
    }

    /// <summary>
    /// The colour whose contrast against the counterpart the row shows, and what it must reach. Normally the role's own seed and its
    /// minimum. A text pair (4.5) keeps the gate's text minimum. A border/mark pair (3 : 1) takes the lower value the gate reviewed for
    /// exactly that pair (the built-in Light border is 2.88 : 1 against 2.8 reviewed); when the gate has no rule for the seed itself
    /// (Dark's decorative border) the first related seed the gate does check against the counterpart (the control border, which follows
    /// the border) is shown instead.
    /// </summary>
    private static (string Seed, double Minimum) Measured(ThemeTokenTheme theme, ThemeUserColor role)
    {
        if (role.Minimum >= ContrastGate.TextMinimum) return (role.Seed, role.Minimum);
        IReadOnlyList<ContrastRule> rules = ContrastRules.For(theme == ThemeTokenTheme.Dark ? ContrastTheme.Dark : ContrastTheme.Light);
        double? Reviewed(string seed) => rules.Where(rule => rule.Backdrop == null && rule.Foreground == seed && rule.Background == role.Counterpart)
            .Select(rule => (double?)rule.Minimum).Min();
        foreach (string seed in role.Seeds)
            if (Reviewed(seed) is { } reviewed) return (seed, Math.Min(role.Minimum, reviewed));
        return (role.Seed, role.Minimum);
    }

    /// <summary>Sets a role's colour in a variant; the built-in colour resets the role instead. False when nothing changed.</summary>
    internal bool SetRole(ThemeTokenTheme theme, string roleId, Color color)
    {
        Color opaque = ThemeCustomization.ParseHex(ThemeColorMath.Format(color));
        ThemeColorOverrides next = opaque == BuiltIn(theme, roleId)
            ? _draft.ResetRole(theme, roleId) : _draft.WithRole(theme, roleId, opaque);
        return Replace(next);
    }

    /// <summary>The hex field: a valid <c>#RRGGBB</c> sets the role, anything else changes nothing.</summary>
    internal ThemeHexResult SetRoleHex(ThemeTokenTheme theme, string roleId, string? text)
    {
        if (!ThemeColorMath.TryParse(text, out Color color)) return ThemeHexResult.Invalid;
        return SetRole(theme, roleId, color) ? ThemeHexResult.Changed : ThemeHexResult.Unchanged;
    }

    internal bool ResetRole(ThemeTokenTheme theme, string roleId) => Replace(_draft.ResetRole(theme, roleId));

    /// <summary>"Reset all": both variants back to the built-in colours.</summary>
    internal bool ResetAll() => Replace(ThemeColorOverrides.Empty);

    private bool ReplaceAppearance(PersonalAppearance next)
    {
        if (next.Equals(_appearance)) return false;
        _appearance = next;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Sets the accent of the editable variants to a preset.</summary>
    internal bool ApplyPreset(ThemeAccentPreset preset) => Replace(ThemeAccentPresets.Apply(_draft, preset, BuiltInAccent, _variants));

    /// <summary>The preset the draft's accent matches in the editable variants, or null.</summary>
    internal ThemeAccentPreset? ActivePreset => ThemeAccentPresets.Active(_draft, BuiltInAccent, _variants);

    /// <summary>Null while the edited variants pass the gate. Otherwise describes the first refusal.</summary>
    internal ThemeApplyBlock? Block
    {
        get
        {
            foreach (ThemeTokenTheme theme in _variants)
            {
                ThemePreview preview = Preview(theme);
                if (preview.Accepted) continue;
                // The sentence says the colour "is too weak for text": a changed role whose colour is the text of a failing pair is named before
                // a changed role that is only its background (a custom accent under text made as light as the panel is not the culprit).
                ThemeContrastIssue[] Errors(ThemeUserColor role) => ThemeCustomization.ForRole(preview.Contrast, theme, role.Id)
                    .Where(issue => issue.Severity == ThemeContrastSeverity.Error).ToArray();
                bool Changed(ThemeUserColor role) => role.Seeds.Any(_draft.For(theme).ContainsKey);
                bool IsText(ThemeUserColor role, ThemeContrastIssue issue) => ThemeCustomization.SeedsOf(theme, issue.Foreground).Any(role.Seeds.Contains);
                string? owner = (ThemeUserColors.All.FirstOrDefault(role => Changed(role) && Errors(role).Any(issue => IsText(role, issue)))
                    ?? ThemeUserColors.All.FirstOrDefault(role => Changed(role) && Errors(role).Length > 0))?.Id;
                ThemeContrastIssue? issue = preview.Contrast.Errors.FirstOrDefault(error => error.Ratio != null && owner != null
                    && ThemeCustomization.SeedsOf(theme, error.Foreground).Any(ThemeUserColors.Require(owner).Seeds.Contains))
                    ?? preview.Contrast.Errors.FirstOrDefault(error => error.Ratio != null);
                return new ThemeApplyBlock(theme, owner, preview.Contrast.Errors.Count, issue);
            }
            return null;
        }
    }

    /// <summary>The draft differs from what is saved and the edited variants pass the gate.</summary>
    internal bool CanApply => IsDirty && Block == null;

    /// <summary>The draft was saved: it is now the baseline.</summary>
    internal void MarkSaved(ThemeColorOverrides saved)
    {
        Saved = saved ?? throw new ArgumentNullException(nameof(saved));
        SavedAppearance = _appearance;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool Replace(ThemeColorOverrides next)
    {
        if (next.Equals(_draft)) return false;
        _draft = next;
        _previews.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
