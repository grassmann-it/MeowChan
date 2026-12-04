using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaPolishBTests : IDisposable
{
    public MediaPolishBTests() => Reset();
    public void Dispose() => Reset();

    private static void Reset()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public static TheoryData<string> AllLanguages()
    {
        Texts.Initialize();
        TheoryData<string> data = new();
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes())) data.Add(code);
        return data;
    }

    [Fact]
    public void SoundAndColorLabelDefaultsMatchPlanInEnglishAndGerman()
    {
        Assert.Equal("Any", Texts.T("media.filter.anySound"));
        Assert.Equal("Any label", Texts.T("media.filter.anyLabel"));

        Texts.SetLanguage("de");
        Assert.Equal("Egal", Texts.T("media.filter.anySound"));
        Assert.Equal("Alle Farbmarken", Texts.T("media.filter.anyLabel"));
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void SoundFilterDefaultDoesNotRepeatFieldNameInAnyLanguage(string code)
    {
        Texts.SetLanguage(code);
        string sound = Texts.T("media.filter.anySound");
        string label = Texts.T("media.filter.anyLabel");

        Assert.False(string.IsNullOrWhiteSpace(sound));
        Assert.DoesNotContain(":", sound, StringComparison.Ordinal);
        Assert.DoesNotContain("：", sound, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(label));
        if (code != "en")
        {
            Assert.NotEqual("Any", sound);
            Assert.NotEqual("Any label", label);
        }
    }
}
