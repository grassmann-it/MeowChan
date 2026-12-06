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
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop.Theming;

/// <summary>Publishes the same resolved snapshot to C# and DynamicResource consumers.</summary>
internal sealed class DesignTokenRuntime(IResourceDictionary target)
{
    private static DesignTokenRuntime? s_application;
    private ResourceDictionary? _published;
    private PersonalDesignOverrides _personal = PersonalDesignOverrides.Empty;
    private SystemDesignSignals _system = SystemDesignSignals.None;
    private ThemeTokenDocument? _document;
    private ResolvedDesignTokens? _dark, _light;

    internal static void Install(Application application)
    {
        var runtime = new DesignTokenRuntime(application.Resources);
        runtime.TryApply(null, PersonalDesignOverrides.Empty, ReadSystemSignals());
        s_application = runtime;
        if (application.PlatformSettings is { } platform)
            platform.ColorValuesChanged += (_, _) => Dispatcher.UIThread.Post(runtime.RefreshSystemSignals);
        MotionPolicy.Changed += runtime.OnMotionPolicyChanged;
    }

    internal static void ResetForTests()
    {
        if (s_application is not { } runtime) return;
        MotionPolicy.Changed -= runtime.OnMotionPolicyChanged;
        s_application = null;
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(RefreshSystemSignals);

    private static SystemDesignSignals ReadSystemSignals() =>
        new(ReducedMotion: MotionPolicy.OsReduced, HighContrast: EffectsEnvironment.ReadHighContrast());

    private void RefreshSystemSignals() => TryApply(_document, _personal, ReadSystemSignals());

    internal static void ApplyPreferences(Config config)
    {
        if (s_application is { } runtime)
        {
            bool wasOff = PersonalMotionOff;
            runtime.TryApply(runtime._document, config.PersonalDesignTokens, ReadSystemSignals());
            if (PersonalMotionOff != wasOff) Motion.MotionPolicy.Refresh();
        }
    }

    internal static bool PersonalMotionOff => s_application?._personal.MotionScale is 0;

    internal static ResolvedDesignTokens Current(ThemeVariant variant)
    {
        if (variant == ThemeVariant.Default)
            variant = Application.Current?.ActualThemeVariant is { } actual && actual != ThemeVariant.Default ? actual : ThemeVariant.Light;
        ThemeTokenTheme theme = ThemeRuntime.Base(variant);
        return s_application?.Get(theme) ?? DesignTokenCatalog.BuiltIn(theme);
    }

    internal ResolvedDesignTokens? Get(ThemeTokenTheme theme) => theme == ThemeTokenTheme.Light ? _light : _dark;

    /// <summary>Resolve both variants before publishing either. A failed document leaves the current snapshot intact.</summary>
    internal bool TryApply(ThemeTokenDocument? document, PersonalDesignOverrides personal, SystemDesignSignals system)
    {
        if (_published != null && ReferenceEquals(document, _document) && personal == _personal && system == _system) return true;

        ThemeTokenResolutionResult dark = ThemeTokenResolver.Resolve(document, ThemeTokenTheme.Dark, personal, system);
        ThemeTokenResolutionResult light = ThemeTokenResolver.Resolve(document, ThemeTokenTheme.Light, personal, system);
        if (dark.Tokens is not { } darkTokens || light.Tokens is not { } lightTokens) return false;

        var next = new ResourceDictionary();
        next.ThemeDictionaries[ThemeVariant.Dark] = VariantResources(darkTokens);
        next.ThemeDictionaries[ThemeVariant.Light] = VariantResources(lightTokens);
        _dark = darkTokens;
        _light = lightTokens;
        _document = document;
        _personal = personal;
        _system = system;
        target.MergedDictionaries.Add(next);
        if (_published != null) target.MergedDictionaries.Remove(_published);
        _published = next;
        return true;
    }

    private static ResourceDictionary VariantResources(ResolvedDesignTokens tokens)
    {
        var resources = new ResourceDictionary();
        tokens.WriteThemeResources(resources);
        tokens.WriteSharedResources(resources);
        resources[DesignTokenKeys.TypeTabularFontFeatures] = FontFeatureCollection.Parse(tokens.Typography.TabularFeatures);
        MotionTokens motion = tokens.Motion;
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
            new BrushTransition { Property = ContentPresenter.BackgroundProperty, Duration = motion.Fast },
            new BrushTransition { Property = ContentPresenter.BorderBrushProperty, Duration = motion.Fast },
            new BrushTransition { Property = ContentPresenter.ForegroundProperty, Duration = motion.Fast }
        };
        resources[DesignTokenKeys.MotionChipTransitions] = new Transitions
        {
            new BrushTransition { Property = TemplatedControl.BackgroundProperty, Duration = motion.Fast },
            new BrushTransition { Property = TemplatedControl.BorderBrushProperty, Duration = motion.Fast }
        };
        resources[DesignTokenKeys.MotionFastOpacity] = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = motion.Fast }
        };
        resources[DesignTokenKeys.MotionNormalOpacity] = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = motion.Normal, Easing = easing }
        };
        return resources;
    }
}
