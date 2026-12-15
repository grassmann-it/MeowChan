using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.FolderSources;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SourcesFolderSourceUxTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public SourcesFolderSourceUxTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void FolderSourceDialogDisablesControlsAndRejectsReentrantConfirmWhileCheckRuns() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string folder = Path.Combine(temp.Path, "photos");
            Directory.CreateDirectory(folder);

            using ManualResetEventSlim checkStarted = new();
            using ManualResetEventSlim releaseCheck = new();
            int checkCalls = 0;
            int addCalls = 0;
            bool throwOnCheck = false;

            FolderSourceDialog dialog = new(new FolderSourceDialogServices(
                _ =>
                {
                    int call = Interlocked.Increment(ref checkCalls);
                    if (call == 1)
                    {
                        checkStarted.Set();
                        releaseCheck.Wait(TimeSpan.FromSeconds(5));
                        return FolderSourceError.FolderIsDownloads;
                    }
                    if (throwOnCheck) throw new IOException("Secret /private/disk-path failed");
                    return FolderSourceError.None;
                },
                (_, _, _) =>
                {
                    Interlocked.Increment(ref addCalls);
                    throw new InvalidOperationException("Add must not run when Check fails.");
                },
                (_, _) => throw new InvalidOperationException()));

            dialog.Show();
            try
            {
                dialog.FolderBox.Text = folder;
                dialog.NameBox.Text = "Photos";
                Dispatcher.UIThread.RunJobs();

                Task first = dialog.ConfirmAsync();
                await BooruTestSupport.WaitAsync(() => checkStarted.IsSet, "folder source check started");

                Assert.False(dialog.ConfirmButton.IsEnabled);
                Assert.False(dialog.FolderBox.IsEnabled);
                Assert.False(dialog.NameBox.IsEnabled);
                Assert.False(dialog.SubfoldersBox.IsEnabled);

                Task second = dialog.ConfirmAsync();
                Assert.True(second.IsCompleted);
                Assert.Equal(1, Volatile.Read(ref checkCalls));

                releaseCheck.Set();
                await first;
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, Volatile.Read(ref checkCalls));
                Assert.Equal(0, Volatile.Read(ref addCalls));
                Assert.True(dialog.ConfirmButton.IsEnabled);
                Assert.True(dialog.FolderBox.IsEnabled);
                Assert.True(dialog.NameBox.IsEnabled);
                Assert.True(dialog.SubfoldersBox.IsEnabled);
                Assert.Equal(Texts.T("folderSource.error.downloads"), dialog.ErrorText.Text);

                throwOnCheck = true;
                await dialog.ConfirmAsync();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(2, Volatile.Read(ref checkCalls));
                Assert.True(dialog.ConfirmButton.IsEnabled);
                Assert.True(dialog.FolderBox.IsEnabled);
                Assert.Equal(Texts.T("folderSource.error.io"), dialog.ErrorText.Text);
                Assert.DoesNotContain("/private/", dialog.ErrorText.Text ?? string.Empty, StringComparison.Ordinal);
            }
            finally
            {
                releaseCheck.Set();
                dialog.Close();
            }
        });

    [Fact]
    public void SourcesPageKeepsWebsiteAddressAndAddHintTooltipsAcrossShortcutRebinding() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ShortcutBindingsSection previousBindings = ShortcutService.CurrentSection;
            SourcesPage page = new(_ => false, _ => { }, _ => { }, () => { }, () => { });
            Window window = new() { Width = 1100, Height = 760, Content = page };
            window.Show();
            try
            {
                ShortcutService.Publish(new ShortcutBindingsSection());
                ProviderDescriptor provider = new("4chan", "4chan", new Uri("https://boards.4chan.org/"),
                    ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog,
                    ["boards.4chan.org"], null, true);
                DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
                page.CanOpenBooruWatchers = () => false;
                page.Refresh([provider], view, available: true);
                page.SelectSource("4chan");
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Button website = page.FindControl<Button>("SourceWebsiteButton")!;
                Button addToDownloads = page.FindControl<Button>("SourceAddToDownloadsButton")!;
                Button overview = page.FindControl<Button>("SourceShowOverview")!;
                Button openWatch = page.FindControl<Button>("SourceOpenWatchButton")!;
                Button booruWatchers = page.FindControl<Button>("SourceBooruWatchersButton")!;
                Button account = page.FindControl<Button>("SourceAccountButton")!;

                Assert.Contains("https://boards.4chan.org/", ToolTip.GetTip(website)?.ToString() ?? string.Empty, StringComparison.Ordinal);
                Assert.Contains(Texts.T("sources.addInDownloadsHint"), ToolTip.GetTip(addToDownloads)?.ToString() ?? string.Empty, StringComparison.Ordinal);
                Assert.Equal(Texts.T("sources.overview.title"), ToolTip.GetTip(overview));
                Assert.Equal(Texts.T("plugins.list.accountFor", "4chan"), ToolTip.GetTip(account));

                Assert.False(openWatch.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(openWatch));
                Assert.Contains(Texts.T("menu.unavailable.target"), ToolTip.GetTip(openWatch)?.ToString() ?? string.Empty, StringComparison.Ordinal);

                Assert.False(booruWatchers.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(booruWatchers));
                Assert.Contains(Texts.T("menu.unavailable.target"), ToolTip.GetTip(booruWatchers)?.ToString() ?? string.Empty, StringComparison.Ordinal);

                ShortcutGesture websiteGesture = ShortcutGesture.Parse("Primary+Shift+F11");
                ShortcutGesture addGesture = ShortcutGesture.Parse("Primary+Shift+F12");
                ShortcutBindingsSection rebound = new ShortcutBindingsSection()
                    .Set("location.open-source", [websiteGesture])
                    .Set("input.focus-url", [addGesture]);

                foreach (ShortcutPlatform targetPlatform in new[] { ShortcutPlatform.Windows, ShortcutPlatform.Linux, ShortcutPlatform.MacOS })
                {
                    EffectiveShortcutBindings validated = EffectiveShortcutBindings.Build(rebound, targetPlatform);
                    Assert.Empty(validated.Issues);
                    Assert.Equal(targetPlatform == ShortcutPlatform.MacOS ? "⇧⌘F11 (Fn)" : "Ctrl+Shift+F11", validated.Display("location.open-source"));
                    Assert.Equal(targetPlatform == ShortcutPlatform.MacOS ? "⇧⌘F12 (Fn)" : "Ctrl+Shift+F12", validated.Display("input.focus-url"));
                }

                ShortcutService.Publish(rebound);
                Dispatcher.UIThread.RunJobs();

                Assert.Empty(ShortcutService.Current.Issues);
                string expectedWebsiteShortcut = OperatingSystem.IsMacOS() ? "⇧⌘F11 (Fn)" : "Ctrl+Shift+F11";
                string expectedAddShortcut = OperatingSystem.IsMacOS() ? "⇧⌘F12 (Fn)" : "Ctrl+Shift+F12";
                Assert.Equal(expectedWebsiteShortcut, CommandCatalog.ShortcutTooltipDisplay("location.open-source"));
                Assert.Equal(expectedAddShortcut, CommandCatalog.ShortcutTooltipDisplay("input.focus-url"));

                string websiteTip = Assert.IsType<string>(ToolTip.GetTip(website));
                Assert.Equal(
                    Texts.T("sources.website") + " · " + expectedWebsiteShortcut + "\nhttps://boards.4chan.org/",
                    websiteTip);
                Assert.Equal(websiteTip, AutomationProperties.GetHelpText(website));

                string addTip = Assert.IsType<string>(ToolTip.GetTip(addToDownloads));
                Assert.Equal(
                    Texts.T("sources.addInDownloads") + " · " + expectedAddShortcut + "\n" + Texts.T("sources.addInDownloadsHint"),
                    addTip);
                Assert.Equal(addTip, AutomationProperties.GetHelpText(addToDownloads));
            }
            finally
            {
                ShortcutService.Publish(previousBindings);
                page.EndLifetime();
                window.Close();
            }
        });

    [Fact]
    public void SourcesPageShowsLocalizedErrorWhenOpeningWebsiteFails() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            SourcesPage page = new(_ => false, _ => { }, _ => { }, () => { }, () => { })
            {
                OpenExternalAddress = _ => Task.FromException(new InvalidOperationException("raw-secret-browser-failure"))
            };
            Window window = new() { Width = 1100, Height = 760, Content = page };
            window.Show();
            try
            {
                ProviderDescriptor provider = new("4chan", "4chan", new Uri("https://boards.4chan.org/"),
                    ProviderCapabilities.ThreadWatch, ["boards.4chan.org"], null, true);
                DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
                page.Refresh([provider], view, available: true);
                page.SelectSource("4chan");
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Button website = page.FindControl<Button>("SourceWebsiteButton")!;
                WorkspaceBanner banner = page.FindControl<WorkspaceBanner>("SourcesActionErrorBanner")!;
                TextBlock errorText = page.FindControl<TextBlock>("SourcesActionError")!;

                website.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => banner.IsVisible, "localized website error banner visible");
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(Texts.T("sources.openFailed"), errorText.Text);
                Assert.DoesNotContain("raw-secret-browser-failure", errorText.Text ?? string.Empty, StringComparison.Ordinal);
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }
        });

    [Fact]
    public void FolderSourcesPanelUsesUnconstrainedToolbarReportsPauseIoErrorAndExplainsDisabledActions() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            FolderSourceRoot root = new(Guid.NewGuid(), Path.GetFullPath("Photos"), "Photos",
                DateTimeOffset.UnixEpoch, false, null, null);
            FolderSourceError blocked = FolderSourceError.None;

            FolderSourcesPanel panel = new(new FolderSourcePanelServices(
                () => [new FolderSourceView(root, new FolderSourceCounts(root.Id, 0, 0, 0), true)],
                () => new FolderSourceActivity(null, null, new FolderSourceHashStatus(0, 0, false, false), 0, 0),
                () => blocked,
                new FolderSourceDialogServices(_ => FolderSourceError.None, (_, _, _) => Task.FromResult(root), (_, _) => Task.FromResult(root)),
                _ => Task.CompletedTask,
                _ => Task.CompletedTask,
                () => false,
                _ => throw new IOException("Secret /private/config.json locked")));

            Window window = new() { Width = 760, Height = 580, Content = panel };
            window.Show();
            try
            {
                await BooruTestSupport.WaitAsync(() => panel.Rows.Children.Count == 1, "folder source row rendered");
                Dispatcher.UIThread.RunJobs();

                WrapPanel toolbar = Assert.IsType<WrapPanel>(panel.AddButton.Parent);
                Assert.Contains("workspace-toolbar", toolbar.Classes);
                Assert.Equal(HorizontalAlignment.Right, toolbar.HorizontalAlignment);
                Assert.True(double.IsPositiveInfinity(toolbar.MaxWidth));

                Button rescan = Assert.Single(panel.Rows.GetLogicalDescendants().OfType<Button>(),
                    button => button.Name == "FolderSourceRescan_" + FolderSourceIdentity.Format(root.Id));
                Assert.False(rescan.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(rescan));
                Assert.Equal(Texts.T("folderSource.row.scanning"), ToolTip.GetTip(rescan));

                TextBlock error = Assert.Single(panel.GetLogicalDescendants().OfType<TextBlock>(),
                    block => block.Name == "FolderSourcesError");
                panel.PauseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.True(error.IsVisible);
                Assert.Equal(Texts.T("folderSource.error.io"), error.Text);
                Assert.DoesNotContain("Secret", error.Text ?? string.Empty, StringComparison.Ordinal);

                blocked = FolderSourceError.TooManyRoots;
                panel.Refresh();
                await BooruTestSupport.WaitAsync(() => !panel.AddButton.IsEnabled, "add button disabled when blocked");

                Assert.True(ToolTip.GetShowOnDisabled(panel.AddButton));
                Assert.Equal(Texts.T("folderSource.error.tooManyRoots"), ToolTip.GetTip(panel.AddButton));
            }
            finally
            {
                window.Close();
            }
        });
}
