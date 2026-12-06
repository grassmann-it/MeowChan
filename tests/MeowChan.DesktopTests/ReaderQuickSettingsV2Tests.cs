using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>R15: the reader settings popover's category tabs, the session view count and reset, and their texts. The surface itself needs a running application (smoke "reader-quick-settings").</summary>
[Collection("Localization")]
public sealed class ReaderQuickSettingsV2Tests : IDisposable
{
    public ReaderQuickSettingsV2Tests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static readonly string[] NewKeys =
    {
        "quicksettings.reader.tab.display", "quicksettings.reader.tab.video", "quicksettings.reader.resetView",
        "quicksettings.reader.resetView.tip", "quicksettings.reader.activeFilters"
    };

    [Fact]
    public void ActiveCountCountsTheSwitchesThatAreOn()
    {
        ReaderViewState state = new();
        Assert.Equal(0, state.ActiveCount);
        state.MediaOnly = true;
        Assert.Equal(1, state.ActiveCount);
        state.HideMedia = true; state.Conversation = true;
        Assert.Equal(3, state.ActiveCount);
    }

    [Fact]
    public void ResetTurnsEverythingOffAndRaisesChangedOnce()
    {
        ReaderViewState state = new() { MediaOnly = true, Conversation = true };
        int changes = 0;
        state.Changed += (_, _) => changes++;
        state.Reset();
        Assert.True(state.IsDefault);
        Assert.Equal(0, state.ActiveCount);
        Assert.Equal(1, changes);
        state.Reset();
        Assert.Equal(1, changes);
    }

    [Fact]
    public void TheReaderSpecHasThreeTabsAndEverySectionNamesOne()
    {
        QuickSettingsSpec spec = ReaderQuickSettings.Spec;
        Assert.NotNull(spec.Tabs);
        Assert.Equal(new[] { "display", "media", "video" }, spec.Tabs!.Select(tab => tab.Id));
        QuickSettingsSection[] sections = ReaderQuickSettings.Layout.OfType<QuickSettingsSection>().ToArray();
        Assert.Equal(6, sections.Length);
        Assert.All(sections, section => Assert.Contains(spec.Tabs, tab => tab.Id == section.TabId));
        Assert.Equal(new[] { "display", "media", "video", "video", "display", "display" }, sections.Select(section => section.TabId));
        // The order the rest of the popover relies on is unchanged.
        Assert.IsType<QuickSettingsFieldEntry>(ReaderQuickSettings.Layout[0]);
        Assert.Equal("quicksettings.reader.section.view", ((QuickSettingsSection)ReaderQuickSettings.Layout[1]).TitleKey);
        Assert.Equal("watch.follow-live", ((QuickSettingsSessionEntry)ReaderQuickSettings.Layout[^1]).CommandId);
    }

    [Fact]
    public void ALayoutNamingAnUnknownTabOrTabsWithoutIdsIsRefused()
    {
        QuickSettingsTab[] tabs = { new("a", "t.a"), new("b", "t.b") };
        Assert.Throws<ArgumentException>(() => QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsSection("s", "missing")], tabs));
        Assert.Throws<ArgumentException>(() => QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsSection("s", "a")]));
        Assert.Throws<ArgumentException>(() => QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsSection("s")], [new("a", "t.a"), new("a", "t.b")]));
        Assert.Throws<ArgumentException>(() => QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsSection("s")], [new(" ", "t.a")]));
        QuickSettingsSpec spec = QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsSection("s", "b")], tabs);
        Assert.Equal(2, spec.Tabs!.Count);
    }

    [Fact]
    public void TheNewTextsExistInBothLanguagesAndEveryPackWithoutBeingTheEnglishText()
    {
        Assert.All(NewKeys, key => Assert.Contains(QuickSettingsCatalog.Entries, entry => entry.Key == key));
        Assert.Equal("View & Text", Texts.T("quicksettings.reader.tab.display"));
        Texts.SetLanguage("de");
        Assert.Equal("Ansicht zurücksetzen", Texts.T("quicksettings.reader.resetView"));
        Assert.Equal("3 aktiv", Texts.T("quicksettings.reader.activeFilters", 3));
        foreach (string code in new[] { "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" })
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement strings = document.RootElement.GetProperty("strings");
            foreach (string key in NewKeys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), code + " lacks " + key);
                Assert.NotEqual(BuiltInCatalog.English[key], value.GetString());
            }
            Assert.False(strings.TryGetProperty("quicksettings.reader.activeFilters.one", out _), code);
        }
    }
}
