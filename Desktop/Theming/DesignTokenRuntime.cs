using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;

namespace MeowChan.Desktop.Theming;

/// <summary>Publishes the same resolved snapshot to C# and DynamicResource consumers.</summary>
internal static class DesignTokenRuntime
{
    internal static bool PersonalMotionOff => ThemeRuntime.PersonalMotionOff;

    internal static ResolvedDesignTokens Current(ThemeVariant variant)
    {
        if (variant == ThemeVariant.Default)
            variant = Application.Current?.ActualThemeVariant is { } actual && actual != ThemeVariant.Default ? actual : ThemeVariant.Light;
        ThemeTokenTheme theme = ThemeRuntime.Base(variant);
        return ThemeRuntime.CurrentTokens(theme) ?? DesignTokenCatalog.BuiltIn(theme);
    }

    internal static void WriteResources(ResourceDictionary resources, ResolvedDesignTokens tokens)
    {
        tokens.WriteThemeResources(resources);
        tokens.WriteSharedResources(resources);
        string language = Localization.Texts.Language;
        resources[ReaderFonts.UiFamilyResource] = new FontFamily(ReaderFonts.UiFamily(language, tokens.Typography.UiFontFamily));
        resources[ReaderFonts.ReadingFamilyResource] = new FontFamily(ReaderFonts.ReadingFamily(language, tokens.Typography.ReadingFontFamily));
        resources[ReaderFonts.MonoFamilyResource] = new FontFamily(ReaderFonts.MonoFamily(language, tokens.Typography.MonoFontFamily));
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
    }
}
