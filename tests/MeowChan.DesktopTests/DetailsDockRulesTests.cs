using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

public sealed class DetailsDockRulesTests
{
    [Theory]
    [InlineData(443, 221, 238)]
    [InlineData(573, 286, 368)]
    [InlineData(643, 321, 438)]
    public void FittedStagesKeepTheListMinimum(double available, double half, double large)
    {
        double minimum = DetailsDockRules.ListMinimum(40, 33, 44, 3);
        Assert.Equal(205, minimum);
        Assert.Equal(new DetailsDockFit(half, DetailsDockSize.Half, false), Fit(DetailsDockSize.Half));
        Assert.Equal(new DetailsDockFit(large, DetailsDockSize.Large, false), Fit(DetailsDockSize.Large));
        Assert.Equal(new DetailsDockFit(160, DetailsDockSize.Compact, false), Fit(DetailsDockSize.Compact));
        Assert.Equal(new DetailsDockFit(66, DetailsDockSize.Bar, false), Fit(DetailsDockSize.Bar));
        Assert.Equal(large, Fit(DetailsDockSize.Custom).Height);

        DetailsDockFit Fit(DetailsDockSize size) => DetailsDockRules.Fit(size, 4096, false, available, minimum);
    }

    [Fact]
    public void AShortWindowClampsTheWishAndStillAllowsFullHeight()
    {
        Assert.Equal(new DetailsDockFit(66, DetailsDockSize.Bar, false),
            DetailsDockRules.Fit(DetailsDockSize.Custom, 260, false, 350, 205));
        Assert.Equal(new DetailsDockFit(350, DetailsDockSize.Custom, true),
            DetailsDockRules.Fit(DetailsDockSize.Custom, 260, true, 350, 205));
        Assert.Equal(260, DetailsDockRules.Fit(DetailsDockSize.Custom, 260, false, 573, 205).Height);
    }

    [Theory]
    [InlineData(60, true, DetailsDockSize.Bar, 66)]
    [InlineData(112, true, DetailsDockSize.Bar, 66)]
    [InlineData(113, true, DetailsDockSize.Compact, 160)]
    [InlineData(150, true, DetailsDockSize.Compact, 160)]
    [InlineData(275, true, DetailsDockSize.Half, 286)]
    [InlineData(297, true, DetailsDockSize.Half, 286)]
    [InlineData(299, true, DetailsDockSize.Custom, 299)]
    [InlineData(297, false, DetailsDockSize.Custom, 297)]
    [InlineData(400, true, DetailsDockSize.Large, 368)]
    public void DragFitsAndSnaps(double raw, bool magnet, DetailsDockSize size, double height) =>
        Assert.Equal((size, height), DetailsDockRules.Snap(raw, 573, 205, magnet));

    [Fact]
    public void DoubleClickSkipsNearbyStagesAndTheKeyboardCanReachEveryStage()
    {
        Assert.Equal(DetailsDockSize.Half, DetailsDockRules.Next(DetailsDockSize.Bar, 443, 205));
        Assert.Equal(DetailsDockSize.Half, DetailsDockRules.Next(DetailsDockSize.Custom, 573, 205));
        Assert.Equal(DetailsDockSize.Half, DetailsDockRules.Next(DetailsDockSize.Compact, 573, 205));
        Assert.Equal(DetailsDockSize.Large, DetailsDockRules.Next(DetailsDockSize.Half, 573, 205));
        Assert.Equal(DetailsDockSize.Compact, DetailsDockRules.Next(DetailsDockSize.Large, 573, 205));
        Assert.Equal(DetailsDockSize.Large, DetailsDockRules.Next(DetailsDockSize.Compact, 443, 205));

        DetailsDockSize[] stages = [DetailsDockSize.Bar, DetailsDockSize.Compact, DetailsDockSize.Half, DetailsDockSize.Large];
        for (int i = 0; i < stages.Length - 1; i++)
        {
            Assert.Equal(stages[i + 1], DetailsDockRules.Step(stages[i], true, 573, 205, out bool full));
            Assert.False(full);
            Assert.Equal(stages[i], DetailsDockRules.Step(stages[i + 1], false, 573, 205, out full));
            Assert.False(full);
        }
        DetailsDockRules.Step(DetailsDockSize.Large, true, 573, 205, out bool atFullHeight);
        Assert.True(atFullHeight);
    }

    [Theory]
    [InlineData(119, "Line")]
    [InlineData(120, "Medium")]
    [InlineData(219, "Medium")]
    [InlineData(220, "Full")]
    public void DensityFollowsContentHeight(double height, string density) =>
        Assert.Equal(density, DetailsDockRules.Density(height).ToString());

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void DetailsAndTaggingHaveIndependentDirectionalShortcuts(ShortcutPlatform platform)
    {
        var bindings = EffectiveShortcutBindings.Build(null, platform);
        foreach (string id in new[] { "details.size.larger", "details.size.smaller", "details.size.full", "tagging.move-up", "tagging.move-down" })
            Assert.NotEmpty(bindings.For(id));
    }
}
