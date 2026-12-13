using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Motion;
using Avalonia.VisualTree;
using Serilog;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Writes generated palettes (<see cref="ThemePalette"/>) into one resource dictionary: a single merged dictionary of the
/// target whose <c>ThemeDictionaries[Dark/Light]</c> hold the brushes and shadows. Every apply replaces that merged dictionary
/// as a whole, so the owner raises one resource change and every <c>DynamicResource</c> follows live, without a restart.
/// Separate from <see cref="ThemeRuntime"/> so the applying can be tested on a plain dictionary without an application.
/// </summary>
internal sealed class ThemeRuntimeHost
{
    private readonly IResourceDictionary _target;
    private readonly FrozenDictionary<ThemeTokenTheme, ThemePaletteBase> _bases;
    private ThemePalette _sepia;
    private ThemePalette _classicDark;
    private ThemePalette _classicLight;
    private readonly ThemePalette _highContrastDark;
    private readonly ThemePalette _highContrastLight;
    private readonly Dictionary<ThemeTokenTheme, ThemePalette> _palettes = new();
    private readonly Dictionary<ThemeTokenTheme, ThemePalette> _baseApplied = new();
    // The stored overrides last handled per base (applied or refused), so an unchanged settings save does not rebuild the palette.
    private readonly Dictionary<ThemeTokenTheme, IReadOnlyDictionary<string, string>> _requested = new();
    private Color? _systemAccent;
    private ResourceDictionary? _generated;
    private ResolvedDesignTokens? _darkTokens, _lightTokens;
    private ThemeTokenDocument? _document;
    private ThemeFontCollection? _fonts;
    internal ThemeFontCollection? InstalledFonts { get; set; }
    internal ThemeFontSelection? InstalledFontSelection { get; set; }
    private PersonalDesignOverrides _personal = PersonalDesignOverrides.Empty;
    private SystemDesignSignals _system = SystemDesignSignals.None;
    private ThemeColorOverrides _legacy = ThemeColorOverrides.Empty;
    private CjkScript _fontScript;
    private string? _systemUiFamilies;

    internal ThemeRuntimeHost(IResourceDictionary target, ThemePaletteBase dark, ThemePaletteBase light)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        ArgumentNullException.ThrowIfNull(dark);
        ArgumentNullException.ThrowIfNull(light);
        if (dark.Theme != ThemeTokenTheme.Dark || light.Theme != ThemeTokenTheme.Light)
            throw new ArgumentException("The Dark and Light bases must be the Dark and Light palettes.");
        _bases = new Dictionary<ThemeTokenTheme, ThemePaletteBase> { [ThemeTokenTheme.Dark] = dark, [ThemeTokenTheme.Light] = light }.ToFrozenDictionary();
        _sepia = WorkspaceThemePresets.BuildSepia(light);
        _classicDark = WorkspaceThemePresets.BuildClassic(dark, ThemePreference.ClassicDark);
        _classicLight = WorkspaceThemePresets.BuildClassic(light, ThemePreference.ClassicLight);
        _highContrastDark = WorkspaceThemePresets.BuildHighContrast(dark);
        _highContrastLight = WorkspaceThemePresets.BuildHighContrast(light);
    }

    /// <summary>The merged dictionary that currently carries the generated palettes; null before the first apply.</summary>
    internal ResourceDictionary? Generated => _generated;

    /// <summary>True while the OS high-contrast signal is active on this host.</summary>
    internal bool IsHighContrast => _system.HighContrast;

    /// <summary>The palette last applied for a base, or null.</summary>
    internal ThemePalette? Current(ThemeTokenTheme theme) =>
        _system.HighContrast && _palettes.ContainsKey(theme)
            ? HighContrastPalette(theme)
            : _palettes.GetValueOrDefault(theme);

    internal ThemePalette? Current(ThemeVariant variant) =>
        _system.HighContrast
            ? HighContrastPalette(ThemeRuntime.Base(variant))
            : variant == ThemePreference.SepiaVariant ? _sepia
            : variant == ThemePreference.ClassicDarkVariant ? _classicDark
            : variant == ThemePreference.ClassicLightVariant ? _classicLight
            : Current(ThemeRuntime.Base(variant));

    private ThemePalette HighContrastPalette(ThemeTokenTheme theme) =>
        theme == ThemeTokenTheme.Dark ? _highContrastDark : _highContrastLight;

    /// <summary>The last saved/base palette applied through <see cref="Use"/> (before any transient dynamic accent).</summary>
    internal ThemePalette? BaseApplied(ThemeTokenTheme theme) => _baseApplied.GetValueOrDefault(theme);

    internal ThemePalette? BaseApplied(ThemeVariant variant) =>
        variant == ThemePreference.SepiaVariant ? _sepia
            : variant == ThemePreference.ClassicDarkVariant ? _classicDark
            : variant == ThemePreference.ClassicLightVariant ? _classicLight
            : BaseApplied(ThemeRuntime.Base(variant));

    internal ResolvedDesignTokens? CurrentTokens(ThemeTokenTheme theme) => theme == ThemeTokenTheme.Dark ? _darkTokens : _lightTokens;
    internal bool PersonalMotionOff => _personal.MotionScale is 0;

    internal bool NeedsApply(ThemeTokenDocument? document, ThemeColorOverrides overrides, PersonalDesignOverrides personal,
        SystemDesignSignals system, ThemeFontCollection? fonts = null, Color? systemAccent = null) =>
        _darkTokens == null || !ReferenceEquals(document, _document) || !ReferenceEquals(fonts, _fonts)
        || personal != _personal || system != _system
        || _systemAccent != systemAccent || !_legacy.Equals(overrides)
        || (document == null && NeedsApply(overrides, systemAccent));

    internal bool TryApplyConfiguration(ThemeTokenDocument? document, ThemeColorOverrides overrides,
        PersonalDesignOverrides personal, SystemDesignSignals system, out ThemeOverridesApplyResult? result, ThemeFontCollection? fonts = null, Color? systemAccent = null)
    {
        result = null;
        if (!NeedsApply(document, overrides, personal, system, fonts, systemAccent)) return true;

        if (document == null)
        {
            bool tokensChanged = _darkTokens == null || _document != null || _personal != personal || _system != system;
            if (tokensChanged)
            {
                _darkTokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, personal, system).Tokens;
                _lightTokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Light, personal, system).Tokens;
                if (system.HighContrast)
                {
                    _darkTokens = _darkTokens is { } dt ? SynchronizeHighContrastTokens(dt, _highContrastDark) : null;
                    _lightTokens = _lightTokens is { } lt ? SynchronizeHighContrastTokens(lt, _highContrastLight) : null;
                }
            }
            if (_document != null) _requested.Clear();
            _document = null;
            _fonts = null;
            _personal = personal;
            _system = system;
            _legacy = overrides;
            result = ApplyOverridesCore(overrides, tokensChanged, systemAccent);
            return true;
        }

        ThemeResolution resolution = ThemeResolver.Resolve(document, BaseOf, personal, system, fonts);
        if (resolution is not { Dark: { } dark, Light: { } light }) return false;

        _requested.Clear();
        _document = document;
        _fonts = fonts;
        _personal = personal;
        _system = system;
        _legacy = overrides;
        _systemAccent = systemAccent;
        _darkTokens = system.HighContrast ? SynchronizeHighContrastTokens(dark.Tokens, _highContrastDark) : dark.Tokens;
        _lightTokens = system.HighContrast ? SynchronizeHighContrastTokens(light.Tokens, _highContrastLight) : light.Tokens;
        Use(
            ThemeResolver.FitSystemAccent(_bases[ThemeTokenTheme.Dark], dark, document.VariantOrNull(ThemeTokenTheme.Dark), systemAccent),
            ThemeResolver.FitSystemAccent(_bases[ThemeTokenTheme.Light], light, document.VariantOrNull(ThemeTokenTheme.Light), systemAccent));
        result = new(new(ThemeTokenTheme.Dark, ThemeApplyStatus.Applied, dark.Preview),
            new(ThemeTokenTheme.Light, ThemeApplyStatus.Applied, light.Preview));
        return true;
    }

    internal bool RefreshSystemAccent(ThemeColorOverrides overrides, Color? accent)
    {
        ResourceDictionary? previous = Generated;
        TryApplyConfiguration(_document, overrides, _personal, _system, out _, _fonts, accent);
        return !ReferenceEquals(Generated, previous);
    }

    internal void RefreshSystemSignals(SystemDesignSignals system)
    {
        if (system != _system) TryApplyConfiguration(_document, _legacy, _personal, system, out _, _fonts, _systemAccent);
    }

    internal bool RefreshLocaleFonts(string? language)
    {
        if (_fontScript == ReaderFonts.PreferredScript(language) && _systemUiFamilies == ReaderFonts.SystemUiFamilies) return false;
        Publish();
        return true;
    }

    /// <summary>TS-40: puts a new personal layer (studio trial or rollback) on the running theme; colours and the document stay as they are.</summary>
    internal bool ApplyPersonal(PersonalDesignOverrides personal) =>
        TryApplyConfiguration(_document, _legacy, personal, _system, out _, _fonts, _systemAccent);

    /// <summary>The built-in base of a theme as read at startup.</summary>
    internal ThemePaletteBase BaseOf(ThemeTokenTheme theme) => _bases[theme];

    /// <summary>Builds the palette of <paramref name="theme"/> from its base and the overrides and applies it; the other base keeps its palette.</summary>
    internal ThemePalette Apply(ThemeTokenTheme theme, IReadOnlyDictionary<string, Color>? overrides)
    {
        ThemePalette palette = ThemePalette.Build(_bases[theme], overrides);
        Use(palette);
        // Raw seeds bypass the stored-override bookkeeping: only "no overrides" is known to match an empty stored set.
        if (_systemAccent == null && (overrides is null or { Count: 0 })) _requested[theme] = FrozenDictionary<string, string>.Empty;
        else _requested.Remove(theme);
        return palette;
    }

    /// <summary>Whether <see cref="ApplyOverrides"/> would look at a base again (its stored overrides differ from the last ones seen).</summary>
    internal bool NeedsApply(ThemeColorOverrides overrides, Color? systemAccent = null)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        return _systemAccent != systemAccent || _bases.Keys.Any(theme => !_requested.TryGetValue(theme, out IReadOnlyDictionary<string, string>? last)
            || !ThemeColorOverrides.Same(last, overrides.For(theme)));
    }

    /// <summary>
    /// TH2: applies stored overrides (<c>Config.ThemeOverrides</c>) to both bases. A base is skipped when both its overrides and
    /// the system accent are unchanged. Otherwise the contrast gate (<see cref="ThemeCustomization.Preview"/>) chooses the
    /// accepted overrides or the built-in palette. The system accent is fitted over that palette when available.
    /// All changed bases are written with one dictionary replacement.
    /// </summary>
    internal ThemeOverridesApplyResult ApplyOverrides(ThemeColorOverrides overrides, Color? systemAccent = null)
    {
        ThemeOverridesApplyResult? result = null;
        if (_document != null || NeedsApply(overrides, systemAccent))
            TryApplyConfiguration(null, overrides, _personal, _system, out result, systemAccent: systemAccent);
        return result ?? new(new(ThemeTokenTheme.Dark, ThemeApplyStatus.Unchanged, null),
            new(ThemeTokenTheme.Light, ThemeApplyStatus.Unchanged, null));
    }

    private ThemeOverridesApplyResult ApplyOverridesCore(ThemeColorOverrides overrides, bool tokensChanged, Color? systemAccent)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var outcomes = new Dictionary<ThemeTokenTheme, ThemeApplyOutcome>();
        var changed = new List<ThemePalette>();
        foreach (ThemeTokenTheme theme in new[] { ThemeTokenTheme.Dark, ThemeTokenTheme.Light })
        {
            IReadOnlyDictionary<string, string> wanted = overrides.For(theme);
            bool same = _requested.TryGetValue(theme, out IReadOnlyDictionary<string, string>? last) && ThemeColorOverrides.Same(last, wanted);
            if (same && _systemAccent == systemAccent)
            {
                outcomes[theme] = new(theme, ThemeApplyStatus.Unchanged, null);
                continue;
            }
            if (wanted.Count == 0 && systemAccent == null && !_palettes.ContainsKey(theme))
            {
                changed.Add(ThemePalette.Build(_bases[theme]));
                _requested[theme] = wanted;
                outcomes[theme] = new(theme, ThemeApplyStatus.Applied, null);
                continue;
            }
            ThemePreview preview = ThemeCustomization.Preview(_bases[theme], overrides.ColorsFor(theme));
            ThemePalette palette = preview.Accepted ? preview.Palette : ThemePalette.Build(_bases[theme]);
            if (systemAccent is { } accent)
            {
                ThemePreview saved = preview.Accepted ? preview : ThemeCustomization.Preview(_bases[theme], null);
                ThemePreview? fitted = SystemAccentPolicy.FitSavedAccent(_bases[theme], saved, accent, out bool adjusted);
                if (fitted != null)
                {
                    palette = fitted.Palette;
                    if (adjusted) Log.Information("The system accent was adjusted for text contrast in the {Theme} theme.", theme);
                }
                else Log.Debug("The {Theme} theme kept its saved accent because the system accent did not meet text contrast.", theme);
            }
            changed.Add(palette);
            _requested[theme] = wanted;
            outcomes[theme] = new(theme, preview.Accepted ? ThemeApplyStatus.Applied : ThemeApplyStatus.Rejected, preview);
        }
        _systemAccent = systemAccent;
        if (changed.Count > 0) Use(changed.ToArray());
        else if (tokensChanged) Publish();
        return new ThemeOverridesApplyResult(outcomes[ThemeTokenTheme.Dark], outcomes[ThemeTokenTheme.Light]);
    }

    /// <summary>Applies already built palettes (one per base at most) with a single dictionary replacement.</summary>
    internal void Use(params ThemePalette[] palettes)
    {
        ArgumentNullException.ThrowIfNull(palettes);
        if (palettes.Length == 0) return;
        foreach (ThemePalette palette in palettes)
        {
            _palettes[palette.Theme] = palette;
            _baseApplied[palette.Theme] = palette;
        }
        Publish();
    }

    private ThemePalette PresetWithAccent(string preference, ThemeTokenTheme theme) =>
        WorkspaceThemePresets.WithAccent(WorkspaceThemePresets.BuildFixed(_bases[theme], preference), _legacy, _systemAccent);

    private void Publish()
    {
        _fontScript = ReaderFonts.PreferredScript(Localization.Texts.Language);
        _systemUiFamilies = ReaderFonts.SystemUiFamilies;
        var next = new ResourceDictionary();
        foreach (var (key, palette) in _palettes)
            next.ThemeDictionaries[ThemeRuntime.Variant(key)] = WithTokens(palette);

        _sepia = PresetWithAccent(ThemePreference.Sepia, ThemeTokenTheme.Light);
        _classicDark = PresetWithAccent(ThemePreference.ClassicDark, ThemeTokenTheme.Dark);
        _classicLight = PresetWithAccent(ThemePreference.ClassicLight, ThemeTokenTheme.Light);
        next.ThemeDictionaries[ThemePreference.SepiaVariant] = WithTokens(_sepia);
        next.ThemeDictionaries[ThemePreference.ClassicDarkVariant] = WithTokens(_classicDark);
        next.ThemeDictionaries[ThemePreference.ClassicLightVariant] = WithTokens(_classicLight);

        int previous = _generated == null ? -1 : _target.MergedDictionaries.IndexOf(_generated);
        _generated = next;
        if (previous < 0) _target.MergedDictionaries.Add(next);
        else _target.MergedDictionaries[previous] = next;
    }

    /// <summary>
    /// FX-06: updates only the changed <see cref="SolidColorBrush"/> colours in place for <paramref name="theme"/>
    /// without replacing the merged dictionary, so 200 ms accent transitions do not trigger tree-wide resource swaps.
    /// Does not alter stored-override bookkeeping (<c>_requested</c>) or <c>_baseApplied</c>.
    /// </summary>
    internal bool UpdateBrushesInPlace(ThemeTokenTheme theme, IReadOnlyDictionary<string, Color> colors, ThemePalette? settledPalette = null)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (_system.HighContrast) return false;
        if (_generated == null || !_generated.ThemeDictionaries.TryGetValue(ThemeRuntime.Variant(theme), out IThemeVariantProvider? provider)
            || provider is not ResourceDictionary dictionary)
            return false;

        bool changed = false;
        foreach (var (key, color) in colors)
        {
            if (dictionary.TryGetValue(key, out object? existing) && existing is SolidColorBrush brush && brush.Color != color)
            {
                brush.Color = color;
                changed = true;
            }
        }
        if (settledPalette != null) _palettes[theme] = settledPalette;
        return changed;
    }

    private ResourceDictionary WithTokens(ThemePalette palette)
    {
        ThemePalette effective = _system.HighContrast ? HighContrastPalette(palette.Theme) : palette;
        ResourceDictionary resources = ToDictionary(effective);
        if (CurrentTokens(effective.Theme) is { } tokens)
        {
            ResolvedDesignTokens effectiveTokens = _system.HighContrast
                ? SynchronizeHighContrastTokens(tokens, effective)
                : (_document == null || ReferenceEquals(palette, _sepia) || ReferenceEquals(palette, _classicDark) || ReferenceEquals(palette, _classicLight))
                    ? SynchronizePaletteTokens(tokens, effective)
                    : tokens;
            DesignTokenRuntime.WriteResources(resources, effectiveTokens);
            ThemeRuntime.WriteOverlayShadows(resources, effective, effectiveTokens.Elevation);
        }
        return resources;
    }

    private static ResolvedDesignTokens SynchronizeHighContrastTokens(ResolvedDesignTokens tokens, ThemePalette hc)
    {
        IReadOnlyDictionary<string, Color> c = hc.Colors;
        Color bg = c["Workspace.Background"];
        Color panel = c["Workspace.Panel"];
        Color card = c["Workspace.Card"];
        Color overlay = c["Workspace.Overlay"];
        Color text = c["Workspace.Text"];
        Color muted = c["Workspace.Muted"];
        Color border = c["Workspace.Border"];
        Color controlBorder = c["Workspace.ControlBorder"];
        Color scrim = c["Workspace.Scrim"];
        return tokens with
        {
            Elevation = tokens.Elevation with
            {
                Profile = ElevationProfile.Flat,
                E0 = bg,
                E1 = bg,
                E2 = panel,
                E3 = card,
                E4 = overlay,
                E5 = overlay,
                E4Shadow = default,
                E5Shadow = default,
                E5Scrim = scrim,
                E4Contour = controlBorder,
                TextPrimary = text,
                TextSecondary = muted,
                TextTertiary = muted,
                LineSubtle = border,
                LineStrong = controlBorder,
                SurfaceTintHint = DesignTokenBounds.SurfaceTintHintMax,
            }
        };
    }

    private static ResolvedDesignTokens SynchronizePaletteTokens(ResolvedDesignTokens tokens, ThemePalette palette)
    {
        IReadOnlyDictionary<string, Color> c = palette.Colors;
        ElevationTokens el = tokens.Elevation;
        Color e1 = c["Workspace.Background"];
        Color e2 = c["Workspace.Panel"];
        Color e3 = c["Workspace.Card"];
        Color e4 = c["Workspace.Overlay"];
        Color textPrimary = c["Workspace.Text"];
        Color textSecondary = c["Workspace.Muted"];
        if (e1 == el.E1 && e2 == el.E2 && e3 == el.E3 && e4 == el.E4 && e4 == el.E5
            && textPrimary == el.TextPrimary && textSecondary == el.TextSecondary)
            return tokens;

        Color e0 = e1 == el.E1 ? el.E0 : ThemePalette.Scale(e1, palette.Theme == ThemeTokenTheme.Dark ? 0.78 : 0.96);
        if (!PassesTextContrast(textPrimary, e0) || !PassesTextContrast(textSecondary, e0))
            e0 = e1;
        Color textTertiary = PassesTextContrast(el.TextTertiary, e0, e1, e2, e3, e4) ? el.TextTertiary : textSecondary;
        var (lineSubtle, lineStrong) = ElevationTokens.DeriveHairlines(textPrimary);
        Color e4Contour = el.E4Contour.A == 0 ? el.E4Contour : lineStrong;
        return tokens with
        {
            Elevation = el with
            {
                E0 = e0,
                E1 = e1,
                E2 = e2,
                E3 = e3,
                E4 = e4,
                E5 = e4,
                E4Contour = e4Contour,
                TextPrimary = textPrimary,
                TextSecondary = textSecondary,
                TextTertiary = textTertiary,
                LineSubtle = lineSubtle,
                LineStrong = lineStrong,
            }
        };
    }

    private static bool PassesTextContrast(Color fg, params Color[] surfaces)
    {
        double fgLum = ContrastRules.Luminance(fg.R, fg.G, fg.B);
        foreach (Color bg in surfaces)
        {
            double bgLum = ContrastRules.Luminance(bg.R, bg.G, bg.B);
            if ((Math.Max(fgLum, bgLum) + 0.05) / (Math.Min(fgLum, bgLum) + 0.05) < ContrastGate.TextMinimum)
                return false;
        }
        return true;
    }

    /// <summary>One theme dictionary: a new SolidColorBrush per colour key (brushes are not shared between keys) and the shadows.</summary>
    internal static ResourceDictionary ToDictionary(ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        var dictionary = new ResourceDictionary();
        foreach (var (key, color) in palette.Colors) dictionary[key] = new SolidColorBrush(color);
        foreach (var (key, shadows) in palette.Shadows) dictionary[key] = shadows;
        return dictionary;
    }
}

internal sealed record ThemeFontSelection(string Profile, Guid Package, ThemePackageLimits Limits)
{
    internal static ThemeFontSelection? For(Config config) => config.ActiveUserTheme is { PackageId: { } id, Document: { } document }
        && config.ProfileDirectory is { } profile && ThemeFontValidator.Slots(document).Any()
        ? new(profile, id, config.ThemeLimits) : null;

    internal ThemeFontCollection Open(ThemeTokenDocument document) => ThemeFontCollection.Open(document, Limits,
        (name, ceiling) => ThemePackStore.ReadOptionalAsset(Profile, Package, name, ceiling), preview: false);
}

/// <summary>Reads the built-in palettes and publishes colours and typed tokens together, with separate fixed palettes for Sepia and Klassisch.</summary>
internal static class ThemeRuntime
{
    internal const string HighContrastClass = "high-contrast";

    private static ThemeRuntimeHost? s_host;
    internal static Color? SystemAccent { get; private set; }
    private static ThemeColorOverrides? s_followingOverrides;
    private static string s_motionSetting = MotionPolicy.System;
    private static bool s_topLevelsHooked;
    private static readonly ConditionalWeakTable<TopLevel, object> s_highContrastAttached = new();
    private static event Action<bool>? HighContrastChanged;

    internal static bool IsInstalled => s_host != null;
    internal static bool IsHighContrast => s_host?.IsHighContrast == true;

    /// <summary>
    /// D6: every own-surface popup shadow (menu, flyout, drop-down, suggestion, toast, Popup and the overlay seed) is the profile-resolved E4 shadow,
    /// while Dialog follows E5 and Dock/FocusGlow/HoverGlow scale with the active elevation profile (and flatten to zero under Flat / High Contrast).
    /// </summary>
    internal static void WriteOverlayShadows(ResourceDictionary target, BoxShadows e4Shadow)
    {
        ArgumentNullException.ThrowIfNull(target);
        foreach (string key in ThemePalette.PopupShadowKeys) target[key] = e4Shadow;
    }

    internal static void WriteOverlayShadows(ResourceDictionary target, ThemePalette palette, ElevationTokens elevation)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(elevation);
        if (elevation.Profile == ElevationProfile.Flat)
        {
            foreach (string key in ThemePalette.ShadowKeys) target[key] = default(BoxShadows);
            return;
        }

        foreach (string key in ThemePalette.PopupShadowKeys) target[key] = elevation.E4Shadow;
        target[WorkspaceTokens.ShadowDialog] = elevation.E5Shadow;
        double factor = elevation.Profile == ElevationProfile.Subtle ? 0.5 : 1.0;
        target[WorkspaceTokens.ShadowDock] = ScaleShadows(palette.Shadows[WorkspaceTokens.ShadowDock], factor);
        foreach (string key in ThemeTokens.AccentGlowShadowKeys)
            target[key] = ScaleShadows(palette.Shadows[key], factor);
    }

    private static BoxShadows ScaleShadows(BoxShadows source, double factor)
    {
        if (source.Count == 0 || factor <= 0) return default;
        if (Math.Abs(factor - 1.0) < 1e-9) return source;
        BoxShadow ScaleOne(BoxShadow shadow) => new()
        {
            OffsetX = Math.Round(shadow.OffsetX * factor, 2),
            OffsetY = Math.Round(shadow.OffsetY * factor, 2),
            Blur = Math.Round(shadow.Blur * factor, 2),
            Spread = Math.Round(shadow.Spread * factor, 2),
            Color = ThemePalette.WithAlpha(shadow.Color, (byte)Math.Clamp(Math.Round(shadow.Color.A * factor, MidpointRounding.AwayFromZero), 0, 255)),
            IsInset = shadow.IsInset,
        };
        BoxShadow first = ScaleOne(source[0]);
        if (source.Count == 1) return new BoxShadows(first);
        var rest = new BoxShadow[source.Count - 1];
        for (int i = 1; i < source.Count; i++) rest[i - 1] = ScaleOne(source[i]);
        return new BoxShadows(first, rest);
    }

    internal static void ApplyHighContrastClass(TopLevel top)
    {
        ArgumentNullException.ThrowIfNull(top);
        top.Classes.Set(HighContrastClass, IsHighContrast);
    }

    internal static void AttachHighContrast(TopLevel top)
    {
        ArgumentNullException.ThrowIfNull(top);
        if (s_highContrastAttached.TryGetValue(top, out _)) { ApplyHighContrastClass(top); return; }
        s_highContrastAttached.Add(top, top);
        WeakReference<TopLevel> weak = new(top);
        Action<bool>? handler = null;
        handler = active =>
        {
            if (weak.TryGetTarget(out TopLevel? alive)) alive.Classes.Set(HighContrastClass, active);
            else HighContrastChanged -= handler;
        };
        HighContrastChanged += handler;
        top.Closed += (_, _) => HighContrastChanged -= handler;
        ApplyHighContrastClass(top);
    }

    private static void HookHighContrastTopLevels()
    {
        if (s_topLevelsHooked) return;
        s_topLevelsHooked = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => AttachHighContrast(window));
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<PopupRoot>((root, _) => AttachHighContrast(root));
        Control.LoadedEvent.AddClassHandler<PopupRoot>((root, _) => AttachHighContrast(root));
    }

    /// <summary>Reads the built-in bases from the application's styles and applies them unchanged. Idempotent.</summary>
    internal static void Install(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        if (s_host != null) return;
        try
        {
            var host = new ThemeRuntimeHost(application.Resources,
                ReadBase(application.Styles, ThemeTokenTheme.Dark), ReadBase(application.Styles, ThemeTokenTheme.Light));
            host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty, ReadSystemSignals(MotionPolicy.Setting), out _);
            s_host = host;
            HookHighContrastTopLevels();
            if (application.PlatformSettings is { } platform)
                platform.ColorValuesChanged += (_, _) => Dispatcher.UIThread.Post(RefreshSystemSignals);
            MotionPolicy.Changed -= OnMotionPolicyChanged;
            MotionPolicy.Changed += OnMotionPolicyChanged;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            // Fail closed to the XAML palette: the app looks exactly as without the runtime palette.
            Log.Warning(error, "The runtime theme palette could not be installed; the built-in theme dictionaries stay in use.");
        }
    }

    private static void OnMotionPolicyChanged(object? sender, EventArgs args) => RefreshSystemSignals();

    /// <summary>
    /// Test seam (N9): applies raw <paramref name="overrides"/> (seed key → colour) on top of the built-in <paramref name="baseVariant"/>
    /// (Light, Dark or a variant inheriting one of them) and returns the palette now in use; null when the runtime palette is
    /// not installed. An empty map restores the built-in palette of that base. It bypasses the contrast gate and the stored-override
    /// bookkeeping on purpose, so production code must never call it: the one way to put colours on the window is <see cref="ApplyOverrides"/>
    /// (a test pins that no source file under Desktop calls this). Call on the UI thread.
    /// </summary>
    internal static ThemePalette? ApplyForTests(ThemeVariant baseVariant, IReadOnlyDictionary<string, Color> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        if (s_host == null) return null;
        ThemePalette palette = s_host.Apply(Base(baseVariant), overrides);
        Applied?.Invoke();
        return palette;
    }

    /// <summary>
    /// Raised on the UI thread after every palette apply (the generated dictionary was replaced). <c>DynamicResource</c> follows
    /// by itself; code that resolved a colour once (<c>TryFindResource</c>) re-reads it here, see <see cref="FollowApplied"/>.
    /// </summary>
    internal static event Action? Applied;

    /// <summary>
    /// TH2: applies <c>Config.ThemeOverrides</c> to both bases, live (see <see cref="ThemeRuntimeHost.ApplyOverrides"/>): unchanged
    /// bases are skipped. A set the contrast gate refuses is logged and falls back to the built-in palette, with a fitted system
    /// accent when following is enabled and an accent is available. Called at startup and after every settings apply.
    /// Null when the runtime palette is not installed. Call on the UI thread.
    /// </summary>
    internal static ThemeOverridesApplyResult? ApplyOverrides(ThemeColorOverrides overrides, bool followSystemAccent = false)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        if (s_host == null) return null;
        ConfigureSystemAccent(overrides, followSystemAccent);
        return ApplyPalette(overrides, SystemAccent);
    }

    private static void ConfigureSystemAccent(ThemeColorOverrides overrides, bool follow)
    {
        if (!follow) { StopFollowingSystemAccent(); return; }
        if (s_followingOverrides == null) SystemAccentService.Configure(true);
        s_followingOverrides = overrides;
    }

    internal static void StopFollowingSystemAccent()
    {
        s_followingOverrides = null;
        SystemAccentService.Shutdown();
    }

    internal static void SetSystemAccent(Color? accent)
    {
        if (SystemAccent == accent) return;
        SystemAccent = accent;
        if (s_followingOverrides is not { } overrides || s_host is not { } host) return;
        MotionPolicy.WhileThemeChanges(() =>
        {
            if (host.RefreshSystemAccent(overrides, accent)) Applied?.Invoke();
        });
    }

    private static ThemeOverridesApplyResult ApplyPalette(ThemeColorOverrides overrides, Color? accent)
    {
        ThemeOverridesApplyResult result = s_host!.ApplyOverrides(overrides, accent);
        LogRejected(result);
        if (result.Changed) Applied?.Invoke();
        return result;
    }

    private static void LogRejected(ThemeOverridesApplyResult result)
    {
        foreach (ThemeApplyOutcome outcome in new[] { result.Dark, result.Light })
            if (outcome is { Status: ThemeApplyStatus.Rejected, Preview: { } preview })
                Log.Warning("The {Theme} colour overrides were not applied: {Count} text contrast pairs are below 4.5:1 (first: {Pairs}).",
                    outcome.Theme, preview.Contrast.Errors.Count, string.Join(", ", preview.Contrast.Errors.Take(3).Select(issue =>
                        issue.Foreground + " on " + issue.Background + (issue.Ratio is { } ratio ? " " + ratio.ToString("0.00", CultureInfo.InvariantCulture) : ""))));
    }

    /// <summary>Whether <see cref="ApplyOverrides"/> would change anything; false when not installed.</summary>
    internal static bool NeedsApply(ThemeColorOverrides overrides, bool followSystemAccent = false) => s_host != null &&
        ((s_followingOverrides != null) != followSystemAccent || s_host.NeedsApply(overrides, SystemAccent));
    internal static bool NeedsApply(Config config) => IconRuntime.NeedsApply(config) || (s_host is { } host &&
        ((s_followingOverrides != null) != config.UsesSystemAccent || host.InstalledFontSelection != ThemeFontSelection.For(config)
            || host.NeedsApply(config.ActiveUserTheme?.Document, config.EffectiveThemeOverrides, config.PersonalDesignTokens,
                ReadSystemSignals(config.Animations), host.InstalledFonts, SystemAccent)));

    internal static bool TryApplyConfiguration(Config config, out ThemeOverridesApplyResult? result) =>
        TryApplyConfiguration(config.ActiveUserTheme?.Document, config.EffectiveThemeOverrides, config, out result, applyInstalledAssets: true);

    /// <param name="personal">TS-40: the personal layer to use instead of the profile's (the studio's trial); null uses the profile's.</param>
    internal static bool TryApplyConfiguration(ThemeTokenDocument? document, ThemeColorOverrides overrides,
        Config config, out ThemeOverridesApplyResult? result, PersonalDesignOverrides? personal = null, bool applyInstalledAssets = false, ThemeFontCollection? previewFonts = null)
    {
        result = null;
        if (s_host is not { } host)
        {
            if (applyInstalledAssets) IconRuntime.Apply(config);
            return true;
        }
        ResourceDictionary? previous = host.Generated;
        bool motionOff = host.PersonalMotionOff;
        bool wasHighContrast = host.IsHighContrast;
        ThemeFontSelection? selection = applyInstalledAssets ? ThemeFontSelection.For(config) : null;
        bool replaceFonts = applyInstalledAssets && selection != host.InstalledFontSelection;
        ThemeFontCollection? fonts = replaceFonts ? selection?.Open(document!) : applyInstalledAssets ? host.InstalledFonts : previewFonts;
        bool accepted = false;
        ConfigureSystemAccent(overrides, config.UsesSystemAccent);
        try
        {
            accepted = host.TryApplyConfiguration(document, overrides, personal ?? config.PersonalDesignTokens,
                ReadSystemSignals(config.Animations), out result, fonts, SystemAccent);
        }
        finally
        {
            if (replaceFonts && !accepted) fonts?.Close();
        }
        if (!accepted) return false;
        ThemeFontCollection? retired = null;
        if (replaceFonts)
        {
            retired = host.InstalledFonts;
            host.InstalledFonts = fonts;
            host.InstalledFontSelection = selection;
            if (fonts != null)
                foreach (ThemeTokenDiagnostic diagnostic in fonts.Diagnostics(config.Language))
                    Log.Warning("Theme font {Role}: {Diagnostic}.", diagnostic.TokenPath, diagnostic.Code);
        }
        s_motionSetting = config.Animations;
        try
        {
            if (applyInstalledAssets) IconRuntime.Apply(config);
            if (host.IsHighContrast != wasHighContrast) HighContrastChanged?.Invoke(host.IsHighContrast);
            if (!ReferenceEquals(previous, host.Generated)) Applied?.Invoke();
        }
        finally { retired?.Close(); }
        if (host.PersonalMotionOff != motionOff) MotionPolicy.Refresh();
        if (result != null) LogRejected(result);
        return true;
    }

    /// <summary>TS-40: applies a personal layer live (see <see cref="ThemeRuntimeHost.ApplyPersonal"/>); false when not installed or refused. UI thread.</summary>
    internal static bool ApplyPersonal(PersonalDesignOverrides personal)
    {
        ArgumentNullException.ThrowIfNull(personal);
        if (s_host is not { } host) return false;
        ResourceDictionary? previous = host.Generated;
        bool motionOff = host.PersonalMotionOff;
        if (!host.ApplyPersonal(personal)) return false;
        if (!ReferenceEquals(previous, host.Generated)) Applied?.Invoke();
        if (host.PersonalMotionOff != motionOff) MotionPolicy.Refresh();
        return true;
    }

    internal static bool PersonalMotionOff => s_host?.PersonalMotionOff == true;
    internal static ResolvedDesignTokens? CurrentTokens(ThemeTokenTheme theme) => s_host?.CurrentTokens(theme);

    internal static void ReleaseInstalledFonts()
    {
        if (s_host is not { } host) return;
        host.InstalledFonts?.Close();
        host.InstalledFonts = null;
        host.InstalledFontSelection = null;
    }

    internal static void RefreshLocaleFonts(string? language)
    {
        if (s_host?.RefreshLocaleFonts(language) == true) Applied?.Invoke();
    }

    private static SystemDesignSignals ReadSystemSignals(string setting) => new(
        ReducedMotion: MotionPolicy.Resolve(MotionPolicy.FromEnvironment(Environment.GetEnvironmentVariable), setting, MotionPolicy.OsReduced),
        ReducedTransparency: WindowMaterialSystem.ReadReducedTransparency(),
        HighContrast: EffectsEnvironment.ReadHighContrast());

    private static void RefreshSystemSignals()
    {
        if (s_host is not { } host) return;
        bool wasHighContrast = host.IsHighContrast;
        ResourceDictionary? previous = host.Generated;
        host.RefreshSystemSignals(ReadSystemSignals(s_motionSetting));
        if (host.IsHighContrast != wasHighContrast) HighContrastChanged?.Invoke(host.IsHighContrast);
        if (!ReferenceEquals(previous, host.Generated))
        {
            if (Application.Current is { } app) ReaderFonts.Apply(app, Localization.Texts.Language);
            Applied?.Invoke();
        }
    }

    /// <summary>
    /// TH3: the palette and contrast report <paramref name="overrides"/> would give on the built-in <paramref name="baseVariant"/>,
    /// without applying anything; null when the runtime palette is not installed.
    /// </summary>
    internal static ThemePreview? Preview(ThemeVariant baseVariant, IReadOnlyDictionary<string, Color> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        return s_host == null ? null : ThemeCustomization.Preview(s_host.BaseOf(Base(baseVariant)), overrides);
    }

    /// <summary>The built-in base of a variant as read at startup; null when the runtime palette is not installed.</summary>
    internal static ThemePaletteBase? BaseOf(ThemeVariant baseVariant) => s_host?.BaseOf(Base(baseVariant));

    /// <summary>
    /// Runs <paramref name="reapply"/> after every palette apply while <paramref name="control"/> is in the visual tree (the
    /// subscription ends when it leaves, so a closed view is not kept alive). For colours resolved once in code; a theme variant
    /// change still needs the control's own <c>ActualThemeVariantChanged</c>.
    /// </summary>
    internal static void FollowApplied(Visual control, Action reapply)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(reapply);
        bool subscribed = false;
        void OnApplied() => reapply();
        void Subscribe() { if (!subscribed) { Applied += OnApplied; subscribed = true; } }
        void Unsubscribe() { if (subscribed) { Applied -= OnApplied; subscribed = false; } }
        control.AttachedToVisualTree += (_, _) => Subscribe();
        control.DetachedFromVisualTree += (_, _) => Unsubscribe();
        if (control.IsAttachedToVisualTree()) Subscribe();
    }

    /// <summary>The palette in use for a variant, or null when the runtime palette is not installed.</summary>
    internal static ThemePalette? Current(ThemeVariant variant) => s_host?.Current(variant);

    /// <summary>The last saved base palette for a variant (before any transient media accent), or null.</summary>
    internal static ThemePalette? BaseApplied(ThemeVariant variant) => s_host?.BaseApplied(variant);

    /// <summary>FX-06 animation step: mutates only the changed accent brushes in place without raising <see cref="Applied"/>.</summary>
    internal static bool UpdateDynamicAccentFrame(ThemeTokenTheme theme, IReadOnlyDictionary<string, Color> colors) =>
        s_host?.UpdateBrushesInPlace(theme, colors) ?? false;

    /// <summary>FX-06 settled palette: commits the final accent palette in place and raises <see cref="Applied"/> once if anything changed.</summary>
    internal static bool CommitDynamicAccentPalette(ThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        if (s_host == null) return false;
        bool changed = s_host.UpdateBrushesInPlace(palette.Theme, palette.Colors, palette);
        if (changed) Applied?.Invoke();
        return changed;
    }

    /// <summary>The built-in base of a variant: Light, Dark, or what a custom variant inherits from. Default has none.</summary>
    internal static ThemeTokenTheme Base(ThemeVariant variant)
    {
        ArgumentNullException.ThrowIfNull(variant);
        for (ThemeVariant? current = variant; current != null; current = current.InheritVariant)
        {
            if (current == ThemeVariant.Dark) return ThemeTokenTheme.Dark;
            if (current == ThemeVariant.Light) return ThemeTokenTheme.Light;
        }
        throw new ArgumentException($"The theme variant {variant} is neither Light nor Dark nor inherits one of them.", nameof(variant));
    }

    internal static ThemeVariant Variant(ThemeTokenTheme theme) => theme switch
    {
        ThemeTokenTheme.Dark => ThemeVariant.Dark,
        ThemeTokenTheme.Light => ThemeVariant.Light,
        _ => throw new ArgumentOutOfRangeException(nameof(theme))
    };

    /// <summary>
    /// The colours of one built-in theme as the loaded styles resolve them (WorkspaceStyles.axaml is the last style, so its
    /// dictionaries answer). Every inventory key must be an opaque-opacity solid brush (or the shadow); anything else throws.
    /// </summary>
    internal static ThemePaletteBase ReadBase(IResourceNode styles, ThemeTokenTheme theme)
    {
        ArgumentNullException.ThrowIfNull(styles);
        ThemeVariant variant = Variant(theme);
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (string key in ThemePalette.ColorKeys(theme))
        {
            if (!styles.TryGetResource(key, variant, out object? value) || value is not ISolidColorBrush { Opacity: 1 } brush)
                throw new InvalidOperationException($"The {theme} theme resource \"{key}\" is not a solid colour brush.");
            colors[key] = brush.Color;
        }
        var shadows = new Dictionary<string, BoxShadows>(StringComparer.Ordinal);
        foreach (string key in ThemePalette.ShadowKeys)
        {
            if (!styles.TryGetResource(key, variant, out object? value) || value is not BoxShadows shadow)
                throw new InvalidOperationException($"The {theme} theme resource \"{key}\" is not a box shadow.");
            shadows[key] = shadow;
        }
        return new ThemePaletteBase(theme, colors, shadows);
    }
}

/// <summary>What <see cref="ThemeRuntimeHost.ApplyOverrides"/> did with one base.</summary>
internal enum ThemeApplyStatus
{
    /// <summary>The stored overrides and the system accent stayed the same; nothing was rebuilt.</summary>
    Unchanged,
    /// <summary>The overrides passed the gate and are in use (an empty set restores the built-in palette).</summary>
    Applied,
    /// <summary>The gate refused the overrides; the built-in palette is used, with a fitted system accent when available.</summary>
    Rejected,
}

/// <summary>One base's outcome; <paramref name="Preview"/> is null when unchanged.</summary>
internal sealed record ThemeApplyOutcome(ThemeTokenTheme Theme, ThemeApplyStatus Status, ThemePreview? Preview);

internal sealed record ThemeOverridesApplyResult(ThemeApplyOutcome Dark, ThemeApplyOutcome Light)
{
    internal bool Changed => Dark.Status != ThemeApplyStatus.Unchanged || Light.Status != ThemeApplyStatus.Unchanged;
    internal bool Accepted => Dark.Status != ThemeApplyStatus.Rejected && Light.Status != ThemeApplyStatus.Rejected;
}
