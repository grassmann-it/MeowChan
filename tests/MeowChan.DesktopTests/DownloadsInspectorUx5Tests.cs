using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Shared;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsInspectorUx5Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void InspectorWithoutSelectionShowsTheSharedEmptyState() => Run(fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        fixture.Select();
        if (!fixture.Find<Border>("WorkspaceInspector").IsVisible)
            fixture.CallWindow("ToggleWorkspaceDetails");
        fixture.Layout();

        WorkspaceEmptyState empty = fixture.Find<WorkspaceEmptyState>("InspectorEmptyState");
        Assert.True(empty.IsEffectivelyVisible);
        Assert.DoesNotContain(WorkspaceEmptyState.NarrowClass, empty.Classes);
        Border icon = Assert.Single(empty.Children.OfType<Border>(), element => element.Classes.Contains("workspace-empty-icon"));
        Assert.Equal(48d, icon.Width);
        Assert.Equal(48d, icon.Height);
        Assert.Equal(Texts.T("emptyState.details.title"), empty.Title);
        Assert.Equal(Texts.T("detail.empty"), empty.Sentence!.Text);
        AssertCentered(empty, fixture.Find<Grid>("InspectorLayout"));

        fixture.Select(1);
        Assert.False(empty.IsVisible);

        fixture.ShowThreads([]);
        WorkspaceEmptyState list = fixture.Find<WorkspaceEmptyState>("ThreadsEmptyPanel");
        Assert.True(list.IsEffectivelyVisible);
        Assert.False(fixture.Find<Border>("WorkspaceInspector").IsEffectivelyVisible);
        AssertCentered(list, fixture.Find<Panel>("DownloadsThreadsEmptyLayer"));
        return Task.CompletedTask;

        static void AssertCentered(Control content, Control host)
        {
            Point center = content.TranslatePoint(new Rect(content.Bounds.Size).Center, host)!.Value;
            Assert.InRange(Math.Abs(center.X - host.Bounds.Width / 2), 0, 1);
            Assert.InRange(Math.Abs(center.Y - host.Bounds.Height / 2), 0, 1);
        }
    });

    [Fact]
    public void InspectorExplainsDisabledActionsAndUsesPlatformEscapeKey() => Run(fixture =>
    {
        DesktopThreadEntry uncaptured = Thread(1, directory: "");
        uncaptured = uncaptured with
        {
            Snapshot = uncaptured.Snapshot with { Content = new ThreadContentStatus(true, null, null, null, 0) }
        };
        fixture.ShowThreads([uncaptured]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorInfoTab");
        fixture.Layout();

        Button close = fixture.Find<Button>("InspectorCloseButton");
        ToggleButton details = fixture.Find<ToggleButton>("DetailsToggleButton");
        MenuFlyout menu = fixture.OpenInspectorMenu();
        Button openFolder = fixture.Find<Button>("InspectorFolderAction");
        Assert.True(openFolder.IsEffectivelyVisible);
        Button copyFolder = fixture.Find<Button>("InspectorCopyDirectoryButton");
        Button gallery = fixture.Find<Button>("InspectorInfoGallery");
        Button check = fixture.Find<Button>("InspectorCheckButton");

        string expectedEsc = ShortcutGesture.Parse("Escape").Display(EffectiveShortcutBindings.CurrentPlatform);
        string expectedHideTip = Texts.T("action.hideDetails") + " · " + expectedEsc;
        Assert.Equal(Texts.T("detail.dock.close") + " · " + expectedEsc, ToolTip.GetTip(close));
        Assert.Equal(expectedHideTip, ToolTip.GetTip(details));

        AssertDisabledExplained(openFolder, CommandBindings.Tooltip("location.open-folder", Texts.T("detail.noDirectory")));
        AssertDisabledExplained(copyFolder, Texts.T("detail.copyDirectory") + " · " + Texts.T("detail.noDirectory"));
        Assert.Equal(Texts.T("detail.copyDirectory"), AutomationProperties.GetName(copyFolder));
        AssertDisabledExplained(gallery, CommandBindings.Tooltip("gallery.open", Texts.T("menu.unavailable.nothingCaptured"), Texts.T("detail.infoOpenGallery")));
        AssertDisabledExplained(check, CommandBindings.Tooltip("watch.check", Texts.T("menu.unavailable.nothingToCheck"),
            visibleLabel: Texts.T("check.action")));

        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage("de");
            fixture.CallWindow("LocalizeInspectorActions");
            fixture.Layout();

            AssertDisabledExplained(openFolder, CommandBindings.Tooltip("location.open-folder", Texts.T("detail.noDirectory")));
            AssertDisabledExplained(copyFolder, Texts.T("detail.copyDirectory") + " · " + Texts.T("detail.noDirectory"));
            AssertDisabledExplained(gallery, CommandBindings.Tooltip("gallery.open", Texts.T("menu.unavailable.nothingCaptured"), Texts.T("detail.infoOpenGallery")));
            AssertDisabledExplained(check, CommandBindings.Tooltip("watch.check", Texts.T("menu.unavailable.nothingToCheck"),
                visibleLabel: Texts.T("check.action")));
        }
        finally { Texts.SetLanguage(previous); }
        fixture.CallWindow("LocalizeInspectorActions");
        menu.Hide();

        using TempDirectory folder = new();
        fixture.ShowThreads([Thread(1, directory: folder.Path)], 1);
        fixture.Select(1);
        menu = fixture.OpenInspectorMenu();

        Assert.True(openFolder.IsEnabled);
        Assert.Equal(CommandBindings.Tooltip("location.open-folder"), ToolTip.GetTip(openFolder));
        Assert.True(copyFolder.IsEnabled);
        Assert.Equal(Texts.T("detail.copyDirectory"), ToolTip.GetTip(copyFolder));
        Assert.True(gallery.IsEnabled);
        Assert.Equal(CommandBindings.Tooltip("gallery.open", visibleLabel: Texts.T("detail.infoOpenGallery")), ToolTip.GetTip(gallery));
        Assert.True(check.IsEnabled);
        Assert.Equal(CommandBindings.Tooltip("watch.check", visibleLabel: Texts.T("check.action")), ToolTip.GetTip(check));
        menu.Hide();
        return Task.CompletedTask;
    });

    [Fact]
    public void PrimaryActionsKeepTheirIconsAndOverflowOnlyInPriorityOrder() => Run(fixture =>
    {
        fixture.ShowThreads([Thread(1)], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        ActionLabelRow row = fixture.Find<ActionLabelRow>("InspectorActionRow");
        Button[] actions =
        [
            fixture.Find<Button>("InspectorReadPosts"),
            fixture.Find<Button>("InspectorCheckButton"), fixture.Find<Button>("InspectorFolderAction"),
            fixture.Find<Button>("InspectorBrowserAction")
        ];
        string[] overflowEntries =
        [
            "InspectorReadMenu", "InspectorCheckMenu", "InspectorOpenFolderButton", "InspectorOpenBrowserButton"
        ];
        Assert.All(actions, action => Assert.True(action.IsEffectivelyVisible));
        Assert.DoesNotContain(row.Children, action => CommandBindings.ActionId(action) == "session.pause");
        Button pause = fixture.Find<Button>("PauseButton");
        Assert.True(pause.IsEffectivelyVisible && pause.IsEnabled);
        Assert.Equal("Pause all downloads and checks", AutomationProperties.GetName(pause));
        AssertOverflowMatchesRow();
        row.Width = 132;
        fixture.Layout();
        Assert.True(actions[0].IsEffectivelyVisible && actions[1].IsEffectivelyVisible);
        Assert.False(actions[^1].IsEffectivelyVisible);
        Assert.Equal(actions.OrderByDescending(action => action.IsEffectivelyVisible), actions);
        AssertOverflowMatchesRow();

        row.ClearValue(ActionLabelRow.WidthProperty);
        fixture.Layout();
        Assert.All(actions, action => Assert.True(action.IsEffectivelyVisible));
        AssertOverflowMatchesRow();
        return Task.CompletedTask;

        void AssertOverflowMatchesRow()
        {
            MenuFlyout menu = fixture.OpenInspectorMenu();
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => CommandBindings.ActionId(item) == "session.pause");
            for (int i = 0; i < actions.Length; i++)
            {
                MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == overflowEntries[i]);
                Assert.Equal(!actions[i].IsEffectivelyVisible, item.IsVisible);
            }
            Assert.True(menu.Items.OfType<MenuItem>().Count(item => item.IsVisible) > 1);
            menu.Hide();
        }
    });

    [Fact]
    public void PausedSessionExplainsDisabledInspectorCheckButton() => Run(fixture =>
    {
        fixture.ShowThreads([Thread(1)], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Button check = fixture.Find<Button>("InspectorCheckButton");
        Assert.True(check.IsEnabled);

        DesktopSessionHost host = fixture.Window.SessionHost;
        FieldInfo published = typeof(DesktopSessionHost).GetField("_published", BindingFlags.Instance | BindingFlags.NonPublic)!;
        DesktopSessionProjection current = host.Projection;
        published.SetValue(host, current with { Version = current.Version + 1, IsPaused = true });
        fixture.CallWindow("RefreshSession");
        fixture.Layout();

        AssertDisabledExplained(check, CommandBindings.Tooltip("watch.check", Texts.T("check.paused"),
            visibleLabel: Texts.T("check.action")));
        return Task.CompletedTask;
    });

    [Fact]
    public void WatcherFindingsEnterAndDoubleClickOpenLocalInMediaAndRemoteInBooru() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
                ShowBooruTools = true, AutomaticUpdateChecks = false
            }.SaveConfig(profile.Path);
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            {
                lease.Admission.CompleteStartup();
                using ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter();
                new BooruContentProfileStore(lease).SaveAdmitted(new(BooruPostClaimRating.General, string.Empty, []), 0, writer);
            }

            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
            BooruUiHarness harness = new();
            harness.Watchers.OnOpenFinding = (watcherId, _) => watcherId == "w";
            FakeBooruSearchPort search = new()
            {
                OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(BooruUiFixtures.Post(id, preview: false)))
            };
            BooruContentSettings settings = new(BooruPostClaimRating.General, string.Empty, []);
            BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
            harness.Watchers.Seed(BooruUiFixtures.Watcher("w", "sky", clock: harness.Clock) with
            {
                FindingsFilter = content.Snapshot.Filter,
                LastCheckReport = new(Now, DanbooruWatcherCheckKind.Completed,
                    [new("41", BooruWatcherCheckRowState.Saved), new("42", BooruWatcherCheckRowState.Saved)])
            });
            session.BooruServices = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };

            await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            BooruPostKey localKey = BooruPostKey.FromLegacy("danbooru", "41");
            BooruPostKey remoteKey = BooruPostKey.FromLegacy("danbooru", "42");
            string localDirectory = Path.Combine(profile.Path, "watcher-fixture", "41");
            Directory.CreateDirectory(localDirectory);
            byte[] png = BooruUiFixtures.Png(10);
            string localPath = Path.Combine(localDirectory, "41.png");
            File.WriteAllBytes(localPath, png);
            File.WriteAllText(Path.Combine(localDirectory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
            {
                Version = 1,
                Entries = new Dictionary<string, object>
                {
                    ["41.png"] = new
                    {
                        MediaIdentifier = BooruMediaKey.Original(localKey).StorageId,
                        Variant = "original",
                        SourceUrl = "https://cdn.donmai.us/original/41.png",
                        FileName = "41.png",
                        OriginalFileName = "41.png",
                        Length = png.Length,
                        Sha256 = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant(),
                        Md5 = Convert.ToBase64String(MD5.HashData(png))
                    }
                }
            }));
            string assetId = (await MediaAssetReader.OpenAsync(localDirectory)).GetPage().Single().AssetId;

            BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
            BooruPostClaim general = new("danbooru", "41", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.General, RawRating: "g");
            catalog.RecordObservation(general, Now, BooruFindingKind.Watcher, "w", "sky");
            catalog.LinkLocalAsset("danbooru", "41", assetId, localPath);
            catalog.RecordObservation(general with { PostId = "42" }, Now.AddMinutes(1), BooruFindingKind.Watcher, "w", "sky");

            window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
            ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
            ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
            await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1, "the seeded watcher");
            watchers.SelectedIndex = 0;
            TabControl tabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
            TabItem info = window.FindControl<TabItem>("InspectorInfoTab")!;
            TabItem results = window.FindControl<TabItem>("InspectorMediaTab")!;
            Assert.Equal(new[] { info, results }, tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible));
            Assert.Same(info, tabs.SelectedItem);
            Assert.True(window.FindControl<Control>("DownloadsWatcherInfoBody")!.IsEffectivelyVisible);
            Assert.False(findings.IsEffectivelyVisible);

            var infoPane = window.FindControl<Control>("DownloadsWatcherInfoBody")!;
            var decodeGate = new ThumbnailDecodeGate(1);
            var heldDecode = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var occupied = decodeGate.RunAsync(ThumbnailDecodePriority.Image, () => heldDecode.Task, CancellationToken.None);
            Assert.Equal(0, decodeGate.Free);
            Assert.IsType<InspectorMediaGrid>(findings).UseDecodeGate(decodeGate);
            var report = infoPane.GetVisualDescendants().OfType<BooruWatcherCheckReportExpander>().Single();
            await BooruTestSupport.WaitAsync(() => report.IsEffectivelyVisible
                && infoPane.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Name == "DownloadsWatcherMetric0" && label.Text == Texts.T("downloads.watcher.findingsCount", 2)),
                "the Info metrics and last check report");
            Assert.False(report.IsExpanded);
            report.IsExpanded = true;
            var groups = Assert.IsType<StackPanel>(report.Content);
            Assert.Single(groups.Children.OfType<MinLineWrapPanel>());
            Assert.Equal(2, Assert.Single(groups.Children.OfType<MinLineWrapPanel>()).Children.OfType<Button>().Count());
            var showCheck = infoPane.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "DownloadsWatcherShowCheckFindings");
            Assert.True(showCheck.Focus());
            ContextGestures.KeyStroke(showCheck, Key.Enter, PhysicalKey.Enter);
            Assert.Same(results, tabs.SelectedItem);
            Assert.True(results.IsFocused);
            Button reportFilter = window.FindControl<Button>("DownloadsWatcherReportFilter")!;
            Assert.True(reportFilter.IsVisible);
            reportFilter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(reportFilter.IsVisible);
            tabs.SelectedItem = info;
            Panel metrics = window.FindControl<Panel>("DownloadsWatcherInfoMetrics")!;
            Assert.Equal(3, metrics.Children.Count);
            Button local = Assert.IsType<Button>(metrics.Children[1]);
            Assert.True(local.Focus());
            ContextGestures.KeyStroke(local, Key.Space, PhysicalKey.Space);
            Assert.Same(results, tabs.SelectedItem);
            Assert.True(results.IsFocused);
            Assert.Equal(localKey, Assert.IsType<InspectorKeyedMediaItem>(Assert.Single(findings.Items)).Key);
            window.FindControl<ComboBox>("DownloadsWatcherStateFilter")!.SelectedIndex = 0;

            tabs.SelectedItem = results;
            await BooruTestSupport.WaitAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 2,
                "both local and remote findings in the inspector");
            Assert.Equal(Texts.T("downloads.watcher.findingsCount", 2), AutomationProperties.GetName(results));
            var state = window.FindControl<ComboBox>("DownloadsWatcherStateFilter")!;
            state.SelectedIndex = 1;
            Assert.Equal(localKey, Assert.IsType<InspectorKeyedMediaItem>(Assert.Single(findings.Items)).Key);
            state.SelectedIndex = 0;
            Assert.Equal("42", Assert.IsType<InspectorKeyedMediaItem>(findings.Items[0]).Key.PostId);
            Assert.Equal(DownloadsWatcherFindingState.Found, Assert.IsType<InspectorKeyedMediaItem>(findings.Items[0]).Finding.State);
            Assert.Equal("41", Assert.IsType<InspectorKeyedMediaItem>(findings.Items[1]).Key.PostId);
            Assert.Equal(DownloadsWatcherFindingState.Local, Assert.IsType<InspectorKeyedMediaItem>(findings.Items[1]).Finding.State);

            try
            {
                await BooruTestSupport.WaitAsync(() => findings.Items.Cast<InspectorKeyedMediaItem>()
                    .Single(item => item.Key == localKey).Presentation.Preview is not null,
                    "the resolved original waiting for its decode slot");
                ListBoxItem blockedTile = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(1));
                tabs.SelectedItem = info;
                Assert.False(findings.IsEffectivelyVisible);
                heldDecode.TrySetResult(true);
                await occupied;
                Assert.DoesNotContain(blockedTile.GetVisualDescendants().OfType<Image>(), image => image.Source is not null);
            }
            finally { heldDecode.TrySetResult(true); }
            tabs.SelectedItem = results;
            await BooruTestSupport.WaitAsync(() => findings.ContainerFromIndex(1) is { } tile
                && tile.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null),
                "the thumbnail is decoded only for the visible Watcher tab");

            window.UpdateLayout();
            ListBoxItem localRow = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(1));
            localRow.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await BooruTestSupport.WaitAsync(GalleryAtOriginal, "Enter opened the saved finding in the gallery");
            Assert.Equal(0, search.Requests);

            CloseWatcherGallery();
            await BooruTestSupport.WaitAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 2,
                "returning to watcher findings before opening a remote post");
            window.UpdateLayout();
            ListBoxItem remoteRow = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(0));
            remoteRow.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await BooruTestSupport.WaitAsync(() => window.BooruPageForTests is { IsEffectivelyVisible: true } booru
                && booru.Model.Search.View.ExecutedPostIdentity == remoteKey
                && booru.View.ResultView == BooruResultView.Gallery && booru.View.Gallery.CurrentPostId == remoteKey.PostId,
                "Enter opened the exact remote finding in Booru’s gallery");
            Assert.Equal(["42"], search.PostReads);

            WorkspaceNavigationTab downloads = window.FindControl<WorkspaceNavigationTab>("DownloadsNavigationButton")!;
            Control downloadsHost = window.FindControl<Control>("WorkspaceBody")!;
            Control mediaHost = window.FindControl<Control>("MediaPageHost")!;
            Control booruHost = window.FindControl<Control>("BooruPageHost")!;
            downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => downloads.IsSelected && downloadsHost.IsEffectivelyVisible
                && findings.IsEffectivelyVisible && findings.IsEffectivelyEnabled && findings.ItemCount == 2,
                "returning to watcher findings before double-clicking a local finding");
            Assert.False(mediaHost.IsEffectivelyVisible);
            Assert.False(booruHost.IsEffectivelyVisible);
            window.UpdateLayout();
            ListBoxItem localRowAgain = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(1));
            Assert.True(localRowAgain.IsEffectivelyVisible && localRowAgain.IsEffectivelyEnabled);
            ContextGestures.DoubleClick(localRowAgain);
            await BooruTestSupport.WaitAsync(GalleryAtOriginal, "double-click opened the saved finding in the gallery");
            Assert.Equal(["42"], search.PostReads);

            bool GalleryAtOriginal() => window.FindControl<ContentControl>("GalleryHost") is { IsEffectivelyVisible: true, Content: GalleryViewer gallery }
                && gallery.CurrentEntry?.Key.Thread == BooruMediaIdentity.Thread(localKey);

            void CloseWatcherGallery()
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void InspectorRefreshUpdatesReadAndGalleryInSinglePassWithoutToggle() => Run(fixture =>
    {
        DesktopThreadEntry uncaptured = Thread(1, directory: "");
        uncaptured = uncaptured with
        {
            Snapshot = uncaptured.Snapshot with { Content = new ThreadContentStatus(true, null, null, null, 0) }
        };
        fixture.ShowThreads([uncaptured]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        fixture.SelectInspectorTab("InspectorPostTab");
        Button read = fixture.Find<Button>("InspectorReadPosts");
        MenuFlyout menu = fixture.OpenInspectorMenu();
        MenuItem gallery = MenuAction(menu, "InspectorGallery", "gallery.open");
        string nothingCapturedRead = CommandBindings.Tooltip("thread.read", Texts.T("menu.unavailable.nothingCaptured"));
        string nothingCapturedGallery = CommandBindings.Tooltip("gallery.open", Texts.T("menu.unavailable.nothingCaptured"));
        AssertDisabledExplained(read, nothingCapturedRead);
        AssertDisabledExplained(gallery, nothingCapturedGallery);

        List<bool> galleryEnabledChanges = [];
        List<object?> readTipChanges = [];
        gallery.PropertyChanged += (_, e) =>
        {
            if (e.Property == MenuItem.IsEnabledProperty) galleryEnabledChanges.Add(gallery.IsEnabled);
        };
        read.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToolTip.TipProperty) readTipChanges.Add(ToolTip.GetTip(read));
        };

        // Re-running the inspector refresh for the same uncaptured thread must never flip Gallery enabled -> disabled.
        fixture.CallWindow("RefreshWorkspaceInspector");
        Assert.Empty(galleryEnabledChanges);
        Assert.Empty(readTipChanges);
        AssertDisabledExplained(read, nothingCapturedRead);
        AssertDisabledExplained(gallery, nothingCapturedGallery);

        // While a selection command is running, refreshing again must keep the busy tooltip on Read without toggling back to the plain tip.
        FieldInfo selectionRunning = typeof(MainWindow).GetField("_selectionCommandRunning", BindingFlags.Instance | BindingFlags.NonPublic)!;
        selectionRunning.SetValue(fixture.Window, true);
        try
        {
            fixture.CallWindow("RefreshWorkspaceInspector");
            string busyRead = CommandBindings.Tooltip("thread.read", Texts.T("menu.unavailable.busy"));
            string busyGallery = CommandBindings.Tooltip("gallery.open", Texts.T("menu.unavailable.busy"));
            AssertDisabledExplained(read, busyRead);
            AssertDisabledExplained(gallery, busyGallery);

            galleryEnabledChanges.Clear();
            readTipChanges.Clear();
            fixture.CallWindow("RefreshWorkspaceInspector");
            Assert.Empty(galleryEnabledChanges);
            Assert.Empty(readTipChanges);
            AssertDisabledExplained(read, busyRead);
            AssertDisabledExplained(gallery, busyGallery);
        }
        finally { selectionRunning.SetValue(fixture.Window, false); menu.Hide(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void InspectorLocalActionsResolveSelectionAndReasonOncePerRefresh()
    {
        SyntaxNode presentation = CSharpSource.Parse(File.ReadAllText(Root("Desktop/Shell/MainWindow.Presentation.cs")));
        SyntaxNode readerActions = CSharpSource.Parse(File.ReadAllText(Root("Desktop/Shell/MainWindow.ReaderActions.cs")));
        SyntaxNode inspectorActions = CSharpSource.Parse(File.ReadAllText(Root("Desktop/Shell/MainWindow.InspectorActions.cs")));

        MethodDeclarationSyntax refresh = presentation.Method("RefreshWorkspaceInspector");
        Assert.Single(refresh.Calls("RefreshInspectorLocalActions"));
        Assert.Empty(refresh.Calls("RefreshInspectorGalleryAction"));

        MethodDeclarationSyntax localActions = readerActions.Method("RefreshInspectorLocalActions");
        Assert.Single(localActions.Calls("InspectorLocalActionReason"));
        Assert.Empty(localActions.Calls("SelectedThreads"));
        Assert.Empty(localActions.Calls("GetWorkspaceSelection"));
        Assert.Empty(localActions.Calls("SingleSelectedThread"));
        Assert.Empty(localActions.Calls("Contains"));
        Assert.Single(localActions.Calls("ApplyInspectorLocalActionTip"),
            call => call.ArgumentList.Arguments[0].Expression is IdentifierNameSyntax id && id.Identifier.ValueText == "InspectorReadPosts");
        Assert.Single(localActions.Calls("ApplyInspectorLocalActionTip"),
            call => call.ArgumentList.Arguments[0].Expression is IdentifierNameSyntax id && id.Identifier.ValueText == "InspectorGallery");

        MethodDeclarationSyntax reasonMethod = readerActions.Method("InspectorLocalActionReason");
        Assert.Empty(reasonMethod.Calls("SelectedThreads"));
        Assert.Empty(reasonMethod.Calls("GetWorkspaceSelection"));
        Assert.Empty(reasonMethod.Calls("SingleSelectedThread"));
        Assert.Empty(reasonMethod.Calls("Contains"));

        MethodDeclarationSyntax localizeBoth = inspectorActions.Method("ApplyInspectorReadAndGallery");
        Assert.Single(localizeBoth.Calls("SingleSelectedThread"));
        Assert.Single(localizeBoth.Calls("InspectorLocalActionReason"));
        Assert.Empty(localizeBoth.Calls("SelectedThreads"));
        Assert.Empty(localizeBoth.Calls("GetWorkspaceSelection"));

        MethodDeclarationSyntax applyCheck = inspectorActions.Method("ApplyInspectorCheck");
        Assert.Single(applyCheck.Calls("InspectorCheckReason"), call => call.ArgumentList.Arguments.Count == 2);
        Assert.Empty(applyCheck.Calls("GetWorkspaceSelection"));
        Assert.Empty(applyCheck.Calls("SelectedThreads"));
        Assert.Empty(applyCheck.Calls("SelectedBoards"));
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static MenuItem MenuAction(MenuFlyout menu, string name, string command)
    {
        MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == name);
        Assert.True(item.IsEffectivelyVisible);
        Assert.Equal(CommandCatalog.Label(command), item.Header);
        Assert.Equal(CommandCatalog.Label(command), AutomationProperties.GetName(item));
        return item;
    }

    private static void AssertDisabledExplained(Control action, string expectedTip)
    {
        Assert.False(action.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(action));
        Assert.Equal(expectedTip, ToolTip.GetTip(action));
        Assert.Equal(expectedTip, AutomationProperties.GetHelpText(action));
    }
}
