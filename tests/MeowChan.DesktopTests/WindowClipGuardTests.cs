using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using Xunit.Abstractions;
using WorkspacePage = MeowChan.MainWindow.WorkspacePage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WindowClipGuardTests(ITestOutputHelper output)
{
    private const int CasesPerShard = 3;
    private const int Height = 900;
    private const string TableHeader = "| Seite | Zustand | Breite (DIP) | Sprache | Control-Pfad | Befund | Überstand (DIP) |\n"
        + "| --- | --- | ---: | --- | --- | --- | ---: |";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CaseDeadline = TimeSpan.FromSeconds(45);

    public static IEnumerable<object[]> Viewports()
    {
        int[] widths = [800, 1280, 1920];
        if (widths.Length > CasesPerShard)
            throw new InvalidOperationException("The viewport matrix exceeds the clip-guard shard budget.");
        foreach (int width in widths)
            yield return [width];
    }

    [Theory]
    [MemberData(nameof(Viewports))]
    public void WorkspaceControlsFitInEnglish(int width) => AuditViewport(width, "en");

    [Theory]
    [MemberData(nameof(Viewports))]
    public void WorkspaceControlsFitInGerman(int width) => AuditViewport(width, "de");

    [Theory]
    [MemberData(nameof(Viewports))]
    public void WorkspaceControlsFitInRussian(int width) => AuditViewport(width, "ru");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmbeddedReaderKeepsItsToolbarAndOverflowReachableAcrossResizes(bool sidebar) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        try
        {
            await WithSeededShellAsync(1280, "en", async (window, thread, _) =>
            {
                Button shellFullscreen = Find<Button>(window, "FullscreenButton");
                Assert.True(shellFullscreen.IsEffectivelyVisible);
                Click(Find<Button>(window, "ArchiveNavigationButton"));
                Assert.Equal(WorkspacePage.Archive, window.SelectedPage);
                ArchivePage archive = window.ArchivePage;
                archive.ArchiveLayoutPreference = "List";
                archive.ArchiveThreadListHiddenPreference = false;
                ListBox threads = Find<ListBox>(archive, "ArchiveThreads");
                await BooruTestSupport.WaitAsync(() => !archive.IsBusy && threads.Items.Count > 0, "the populated archive list");
                archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = sidebar, WideSidebarAutoOpen = false });
                await archive.LoadThreadAsync(thread.Summary.Id, preparedThread: thread).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                await archive.MediaLoadTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                TabControl tabs = Find<TabControl>(archive, "ArchiveContentTabs");
                TabItem postsTab = Find<TabItem>(archive, "ArchivePostsTab");
                Layout(window, "embedded reader (en): initial thread layout");
                tabs.SelectedItem = postsTab;
                ListBox posts = Find<ListBox>(archive, "ArchivePosts");
                await BooruTestSupport.WaitAsync(() => posts.Items.Count > 0, "the archived posts");
                posts.SelectedIndex = 0;
                Assert.NotNull(posts.SelectedItem);

                ActionToolBar bar = Find<ActionToolBar>(archive, "ReaderToolbar");
                StackPanel header = Find<StackPanel>(archive, "ReaderHeaderRows");
                Button readerFullscreen = Find<Button>(archive, "ArchiveReaderFullscreen");
                Button copy = Find<Button>(archive, "ReaderCopyPostLink");
                Button postLink = Find<Button>(archive, "ArchivePostLinkOpen");
                Button archiveMenu = Find<Button>(archive, "ArchiveReaderPageMenu");
                Button bookmarks = archive.PostBookmarksButton;
                Button display = Find<Button>(archive, "ReaderSettingsOpen");
                Button threadMenu = Find<Button>(archive, "ReaderThreadOpen");
                Button find = Find<Button>(archive, "ReaderFindOpen");
                Button reader = Find<Button>(archive, "ArchiveReadPosts");
                Button gallery = Find<Button>(archive, "ArchiveOpenGallery");
                Assert.Equal("post.copy-link", CommandBindings.ActionId(copy));
                Assert.Equal("archive.post-link", CommandBindings.ActionId(postLink));
                output.WriteLine(TableHeader);
                foreach (int width in new[] { 1280, 1366, 1500, 1600, 1920, 940, 760, 940, 1280 })
                {
                    BooruReviewTestPlatform.Resize(window, width);
                    Layout(window, $"embedded reader (en): resize {width} DIP");
                    Assert.Equal(width, window.ClientSize.Width, precision: 1);
                    Assert.Equal(thread.Summary.Id, archive.CurrentThread?.Summary.Id);
                    Assert.Same(postsTab, tabs.SelectedItem);
                    Assert.True(archive.ReaderShowsPosts);
                    Assert.True(bar.IsEffectivelyVisible && bar.Bounds.Width > 0);
                    Assert.True(readerFullscreen.IsEffectivelyVisible);
                    Assert.False(shellFullscreen.IsEffectivelyVisible);
                    Assert.True(copy.IsVisible);
                    ActionToolBarPanel inline = Assert.IsType<ActionToolBarPanel>(bar.DirectHost);
                    ToggleButton more = Assert.IsType<ToggleButton>(bar.More);
                    Panel menu = Assert.IsAssignableFrom<Panel>(bar.OverflowHost);
                    Control[] direct = inline.Children.Where(item => item.IsEffectivelyVisible).ToArray();
                    Control[] entries = menu.Children.Where(item => item.IsVisible).ToArray();
                    Assert.NotEmpty(direct);
                    Assert.InRange(bar.LabelDecisionWidth, inline.Bounds.Width - 1, inline.Bounds.Width + 1);
                    Assert.Equal(entries.Length, bar.OverflowCount);
                    Assert.Equal(entries.Length > 0, more.IsEffectivelyVisible);
                    Assert.All(bar.GeneratedItems.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item)),
                        item => Assert.NotEqual(direct.Contains(item), bar.IsInOverflow(item)));

                    Assert.Contains(bookmarks, entries);
                    Assert.True(ActionToolBar.IsExplicitMenuAction(bookmarks));
                    if (width is 1280 or 1600 or 1920)
                    {
                        Assert.True(Find<Grid>(archive, "ArchiveListPane").IsEffectivelyVisible);
                        foreach (Button action in new[] { reader, gallery })
                        {
                            Assert.Contains(action, direct);
                            Assert.True(ReaderToolbarProgressiveLabelsTests.HasLabel(action), action.Name);
                        }
                    }
                    if (width == 1920 || (!sidebar && (width is 1280 or 1600)))
                    {
                        foreach (Button action in new[] { display, threadMenu })
                        {
                            Assert.Contains(action, direct);
                            Assert.True(ReaderToolbarProgressiveLabelsTests.HasLabel(action), action.Name);
                        }
                        Assert.Contains(find, direct);
                        Assert.Contains(postLink, direct);
                    }
                    if (direct.Contains(copy))
                    {
                        Assert.Contains(postLink, direct);
                        Assert.Contains(postLink.GetVisualDescendants().OfType<TextBlock>(),
                            label => label.IsEffectivelyVisible && label.Text == Texts.T("archive.header.postLink"));
                    }
                    if (!sidebar && (width is 1600 or 1920))
                    {
                        Assert.Contains(copy, direct);
                        Assert.Same(bookmarks, Assert.Single(entries));
                    }
                    if (!sidebar && width == 1920)
                        Assert.Contains(copy.GetVisualDescendants().OfType<TextBlock>(),
                            label => label.IsEffectivelyVisible && label.Text == CommandCatalog.Label("post.copy-link"));
                    string[] commands = direct.Concat(entries).Select(CommandBindings.ActionId).OfType<string>().ToArray();
                    Assert.Single(commands, id => id == "post.copy-link");
                    Assert.Single(commands, id => id == "archive.post-link");
                    Assert.Equal(commands.Length, commands.Distinct(StringComparer.Ordinal).Count());
                    var nestedCommands = archive.BuildArchivePageMenu()!.Items.OfType<MenuItem>().Select(item => item.Tag);
                    Assert.DoesNotContain("archive.post-link", nestedCommands);
                    Assert.DoesNotContain("post.copy-link", nestedCommands);
                    if (width is 760 or 940)
                    {
                        Assert.True(bar.IsInOverflow(archiveMenu));
                        Assert.True(ActionToolBar.IsExplicitMenuAction(archiveMenu));
                    }

                    Assert.All(direct.Append(more).Where(item => item.IsEffectivelyVisible), item =>
                    {
                        Point origin = Assert.IsType<Point>(item.TranslatePoint(default, header));
                        Assert.True(item.Bounds.Width > 0 && item.Bounds.Height > 0, item.Name);
                        Assert.InRange(origin.X, -1, header.Bounds.Width);
                        Assert.InRange(origin.X + item.Bounds.Width, origin.X, header.Bounds.Width + 1);
                    });
                    CheckClips("Posts");
                    if (more.IsEffectivelyVisible)
                    {
                        Popup popup = Assert.IsAssignableFrom<Panel>(more.Parent).Children.OfType<Popup>().Single();
                        var buttons = ButtonPositions();
                        var labels = Labels();
                        int step = bar.SpaceStep;
                        int fits = inline.FitPassCount;
                        if (width == 1500) Assert.NotEmpty(labels);
                        ContextGestures.Click(more);
                        try
                        {
                            Assert.True(popup.IsOpen);
                            AssertProjection();
                            Assert.Equal(fits, inline.FitPassCount);
                            Assert.Equal(entries, menu.Children.Where(item => item.IsEffectivelyVisible));
                            Assert.All(entries, item => Assert.True(item.Bounds.Width > 0 && item.Bounds.Height > 0, item.Name));
                            Assert.Contains(bookmarks.GetVisualDescendants().OfType<TextBlock>(), label =>
                                label.IsEffectivelyVisible && label.Text == CommandCatalog.Label("post-bookmarks.open-manager"));
                            CheckClips("Posts · Werkzeugleistenmenü offen");
                        }
                        finally { more.IsChecked = false; }
                        ContextGestures.Settle(window);
                        Assert.False(popup.IsOpen);
                        AssertProjection();

                        (Control Control, Rect Bounds)[] ButtonPositions() => inline.Children
                            .Append(more).Where(item => item.IsEffectivelyVisible)
                            .Select(item => (item, BoundsInWindow(item))).ToArray();

                        (TextBlock Label, string? Text, Rect Bounds)[] Labels() => inline.Children
                            .SelectMany(item => item.GetVisualDescendants().OfType<TextBlock>())
                            .Where(label => label.IsEffectivelyVisible && label.Opacity > 0 && label.Bounds.Width > 0)
                            .Select(label => (label, label.Text, BoundsInWindow(label))).ToArray();

                        Rect BoundsInWindow(Control item) =>
                            new(Assert.IsType<Point>(item.TranslatePoint(default, window)), item.Bounds.Size);

                        void AssertProjection()
                        {
                            Assert.Equal(step, bar.SpaceStep);
                            Assert.InRange(bar.LabelDecisionWidth, inline.Bounds.Width - 0.5, inline.Bounds.Width + 0.5);
                            Assert.Equal(entries, menu.Children.Where(item => item.IsVisible));
                            Assert.Equal(buttons, ButtonPositions());
                            Assert.Equal(labels, Labels());
                        }
                    }

                    void CheckClips(string state)
                    {
                        List<string> findings = [];
                        VisualClipGuard.Inspect(window, finding =>
                        {
                            if (finding.Path.Contains("/ReaderToolbar/", StringComparison.Ordinal))
                                findings.Add(VisualClipGuard.TableRow("Archiv", state, width, "en", finding));
                        });
                        Assert.True(findings.Count == 0, TableHeader + "\n" + string.Join("\n", findings));
                        output.WriteLine($"| Archiv | {state} | {width} | en | ReaderToolbar | OK | 0 |");
                    }
                }
                Click(Find<Button>(window, "DownloadsNavigationButton"));
                Layout(window, "return to Downloads");
                Assert.Equal(WorkspacePage.Downloads, window.SelectedPage);
                Assert.True(shellFullscreen.IsEffectivelyVisible);
                Assert.False(readerFullscreen.IsEffectivelyVisible);
            }, withPostLinks: true);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    }, timeout: CaseDeadline);

    [Theory]
    [InlineData(640, "ru")]
    [InlineData(1280, "de")]
    public void ThreadOverviewAndExportSectionsFitTheirSurfaces(int width, string language) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        try
        {
            await WithSeededShellAsync(width, language, async (window, thread, _) =>
            {
                Click(Find<Button>(window, "ArchiveNavigationButton"));
                ArchivePage page = window.ArchivePage;
                await BooruTestSupport.WaitAsync(() => !page.IsBusy, "the populated archive");
                await page.LoadThreadAsync(thread.Summary.Id, preparedThread: thread).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                await page.MediaLoadTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                Layout(window, $"thread overview ({width} DIP, {language}): loaded thread");
                page.OpenReaderThreadInfo(Find<Button>(page, "ReaderThreadInfoOpen"), ArchivePage.ThreadInfoPage.Overview);
                Control surface = Assert.IsAssignableFrom<Control>(page.ReaderThreadInfoContent);
                ThreeWayToggle tabs = Part<ThreeWayToggle>(surface, "ReaderThreadInfoTabs");
                await BooruTestSupport.WaitAsync(() => tabs.IsEffectivelyEnabled && tabs.Bounds.Width > 0, "the loaded thread overview");
                TopLevel popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(surface));
                PopupContentAssertions.Rendered(surface, "Reader thread information");
                ToggleButton[] segments = [tabs.First, tabs.Second, tabs.Third];
                Assert.All(segments, tab => Assert.InRange(tab.Bounds.Width + tab.Margin.Left,
                    tabs.Bounds.Width / 3 - 1, tabs.Bounds.Width / 3 + 1));
                Assert.InRange(tabs.First.Bounds.Left, -1, 1);
                Assert.InRange(tabs.Third.Bounds.Right, tabs.Bounds.Width - 1, tabs.Bounds.Width + 1);
                Assert.Equal(tabs.Margin.Left + tabs.Margin.Right, surface.Bounds.Width - tabs.Bounds.Width, precision: 0);

                UniformGrid actions = Part<UniformGrid>(surface, "ReaderThreadInfoActions");
                Button[] buttons = actions.Children.OfType<Button>().ToArray();
                Assert.Equal(4, buttons.Length);
                for (int i = 0; i < buttons.Length; i++)
                {
                    Assert.True(buttons[i].IsEffectivelyVisible && buttons[i].Bounds.Width > 0);
                    Assert.InRange(buttons[i].Bounds.Width, buttons[0].Bounds.Width - 1, buttons[0].Bounds.Width + 1);
                    Assert.Equal(buttons[i % 2].Bounds.Left, buttons[i].Bounds.Left, precision: 0);
                    Assert.Equal(buttons[i / 2 * 2].Bounds.Top, buttons[i].Bounds.Top, precision: 0);
                }
                CheckClips(popup, "/ReaderThreadInfo/", "Thread-Übersicht");
                Click(tabs.Third);
                Assert.Equal(2, tabs.SelectedIndex);
                Assert.False(actions.IsEffectivelyVisible);
                Assert.True(page.TryDismissOverlay());

                await page.OpenExportForThreadAsync(thread.Summary.Id, null).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                Layout(window, $"export dialog ({width} DIP, {language}): opened");
                Control exportDialog = Find<Control>(page, "ArchiveExportDialog");
                Assert.True(exportDialog.IsEffectivelyVisible);
                Expander legacy = Assert.IsType<Expander>(page.FindControl<Control>("ArchiveExportLegacySection"));
                Assert.True(legacy.IsEffectivelyVisible);
                Assert.False(legacy.IsExpanded);
                Assert.False(page.FindControl<ComboBox>("ArchiveExportLegacy")!.IsVisible);
                Assert.False(page.FindControl<Button>("ArchiveExportLegacyAssociate")!.IsVisible);
                Control destination = page.FindControl<TextBox>("ArchiveExportDestination")!;
                Button browse = page.FindControl<Button>("ArchiveExportBrowse")!;
                Button open = page.FindControl<Button>("ArchiveExportOpen")!;
                Button close = page.FindControl<Button>("ArchiveExportClose")!;
                Button export = page.FindControl<Button>("ArchiveExportStart")!;
                Rect path = InDialog(destination), picker = InDialog(browse);
                Assert.InRange(Math.Abs(path.Center.Y - picker.Center.Y), 0, 1);
                Assert.True(path.Width > 0 && picker.Width > 0 && path.Right < picker.Left);
                Rect openFolder = InDialog(open);
                Assert.True(openFolder.Right < Math.Min(InDialog(close).Left, InDialog(export).Left));
                Assert.True(export.Classes.Contains("primary"));
                CheckClips(window, "/ArchiveExportDialog/", "Export");
                Assert.True(page.TryDismissOverlay());

                Rect InDialog(Control control)
                {
                    Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0, control.Name);
                    var bounds = new Rect(control.TranslatePoint(default, exportDialog)!.Value, control.Bounds.Size);
                    Assert.True(new Rect(exportDialog.Bounds.Size).Inflate(1).Contains(bounds), control.Name);
                    return bounds;
                }
            });
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }

        static T Part<T>(Control parent, string id) where T : Control => Assert.Single(parent.GetVisualDescendants()
            .OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

        void CheckClips(TopLevel root, string path, string state)
        {
            List<string> findings = [];
            VisualClipGuard.Inspect(root, clip =>
            {
                if (clip.Path.Contains(path, StringComparison.Ordinal))
                    findings.Add(VisualClipGuard.TableRow("Archiv", state, width, language, clip));
            });
            Assert.True(findings.Count == 0, TableHeader + "\n" + string.Join("\n", findings));
        }
    }, timeout: CaseDeadline);

    [Theory]
    [InlineData(640)]
    [InlineData(760)]
    [InlineData(800)]
    [InlineData(940)]
    [InlineData(1000)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void WorkspaceToolbarsRenderWithoutLayoutCycles(int width) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        ILogSink? previousSink = Logger.Sink;
        LayoutCycleLog log = new(previousSink);
        Logger.Sink = log;
        try
        {
            ToolbarLayout pinnedArchiveActions = new(ToolbarLabels.Text, [],
                [new("archive.results.gallery", ToolbarPlacement.Bar, true), new("archive.results.export", ToolbarPlacement.Bar, true)]);
            string layouts = ToolbarLayoutSet.Empty.With("ArchiveResultActions", pinnedArchiveActions).Format();
            await WithSeededShellAsync(width, "de", async (window, thread, snapshot) =>
            {
                BooruComponentDispatcher.RecordPhase($"layout cycles ({width} DIP, de): navigating to Archive");
                Navigate(WorkspacePage.Archive);
                ArchivePage archive = window.ArchivePage;
                archive.ArchiveLayoutPreference = "List";
                ListBox threads = Find<ListBox>(archive, "ArchiveThreads");
                BooruComponentDispatcher.RecordPhase($"layout cycles ({width} DIP, de): waiting for Archive thread list");
                await BooruTestSupport.WaitAsync(() => !archive.IsBusy && threads.Items.Count > 0, "the populated archive list");
                RenderToolbar(Find<ActionToolBar>(archive, "ArchiveResultActions"));
                ToggleButton filters = Find<ToggleButton>(archive, "ArchiveFilters");
                filters.IsChecked = true;
                RenderToolbar(Find<Control>(archive, "ArchiveFilterSurfaceHeader"));
                filters.IsChecked = false;

                BooruComponentDispatcher.RecordPhase($"layout cycles ({width} DIP, de): loading Archive thread");
                await archive.LoadThreadAsync(thread.Summary.Id, preparedThread: thread).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                BooruComponentDispatcher.RecordPhase($"layout cycles ({width} DIP, de): waiting for Archive media load");
                await archive.MediaLoadTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                RenderToolbar(Find<ActionToolBar>(archive, "ReaderToolbar"));

                BooruComponentDispatcher.RecordPhase($"layout cycles ({width} DIP, de): navigating to Media");
                Navigate(WorkspacePage.Media);
                MediaPage library = Assert.IsType<MediaPage>(window.MediaPageForTests);
                await library.BuildTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => library.Grid.ItemCount > 0, "the archived image in the library");
                RenderToolbar(library.ToolbarRow);

                BooruComponentDispatcher.RecordPhase($"layout cycles ({width} DIP, de): opening Tagging queue");
                TagQueueItem queueItem = Assert.IsType<TagQueueItem>(
                    TagQueueItem.From(Assert.Single(GallerySelection.Build(thread, [snapshot]).Entries), DateTimeOffset.UnixEpoch));
                await window.SessionHost.EnqueueTagQueueAsync([queueItem]).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                Assert.True(window.ShowTaggingPage());
                TaggingPage tagging = Assert.IsType<TaggingPage>(window.TaggingPage);
                await BooruTestSupport.WaitAsync(() => !tagging.IsBusy && tagging.Queue.Count == 1, "the populated tagging queue");
                RenderToolbar(tagging.Header);
                tagging.ShownList.SelectedIndex = 0;
                foreach (double viewport in new[] { 800d, 950, 1280, 1600, 1920, 950 })
                {
                    BooruReviewTestPlatform.Resize(window, viewport);
                    RenderToolbar(tagging.Header, viewport);
                    Assert.False(tagging.Header.HasPendingProjection);
                    int settledProjections = tagging.Header.ProjectionCount;
                    var first = ReadProjection(tagging.Header);
                    RenderToolbar(tagging.Header, viewport);
                    Assert.False(tagging.Header.HasPendingProjection);
                    Assert.Equal(settledProjections, tagging.Header.ProjectionCount);
                    var next = ReadProjection(tagging.Header);
                    Assert.Equal(first.Placements, next.Placements);
                    Assert.Equal(first.Labels, next.Labels);
                    Assert.Equal(first.Controls, next.Controls);
                }
                BooruReviewTestPlatform.Resize(window, 1600);
                tagging.RestorePanelEnabled(true);
                RenderToolbar(tagging.Header, 1600);
                GridSplitter handle = tagging.GetVisualDescendants().OfType<GridSplitter>()
                    .Single(control => control.Name == "TaggingPanelHandle");
                Assert.True(handle.IsEffectivelyVisible);
                Point dragStart = handle.TranslatePoint(new Rect(handle.Bounds.Size).Center, window)!.Value;
                TaggingHeaderProjection previousProjection = tagging.Header.Plan!.Projection;
                int sameProjectionSteps = 0;
                window.MouseDown(dragStart, MouseButton.Left);
                foreach (double dx in new[] { -6d, -12, -18, -32, -80, -160, -240, -360, -240, -80, -18, 0 })
                {
                    int projectionsBefore = tagging.Header.ProjectionCount;
                    window.MouseMove(new Point(dragStart.X + dx, dragStart.Y), RawInputModifiers.LeftMouseButton);
                    Layout(window, $"layout cycles ({width} DIP, de): TaggingPanelHandle drag dx={dx}");
                    Assert.False(tagging.Header.HasPendingProjection);
                    TaggingHeaderProjection currentProjection = tagging.Header.Plan!.Projection;
                    if (currentProjection == previousProjection)
                    {
                        sameProjectionSteps++;
                        Assert.Equal(projectionsBefore, tagging.Header.ProjectionCount);
                    }
                    else
                    {
                        Assert.Equal(projectionsBefore + 1, tagging.Header.ProjectionCount);
                        previousProjection = currentProjection;
                    }
                }
                window.MouseUp(dragStart, MouseButton.Left);
                Layout(window, $"layout cycles ({width} DIP, de): TaggingPanelHandle released");
                Assert.True(sameProjectionSteps > 0, "Expected splitter drag steps without redundant header projections.");
                Assert.False(tagging.Header.HasPendingProjection);
                int settledAfterDrag = tagging.Header.ProjectionCount;
                var afterDrag = ReadProjection(tagging.Header);
                Layout(window, $"layout cycles ({width} DIP, de): TaggingHeader post-drag settle");
                Assert.False(tagging.Header.HasPendingProjection);
                Assert.Equal(settledAfterDrag, tagging.Header.ProjectionCount);
                Assert.Equal(afterDrag.Placements, ReadProjection(tagging.Header).Placements);
                BooruReviewTestPlatform.Resize(window, width);

                BooruComponentDispatcher.RecordPhase($"layout cycles ({width} DIP, de): opening Gallery");
                await window.OpenGalleryAsync(thread.Summary.Id).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                ContentControl galleryHost = Find<ContentControl>(window, "GalleryHost");
                await BooruTestSupport.WaitAsync(() => galleryHost.Content is GalleryViewer, "the populated gallery");
                GalleryViewer viewer = Assert.IsType<GalleryViewer>(galleryHost.Content);
                RenderToolbar(Assert.Single(viewer.GetVisualDescendants().OfType<GalleryToolbarPanel>()));

                void Navigate(WorkspacePage page)
                {
                    Click(Find<Button>(window, page + "NavigationButton"));
                    Assert.Equal(page, window.SelectedPage);
                }

                static (TaggingHeaderPlan.TaggingHeaderPlacement[] Placements, (int, int, bool, bool, TaggingStampTier) Labels,
                    (string?, Rect)[] Controls) ReadProjection(TaggingHeader header)
                {
                    TaggingHeaderPlan plan = header.Plan!;
                    return (plan.Placements, (plan.QueueLabels, plan.SelectionLabels, plan.AddLabel, plan.ViewLabels, plan.StampTier),
                        header.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible && control.Name != null)
                            .Select(control => (control.Name, control.Bounds)).ToArray());
                }

                void RenderToolbar(Control toolbar, double? viewport = null)
                {
                    Layout(window, $"layout cycles ({width} DIP, de): {toolbar.Name ?? toolbar.GetType().Name} at {viewport ?? width} DIP");
                    Assert.Equal(viewport ?? width, window.ClientSize.Width, precision: 1);
                    Assert.True(toolbar.IsEffectivelyVisible, toolbar.Name);
                    Assert.True(toolbar.Bounds.Width > 0 && toolbar.Bounds.Height > 0, toolbar.Name);
                }
            }, toolbarLayouts: layouts);
        }
        finally
        {
            Logger.Sink = previousSink;
            output.WriteLine($"Avalonia layout cycles at {width} DIP: {log.Cycles.Count}");
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
        Assert.True(log.Cycles.IsEmpty, string.Join("\n", log.Cycles));
    }, timeout: CaseDeadline);

    [Fact]
    public void BooruGridKeepsItsGutterAcrossTheVerticalScrollThreshold() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ILogSink? previousSink = Logger.Sink;
        LayoutCycleLog log = new(previousSink);
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 20);
        using BooruPage page = new(harness.Services);
        page.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
        Window window = new() { Content = page, Width = 1280, Height = Height };
        Logger.Sink = log;
        try
        {
            window.Show();
            await BooruTestSupport.SearchAsync(page.Model.Search, "fixture");
            Layout(window, "booru gutter: initial search results");
            ScrollViewer scroll = SidePanelDesignTests.ById<ScrollViewer>(page, "BooruResultScroll");
            BooruTilePanel grid = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
            Assert.False(scroll.AllowAutoHide);
            Assert.True(scroll.Viewport.Width < scroll.Bounds.Width);
            double width = grid.Bounds.Width;
            double right = RightOfGrid(grid);
            double viewportWidth = scroll.Viewport.Width;
            ScrollBar vertical = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollBar>(),
                bar => bar.Name == "PART_VerticalScrollBar");
            CheckOverflow(grid, expected: true);

            // The grid adds balanced rows as the viewport grows, so overflow is not monotone in window height.
            // Cross the threshold by changing the result count at the same viewport and check both transitions twice.
            for (int transition = 0; transition < 4; transition++)
            {
                bool overflow = transition % 2 == 1;
                int count = overflow ? 20 : 1;
                harness.Serve(pages: 1, perPage: count);
                await BooruTestSupport.SearchAsync(page.Model.Search, $"fixture_{transition}");
                Layout(window, $"booru gutter: {count} search results");
                BooruTilePanel current = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
                Assert.Equal(count, current.Children.Count);
                CheckOverflow(current, overflow);
            }

            double RightOfGrid(BooruTilePanel current) =>
                current.TranslatePoint(new Point(current.Bounds.Width, 0), scroll)!.Value.X;

            void CheckOverflow(BooruTilePanel current, bool expected)
            {
                Assert.Equal(viewportWidth, scroll.Viewport.Width, precision: 1);
                Assert.Equal(width, current.Bounds.Width, precision: 1);
                Assert.Equal(right, RightOfGrid(current), precision: 1);
                Assert.True(vertical.IsEffectivelyVisible && vertical.Bounds.Width > 0);
                Assert.True(RightOfGrid(current) < scroll.Bounds.Width);
                Assert.True(current.IsMeasureValid && current.IsArrangeValid);
                bool overflows = scroll.Extent.Height > scroll.Viewport.Height;
                Assert.True(overflows == expected,
                    $"Expected overflow={expected} for {current.Children.Count} tiles (extent {scroll.Extent}, viewport {scroll.Viewport}).");
                Assert.Equal(overflows, vertical.Maximum > vertical.Minimum);
            }
            Assert.True(log.Cycles.IsEmpty, string.Join("\n", log.Cycles));
        }
        finally
        {
            window.Close();
            Logger.Sink = previousSink;
        }
    }, timeout: CaseDeadline);

    private sealed class LayoutCycleLog(ILogSink? previous) : ILogSink
    {
        internal ConcurrentQueue<string> Cycles { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            (area == "Layout" && level >= LogEventLevel.Warning) || previous?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (area == "Layout" && level >= LogEventLevel.Warning
                && (messageTemplate.Contains("cycle", StringComparison.OrdinalIgnoreCase)
                    || messageTemplate.Contains("loop", StringComparison.OrdinalIgnoreCase)))
                Cycles.Enqueue(messageTemplate + " " + string.Join(", ", propertyValues));
            if (previous?.IsEnabled(level, area) == true)
                previous.Log(level, area, source, messageTemplate, propertyValues);
        }
    }

    private void AuditViewport(int width, string language) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        List<string> findings = [];
        output.WriteLine(TableHeader);
        try
        {
            await AuditShellAsync(width, language, Audit);
            await AuditBooruAsync(width, Audit);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
        Assert.True(findings.Count == 0, TableHeader + "\n" + string.Join("\n", findings));

        void Audit(Window window, string page, string state)
        {
            Layout(window, $"clip audit ({width} DIP, {language}): {page} · {state}");
            BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): inspecting {page} · {state}");
            Assert.Equal(width, window.ClientSize.Width, precision: 1);
            Assert.Equal(language, Texts.Language);
            if (width >= 1920)
            {
                foreach (ActionToolBar bar in window.GetVisualDescendants().OfType<ActionToolBar>().Where(bar => bar.IsEffectivelyVisible))
                {
                    Control[] offered = bar.GeneratedItems.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item)).ToArray();
                    Control[] parked = offered.Where(bar.IsInOverflow).ToArray();
                    Assert.All(offered, item => Assert.NotEqual(bar.DirectHost!.Children.Contains(item), bar.IsInOverflow(item)));
                    if (parked is [Control single] && WorkspaceIcons.KeyOf(bar.More?.Content) == WorkspaceIcons.More)
                        Assert.True(ActionToolBar.IsExplicitMenuAction(single), $"{bar.Name}: {single.Name} is alone under More.");
                    string[] inlineIds = offered.Except(parked).Select(CommandBindings.ActionId).OfType<string>().ToArray();
                    Assert.DoesNotContain(parked.Select(CommandBindings.ActionId).OfType<string>(), inlineIds.Contains);
                }
            }
            int before = findings.Count;
            VisualClipGuard.Inspect(window, finding =>
            {
                string row = VisualClipGuard.TableRow(page, state, width, language, finding);
                findings.Add(row);
                output.WriteLine(row);
            });
            if (findings.Count == before) output.WriteLine($"| {page} | {state} | {width} | {language} | — | OK | 0 |");
        }
    }, timeout: CaseDeadline);

    [Fact]
    public void EmbeddedReaderRefitsAtEveryMediaSplitterStep() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        ToolbarLayoutSet originalLayouts = ToolbarCustomization.Current;
        ILogSink? previousSink = Logger.Sink;
        LayoutCycleLog log = new(previousSink);
        Logger.Sink = log;
        try
        {
            await WithSeededShellAsync(1920, "en", async (window, thread, _) =>
            {
                BooruComponentDispatcher.RecordPhase("media splitter (en): opening Archive thread");
                Click(Find<Button>(window, "ArchiveNavigationButton"));
                ArchivePage archive = window.ArchivePage;
                archive.ArchiveLayoutPreference = "List";
                archive.ArchiveSplitPreference = 460;
                ListBox threads = Find<ListBox>(archive, "ArchiveThreads");
                await BooruTestSupport.WaitAsync(() => !archive.IsBusy && threads.Items.Count > 0, "the populated archive list");
                await archive.LoadThreadAsync(thread.Summary.Id, preparedThread: thread).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                await archive.MediaLoadTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                Find<TabControl>(archive, "ArchiveContentTabs").SelectedIndex = 0;
                ListBox archivePosts = Find<ListBox>(archive, "ArchivePosts");
                await BooruTestSupport.WaitAsync(() => archivePosts.Items.Count > 0, "the archived posts");
                archivePosts.SelectedIndex = 0;

                // Include pinned thread tools so the compact toolbar also runs out of room.
                const string barName = "ReaderToolbar";
                ToolbarLayout toolbarLayout = new(ToolbarLabels.Text, [],
                    [new("reader.toolbar.thread-day", ToolbarPlacement.Bar, true),
                    new("reader.toolbar.thread-info", ToolbarPlacement.Bar, true),
                    new("reader.toolbar.tags", ToolbarPlacement.Bar, true),
                    new("reader.toolbar.thread-favorite", ToolbarPlacement.Bar, true),
                    new("reader.toolbar.export", ToolbarPlacement.Bar, true)]);
                ToolbarCustomization.Load(ToolbarCustomization.Current.With(barName, toolbarLayout).Format());
                archive.ApplyToolbarLayouts();

                const int startWidth = 320, steps = 10;
                const int minimum = ReaderDisplayPreferences.ContentWidthMinimum;
                double gap = ReaderMediaSidebarRules.Gaps(largeReader: false) + ReaderMediaSidebarRules.SplitterWidth;
                Grid pane = Find<Grid>(archive, "ArchiveReaderPane");
                archive.ApplyReaderMediaPreferences(archive.ReaderMedia with
                {
                    Sidebar = true, SidebarAlways = true, SidebarRight = true, SidebarWidth = startWidth,
                    ContentMinimumWidth = minimum
                });
                Layout(window, $"media splitter (en): initial sidebar {startWidth} DIP");
                Assert.True(archive.IsMediaSidebarShown && archive.IsMediaSidebarInArchiveView);
                ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(archive.MediaSidebar);
                GridSplitter splitter = Assert.Single(pane.Children.OfType<GridSplitter>());
                Border posts = Find<Border>(archive, "ArchiveReaderContent");
                HeaderBar header = Find<HeaderBar>(archive, "ReaderHeaderBar");
                ActionToolBar bar = Find<ActionToolBar>(archive, barName);
                ActionToolBarPanel inline = Assert.IsType<ActionToolBarPanel>(bar.DirectHost);
                ToggleButton more = Assert.IsType<ToggleButton>(bar.More);
                Panel menu = Assert.IsAssignableFrom<Panel>(bar.OverflowHost);
                Button fullscreen = Find<Button>(archive, "ArchiveReaderFullscreen");
                SidebarToggleGroup switches = Find<SidebarToggleGroup>(archive, "ReaderSidebarToggles");
                ToggleButton threadsToggle = Find<ToggleButton>(archive, "ArchiveThreadListToggle");
                ToggleButton mediaToggle = Find<ToggleButton>(archive, "ReaderMediaSidebarToggle");
                double windowWidth = window.ClientSize.Width;
                double paneWidth = pane.Bounds.Width;
                double endWidth = paneWidth - minimum - gap;
                CheckToolbar(startWidth);
                Control[] initiallyInline = inline.Children.Where(item => item.IsEffectivelyVisible).ToArray();

                var labelSteps = bar.Steps.Select((step, index) => (step, index))
                    .Where(entry => entry.step.Operation == ToolbarSpaceOperation.Label).ToArray();
                Control[] labelledActions = labelSteps.Select(entry => bar.GeneratedItems[entry.step.Item]).ToArray();
                bool[] labels = labelledActions.Select(LabelShown).ToArray();
                int[] changes = new int[labels.Length];
                List<string>[] transitions = labels.Select(_ => new List<string>()).ToArray();
                HashSet<Control> hidden = [], restored = [];
                double criticalWidth = labelSteps.Select(entry => startWidth + bar.LabelBudget - bar.StepNeeds[entry.index + 1])
                    .First(width => width > startWidth + ToolbarLabelTiers.LabelReturnRoom + 3 && width < endWidth - 3);
                int criticalPixel = (int)Math.Round(criticalWidth);
                // Sweep both hysteresis edges at one DIP per move, with a coarser sweep across the rest of the track.
                double[] sweep = Enumerable.Range(0, steps + 1).Select(step => Math.Round(startWidth + (endWidth - startWidth) * step / steps))
                    .Concat(Enumerable.Range(criticalPixel - (int)ToolbarLabelTiers.LabelReturnRoom - 2,
                        (int)ToolbarLabelTiers.LabelReturnRoom + 5).Select(width => (double)width))
                    .Distinct().Order().ToArray();
                Point start = splitter.TranslatePoint(new Rect(splitter.Bounds.Size).Center, window)!.Value;
                Point end = new(start.X - (endWidth - startWidth), start.Y);
                window.MouseDown(start, MouseButton.Left);
                window.LayoutUpdated += TrackLabels;
                try
                {
                    foreach (double width in sweep.Skip(1)) Drag(width, wideningSidebar: true);
                    foreach (double width in sweep.Reverse().Skip(1)) Drag(width, wideningSidebar: false);
                    Assert.NotEmpty(hidden.Intersect(restored));

                    // Continuing the drag past the limit leaves the posts their full minimum width.
                    window.MouseMove(new Point(end.X - 100, end.Y), RawInputModifiers.LeftMouseButton);
                    Layout(window, "media splitter (en): drag past limit");
                    CheckToolbar(endWidth);
                    Assert.Equal(minimum, posts.Bounds.Width, precision: 1);
                }
                finally
                {
                    window.LayoutUpdated -= TrackLabels;
                    window.MouseUp(end, MouseButton.Left);
                }

                Assert.Equal(ReaderMediaSidebarRules.ClampWidth(endWidth), archive.ReaderMedia.SidebarWidth);
                Assert.True(more.IsEffectivelyVisible);
                Control[] moved = initiallyInline.Where(item => item.IsVisible && bar.IsInOverflow(item)).ToArray();
                Assert.NotEmpty(moved);
                BooruComponentDispatcher.RecordPhase("media splitter (en): clicking ReaderToolbar more");
                ContextGestures.Click(more);
                try
                {
                    Assert.True(more.IsChecked);
                    Assert.All(moved.Select(bar.OverflowPresentation), item =>
                        Assert.True(item.IsEffectivelyVisible && item.Bounds.Width > 0, item.Name));
                }
                finally { more.IsChecked = false; }

                const int widerMinimum = minimum + 80;
                archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { ContentMinimumWidth = widerMinimum });
                Layout(window, $"media splitter (en): wider minimum {widerMinimum} DIP");
                CheckToolbar(endWidth - 80);
                Assert.Equal(widerMinimum, posts.Bounds.Width, precision: 1);
                archive.ToggleMediaSidebar();
                Layout(window, "media splitter (en): sidebar toggled off");
                Assert.False(sidebar.IsVisible);
                CheckToolbar(0);
                Assert.Contains(moved, item => inline.Children.Contains(item));
                archive.ToggleMediaSidebar();
                Layout(window, "media splitter (en): sidebar toggled on");
                CheckToolbar(endWidth - 80);

                static bool LabelShown(Control item) => !item.Classes.Contains("bar-label-compact");

                void TrackLabels(object? sender, EventArgs e)
                {
                    for (int i = 0; i < labels.Length; i++)
                    {
                        bool current = LabelShown(labelledActions[i]);
                        if (current == labels[i]) continue;
                        labels[i] = current;
                        changes[i]++;
                        transitions[i].Add($"{bar.LabelDecisionWidth:0.##} DIP / {bar.SpaceStep} / {bar.LayoutRevision}");
                    }
                }

                void Drag(double width, bool wideningSidebar)
                {
                    int previousStep = bar.SpaceStep;
                    Array.Clear(changes);
                    foreach (var transition in transitions) transition.Clear();
                    window.MouseMove(new Point(start.X - (width - startWidth), start.Y), RawInputModifiers.LeftMouseButton);
                    Layout(window, $"media splitter (en): sidebar {width:0.##} DIP");
                    int fits = inline.FitPassCount;
                    BooruComponentDispatcher.DrainJobs();
                    window.UpdateLayout();
                    Assert.Equal(fits, inline.FitPassCount);
                    TrackLabels(null, EventArgs.Empty);
                    for (int i = 0; i < labels.Length; i++)
                    {
                        Assert.True(changes[i] <= 1, $"{labelledActions[i].Name} changed labels {changes[i]} times at {width:0.##} DIP. "
                            + $"Fit width / step / revision [{string.Join(", ", transitions[i])}]");
                        if (changes[i] == 0) continue;
                        if (labels[i] == wideningSidebar)
                        {
                            int labelIndex = labelSteps[i].index;
                            // A lower-ranked label can fill the gap when the ranked prefix changes.
                            if (wideningSidebar)
                                Assert.True(bar.SpaceStep < previousStep && bar.CanBackfillStep(labelIndex), labelledActions[i].Name);
                            else
                                Assert.True(bar.SpaceStep > previousStep && labelIndex >= previousStep, labelledActions[i].Name);
                        }
                        (labels[i] ? restored : hidden).Add(labelledActions[i]);
                    }
                    CheckToolbar(width);
                }

                void CheckToolbar(double expectedSidebarWidth)
                {
                    Assert.Equal(windowWidth, window.ClientSize.Width);
                    Assert.Equal(paneWidth, pane.Bounds.Width, precision: 1);
                    Assert.True(threads.IsEffectivelyVisible);
                    if (expectedSidebarWidth > 0)
                    {
                        Assert.True(sidebar.IsEffectivelyVisible);
                        Assert.Equal(expectedSidebarWidth, sidebar.Bounds.Width, precision: 1);
                        Assert.Equal(pane.Bounds.Width, posts.Bounds.Width + gap + sidebar.Bounds.Width, precision: 1);
                    }
                    Assert.Equal(posts.Bounds.Width, header.Bounds.Width, precision: 1);
                    Assert.Equal(posts.Bounds.Width, bar.Bounds.Width, precision: 1);
                    Assert.InRange(bar.LabelDecisionWidth, inline.Bounds.Width - 1, inline.Bounds.Width + 1);
                    Assert.True(bar.StepNeeds[bar.SpaceStep] <= bar.LabelBudget + 0.5);
                    Assert.InRange(bar.UnusedWidth, -ActionToolBarPanel.SlotTolerance, double.PositiveInfinity);
                    Assert.Same(switches, inline.Children[^1]);
                    Assert.Same(Find<Button>(archive, "ReaderSettingsOpen"), inline.Children[^2]);
                    Assert.Same(fullscreen, inline.Children[^3]);
                    Assert.True(threadsToggle.IsEffectivelyVisible && mediaToggle.IsEffectivelyVisible);
                    Assert.All(bar.GeneratedItems.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item)),
                        item => Assert.NotEqual(inline.Children.Contains(item), bar.IsInOverflow(item)));
                    Assert.Equal(menu.Children.Count(item => item.IsVisible), bar.OverflowCount);
                    Assert.Equal(bar.OverflowCount > 0, more.IsEffectivelyVisible);

                    Rect[] row = inline.Children.Append(more).Where(item => item.IsEffectivelyVisible)
                        .Select(BoundsInPosts).OrderBy(bounds => bounds.Left).ToArray();
                    Assert.All(row, bounds =>
                    {
                        Assert.True(bounds.Width > 0);
                        Assert.InRange(bounds.Left, -1, posts.Bounds.Width);
                        Assert.InRange(bounds.Right, bounds.Left, posts.Bounds.Width + 1);
                    });
                    foreach ((Rect left, Rect right) in row.Zip(row.Skip(1)))
                        Assert.True(left.Right <= right.Left + 1, $"{left} overlaps {right} at {expectedSidebarWidth} DIP");
                    Assert.Equal(posts.Bounds.Width, BoundsInPosts(switches).Right, precision: 1);
                }

                Rect BoundsInPosts(Control item) => new(item.TranslatePoint(default, posts)!.Value, item.Bounds.Size);
            }, withPostLinks: true);
        }
        finally
        {
            Logger.Sink = previousSink;
            ToolbarCustomization.Load(originalLayouts.Format());
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
        Assert.True(log.Cycles.IsEmpty, string.Join("\n", log.Cycles));
    }, timeout: CaseDeadline);

    internal static async Task WithSeededShellAsync(int width, string language,
        Func<MainWindow, ArchivedThreadView, MediaAssetSnapshot, Task> exercise, bool withPostLinks = false, string toolbarLayouts = "")
    {
        BooruComponentDispatcher.RecordPhase($"seeded shell ({width} DIP, {language}): creating media fixture");
        using TempDirectory temp = new();
        string root = Path.GetFullPath(temp.Path);
        string profile = Path.Combine(root, "profile");
        ResourceId? resource = withPostLinks ? new ResourceId("4chan", "g", "42") : null;
        using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false, resource: resource);
        ArchivedThreadView fixture = RateAndTagWindowFixture.View(media);
        const string title = "Ein langer Titel im Archiv · A long archived thread title · Длинный заголовок архивной темы";
        var posts = fixture.GetPosts().Concat(Enumerable.Range(45, 72).Select(number =>
            new CapturedPost(number.ToString(), number, PostFieldPresence.All, Html: "Fixture post")));
        string url = withPostLinks ? "https://boards.4chan.org/g/thread/42" : fixture.Summary.Url;
        ArchivedThreadView thread = new(fixture.Summary with { Title = title, PostCount = 74, Url = url }, posts, [media.Directory]);
        new Config
        {
            DownloadPath = Path.Combine(root, "downloads"), FirstRunSetupVersion = 1, DownloadsPaused = true,
            SaveUrlsOnExit = false, WorkspaceMode = "Advanced", Language = language, WindowWidth = width, WindowHeight = Height,
            AutomaticUpdateChecks = false, ToolbarLayouts = toolbarLayouts
        }.SaveConfig(profile);
        BooruComponentDispatcher.RecordPhase($"seeded shell ({width} DIP, {language}): seeding archive profile");
        await RateAndTagWindowFixture.SeedAsync(profile, thread);

        BooruComponentDispatcher.RecordPhase($"seeded shell ({width} DIP, {language}): creating session host and MainWindow");
        await using DesktopSessionHost host = new(profile, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(host)
        {
            Classes = { MotionPolicy.OffClass }, ProfileRegistryPath = Path.Combine(root, "profiles.json")
        };
        try
        {
            BooruComponentDispatcher.RecordPhase($"seeded shell ({width} DIP, {language}): showing MainWindow and waiting startup restore");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
            Assert.Equal(DesktopSessionState.Ready, host.State);
            BooruReviewTestPlatform.Resize(window, width);
            BooruComponentDispatcher.RecordPhase($"seeded shell ({width} DIP, {language}): waiting idle rows");
            await HiddenShellAndPreferenceFlushTests.WaitIdleRowsAsync(window);
            await exercise(window, thread, media.Snapshot);
        }
        finally
        {
            BooruComponentDispatcher.RecordPhase($"seeded shell ({width} DIP, {language}): disposing MainWindow and session host");
        }
    }

    private static Task AuditShellAsync(int width, string language, Action<Window, string, string> audit) =>
        WithSeededShellAsync(width, language, async (window, thread, snapshot) =>
    {
        DesktopSessionHost host = window.SessionHost;
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Downloads");
        Navigate(WorkspacePage.Downloads);
        DownloadWindowFixture downloads = new(window, host);
        downloads.ShowThreads([DownloadWindowFixture.Thread(1)]);
        downloads.Select(1);
        ToggleButton details = Find<ToggleButton>(window, "DetailsToggleButton");
        if (DetailsOpen()) Click(details);
        Layout(window, $"clip audit ({width} DIP, {language}): Downloads · Details zu");
        Assert.False(DetailsOpen());
        audit(window, "Downloads", "Details zu");
        Click(details);
        Layout(window, $"clip audit ({width} DIP, {language}): Downloads · Details offen");
        Assert.True(DetailsOpen(), $"Downloads at {width} DIP, rows={window.UrlList.Count}, applying={window.SessionRowsApplying}, " +
            $"selected=[{string.Join(",", window.SelectedThreadsForTests().Select(row => row.WatchId))}], " +
            $"toggle enabled={details.IsEffectivelyEnabled}, checked={details.IsChecked}");
        audit(window, "Downloads", "Details offen");
        Click(details);
        downloads.ShowThreads([]);

        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Archive · navigating and waiting thread list");
        Navigate(WorkspacePage.Archive);
        ArchivePage archive = window.ArchivePage;
        archive.ArchiveLayoutPreference = "List";
        ListBox threadsList = Find<ListBox>(archive, "ArchiveThreads");
        await BooruTestSupport.WaitAsync(() => !archive.IsBusy && threadsList.Items.Count > 0, "the populated archive list");
        audit(window, "Archiv", "Threadliste");
        Control results = Find<Control>(archive, "ArchiveResultsSurface");
        Assert.InRange(threadsList.TranslatePoint(default, results)!.Value.Y, 0, 1);
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Archive · loading thread");
        await archive.LoadThreadAsync(thread.Summary.Id, preparedThread: thread).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Archive · waiting media load");
        await archive.MediaLoadTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
        Assert.Equal(thread.Summary.Id, archive.CurrentThread?.Summary.Id);
        archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = false, WideSidebarAutoOpen = false });
        audit(window, "Archiv", "Posts · Medienleiste zu");

        archive.ApplyReaderMediaPreferences(archive.ReaderMedia with
        {
            Sidebar = true, SidebarAlways = true, SidebarRight = true,
            SidebarWidth = ReaderDisplayPreferences.MediaSidebarWidthMinimum
        });
        TabControl tabs = Find<TabControl>(archive, "ArchiveContentTabs");
        tabs.SelectedItem = Find<TabItem>(archive, "ArchiveMediaTab");
        Layout(window, $"clip audit ({width} DIP, {language}): Archive · Gespeicherte Medien · Medienleiste offen");
        Assert.True(archive.ReaderPostsInBackground);
        Assert.True(archive.IsMediaSidebarShown);
        audit(window, "Archiv", "Gespeicherte Medien · Medienleiste offen");

        tabs.SelectedIndex = 0;
        archive.ArchiveSplitPreference = Config.ArchiveSplitWidthMaximum;
        Layout(window, $"clip audit ({width} DIP, {language}): Archive · breite Threadliste");
        if (archive.CanToggleThreadList)
        {
            Assert.True(archive.IsMediaSidebarShown);
            Assert.True(archive.IsMediaSidebarAtBottom);
        }
        audit(window, "Archiv", "Posts · breite Threadliste · Medienleiste "
            + (archive.IsMediaSidebarAtBottom ? "unten" : archive.IsMediaSidebarShown ? "offen" : "eingeklappt"));
        if (width == 1280)
        {
            ActionToolBar toolbar = Find<ActionToolBar>(archive, "ReaderToolbar");
            // Exercise width-driven overflow even when compact labels in this locale would all fit.
            Button gallery = Find<Button>(archive, "ArchiveOpenGallery"), reader = Find<Button>(archive, "ArchiveReadPosts");
            gallery.MinWidth = reader.MinWidth = 240;
            Layout(window, $"clip audit ({width} DIP, {language}): Archive · ReaderToolbar forced overflow");
            ToggleButton more = Assert.IsType<ToggleButton>(toolbar.More);
            Panel overflow = Assert.IsAssignableFrom<Panel>(toolbar.OverflowHost);
            Popup popup = Assert.IsAssignableFrom<Panel>(more.Parent).Children.OfType<Popup>().Single();
            Control[] inline = toolbar.DirectHost!.Children.Where(item => item.IsEffectivelyVisible).ToArray();
            Control[] entries = overflow.Children.Where(item => item.IsVisible).ToArray();
            Assert.NotEmpty(inline);
            Assert.NotEmpty(entries);
            BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Archive · clicking ReaderToolbar more");
            ContextGestures.Click(more);
            try
            {
                audit(window, "Archiv", "Posts · breite Threadliste · Werkzeugleistenmenü offen");
                Assert.True(popup.IsOpen);
                Assert.True(overflow.IsEffectivelyVisible);
                Assert.Equal(inline, toolbar.DirectHost.Children.Where(item => item.IsEffectivelyVisible));
                Assert.Equal(entries, overflow.Children.Where(item => item.IsEffectivelyVisible));
            }
            finally
            {
                more.IsChecked = false;
                gallery.ClearValue(Layoutable.MinWidthProperty);
                reader.ClearValue(Layoutable.MinWidthProperty);
            }
        }
        if (archive.CanToggleThreadList)
        {
            archive.ArchiveThreadListHiddenPreference = true;
            Layout(window, $"clip audit ({width} DIP, {language}): Archive · Threadliste zu");
            Assert.True(archive.IsThreadListHiddenBySwitch);
            Assert.True(archive.IsMediaSidebarShown);
            audit(window, "Archiv", "Posts · Threadliste zu · Medienleiste offen");
            archive.ArchiveThreadListHiddenPreference = false;
        }

        // The narrow reader switches to its native back path. At the two wider sizes the Threads control must fit.
        Layout(window, $"clip audit ({width} DIP, {language}): Archive · restoring thread list");
        ToggleButton threads = Find<ToggleButton>(archive, "ArchiveThreadListToggle");
        Assert.Equal(archive.CanToggleThreadList, threads.IsEffectivelyVisible);
        if (archive.CanToggleThreadList) Assert.True(threads.Bounds.Width > 0);
        tabs.SelectedItem = Find<TabItem>(archive, "ArchiveMediaTab");
        Assert.True(archive.ReaderPostsInBackground);
        audit(window, "Archiv", "Gespeicherte Medien");
        archive.SelectAllMedia();
        Layout(window, $"clip audit ({width} DIP, {language}): Archive · Medienauswahl");
        Assert.True(Find<Control>(archive, "ArchiveMediaSelectionStrip").IsEffectivelyVisible);
        audit(window, "Archiv", "Medienauswahl");
        archive.ClearMediaSelection();
        tabs.SelectedIndex = 0;
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Archive · opening Tag-Modus");
        await archive.OpenThreadTagsAsync(thread.Summary.Id).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
        Layout(window, $"clip audit ({width} DIP, {language}): Archive · Tag-Modus");
        Assert.True(Find<Control>(archive, "ReaderTagBar").IsEffectivelyVisible);
        audit(window, "Archiv", "Tag-Modus");
        await archive.OpenThreadTagsAsync(thread.Summary.Id).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);

        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Media");
        Navigate(WorkspacePage.Media);
        MediaPage library = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await library.BuildTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
        await BooruTestSupport.WaitAsync(() => library.Grid.ItemCount > 0, "the archived image in the library");
        audit(window, "Medien", "Bibliothek");
        library.Grid.SelectedIndex = 0;
        Layout(window, $"clip audit ({width} DIP, {language}): Media · Auswahl");
        Assert.Contains(library.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Name == "MediaSelectionStatus" && text.IsEffectivelyVisible && text.Bounds.Width > 0);
        audit(window, "Medien", "Auswahl");

        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Tagging");
        TagQueueItem queueItem = Assert.IsType<TagQueueItem>(
            TagQueueItem.From(Assert.Single(GallerySelection.Build(thread, [snapshot]).Entries), DateTimeOffset.UnixEpoch));
        await host.EnqueueTagQueueAsync([queueItem]).WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
        Assert.True(window.ShowTaggingPage());
        TaggingPage tagging = Assert.IsType<TaggingPage>(window.TaggingPage);
        await BooruTestSupport.WaitAsync(() => !tagging.IsBusy && tagging.Queue.Count == 1, "the archived image in the tag queue");
        Layout(window, $"clip audit ({width} DIP, {language}): Tagging · Warteschlange");
        audit(window, "Tagging", "Warteschlange");
        Assert.DoesNotContain(tagging.Header.GetVisualDescendants().OfType<Control>(), child => child.Name == "TaggingTitle");
        Assert.Equal(0, tagging.StartButton.TranslatePoint(default, tagging.Header)!.Value.X, precision: 1);
        Assert.Equal("0/1", tagging.ProgressText.Text);
        double panelRight = tagging.PanelToggle.TranslatePoint(new Point(tagging.PanelToggle.Bounds.Width, 0), tagging.Header)!.Value.X;
        Assert.InRange(panelRight, tagging.Header.Bounds.Width - 1, tagging.Header.Bounds.Width + 1);
        StackPanel queueActions = tagging.Actions;
        Button[] actions = queueActions.Children.OfType<Button>().ToArray();
        Assert.Equal(3, actions.Length);
        Assert.Equal(tagging.QueueOverflowCount > 0, tagging.SelectionMoreButton.IsEffectivelyVisible);
        var queueCommands = new Dictionary<Button, string>
        {
            [tagging.GroupManageButton] = "tagging.toolbar.groups",
            [tagging.ClearDoneButton] = "tagging.clear-done",
            [tagging.ClearButton] = "tagging.clear",
        };
        Assert.All(actions, action => Assert.NotEqual(action.IsEffectivelyVisible, tagging.IsQueueOverflowed(action)));
        string[] overflowIds = actions.Where(tagging.IsQueueOverflowed).Select(action => queueCommands[action]).Order().ToArray();
        Assert.Equal(tagging.QueueOverflowCount, overflowIds.Length);
        if (overflowIds.Length != 0)
        {
            BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Tagging · clicking overflow menu");
            ContextGestures.Click(tagging.SelectionMoreButton);
            ContextMenu menu = Assert.IsType<ContextMenu>(tagging.OpenSelectionMenu);
            try
            {
                Assert.True(menu.IsOpen);
                MenuItem[] entries = menu.Items.OfType<MenuItem>().Where(item => item.Tag is string id && queueCommands.ContainsValue(id)).ToArray();
                Assert.Equal(overflowIds, entries.Select(item => (string)item.Tag!).Order());
                Assert.All(entries, item => Assert.True(item.IsEffectivelyVisible && item.Bounds.Width > 0, item.Tag as string));
            }
            finally { menu.Close(); }
        }
        Rect slot = new Rect(tagging.Header.Bounds.Size).Inflate(1);
        Rect[] groups = tagging.Header.Children.Where(group => group.IsEffectivelyVisible)
            .Select(group => new Rect(group.TranslatePoint(default, tagging.Header)!.Value, group.Bounds.Size)).ToArray();
        for (int i = 0; i < groups.Length; i++)
        {
            Assert.True(slot.Contains(groups[i]), $"Tagging group {groups[i]} leaves the {tagging.Header.Bounds.Width} DIP slot.");
            Assert.DoesNotContain(groups.Skip(i + 1), group => group.Intersects(groups[i]));
        }
        if (width == 1920)
        {
            bool panelEnabled = tagging.PanelToggle.IsChecked == true;
            if (panelEnabled) tagging.TogglePanel();
            try
            {
                Layout(window, $"clip audit ({width} DIP, {language}): Tagging · Seitenleiste zu");
                Assert.False(tagging.IsPanelShown);
                Assert.False(tagging.SelectionMoreButton.IsEffectivelyVisible);
                Assert.All(actions, action =>
                {
                    Assert.True(action.IsEffectivelyVisible);
                    Assert.True(Assert.IsAssignableFrom<IconLabel>(action.Content).ShowLabel);
                });
                audit(window, "Tagging", "Warteschlange · Seitenleiste zu");
            }
            finally { if (panelEnabled) tagging.TogglePanel(); }
        }
        Assert.True(tagging.SelectKey(queueItem.Key));
        Layout(window, $"clip audit ({width} DIP, {language}): Tagging · Auswahl");
        Assert.True(tagging.SelectionBar.IsEffectivelyVisible);
        audit(window, "Tagging", "Auswahl");
        tagging.RestoreViewMode(TaggingViewMode.Grid);
        audit(window, "Tagging", "Raster");
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Rules");
        Navigate(WorkspacePage.Rules);
        audit(window, "Regeln", "Übersicht");
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Sources");
        Navigate(WorkspacePage.Sources);
        audit(window, "Quellen", "Übersicht");
        foreach (StatusSegment segment in Enum.GetValues<StatusSegment>())
        {
            BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Status · {segment}");
            Assert.True(window.ShowStatus(segment));
            Assert.Equal(segment, window.StatusSegmentSelected);
            audit(window, "Status", segment.ToString());
        }
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP, {language}): Settings");
        Navigate(WorkspacePage.Settings);
        audit(window, "Einstellungen", "Übersicht");

        void Navigate(WorkspacePage page)
        {
            Click(Find<Button>(window, page + "NavigationButton"));
            Assert.Equal(page, window.SelectedPage);
        }

        bool DetailsOpen() => Find<Control>(window, "WorkspaceInspector").IsEffectivelyVisible;
    });

    private static async Task AuditBooruAsync(int width, Action<Window, string, string> audit)
    {
        BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP): Booru · activating");
        BooruUiHarness harness = new();
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = width, Height = Height, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            await page.ActivateAsync().WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
            page.ShowQuery("fixture");
            audit(window, "Booru", "Suchentwurf");
            Assert.Equal(0, harness.ProviderRequests);
        }
        finally
        {
            BooruComponentDispatcher.RecordPhase($"clip audit ({width} DIP): Booru · closing window");
            window.Close();
        }
    }

    [Fact]
    public void FindsClippingOverlapAndUnexplainedEllipsisWhileAllowingScrollContent() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button clipped = new() { Name = "Clipped", Content = "Clipped", Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        Button scrolled = new() { Name = "Scrolled", Content = "Scrolled", Width = 120 };
        Button first = new() { Name = "First", Content = "First", Width = 80 };
        Button second = new() { Name = "Second", Content = "Second", Width = 80, Margin = new Thickness(-18, 0, 0, 0) };
        Button undersized = new() { Name = "Undersized", Classes = { "bar-icons-only" }, Width = 16, Height = 16, MinWidth = 0, MinHeight = 0 };
        TextBlock trimmed = new() { Name = "Trimmed", Text = new string('W', 48), Width = 80, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        StackPanel root = new()
        {
            Children =
            {
                new Border { Width = 60, ClipToBounds = true, Child = clipped },
                new ScrollViewer { Width = 60, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = scrolled },
                new StackPanel { Orientation = Orientation.Horizontal, Children = { first, second } },
                trimmed,
                undersized
            }
        };
        Window window = new() { Width = 360, Height = 360, Content = root };
        try
        {
            window.Show();
            Layout(window, "clip guard synthetic fixture");
            List<VisualClipGuard.Finding> results = [];
            VisualClipGuard.Inspect(window, results.Add);
            Assert.Contains(results, finding => finding.Path.EndsWith("/Clipped") && finding.Kind == "Clip" && finding.Excess > 1);
            Assert.Contains(results, finding => finding.Path.EndsWith("/Second ↔ First") && finding.Kind == "Überlappung");
            Assert.Contains(results, finding => finding.Path.EndsWith("/Trimmed") && finding.Kind == "Ellipsis ohne Tooltip");
            Assert.Contains(results, finding => finding.Path.EndsWith("/Undersized") && finding.Kind == "Werkzeugleistenbutton unter Mindestmaß");
            Assert.DoesNotContain(results, finding => finding.Path.Contains("/Scrolled"));

            ToolTip.SetTip(trimmed, trimmed.Text);
            results.Clear();
            VisualClipGuard.Inspect(window, results.Add);
            Assert.DoesNotContain(results, finding => finding.Path.EndsWith("/Trimmed"));
        }
        finally { window.Close(); }
    });

    private static T Find<T>(Control owner, string name) where T : Control =>
        Assert.IsAssignableFrom<T>(owner.FindControl<Control>(name));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal static void Layout(Window window, string? step = null)
    {
        string prefix = string.IsNullOrEmpty(step) ? "window layout" : step;
        BooruComponentDispatcher.RecordPhase($"{prefix} · draining UI jobs (1)");
        BooruComponentDispatcher.DrainJobs();
        BooruComponentDispatcher.RecordPhase($"{prefix} · updating layout (1)");
        window.UpdateLayout();
        BooruComponentDispatcher.RecordPhase($"{prefix} · draining UI jobs (2)");
        BooruComponentDispatcher.DrainJobs();
        BooruComponentDispatcher.RecordPhase($"{prefix} · updating layout (2)");
        window.UpdateLayout();
        BooruComponentDispatcher.RecordPhase($"{prefix} · ticking headless render timer");
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }
}
