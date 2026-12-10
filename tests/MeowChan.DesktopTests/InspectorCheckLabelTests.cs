using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Styling;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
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

    [Fact]
    public void EveryBundledPackTranslatesTheNewDetailsRowKeys()
    {
        string[] keys = ["detail.check", "detail.folder", "detail.browser"];
        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(stream);
            var strings = pack.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                string translated = strings.GetProperty(key).GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(translated), code + ": empty " + key);
                Assert.NotEqual(BuiltInCatalog.English[key], translated);
            }
            if (code == "it") Assert.Equal("Nel browser", strings.GetProperty("detail.browser").GetString());
            if (code == "pl") Assert.Equal("Katalog", strings.GetProperty("detail.folder").GetString());
        }
    }

    [Fact]
    public void LocalizingInspectorActionsKeepsTheUncapturedReadTooltip() => Run(fixture =>
    {
        DesktopThreadEntry uncaptured = Thread(1);
        uncaptured = uncaptured with
        {
            Snapshot = uncaptured.Snapshot with { Content = new ThreadContentStatus(true, null, null, null, 0) }
        };
        fixture.ShowThreads([uncaptured], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Button read = fixture.Find<Button>("InspectorReadPosts");
        Assert.False(read.IsEnabled);
        string englishReason = CommandBindings.Tooltip("thread.read", Texts.T("menu.unavailable.nothingCaptured"));
        Assert.Equal(englishReason, (string)ToolTip.GetTip(read)!);
        Assert.Equal(englishReason, AutomationProperties.GetHelpText(read));

        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage("de");
            fixture.CallWindow("LocalizeInspectorActions");
            fixture.Layout();

            string germanReason = CommandBindings.Tooltip("thread.read", Texts.T("menu.unavailable.nothingCaptured"));
            Assert.NotEqual(englishReason, germanReason);
            Assert.Equal(germanReason, (string)ToolTip.GetTip(read)!);
            Assert.Equal(germanReason, AutomationProperties.GetHelpText(read));
        }
        finally { Texts.SetLanguage(previous); }
        return Task.CompletedTask;
    });

    [Fact]
    public void ClearingSelectionClearsOptionalDetailsActions() => Run(async fixture =>
    {
        fixture.ShowThreads([
            Thread(1, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume"),
            Thread(2, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume")
        ], 1, 2);
        Button more = fixture.Find<Button>("InspectorMoreActions");
        Button retryAction = fixture.Find<Button>("InspectorRetryAction");

        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        fixture.SelectInspectorTab("InspectorPostTab");
        MenuFlyout menu = fixture.OpenInspectorMenu();
        MenuItem export = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorHtmlExport");
        Assert.True(export.IsEffectivelyVisible);
        Assert.Equal(CommandCatalog.Label("export.open-html-dialog"), export.Header);
        Assert.Equal(CommandCatalog.Label("export.open-html-dialog"), AutomationProperties.GetName(export));
        fixture.Select();
        await BooruTestSupport.WaitAsync(() => !menu.IsOpen && !more.IsEffectivelyVisible, "the inspector to hide export after clearing selection");
        Assert.False(export.IsVisible);

        fixture.Select(1, 2);
        menu = fixture.OpenInspectorMenu();
        Assert.False(export.IsVisible);
        MenuItem retry = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorRetryMenu");
        Assert.True(retry.IsEffectivelyVisible && retry.IsEnabled);
        fixture.Select();
        await BooruTestSupport.WaitAsync(() => !menu.IsOpen && !more.IsEffectivelyVisible, "the inspector to hide retry after clearing selection");
        Assert.False(retry.IsVisible);
        Assert.False(retryAction.IsEffectivelyVisible);
    });

    [Fact]
    public void ParkedOptionalWidthRefreshesAfterFontAndThemeChanges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ActionLabelRow row = new();
        Border standing = new() { Width = 40, Height = 32 };
        Border optional = new() { Width = 200, Height = 32 };
        ActionLabelRow.SetOptional(optional, true);
        ActionLabelRow.SetOffered(optional, true);
        row.Children.Add(standing);
        row.Children.Add(optional);
        ThemeVariantScope scope = new() { RequestedThemeVariant = ThemeVariant.Light, Child = row };
        Size constraint = new(140, 40);

        row.Measure(constraint);
        Assert.False(ActionLabelRow.OnRow(optional));

        optional.Width = 60;
        row.InvalidateMeasure();
        row.Measure(constraint);
        Assert.False(ActionLabelRow.OnRow(optional));

        TextElement.SetFontSize(row, row.GetValue(TextElement.FontSizeProperty) + 4);
        row.Measure(constraint);
        Assert.True(ActionLabelRow.OnRow(optional));

        optional.Width = 200;
        row.InvalidateMeasure();
        row.Measure(constraint);
        Assert.False(ActionLabelRow.OnRow(optional));

        optional.Width = 60;
        scope.RequestedThemeVariant = ThemeVariant.Dark;
        row.Measure(constraint);
        Assert.True(ActionLabelRow.OnRow(optional));
    });
}
