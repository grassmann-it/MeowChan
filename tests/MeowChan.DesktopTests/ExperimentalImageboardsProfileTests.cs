using System;
using System.IO;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using Xunit;

namespace MeowChan.DesktopTests;

public sealed class ExperimentalImageboardsProfileTests : IDisposable
{
    private const string Family = ChanSourceFamilies.ExperimentalImageboards;
    private readonly string _dir = Directory.CreateTempSubdirectory("meowchan-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory, InlineData("kissu", "tvchan"), InlineData("tvchan", "kissu")]
    public void DisablesIndependentlyAndStaysStrict(string off, string on)
    {
        Assert.True(Open().EnableBundledDefaultsForNewProfile());
        Assert.True(Open().SetEnabled(Family, off, false));
        Assert.False(Open().IsEnabled(Family, off));
        Assert.True(Open().IsEnabled(Family, on));
        Assert.True(ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(Family, off));
        Assert.False(ExperimentalSourceActivationPolicy.RequestsMismatchPermission(Family, off));
    }

    [Theory]
    [InlineData(Family, "unknown")]
    [InlineData(ChanSourceFamilies.Vichan, "kissu")]
    [InlineData(ChanSourceFamilies.Vichan, "tvchan")]
    [InlineData(ChanSourceFamilies.Jschan, "kissu")]
    [InlineData(ChanSourceFamilies.Jschan, "tvchan")]
    public void ForeignOrUnknownStaysOff(string owner, string site)
    {
        Assert.True(Open().EnableBundledDefaultsForNewProfile());
        Assert.False(Open().IsEnabled(owner, site));
        Assert.False(ChanSourceFamilies.DefaultEnabled(owner, site, true));
        Assert.False(ExperimentalSourceActivationPolicy.IsEligible(owner, site));
    }

    [Theory]
    [InlineData("leftypol", false, false)]
    [InlineData("sushichan", true, true)]
    [InlineData("uboachan", false, true)]
    [InlineData("wizchan", true, false)]
    [InlineData("dobrochan", false, true)]
    public void VichanSettingsStayUnchanged(string site, bool enabled, bool strict)
    {
        const string owner = ChanSourceFamilies.Vichan;
        Assert.True(Open().SetEnabled(owner, site, enabled));
        Assert.True(Open().EnableBundledDefaultsForNewProfile());
        Assert.Equal(enabled, Open().IsEnabled(owner, site));
        Assert.Equal(strict, ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(owner, site));
        Assert.Equal(!strict, ExperimentalSourceActivationPolicy.RequestsMismatchPermission(owner, site));
    }

    private ChanSiteSwitches Open() => new(_dir);

    private static void AssertSources(ChanSiteSwitches switches, bool kissu, bool tvchan)
    {
        Assert.Equal(kissu, switches.IsEnabled(Family, "kissu"));
        Assert.Equal(tvchan, switches.IsEnabled(Family, "tvchan"));
    }

    [Fact]
    public void NewProfileEnablesBothAndPersists()
    {
        Assert.True(Open().EnableBundledDefaultsForNewProfile());
        AssertSources(Open(), true, true);
        Assert.Equal(30, ChanSourceFamilies.NewProfileOnlySources.Count);
        foreach (string id in ChanSourceFamilies.NewProfileOnlySources)
        {
            Assert.True(Open().IsEnabled(Family, id));
            Assert.True(ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(Family, id));
            Assert.False(ExperimentalSourceActivationPolicy.RequestsMismatchPermission(Family, id));
        }
    }

    [Fact]
    public void NewProfileKeepsExplicitChoice()
    {
        Assert.True(Open().SetEnabled(Family, "kissu", false));
        Assert.True(Open().EnableBundledDefaultsForNewProfile());
        AssertSources(Open(), false, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingProfileStaysOff(bool bundledDefaults)
    {
        Assert.True(Open().SetEnabled(ChanSourceFamilies.Vichan, "lainchan", true));
        string path = Assert.Single(Directory.GetFiles(_dir));
        JsonNode document = JsonNode.Parse(File.ReadAllText(path))!;
        document["BundledDefaults"] = bundledDefaults;
        File.WriteAllText(path, document.ToJsonString());

        AssertSources(Open(), false, false);
        Assert.All(ChanSourceFamilies.NewProfileOnlySources, id => Assert.False(Open().IsEnabled(Family, id)));
        if (bundledDefaults)
        {
            Assert.True(Open().EnableBundledDefaultsForNewProfile());
            AssertSources(Open(), false, false);
        }
    }

    [Fact]
    public void DamagedProfileStaysOffAndUntouched()
    {
        Assert.True(Open().SetEnabled(Family, "kissu", true));
        string path = Assert.Single(Directory.GetFiles(_dir));
        File.WriteAllText(path, "{ malformed");

        ChanSiteSwitches switches = Open();
        Assert.False(switches.EnableBundledDefaultsForNewProfile());
        AssertSources(switches, false, false);
        Assert.Equal("{ malformed", File.ReadAllText(path));
    }
}
