using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

/// <summary>P6 / B8 text pass: plain language, real button names, concise hints and single footer note across all 12 languages.</summary>
[Collection("Localization")]
public sealed class TextPassB8Tests : IDisposable
{
    public TextPassB8Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void DestinationPolicyNamesActualSaveAndDiscardButtonsInAllTwelveLanguages()
    {
        Assert.Equal(12, Texts.Languages.Count);
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string policy = Texts.T("destination.policy");
            string save = Texts.T("settings.save");
            string discard = Texts.T("rules.discard");

            Assert.Contains(save, policy, StringComparison.Ordinal);
            Assert.Contains(discard, policy, StringComparison.Ordinal);
            Assert.DoesNotContain("Apply", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("Übernehmen", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("Cancel", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("Abbrechen", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("test file", policy, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Testdatei", policy, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void SettingsDownloadsPathShowsTwoHintLinesByDefaultAndRevealsPreviewOrStatusOnDemand() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
            editor.DestinationValidator = new DownloadDestinationValidator(1,
                (path, _) => new DownloadDestinationResult(DownloadDestinationStatus.Ready, path));
            Window window = new() { Width = 1000, Height = 750, Content = editor };
            try
            {
                window.Show();
                editor.SelectCategory("settings.downloads");
                BooruComponentDispatcher.DrainJobs();
                window.UpdateLayout();

                TextBlock preview = editor.FindControl<TextBlock>("NormalizedDestinationPreview")!;
                TextBlock scope = editor.FindControl<TextBlock>("DestinationScopeHintText")!;
                HelpButton help = Assert.Single(scope.GetLogicalAncestors().OfType<StackPanel>().First()
                    .GetLogicalDescendants().OfType<HelpButton>());
                TextBlock status = editor.FindControl<TextBlock>("DestinationCheckStatus")!;

                Assert.False(editor.ShowNormalizedDestinationPreview);
                Assert.False(preview.IsVisible);
                Assert.False(editor.HasDestinationStatus);
                Assert.False(status.IsVisible);
                Assert.True(scope.IsVisible);
                Assert.True(help.IsEffectivelyVisible);
                Assert.Contains(Texts.T("destination.policy"), help.Resolve()!.Paragraphs);
                Assert.Contains(scope.Text, help.Resolve()!.Paragraphs);

                editor.DownloadPath = "relative-folder";
                BooruComponentDispatcher.DrainJobs();
                Assert.True(editor.ShowNormalizedDestinationPreview);
                Assert.True(preview.IsVisible);

                editor.DownloadPath = profile.Path;
                BooruComponentDispatcher.DrainJobs();
                Assert.False(editor.ShowNormalizedDestinationPreview);
                Assert.False(preview.IsVisible);

                Button check = editor.FindControl<Button>("CheckDestinationButton")!;
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruComponentDispatcher.WaitUntilAsync(() => !editor.IsBusy && editor.HasDestinationStatus,
                    "destination check completion");
                Assert.True(status.IsVisible);
                Assert.Equal(Texts.T("destination.Ready"), status.Text);
            }
            finally
            {
                editor.EndLifetime();
                window.Close();
            }
        });

    [Fact]
    public void SystemAccentDesktopSourceOmitsPortalInAllTwelveLanguages()
    {
        string[] forbidden = ["portal", "portál", "portail", "portale", "ポータル", "포털", "портал", "门户"];
        Assert.Equal(12, Texts.Languages.Count);
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string source = Texts.T("settings.platform.systemAccent.source.portal");
            Assert.False(string.IsNullOrWhiteSpace(source));
            Assert.All(forbidden, term => Assert.DoesNotContain(term, source, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(source, Texts.T("settings.platform.systemAccent.hint", source), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void UpdatesDisabledNoticeHidesVariableNameAndMovesItToTooltipInAllTwelveLanguages()
    {
        Assert.Equal(12, Texts.Languages.Count);
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string text = Texts.T("updates.disabled");
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain("MEOWCHAN_DISABLE_UPDATE_CHECK", text, StringComparison.OrdinalIgnoreCase);
        }

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
            Window window = new() { Width = 1000, Height = 750, Content = editor };
            try
            {
                window.Show();
                editor.SelectCategory("settings.updates");
                BooruComponentDispatcher.DrainJobs();

                TextBlock disabled = editor.FindControl<TextBlock>("UpdateDisabledText")!;
                Assert.True(editor.UpdatesDisabled);
                Assert.True(disabled.IsVisible);
                Assert.Equal(Texts.T("updates.disabled"), disabled.Text);
                Assert.DoesNotContain(UpdatePresentation.EnvironmentDisableAssignment, disabled.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.Equal(UpdatePresentation.EnvironmentDisableAssignment, ToolTip.GetTip(disabled));
                Assert.Equal(UpdatePresentation.EnvironmentDisableAssignment, AutomationProperties.GetHelpText(disabled));
            }
            finally
            {
                editor.EndLifetime();
                window.Close();
            }
        });
    }

    [Fact]
    public void WorkspaceModePickerPlacesSameSessionOnceInPopupFooterAcrossAllTwelveLanguages() =>
        BooruComponentDispatcher.Run(() =>
        {
            Assert.Equal(12, Texts.Languages.Count);
            ComboBox modes = new()
            {
                Items =
                {
                    new ComboBoxItem { Tag = "Barebones", Content = "Barebones" },
                    new ComboBoxItem { Tag = "Simple", Content = "Simple" },
                    new ComboBoxItem { Tag = "Advanced", Content = "Advanced" }
                },
                SelectedIndex = 1
            };
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                MainWindow.ApplyWorkspaceModeDescriptions(modes);
                string sameSession = Texts.T("mode.sameSession");

                Assert.Equal(sameSession, ComboBoxPopup.GetFooterText(modes));
                Assert.Equal(sameSession, AutomationProperties.GetHelpText(modes));

                foreach (ComboBoxItem item in modes.Items.OfType<ComboBoxItem>())
                {
                    string key = ((string)item.Tag!).ToLowerInvariant();
                    string title = Texts.T("mode." + key);
                    string description = Texts.T("workview.description." + key);

                    Assert.Equal(title, item.Content);
                    Assert.Equal(title, AutomationProperties.GetName(item));
                    Assert.Equal(description, AutomationProperties.GetHelpText(item));

                    StackPanel rendered = Assert.IsType<StackPanel>(item.ContentTemplate!.Build(item.Content));
                    string[] lines = rendered.Children.OfType<TextBlock>().Select(block => block.Text ?? string.Empty).ToArray();
                    Assert.Equal([title, description], lines);
                    Assert.DoesNotContain(sameSession, lines);
                }
            }
        });

    [Fact]
    public void UrlTextExportDialogRendersTwoConciseConsentParagraphs() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ResourceId id = new("4chan", "g", "123");
            ArchiveThreadSummary summary = new(id, "https://boards.4chan.org/g/thread/123", "Title", "/tmp/media",
                ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch, null, 1, 1);
            ArchiveUrlTextExportPlan plan = ArchiveUrlTextExportPlan.TryCreate(id, summary, out _)!;

            UrlTextExportDialog dialog = new(plan, () => Task.FromResult<string?>(null),
                (_, _, _) => Task.FromResult(new UrlTextExportFileWriteResult(UrlTextExportFileWriteStatus.Canceled,
                    UrlTextExportFileWriteError.None)), CancellationToken.None);
            try
            {
                StackPanel consent = dialog.GetLogicalDescendants().OfType<StackPanel>()
                    .Single(panel => panel.Name == "UrlTextExportConsent");
                foreach (string code in new[] { "en", "de", "ja" })
                {
                    Texts.SetLanguage(code);
                    BooruComponentDispatcher.DrainJobs();
                    string[] paragraphs = consent.GetLogicalDescendants().OfType<TextBlock>()
                        .Where(block => block.Classes.Contains("workspace-help"))
                        .Select(block => block.Text ?? string.Empty)
                        .ToArray();
                    Assert.Equal([Texts.T("urltext.export.excluded"), Texts.T("urltext.export.privacy")], paragraphs);
                }
            }
            finally
            {
                await dialog.TerminateAsync();
            }
        });

    [Fact]
    public void BundledRepairCloseButtonMatchesStandardCloseInAllTwelveLanguages()
    {
        Assert.Equal(12, Texts.Languages.Count);
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            Assert.Equal(Texts.T("action.close"), Texts.T("plugins.repair.cancel"));
        }
    }
}
