using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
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

    [Fact]
    public void EmbeddedReaderKeepsItsToolbarAndOverflowReachableAcrossResizes() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        try
        {
            await WithSeededShellAsync(1280, "en", async (window, thread, _) =>
            {
                Click(Find<Button>(window, "ArchiveNavigationButton"));
                Assert.Equal(WorkspacePage.Archive, window.SelectedPage);
                ArchivePage archive = window.ArchivePage;
                archive.ArchiveLayoutPreference = "List";
                ListBox threads = Find<ListBox>(archive, "ArchiveThreads");
                await BooruTestSupport.WaitAsync(() => !archive.IsBusy && threads.Items.Count > 0, "the populated archive list");
                archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = false });
                await archive.LoadThreadAsync(thread.Summary.Id, preparedThread: thread).WaitAsync(Deadline);
                await archive.MediaLoadTask.WaitAsync(Deadline);
                Find<TabControl>(archive, "ArchiveContentTabs").SelectedIndex = 0;
                ListBox posts = Find<ListBox>(archive, "ArchivePosts");
                await BooruTestSupport.WaitAsync(() => posts.Items.Count > 0, "the archived posts");
                posts.SelectedIndex = 0;

                ActionToolBar bar = Find<ActionToolBar>(archive, "ReaderToolbar");
                StackPanel header = Find<StackPanel>(archive, "ReaderHeaderRows");
                Button copy = Find<Button>(archive, "ReaderCopyPostLink");
                Button archiveMenu = Find<Button>(archive, "ArchiveReaderPageMenu");
                output.WriteLine(TableHeader);
                foreach (int width in new[] { 1280, 940, 760, 940, 1280 })
                {
                    BooruReviewTestPlatform.Resize(window, width);
                    Layout(window);
                    Assert.Equal(width, window.ClientSize.Width, precision: 1);
                    Assert.True(archive.ReaderShowsPosts);
                    Assert.True(bar.IsEffectivelyVisible && bar.Bounds.Width > 0);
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
                        item => Assert.NotEqual(direct.Contains(item), entries.Contains(item)));

                    if (width is 760 or 940)
                    {
                        Assert.True(more.IsEffectivelyVisible);
                        Assert.Contains(copy, entries);
                        Assert.Contains(archiveMenu, entries);
                    }
                    else Assert.Contains(copy, direct);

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
                        ContextGestures.Click(more);
                        try
                        {
                            Assert.True(popup.IsOpen);
                            Assert.Equal(direct, inline.Children.Where(item => item.IsEffectivelyVisible));
                            Assert.Equal(entries, menu.Children.Where(item => item.IsEffectivelyVisible));
                            Assert.All(entries, item => Assert.True(item.Bounds.Width > 0 && item.Bounds.Height > 0, item.Name));
                            CheckClips("Posts · Werkzeugleistenmenü offen");
                        }
                        finally { more.IsChecked = false; }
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
            }, withPostLinks: true);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    }, timeout: CaseDeadline);

    [Theory]
    [InlineData(640)]
    [InlineData(800)]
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
            await WithSeededShellAsync(width, "de", async (window, thread, _) =>
            {
                Navigate(WorkspacePage.Archive);
                ArchivePage archive = window.ArchivePage;
                archive.ArchiveLayoutPreference = "List";
                ListBox threads = Find<ListBox>(archive, "ArchiveThreads");
                await BooruTestSupport.WaitAsync(() => !archive.IsBusy && threads.Items.Count > 0, "the populated archive list");
                RenderToolbar(Find<ActionToolBar>(archive, "ArchiveResultActions"));
                ToggleButton filters = Find<ToggleButton>(archive, "ArchiveFilters");
                filters.IsChecked = true;
                RenderToolbar(Find<Control>(archive, "ArchiveFilterSurfaceHeader"));
                filters.IsChecked = false;

                await archive.LoadThreadAsync(thread.Summary.Id, preparedThread: thread).WaitAsync(Deadline);
                await archive.MediaLoadTask.WaitAsync(Deadline);
                RenderToolbar(Find<ActionToolBar>(archive, "ReaderToolbar"));

                Navigate(WorkspacePage.Media);
                MediaPage library = Assert.IsType<MediaPage>(window.MediaPageForTests);
                await library.BuildTask.WaitAsync(Deadline);
                await BooruTestSupport.WaitAsync(() => library.Grid.ItemCount > 0, "the archived image in the library");
                RenderToolbar(library.ToolbarRow);

                await window.OpenGalleryAsync(thread.Summary.Id).WaitAsync(Deadline);
                ContentControl galleryHost = Find<ContentControl>(window, "GalleryHost");
                await BooruTestSupport.WaitAsync(() => galleryHost.Content is GalleryViewer, "the populated gallery");
                GalleryViewer viewer = Assert.IsType<GalleryViewer>(galleryHost.Content);
                RenderToolbar(Assert.Single(viewer.GetVisualDescendants().OfType<GalleryToolbarPanel>()));

                void Navigate(WorkspacePage page)
                {
                    Click(Find<Button>(window, page + "NavigationButton"));
                    Assert.Equal(page, window.SelectedPage);
                }

                void RenderToolbar(Control toolbar)
                {
                    Layout(window);
                    Assert.Equal(width, window.ClientSize.Width, precision: 1);
                    Assert.True(toolbar.IsEffectivelyVisible, toolbar.Name);
                    Assert.True(toolbar.Bounds.Width > 0 && toolbar.Bounds.Height > 0, toolbar.Name);
                }
            }, layouts);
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
            Layout(window);
            Assert.Equal(width, window.ClientSize.Width, precision: 1);
            Assert.Equal(language, Texts.Language);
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

    private static async Task WithSeededShellAsync(int width, string language,
        Func<MainWindow, ArchivedThreadView, MediaAssetSnapshot, Task> exercise, bool withPostLinks = false, string toolbarLayouts = "")
