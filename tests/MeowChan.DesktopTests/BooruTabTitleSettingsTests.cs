using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruTabTitleSettingsTests
{
    [Theory]
    [InlineData("danbooru", "Danbooru", "Danb")]
    [InlineData(BooruTabTitles.SafeSource, "Safebooru (donmai)", "Safe")]
    [InlineData("gelbooru", "Gelbooru (gelbooru.com)", "GB")]
    [InlineData("e621", "e621", "e621")]
    [InlineData("e926", "e926", "e926")]
    [InlineData("safebooruorg", "Safebooru (safebooru.org)", "SB")]
    [InlineData("konachan", "Konachan (konachan.com)", "KO")]
    [InlineData("yandere", "yande.re", "YR")]
    [InlineData("other", "あ🐾猫ÉBo", "あ🐾猫É")]
    public void DefaultPrefixesUseTheSourceIdentityOrName(string source, string name, string expected) =>
        Assert.Equal(expected, BooruTabTitles.Prefix(source, "default", name, null));

    [Fact]
    public void TemplatesReplaceTokensInOnePassAndRespectTheBound()
    {
        Config defaults = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal("{source}: {query}", defaults.BooruTabTitleFormat);
        Assert.Equal("Site · {count} wolf (2)", BooruTabTitles.Format("{source} · {query} ({count})", "Site", "{count} wolf", 2));
        Assert.Equal("⚠ {soruce}: {count} wolf", BooruTabTitles.Format("{soruce}: {query}", "Site", "{count} wolf", 2, markUnknown: true));
        Assert.Equal("{soruce}: wolf", BooruTabTitles.Format("{soruce}: {query}", "Site", "wolf", 2));
        defaults.BooruTabTitleFormat = new string('x', Config.BooruTabTitleFormatMaximum);
        defaults.Validate();
        defaults.BooruTabTitleFormat += "x";
        Assert.Throws<ArgumentOutOfRangeException>(defaults.Validate);
    }

    [Fact]
    public void TabCountFollowsTheAppLanguageNotTheSystemNumberFormat()
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        string originalLanguage = Texts.Language;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Texts.SetLanguage("de");
            Assert.Equal("wolf (1.234)", BooruTabTitles.Format("{query} ({count})", "Site", "wolf", 1234));
            Texts.SetLanguage("en");
            Assert.Equal("wolf (1,234)", BooruTabTitles.Format("{query} ({count})", "Site", "wolf", 1234));
            Assert.Equal("en-US", CultureInfo.CurrentCulture.Name);
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void SettingsPreviewAndSavePrefixesPerInstance() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config? saved = null;
        SettingsEditor editor = new(new Config(), candidate => { saved = candidate; return Task.CompletedTask; });
        editor.IsAvailable = true;
        try
        {
            editor.SetBooruTabSources(new[]
            {
                new FakeBooruSearchPort { ProviderId = "art", ProviderName = "Artwork", InstanceId = "one" },
                new FakeBooruSearchPort { ProviderId = "art", ProviderName = "Artwork", InstanceId = "two" }
            });
            TextBox format = Assert.Single(editor.GetLogicalDescendants().OfType<TextBox>(), control => control.Name == "BooruTabTitleFormatInput");
            TextBox prefix = Assert.Single(editor.GetLogicalDescendants().OfType<TextBox>(), control => control.Name == "BooruTabSourcePrefixInput");
            format.Text = "{query} · {source} [{count}]";
            Assert.True(editor.RevealSetting(SettingsFieldId.BooruTabTitleFormat));
            editor.SelectBooruTabSource(BooruTabTitles.SourceKey("art", "one"));
            Assert.True(editor.RevealSetting(SettingsFieldId.BooruTabSourcePrefix));
            Assert.Equal("one", editor.BooruTabSourceSelection.InstanceId);
            prefix.Text = "A1";
            Assert.Equal(Texts.T("settings.booru.tabTitlePreview", "wolf · A1 [24]"), editor.BooruTabTitlePreview);
            editor.BooruTabSourceSelection = editor.BooruTabSourceChoices.Single(choice => choice.InstanceId == "two");
            Assert.Equal("Artw", prefix.PlaceholderText);
            prefix.Text = "A2";
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => saved is not null && !editor.IsBusy, "Booru title settings saved");
            Config config = JsonSerializer.Deserialize(JsonSerializer.Serialize(saved!, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
            Config imported = SettingsTransfer.Export(config).Deserialize(ConfigJsonContext.Default.Config)!;
            Assert.Equal("{query} · {source} [{count}]", imported.BooruTabTitleFormat);
            Assert.Equal("A1", BooruTabTitles.Prefix("art", "one", "Artwork", imported.BooruTabSourcePrefixes));
            Assert.Equal("A2", BooruTabTitles.Prefix("art", "two", "Artwork", imported.BooruTabSourcePrefixes));
        }
        finally { editor.Dispose(); }
    });
}
