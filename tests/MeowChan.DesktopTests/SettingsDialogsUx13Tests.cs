using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsDialogsUx13Tests : IDisposable
{
    private readonly string _language = Texts.Language;

    public SettingsDialogsUx13Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    private sealed class NoLauncher : IProfileLauncher
    {
        public void Launch(string profileDirectory, string? mediaFolder = null) { }
    }

    [Fact]
    public void DownloadStorageWindowKeepsCloseStableOnRightMovesCopyAndMoveToLeadingAndMakesPathsSelectable() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string destination = Path.Combine(temp.Path, "destination");
            string sourceRoot = Path.Combine(temp.Path, "source-root");
            DownloadStorageActions actions = new(
                (_, _) => Task.FromResult(new DownloadStoragePreview(
                    [],
                    [sourceRoot],
                    3,
                    30,
                    50,
                    1,
                    [],
                    (_, _) => Task.CompletedTask,
                    CanMove: true)),
                _ => Task.FromResult<DownloadStorageStatus?>(null),
                _ => Task.CompletedTask,
                _ => Task.CompletedTask,
                null);
            Window owner = new() { Width = 900, Height = 750 };
            owner.Show();
            using DownloadStorageWindow dialog = new(destination, actions);
            Task shown = dialog.ShowDialog(owner);
            try
            {
                await BooruTestSupport.WaitAsync(() => FindById<RadioButton>(dialog, "DownloadStorageAllManaged").IsEnabled,
                    "initial storage status");
                dialog.UpdateLayout();

                WrapPanel leading = Assert.Single(dialog.GetVisualDescendants().OfType<WrapPanel>(), p => p.Name == DialogFooter.LeadingName);
                WrapPanel actionsPanel = Assert.Single(dialog.GetVisualDescendants().OfType<WrapPanel>(), p => p.Name == DialogFooter.ActionsName);
                Button copy = FindById<Button>(dialog, "DownloadStorageCopy");
                Button move = FindById<Button>(dialog, "DownloadStorageMove");
                Button close = FindById<Button>(dialog, "DownloadStorageClose");
                Button save = FindById<Button>(dialog, "DownloadStorageSave");
                Assert.Equal(new Control[] { copy, move }, leading.Children.ToArray());
                Assert.Equal(new Control[] { close, save }, actionsPanel.Children.ToArray());
                Assert.False(copy.IsVisible);
                Assert.False(move.IsVisible);

                double closeRightBefore = RightEdge(close, dialog);
                FindById<RadioButton>(dialog, "DownloadStorageAllManaged").IsChecked = true;
                Click(FindById<Button>(dialog, "DownloadStoragePreview"));
                await BooruTestSupport.WaitAsync(() => copy.IsVisible && move.IsVisible, "preview transfer actions");
                dialog.UpdateLayout();

                Assert.Equal(closeRightBefore, RightEdge(close, dialog), 1);
                Assert.True(LeftEdge(copy, dialog) < LeftEdge(close, dialog));
                Assert.True(LeftEdge(move, dialog) < LeftEdge(close, dialog));

                SelectableTextBlock target = Assert.Single(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => text.Text == Texts.T("downloadStorage.target", destination));
                SelectableTextBlock status = FindById<SelectableTextBlock>(dialog, "DownloadStorageStatus");
                SelectableTextBlock preview = FindById<SelectableTextBlock>(dialog, "DownloadStoragePreview");
                Assert.True(target.Focusable);
                Assert.True(status.Focusable);
                Assert.True(preview.Focusable);
                Assert.Equal(Texts.T("downloadStorage.noOperation"), status.Text);
                Assert.Contains(sourceRoot, preview.Text);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                await shown;
                owner.Close();
            }
        });

    [Fact]
    public void ThemeColorsDialogMovesResetAllToLeadingAndShowsDisabledApplyBlockTooltip() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
            ThemeColorsDialog dialog = new(model, ThemeTokenTheme.Light, _ => Task.CompletedTask);
            dialog.Show();
            try
            {
                dialog.UpdateLayout();
                WrapPanel leading = Assert.Single(dialog.GetVisualDescendants().OfType<WrapPanel>(), p => p.Name == DialogFooter.LeadingName);
                WrapPanel actionsPanel = Assert.Single(dialog.GetVisualDescendants().OfType<WrapPanel>(), p => p.Name == DialogFooter.ActionsName);
                Assert.Equal(new Control[] { dialog.ResetAllButton }, leading.Children.ToArray());
                Assert.Equal(new Control[] { dialog.CancelButton, dialog.ApplyButton }, actionsPanel.Children.ToArray());
                Assert.True(LeftEdge(dialog.ResetAllButton, dialog) < LeftEdge(dialog.CancelButton, dialog));
                Assert.True(LeftEdge(dialog.CancelButton, dialog) < LeftEdge(dialog.ApplyButton, dialog));

                Assert.False(dialog.ApplyButton.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(dialog.ApplyButton));
                Assert.Null(ToolTip.GetTip(dialog.ApplyButton));

                Color panel = model.Preview(ThemeTokenTheme.Light).Palette.Colors["Workspace.Panel"];
                model.SetRole(ThemeTokenTheme.Light, ThemeUserColors.Text, panel);
                Assert.False(dialog.ApplyButton.IsEnabled);
                string englishBlock = Assert.IsType<string>(ThemeColorsText.BlockText(model.Block));
                Assert.Equal(englishBlock, ToolTip.GetTip(dialog.ApplyButton));
                Assert.True(ToolTip.GetShowOnDisabled(dialog.ApplyButton));

                Texts.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                string germanBlock = Assert.IsType<string>(ThemeColorsText.BlockText(model.Block));
                Assert.NotEqual(englishBlock, germanBlock);
                Assert.Equal(germanBlock, ToolTip.GetTip(dialog.ApplyButton));

                Texts.SetLanguage("en");
                Dispatcher.UIThread.RunJobs();
                model.ResetRole(ThemeTokenTheme.Light, ThemeUserColors.Text);
                model.ApplyPreset(ThemeAccentPresets.Find("green")!);
                Assert.True(dialog.ApplyButton.IsEnabled);
                Assert.Null(ToolTip.GetTip(dialog.ApplyButton));
            }
            finally { dialog.CloseWithOwner(); }

            ThemeColorsDialog named = new(
                new ThemeConfiguratorModel(ThemeColorOverrides.Empty, ThemePaletteTests.Base),
                ThemeTokenTheme.Dark,
                (_, _) => Task.CompletedTask,
                new ThemeColorsDialog.NamedTheme(
                    "settings.userThemes.createTitle",
                    string.Empty,
                    name => string.IsNullOrWhiteSpace(name) ? "settings.userThemes.invalidName" : null),
                null,
                null);
            named.Show();
            try
            {
                Assert.False(named.ApplyButton.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(named.ApplyButton));
                Assert.Equal(Texts.T("settings.userThemes.invalidName"), ToolTip.GetTip(named.ApplyButton));

                named.ThemeNameInput.Text = "Night";
                Dispatcher.UIThread.RunJobs();
                Assert.True(named.ApplyButton.IsEnabled);
                Assert.Null(ToolTip.GetTip(named.ApplyButton));
            }
            finally { named.CloseWithOwner(); }
        });

    [Fact]
    public void ImportedThemeDialogShowsTheFourCategoryReportAndExplainsASeparateReaderPalette() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            var report = new ThemeImportReport(ThemeImportOrigin.Kde,
            [
                new ThemeImportEntry(ThemeImportOutcome.Direct, "Workspace.Background", "Colors:View/BackgroundNormal"),
                new ThemeImportEntry(ThemeImportOutcome.Derived, "Workspace.OnAccent", null),
                new ThemeImportEntry(ThemeImportOutcome.AdjustedForContrast, "Workspace.Muted", "Colors:View/ForegroundInactive", "#112233", "#AABBCC"),
                new ThemeImportEntry(ThemeImportOutcome.Omitted, null, "WM"),
            ]);
            ThemeColorsDialog dialog = new(
                new ThemeConfiguratorModel(ThemeColorOverrides.Empty, ThemePaletteTests.Base),
                ThemeTokenTheme.Dark,
                (_, _) => Task.CompletedTask,
                new ThemeColorsDialog.NamedTheme("settings.userThemes.importTitle", "Fixture", null,
                    ThemeImportOrigin.Kde, AdjustedForContrast: true, ImportReport: report, ReaderPaletteName: "Yotsuba"),
                null,
                null);
            dialog.Show();
            try
            {
                Assert.True(dialog.ImportReportExpander.IsVisible);
                Assert.False(dialog.ImportReportExpander.IsExpanded);
                Assert.Equal(ThemeColorsText.ImportReportSummary(report), dialog.ImportReportSummaryText.Text);
                string details = Assert.IsType<string>(dialog.ImportReportDetailsText.Text);
                Assert.Contains("#112233 → #AABBCC", details);
                Assert.Contains("WM", details);
                Assert.Contains(Texts.T(ThemeColorsText.ImportOriginNoticeKey(ThemeImportOrigin.Kde)!), dialog.IntroText.Text!);
                Assert.True(dialog.ReaderNoticeText.IsVisible);
                Assert.Contains("Yotsuba", dialog.ReaderNoticeText.Text!);
            }
            finally { dialog.CloseWithOwner(); }

            ThemeColorsDialog native = new(
                new ThemeConfiguratorModel(ThemeColorOverrides.Empty, ThemePaletteTests.Base),
                ThemeTokenTheme.Dark, _ => Task.CompletedTask);
            native.Show();
            try
            {
                Assert.False(native.ImportReportExpander.IsVisible);
                Assert.False(native.ReaderNoticeText.IsVisible);
            }
            finally { native.CloseWithOwner(); }
        });

    [Fact]
    public void ImportReportAndReaderNoticeTextsAreLocalizedAndOnlyShownForASeparateReaderPreset()
    {
        Assert.Null(ThemeColorsText.ReaderSeparateNotice(null));
        Assert.Null(ThemeColorsText.ReaderSeparateNotice(ReaderPalette.AppTheme));
        Assert.Null(ThemeColorsText.ImportOriginNoticeKey(null));
        foreach (ThemeImportOrigin origin in Enum.GetValues<ThemeImportOrigin>())
            Assert.NotNull(ThemeColorsText.ImportOriginNoticeKey(origin));

        var report = new ThemeImportReport(ThemeImportOrigin.Kde, [new ThemeImportEntry(ThemeImportOutcome.Direct, "Workspace.Text", "Colors:View/ForegroundNormal")]);
        Texts.SetLanguage("en");
        string english = ThemeColorsText.ImportReportSummary(report);
        string englishReader = Assert.IsType<string>(ThemeColorsText.ReaderSeparateNotice("Yotsuba"));
        Texts.SetLanguage("de");
        Assert.NotEqual(english, ThemeColorsText.ImportReportSummary(report));
        Assert.NotEqual(englishReader, ThemeColorsText.ReaderSeparateNotice("Yotsuba"));
        Assert.Contains("Importbericht", ThemeColorsText.ImportReportSummary(report));
    }

    [Fact]
    public void SwitchProfileDialogMovesNewProfileToLeadingShowsDisabledOpenTooltipsAndMakesPathsSelectable() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string current = ProfileLease.NormalizeDirectory(Path.Combine(temp.Path, "current"));
            string ready = ProfileLease.NormalizeDirectory(Path.Combine(temp.Path, "ready"));
            string inUse = ProfileLease.NormalizeDirectory(Path.Combine(temp.Path, "in-use"));
            string missing = ProfileLease.NormalizeDirectory(Path.Combine(temp.Path, "missing"));
            Directory.CreateDirectory(current);
            using (ProfileLease.Acquire(ready)) { }
            using ProfileLease held = ProfileLease.Acquire(inUse);

            ProfileRegistry registry = new(Path.Combine(temp.Path, "config", ProfileRegistry.FileName));
            registry.Register(ready, "Ready", Guid.NewGuid(), null, ProfileRegistry.DefaultLimit);
            registry.Register(inUse, "In Use", Guid.NewGuid(), null, ProfileRegistry.DefaultLimit);
            registry.Register(missing, "Missing", Guid.NewGuid(), null, ProfileRegistry.DefaultLimit);

            ProfileSwitchService service = new(registry, new NoLauncher(), current, Path.Combine(temp.Path, "downloads"),
                () => ProfileRegistry.DefaultLimit);
            using SwitchProfileDialog dialog = new(service);
            dialog.Show();
            try
            {
                await BooruTestSupport.WaitAsync(() => dialog.LoadTask.IsCompleted, "profile probe completion");
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                WrapPanel leading = Assert.Single(dialog.GetVisualDescendants().OfType<WrapPanel>(), p => p.Name == DialogFooter.LeadingName);
                WrapPanel actionsPanel = Assert.Single(dialog.GetVisualDescendants().OfType<WrapPanel>(), p => p.Name == DialogFooter.ActionsName);
                Button newProfile = Assert.Single(leading.Children.OfType<Button>(), b => b.Name == "SwitchProfileNew");
                Button close = Assert.Single(actionsPanel.Children.OfType<Button>(), b => b.Name == "SwitchProfileClose");
                Assert.Single(leading.Children);
                Assert.Single(actionsPanel.Children);
                Assert.True(LeftEdge(newProfile, dialog) < LeftEdge(close, dialog));

                SelectableTextBlock[] paths = dialog.Rows.GetLogicalDescendants().OfType<SelectableTextBlock>().ToArray();
                foreach (string expected in new[] { current, ready, inUse, missing })
                {
                    SelectableTextBlock block = Assert.Single(paths, item => item.Text == expected);
                    Assert.True(block.Focusable);
                    Assert.Contains("workspace-meta", block.Classes);
                }

                Button openReady = OpenButton(dialog, ready);
                Assert.True(openReady.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(openReady));
                Assert.Null(ToolTip.GetTip(openReady));

                Button openInUse = OpenButton(dialog, inUse);
                string englishInUse = Texts.T("profile.state.inUse");
                Assert.False(openInUse.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(openInUse));
                Assert.Equal(englishInUse, ToolTip.GetTip(openInUse));
                Assert.Equal(englishInUse, AutomationProperties.GetHelpText(openInUse));

                Button openMissing = OpenButton(dialog, missing);
                string englishMissing = Texts.T("profile.state.missing");
                Assert.False(openMissing.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(openMissing));
                Assert.Equal(englishMissing, ToolTip.GetTip(openMissing));
                Assert.Equal(englishMissing, AutomationProperties.GetHelpText(openMissing));

                Texts.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                Assert.NotEqual(englishInUse, Texts.T("profile.state.inUse"));
                Assert.NotEqual(englishMissing, Texts.T("profile.state.missing"));
                Assert.Equal(Texts.T("profile.state.inUse"), ToolTip.GetTip(OpenButton(dialog, inUse)));
                Assert.Equal(Texts.T("profile.state.missing"), ToolTip.GetTip(OpenButton(dialog, missing)));
            }
            finally { dialog.Close(); }
        });

    [Fact]
    public void NewProfileDialogMirrorsFullPathTooltipsOnFolderDownloadsAndMediaBoxes() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string folder = Path.Combine(temp.Path, "very-long-profile-folder-name");
            string downloads = Path.Combine(temp.Path, "very-long-downloads-folder-name");
            string media = Path.Combine(temp.Path, "very-long-media-folder-name");
            ProfileSwitchService service = new(null, new NoLauncher(), Path.Combine(temp.Path, "current"),
                Path.Combine(temp.Path, "current-downloads"), () => Config.ProfileRegistryLimitDefault);
            using NewProfileDialog dialog = new(service, "en");
            dialog.Show();
            try
            {
                dialog.FolderBox.Text = folder;
                dialog.NameBox.Text = "Cats";
                string suggestedDownloads = Path.Combine(temp.Path, "MeowChan-Cats");
                await BooruTestSupport.WaitAsync(() => dialog.DownloadsBox.Text == suggestedDownloads,
                    "suggested download folder tooltip update");
                Assert.Equal(suggestedDownloads, ToolTip.GetTip(dialog.DownloadsBox));

                dialog.DownloadsBox.Text = downloads;
                dialog.MediaOption.IsChecked = true;
                dialog.MediaBox.Text = media;

                Assert.True(ToolTip.GetShowOnDisabled(dialog.FolderBox));
                Assert.True(ToolTip.GetShowOnDisabled(dialog.DownloadsBox));
                Assert.True(ToolTip.GetShowOnDisabled(dialog.MediaBox));
                Assert.Equal(folder, ToolTip.GetTip(dialog.FolderBox));
                Assert.Equal(downloads, ToolTip.GetTip(dialog.DownloadsBox));
                Assert.Equal(media, ToolTip.GetTip(dialog.MediaBox));

                dialog.MediaBox.Text = "   ";
                Assert.Null(ToolTip.GetTip(dialog.MediaBox));
            }
            finally { dialog.Close(); }
        });

    private static Button OpenButton(SwitchProfileDialog dialog, string folder) =>
        Assert.Single(dialog.Rows.GetLogicalDescendants().OfType<Button>(), button => Equals(button.Tag, folder));

    private static T FindById<T>(Control parent, string id) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static double LeftEdge(Control control, Window window) =>
        control.TranslatePoint(default, window)!.Value.X;

    private static double RightEdge(Control control, Window window) =>
        control.TranslatePoint(default, window)!.Value.X + control.Bounds.Width;
}
