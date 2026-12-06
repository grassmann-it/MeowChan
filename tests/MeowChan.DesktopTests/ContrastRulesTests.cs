using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

// Pure arithmetic and contract tests; no Avalonia application, decoder or external palette files.
public sealed class ContrastRulesTests
{
    private static ContrastPalette Palette(params (string Key, string Color)[] colors) =>
        new(ContrastTheme.Dark, colors.ToDictionary(color => color.Key, color => color.Color, StringComparer.Ordinal));

    [Theory]
    [InlineData("#000000", 0.0)]
    [InlineData("#FFFFFF", 1.0)]
    [InlineData("#ff0000", 0.2126)]
    [InlineData("#00FF00", 0.7152)]
    [InlineData("#0000FF", 0.0722)]
    public void LuminanceHasTheOriginalChannelWeights(string hex, double expected) =>
        Assert.Equal(expected, ContrastRules.Luminance(hex), 14);

    [Fact]
    public void SrgbBreakpointKeepsItsLinearAndPowerBranches()
    {
        double low = 10 / 255d, high = 11 / 255d;
        Assert.Equal(low / 12.92, ContrastRules.Luminance("#0A0A0A"), 14);
        Assert.Equal(Math.Pow((high + 0.055) / 1.055, 2.4), ContrastRules.Luminance("#0B0B0B"), 14);
    }

    [Fact]
    public void ContrastIsSymmetricWithOneAndTwentyOneAsEndpoints()
    {
        Assert.Equal(1, ContrastRules.Contrast("#123456", "#123456"));
        Assert.Equal(21, ContrastRules.Contrast("#FFFFFF", "#000000"));
        Assert.Equal(ContrastRules.Contrast("#123456", "#ABCDEF"), ContrastRules.Contrast("#ABCDEF", "#123456"));
        Assert.Equal(0, ContrastRules.DeltaE("#123456", "#123456"));
        Assert.Equal(100, ContrastRules.DeltaE("#FFFFFF", "#000000"), 4);
    }

    [Fact]
    public void ExactMinimumPassesButTheNextRepresentableMinimumFails()
    {
        var palette = Palette(("fg", "#777777"), ("bg", "#FFFFFF"));
        double ratio = ContrastRules.Contrast("#777777", "#FFFFFF");
        Assert.Empty(ContrastRules.Check(palette, new[] { new ContrastRule("fg", "bg", ratio) }));
        var rule = new ContrastRule("fg", "bg", Math.BitIncrement(ratio));
        ContrastFailure failure = Assert.Single(ContrastRules.Check(palette, new[] { rule }));
        Assert.Equal(rule, failure.Rule);
        Assert.Equal(ContrastFailureKind.InsufficientContrast, failure.Kind);
        Assert.Equal(ratio, failure.Ratio);
        Assert.Null(failure.Key);
        // This ratio rounds to 4.5 at one decimal, but is still below the text contract.
        Assert.True(ratio < 4.5);
        Assert.NotEmpty(ContrastRules.Check(palette, new[] { new ContrastRule("fg", "bg", 4.5) }));
        Assert.Empty(ContrastRules.Check(palette, new[] { new ContrastRule("fg", "bg", 3.0) }));
    }

    [Fact]
    public void EmptyPaletteAndMissingBackdropAreNotSilentlySkipped()
    {
        ContrastFailure[] missing = ContrastRules.Check(Palette(), new[] { new ContrastRule("fg", "bg", 3) }).ToArray();
        Assert.Equal(new[] { "fg", "bg" }, missing.Select(failure => failure.Key));
        Assert.All(missing, failure =>
        {
            Assert.Equal(ContrastFailureKind.MissingColor, failure.Kind);
            Assert.Null(failure.Ratio);
        });
        ContrastFailure backdrop = Assert.Single(ContrastRules.Check(Palette(("fg", "#FFFFFF"), ("bg", "#80000000")),
            new[] { new ContrastRule("fg", "bg", 3, "under") }));
        Assert.Equal("under", backdrop.Key);
        Assert.Equal(ContrastFailureKind.MissingColor, backdrop.Kind);
        Assert.NotEmpty(ContrastRules.Check(Palette()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#FFF")]
    [InlineData("FFFFFF")]
    [InlineData("#GG0000")]
    [InlineData(" #FFFFFF")]
    [InlineData("#FFFFFF ")]
    [InlineData("#80FFFFFF")]
    [InlineData(null)]
    public void InvalidOrUncompositedAlphaColoursFailClosed(string? invalid)
    {
        ContrastFailure failure = Assert.Single(ContrastRules.Check(Palette(("fg", invalid!), ("bg", "#000000")),
            new[] { new ContrastRule("fg", "bg", 3) }));
        Assert.Equal(ContrastFailureKind.InvalidColor, failure.Kind);
        Assert.Equal("fg", failure.Key);
        Assert.Null(failure.Ratio);
        Assert.Throws<ArgumentException>(() => ContrastRules.Luminance(invalid!));
    }

    [Fact]
    public void AProblematicPairDoesNotStopOtherFailuresFromBeingReported()
    {
        var rules = new[] { new ContrastRule("missing", "bg", 3), new ContrastRule("bad", "bg", 3), new ContrastRule("fg", "bg", 4.5) };
        var palette = Palette(("bad", "not a colour"), ("fg", "#FFFFFF"), ("bg", "#FFFFFF"));
        Assert.Equal(new[] { ContrastFailureKind.MissingColor, ContrastFailureKind.InvalidColor, ContrastFailureKind.InsufficientContrast },
            ContrastRules.Check(palette, rules).Select(failure => failure.Kind));
    }

    [Theory]
    [InlineData(0, "#000103")]
    [InlineData(1, "#010204")]
    [InlineData(0.5, "#000204")]
    public void BlendPreservesSrgbChannelRoundingToEven(double opacity, string expected) =>
        Assert.Equal(expected, ContrastRules.Blend("#010204", "#000103", opacity));

    [Theory]
    [InlineData("#00000000", "#FFFFFF")]
    [InlineData("#FF000000", "#000000")]
    [InlineData("#80000000", "#7F7F7F")]
    [InlineData("#40000000", "#BFBFBF")]
    [InlineData("#80FF0000", "#FF7F7F")]
    [InlineData("#123456", "#123456")]
    public void EncodedAlphaIsExplicitlyCompositedInSrgb(string scrim, string expected)
    {
        Assert.Equal(expected, ContrastRules.CompositeOver(scrim, "#FFFFFF"));
        var palette = Palette(("fg", "#FFFFFF"), ("scrim", scrim), ("under", "#FFFFFF"));
        double ratio = ContrastRules.Contrast("#FFFFFF", expected);
        Assert.Empty(ContrastRules.Check(palette, new[] { new ContrastRule("fg", "scrim", ratio, "under") }));
        if (ratio < 21)
        {
            ContrastFailure failure = Assert.Single(ContrastRules.Check(palette,
                new[] { new ContrastRule("fg", "scrim", Math.BitIncrement(ratio), "under") }));
            Assert.Equal(ratio, failure.Ratio);
        }
    }

    [Theory]
    [InlineData("scrim", "#GG000000")]
    [InlineData("under", "#80000000")]
    public void MalformedScrimAndNonOpaqueBackdropFailClosed(string key, string value)
    {
        var colors = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fg"] = "#FFFFFF", ["scrim"] = "#80000000", ["under"] = "#FFFFFF"
        };
        colors[key] = value;
        ContrastFailure failure = Assert.Single(ContrastRules.Check(new(ContrastTheme.Dark, colors),
            new[] { new ContrastRule("fg", "scrim", 3.0, "under") }));
        Assert.Equal(ContrastFailureKind.InvalidColor, failure.Kind);
        Assert.Equal(key, failure.Key);
        Assert.Null(failure.Ratio);
    }

    [Fact]
    public void GroupOpacityBlendsBothColoursAgainstTheSameUnderlay()
    {
        double expected = ContrastRules.Contrast("#2E2E2E", "#DADADA");
        Assert.Equal(expected, ContrastRules.CompositeContrast("#1A1A1A", "#FFFFFF", 0.75, "#696969"));
        double nested = ContrastRules.Contrast(ContrastRules.Blend("#1A1A1A", "#DADADA", 0.75), "#DADADA");
        Assert.NotEqual(nested, expected);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidOpacityCannotProduceAPassingRatio(double opacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ContrastRules.Blend("#000000", "#FFFFFF", opacity));

    [Theory]
    [InlineData(0.99)]
    [InlineData(21.01)]
    [InlineData(double.NaN)]
    public void InvalidMinimumIsAProgrammingError(double minimum) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ContrastRules.Check(Palette(("fg", "#000000"), ("bg", "#FFFFFF")),
            new[] { new ContrastRule("fg", "bg", minimum) }));

    [Fact]
    public void RulesKeepTheirThemeSpecificMinimaAndGraphicVsTextContracts()
    {
        foreach (ContrastTheme theme in Enum.GetValues<ContrastTheme>())
        {
            var rules = ContrastRules.For(theme);
            Assert.Equal(rules.Count, rules.Distinct().Count());
            Assert.Contains(new ContrastRule("Workspace.OnAccent", "Workspace.Accent", 4.5), rules);
            Assert.Contains(new ContrastRule("Workspace.AccentHover", "Workspace.AccentSurface", 3.0), rules);
            Assert.DoesNotContain(rules, rule => rule.Foreground == "Workspace.Muted" && rule.Background == "Workspace.ReaderSpoiler");
            Assert.Contains(new ContrastRule("CheckBoxGlyphFill", "CheckBoxCheckedPressedBackground", 4.5), rules);
            Assert.Contains(new ContrastRule("Workspace.Progress", "Workspace.ProgressTrack", theme == ContrastTheme.Dark ? 3.5 : 3.4), rules);
            Assert.Contains(new ContrastRule("Workspace.Panel", "Workspace.Scrim", theme == ContrastTheme.Dark ? 1.1 : 3.0, "Workspace.Background"), rules);
        }
        Assert.Contains(new ContrastRule("Workspace.ProgressTrack", "Workspace.Hover", 1.3), ContrastRules.For(ContrastTheme.Dark));
        Assert.Contains(new ContrastRule("Workspace.ProgressTrack", "Workspace.Hover", 2.4), ContrastRules.For(ContrastTheme.Light));
        Assert.Contains(new ContrastRule("Workspace.Text", "Workspace.Hover", 10.7), ContrastRules.For(ContrastTheme.Light));
        Assert.DoesNotContain(ContrastRules.For(ContrastTheme.Dark), rule => rule.Minimum == 10.7);
        Assert.Throws<ArgumentOutOfRangeException>(() => ContrastRules.For((ContrastTheme)42));
    }

    // TS-26: the worst-case composite gate for window material (text over every backdrop behind the tint).
    private static readonly Dictionary<string, string> MaterialDark = new(StringComparer.Ordinal)
    {
        ["Workspace.Background"] = "#101014", ["Workspace.Text"] = "#F2F1F6",
        ["Workspace.Muted"] = "#F2F1F6", ["Workspace.Accent"] = "#F2F1F6",
    };

    [Theory]
    [InlineData(0.50, 3.107)]
    [InlineData(0.80, 9.053)]
    [InlineData(1.00, 16.763)]
    public void WorstCaseCompositeMatchesTheReviewedNumbers(double opacity, double expected)
    {
        // The worst case is the contrast against the interval end nearest the foreground, not against the two extreme backdrops.
        Assert.Equal(expected, ContrastRules.WorstCaseComposite("#F2F1F6", "#101014", opacity), 3);
    }

    [Fact]
    public void WorstCaseCompositeIsTheContrastAgainstTheNearestIntervalEnd()
    {
        ContrastRules.MaterialInterval interval = ContrastRules.MaterialIntervalOf("#101014", 0.5);
        Assert.True(interval.Max < ContrastRules.Luminance("#F2F1F6"), "light text lies above the interval of a dark tint");
        Assert.Equal((ContrastRules.Luminance("#F2F1F6") + 0.05) / (interval.Max + 0.05),
            ContrastRules.WorstCaseComposite("#F2F1F6", "#101014", 0.5));
        // A light tint with dark text flips the worst case to the dark end of the interval.
        ContrastRules.MaterialInterval light = ContrastRules.MaterialIntervalOf("#EFECE6", 0.5);
        Assert.True(ContrastRules.Luminance("#1A1A1A") < light.Min, "dark text lies below the interval of a light tint");
        Assert.Equal((light.Min + 0.05) / (ContrastRules.Luminance("#1A1A1A") + 0.05),
            ContrastRules.WorstCaseComposite("#1A1A1A", "#EFECE6", 0.5));
    }

    [Fact]
    public void ATransparentTintMeetsItsOwnColourBackdropAndReachesOneToOne()
    {
        // At an opacity of 0 the tint is invisible, so the backdrop shows through unchanged and a mid grey meets a mid grey
        // backdrop at 1:1. Comparing only the two extreme backdrops reported 4.56:1 and passed the gate that the paint path refuses.
        ContrastRules.MaterialInterval interval = ContrastRules.MaterialIntervalOf("#757575", 0.0);
        Assert.Equal(0, interval.Min, 6);
        Assert.Equal(1, interval.Max, 6);
        Assert.Equal(1, ContrastRules.WorstCaseComposite("#757575", "#757575", 0.0));
        Assert.True(ContrastRules.WorstCaseComposite("#757575", "#757575", 0.0) < ContrastRules.MaterialMinimum);
    }

    [Fact]
    public void TheGrainWidensTheIntervalAndDemandsMoreOpacity()
    {
        ContrastRules.MaterialInterval plain = ContrastRules.MaterialIntervalOf("#101014", 0.8);
        ContrastRules.MaterialInterval grainy = ContrastRules.MaterialIntervalOf("#101014", 0.8, grain: true);
        Assert.True(grainy.Max > plain.Max, "the grain layer lifts the brightest tint");
        Assert.True(grainy.Min < plain.Min, "the grain layer darkens the darkest tint");
        Assert.True(ContrastRules.MinimumMaterialPercent(MaterialDark, grain: true) >= ContrastRules.MinimumMaterialPercent(MaterialDark));
    }

    [Fact]
    public void MaterialGateRefusesHalfOpaqueAndAcceptsEightyPercent()
    {
        Assert.NotEmpty(ContrastRules.CheckMaterial(MaterialDark, 0.50));
        Assert.All(ContrastRules.CheckMaterial(MaterialDark, 0.50), failure =>
        {
            Assert.Equal(ContrastFailureKind.InsufficientContrast, failure.Kind);
            Assert.InRange(failure.Ratio!.Value, 3.1, 3.2);
            Assert.Equal(ContrastRules.MaterialMinimum, failure.Rule.Minimum);
        });
        Assert.Empty(ContrastRules.CheckMaterial(MaterialDark, 0.80));
        Assert.Empty(ContrastRules.CheckMaterial(MaterialDark, 1.0));
    }

    [Fact]
    public void MaterialGateReportsMissingAndInvalidColoursInsteadOfPassing()
    {
        var missing = new Dictionary<string, string>(MaterialDark);
        missing.Remove("Workspace.Muted");
        Assert.Contains(ContrastRules.CheckMaterial(missing, 1.0), f => f.Kind == ContrastFailureKind.MissingColor && f.Key == "Workspace.Muted");
        var invalid = new Dictionary<string, string>(MaterialDark) { ["Workspace.Text"] = "#80F2F1F6" };
        Assert.Contains(ContrastRules.CheckMaterial(invalid, 1.0), f => f.Kind == ContrastFailureKind.InvalidColor && f.Key == "Workspace.Text");
        Assert.Equal(100, ContrastRules.MinimumMaterialPercent(missing));
        Assert.Throws<ArgumentOutOfRangeException>(() => ContrastRules.CheckMaterial(MaterialDark, 1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ContrastRules.CheckMaterial(MaterialDark, double.NaN));
    }

    [Fact]
    public void MinimumMaterialPercentIsTheStartOfAGapFreeAllowedRange()
    {
        int minimum = ContrastRules.MinimumMaterialPercent(MaterialDark);
        Assert.Equal(62, minimum);
        for (int percent = minimum; percent <= 100; percent++) Assert.Empty(ContrastRules.CheckMaterial(MaterialDark, percent / 100d));
        Assert.NotEmpty(ContrastRules.CheckMaterial(MaterialDark, (minimum - 1) / 100d));
    }

    [Fact]
    public void MaterialGateNeverTouchesTheRegisteredPaletteRules()
    {
        // The gate is separate from the palette review contracts: no alpha seeds, no new pair in For().
        Assert.DoesNotContain(ContrastRules.For(ContrastTheme.Dark), rule => rule.Background == "Workspace.Material");
        Assert.Equal(new[] { "Workspace.Text", "Workspace.Muted", "Workspace.Accent" }, ContrastRules.MaterialForegrounds);
    }
}
