using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

// The details row says "Check" while the command stays "Check now" (Tom 05.12.2026, ux-fable-details-actions): the short
// form buys a label in the languages whose full label does not fit the row; tooltip and accessible name keep the full one.
[Collection("Localization")]
public sealed class InspectorCheckLabelTests
{
    [Fact]
    public void EveryLanguageCarriesAShortCheckLabelShorterThanTheFullOne()
    {
        Assert.Equal("Check", BuiltInCatalog.English["detail.check"]);
        Assert.Equal("Prüfen", BuiltInCatalog.German["detail.check"]);
        Assert.True(BuiltInCatalog.English["detail.check"].Length < BuiltInCatalog.English["check.action"].Length,
            "en: the row label must be shorter than the full one.");
        Assert.True(BuiltInCatalog.German["detail.check"].Length < BuiltInCatalog.German["check.action"].Length,
            "de: the row label must be shorter than the full one.");
        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(stream);
            var strings = pack.RootElement.GetProperty("strings");
            string full = strings.GetProperty("check.action").GetString()!;
            string rowLabel = strings.GetProperty("detail.check").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(rowLabel), code + ": empty detail.check.");
            Assert.True(rowLabel.Length < full.Length, code + ": \"detail.check\" must be shorter than \"" + full + "\".");
        }
    }

    [Theory]
    [InlineData("en", "Check", "Check now")]
    [InlineData("de", "Prüfen", "Jetzt prüfen")]
    public void TheDetailsRowShowsTheShortLabelWhileTheFullOneNamesTheAction(string language, string rowLabel, string fullLabel)
        => Run(fixture =>
        {
            fixture.ShowThreads([Thread(1)], 1);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.CallWindow("LocalizeInspectorActions");
            fixture.Layout();

            Button check = fixture.Find<Button>("InspectorCheckButton");
            // The row shows the short form; the icon alone names the action through the full label and its shortcut.
            Assert.Equal(rowLabel, Assert.IsType<GalleryToolbarActionContent>(check.Content).Text);
            Assert.Equal(fullLabel, AutomationProperties.GetName(check));
            Assert.Equal(CommandBindings.Tooltip("watch.check", visibleLabel: fullLabel), (string)ToolTip.GetTip(check)!);
            Assert.Equal(ToolTip.GetTip(check), AutomationProperties.GetHelpText(check));
            return Task.CompletedTask;
        }, language: language);
}
