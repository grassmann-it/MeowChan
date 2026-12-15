using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop;

/// <summary>
/// The reader's font size as steps (Ctrl+wheel, Ctrl+Plus / Ctrl+Minus and Ctrl+0). Legacy presets use their original order.
/// An exact size uses one-DIP steps within the same bounds as Settings.
/// </summary>
internal static class ReaderFontSizeSteps
{
    /// <summary>The value Ctrl+0 sets (the default of <c>Config.ReadingFontSize</c>).</summary>
    internal const string Default = "Normal";

    /// <summary>The setting's values from the smallest to the largest, read from the same definition the popover and the settings page use.</summary>
    internal static IReadOnlyList<string> Order { get; } = ReaderQuickSettings.Fields.OfType<QuickChoiceField>()
        .Single(field => string.Equals(field.Id, SettingsFieldId.ReadingFontSize, StringComparison.Ordinal))
        .Choices.Select(choice => choice.Value).ToArray();

    /// <summary>The setting's field of the popover, the one every change goes through (its change is the saved, validated one).</summary>
    internal static QuickSettingField Field { get; } = ReaderQuickSettings.Fields
        .Single(field => string.Equals(field.Id, SettingsFieldId.ReadingFontSize, StringComparison.Ordinal));

    internal static QuickIntegerField DipField { get; } = new(SettingsFieldId.ReadingFontSize, "settings.reader.fontDip", null,
        PersonalAppearance.ReaderFontDipMinimum, PersonalAppearance.ReaderFontDipMaximum, 1,
        config => (int)config.EffectiveReaderFontDip,
        (config, value) => config.PersonalAppearance = config.PersonalAppearance with { ReaderFontDip = value });

    /// <summary>
    /// The value one step larger (<paramref name="steps"/> &gt; 0) or smaller than <paramref name="current"/>. Several notches at once still move one step;
    /// at the ends, and for no step, the value stays. A value that is not one of the three counts as <see cref="Default"/>.
    /// </summary>
    internal static string Step(string? current, int steps)
    {
        int index = IndexOf(current);
        return Order[Math.Clamp(index + Math.Sign(steps), 0, Order.Count - 1)];
    }

    /// <summary>
    /// The next Small/Normal/Large step from the configuration's effective reader size (personal DIP override or legacy choice).
    /// Returns null when the effective size is already at or beyond the requested end of the three-step ladder.
    /// </summary>
    internal static string? Step(Config config, int steps)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (steps == 0) return null;
        if (config.PersonalAppearance.ReaderFontDip is not { } dip)
        {
            string current = config.ReadingFontSize;
            string next = Step(current, steps);
            return string.Equals(next, current, StringComparison.Ordinal) ? null : next;
        }
        double effective = ThemeCustomization.EffectiveReaderFontDip(config.ReadingFontSize, dip);
        if (steps > 0)
        {
            if (effective < ThemeCustomization.SmallReaderFontDip) return "Small";
            if (effective < ThemeCustomization.DefaultReaderFontDip) return "Normal";
            if (effective < ThemeCustomization.LargeReaderFontDip) return "Large";
            return null;
        }
        if (effective > ThemeCustomization.LargeReaderFontDip) return "Large";
        if (effective > ThemeCustomization.DefaultReaderFontDip) return "Normal";
        if (effective > ThemeCustomization.SmallReaderFontDip) return "Small";
        return null;
    }

    private static int IndexOf(string? value)
    {
        for (int index = 0; index < Order.Count; index++)
            if (string.Equals(Order[index], value?.Trim(), StringComparison.OrdinalIgnoreCase)) return index;
        for (int index = 0; index < Order.Count; index++)
            if (Order[index] == Default) return index;
        return 0;
    }
}
