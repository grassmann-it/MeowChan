using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DesktopFeatureFlagsTests
{
    private const string Marketplace = "MEOWCHAN_ENABLE_MARKETPLACE";
    private const string LocalTagger = "MEOWCHAN_ENABLE_LOCAL_TAGGER";

    [Theory]
    [InlineData(null, null, false, false)]
    [InlineData("1", "TRUE", false, true)]
    [InlineData("true", "0", false, false)]
    [InlineData("yes", "1", false, true)]
    [InlineData(" true", "false", false, false)]
    public void MarketplaceIsOffInThisReleaseEvenWithTheOldEnvironmentOptIn(string? marketplace, string? tagger,
        bool marketplaceEnabled, bool taggerEnabled)
    {
        string? oldMarketplace = Environment.GetEnvironmentVariable(Marketplace);
        string? oldTagger = Environment.GetEnvironmentVariable(LocalTagger);
        try
        {
            Environment.SetEnvironmentVariable(Marketplace, marketplace);
            Environment.SetEnvironmentVariable(LocalTagger, tagger);
            Assert.Equal(marketplaceEnabled, DesktopFeatureFlags.MarketplaceEnabled);
            Assert.Equal(taggerEnabled, DesktopFeatureFlags.LocalTaggerEnabled);
            using (DesktopFeatureFlags.OverrideForTests(!marketplaceEnabled, !taggerEnabled))
            {
                Assert.Equal(!marketplaceEnabled, DesktopFeatureFlags.MarketplaceEnabled);
                Assert.Equal(!taggerEnabled, DesktopFeatureFlags.LocalTaggerEnabled);
            }
            Assert.Equal(marketplaceEnabled, DesktopFeatureFlags.MarketplaceEnabled);
            Assert.Equal(taggerEnabled, DesktopFeatureFlags.LocalTaggerEnabled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Marketplace, oldMarketplace);
            Environment.SetEnvironmentVariable(LocalTagger, oldTagger);
        }
    }

    [Fact]
    public void DisabledMarketplaceCreatesNoNetworkClient()
    {
        Assert.False(DesktopFeatureFlags.MarketplaceEnabled);
        Assert.Throws<InvalidOperationException>(() => MeowChan.Desktop.Distribution.MarketplaceHttp.CreateClient());
        using (DesktopFeatureFlags.OverrideForTests(marketplace: true, localTagger: false))
            MeowChan.Desktop.Distribution.MarketplaceHttp.CreateClient().Dispose();
    }
}
