using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>WV3 (plan AP5 §1.5): the reader rows of <see cref="WorkViewPolicy"/> and their registration in ArchivePage.axaml.</summary>
[Collection("Localization")]
public sealed class ReaderWorkViewTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Wv = "using:MeowChan.Desktop.WorkViews";
    private static readonly string[] ReaderBars = ["ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions"];

    private static WorkViewEntry[] ReaderRows() => WorkViewPolicy.Entries.Where(entry => entry.Page == WorkViewPage.Reader).ToArray();

    private static XElement Page() => XDocument.Load(Root("Desktop/Views/Archive/ArchivePage.axaml")).Root!;

    private static XElement Bar(string name) => Page().Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);

    private static string? Id(XElement element) => (string?)element.Attribute(XName.Get("WorkViewElement.Id", Wv));

    private static XElement[] Items(XElement bar) => bar.Elements().Where(element => !element.Name.LocalName.EndsWith(".Styles", StringComparison.Ordinal)).ToArray();

    [Fact]
    public void EveryReaderBarItemIsRegisteredAndTheViewGroupDocksToTheRight()
    {
        foreach (string name in ReaderBars)
        {
            XElement bar = Bar(name);
            Assert.Equal("True", (string?)bar.Attribute("PrioritizedOverflow"));
            XElement[] items = Items(bar);
            Assert.NotEmpty(items);
            foreach (XElement item in items.SelectMany(item => item.Name.LocalName == "SidebarToggleGroup" ? item.Elements() : [item]))
            {
                string label = name + "/" + (string?)item.Attribute(X + "Name");
                string id = Id(item) ?? throw new Xunit.Sdk.XunitException(label + " has no wv:WorkViewElement.Id.");
                Assert.Equal(id.StartsWith("archive.header.", StringComparison.Ordinal) ? WorkViewPage.Archive : WorkViewPage.Reader,
                    WorkViewPolicy.Get(id).Page);
                XAttribute? overflow = item.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == "ToolBar.OverflowMode");
                if (id == "reader.toolbar.fullscreen") Assert.Equal("Never", overflow?.Value);
                else Assert.Null(overflow);
            }
        }
        XElement readerToolbar = Bar("ReaderToolbar");
        XNamespace toolbarNamespace = readerToolbar.Name.Namespace;
        XElement[] toolbar = Items(readerToolbar);
        XElement[] viewGroup = toolbar.Where(item => (bool?)item.Attribute(toolbarNamespace + "ActionToolBar.End") == true
            || (string?)item.Attribute(toolbarNamespace + "ActionToolBar.PanelSlot") == "Right").ToArray();
        Assert.Equal(new[] { "ArchiveReaderPageMenu", "ReaderUnreadReturn", "ArchiveHistoryBack", "ArchiveHistoryForward",
            "ArchiveReaderFullscreen", "ReaderSidebarToggles" }, viewGroup.Select(item => (string?)item.Attribute(X + "Name")));
        Assert.Equal(new[] { "reader.toolbar.thread-list", "reader.toolbar.media-sidebar" }, viewGroup[^1].Elements().Select(Id));
        Assert.Equal(viewGroup, toolbar.TakeLast(viewGroup.Length));
        Assert.NotNull(Assert.Single(viewGroup.Select(item => (int?)item.Attribute(toolbarNamespace + "ActionToolBar.Group")).Distinct()));
    }

    [Fact]
    public void SidebarGroupStaysInlineAndTheArchiveMenuUsesReaderOverflow()
    {
        // The containing group owns placement. It stays on the toolbar and gives up its labels before either switch.
        XElement group = Assert.Single(ReaderBars.SelectMany(name => Items(Bar(name)))
            .Where(item => item.Name.LocalName == "SidebarToggleGroup"));
        Assert.Equal("SidebarToggleGroup", group.Name.LocalName);
        Assert.Equal("Never", group.Attributes().Single(attribute => attribute.Name.LocalName == "ToolBar.OverflowMode").Value);
        Assert.All(group.Elements(), segment => Assert.All(WorkViewSetting.All,
            view => Assert.Equal(Presence.Required, WorkViewPolicy.Resolve(Id(segment)!, view))));
        WorkViewEntry archiveMenu = WorkViewPolicy.Get("archive.header.reader-menu");
        Assert.All(WorkViewSetting.All, view =>
        {
            Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve(archiveMenu.Id, view));
            Assert.False(ToolbarCustomization.IsCustomizable(archiveMenu, view));
        });
    }

    [Theory]
    [InlineData(820, true)]
    [InlineData(280, false)]
    public void ArchiveSidebarKeepsItsFactsAndActionsBelowAResponsiveHeader(int width, bool singleRow) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        const string dimensions = "2001×3000";
        string fileName = "wide-example-" + new string('W', 100) + ".jpg";
        ReaderMediaSidebar sidebar = new();
        sidebar.Describe("No. 22486939", fileName, dimensions, canOpen: true, threadPosition: new(3, 37, false), savedBytes: 500 * 1024);
        sidebar.ConfigureFavorite(() => true, () => true, () => Task.CompletedTask);
        Window window = new() { Content = sidebar, Width = width, Height = 480, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Settle();
            Control header = Find<Control>("ReaderMediaSidebarHeaderRow");
            TextBlock title = Find<TextBlock>("ReaderMediaSidebarHeading");
            TextBlock file = Find<TextBlock>("ReaderMediaSidebarMeta");
            TextBlock position = Find<TextBlock>("ReaderMediaSidebarPosition");
            Button open = Find<Button>("ReaderMediaSidebarOpen");
            ToggleButton info = Find<ToggleButton>("ReaderMediaSidebarInfoToggle");
            Control facts = Find<Control>("ReaderMediaSidebarFacts");
            Control actions = Find<Control>("ReaderMediaSidebarInfoBar");
            Control card = Find<Control>("ReaderMediaSidebarCard");

            Assert.Equal(Texts.T("reader.sidebar.title"), AutomationProperties.GetName(sidebar));
            Assert.Contains(open, header.GetVisualDescendants());
            Assert.Contains(title, header.GetVisualDescendants());
            SidePanelDesignTests.AssertCompactHeader(sidebar);
            // W112-72, Fable variant A §§2.1–2.2: “Einzeilig, sobald es mit Icon-Knöpfen passt”; dimensions belong to the facts.
            Rect filename = BoundsIn(file, header), index = BoundsIn(position, header), gallery = BoundsIn(open, header);
            if (singleRow)
            {
                Assert.Equal(WorkspaceMetrics.InputHeight, header.Bounds.Height);
                Assert.Equal(WorkspaceMetrics.Space8, filename.Top);
                Assert.Equal(gallery.Center.Y, filename.Center.Y, 0.5);
                Assert.True(BoundsIn(title, header).Right <= index.Left);
            }
            else
            {
                Assert.Equal(WorkspaceMetrics.InputHeight, Math.Min(filename.Top, index.Top));
                Assert.Equal(Math.Max(filename.Bottom, index.Bottom), header.Bounds.Height);
                Assert.True(gallery.Bottom <= filename.Top);
            }
            Assert.Equal(filename.Top, index.Top, 0.5);
            Assert.True(index.Right <= filename.Left);
            Assert.True(gallery.Right <= header.Bounds.Width);
            Assert.Contains("…", file.Text);
            Assert.EndsWith(".jpg · 500 KiB", file.Text);
            Assert.Contains(fileName, ToolTip.GetTip(file)?.ToString());

            // Variant A §3 docks the actions and facts below the card and lets Info collapse just the facts.
            Assert.True(BoundsIn(card, sidebar).Bottom <= BoundsIn(actions, sidebar).Top);
            Assert.True(BoundsIn(actions, sidebar).Bottom <= BoundsIn(facts, sidebar).Top);
            Assert.Contains(facts.GetVisualDescendants().OfType<SelectableTextBlock>(), value => value.IsEffectivelyVisible && value.Text == dimensions);
            int galleryClicks = 0;
            open.Click += (_, _) => galleryClicks++;
            Click(open);
            Assert.Equal(1, galleryClicks);
            Click(info);
            Assert.False(facts.IsEffectivelyVisible);
            Assert.True(actions.IsEffectivelyVisible);
            Click(info);
            Assert.True(facts.IsEffectivelyVisible);
        }
        finally { window.Close(); }

        T Find<T>(string id) where T : Control => SidePanelDesignTests.ById<T>(sidebar, id);
        static Rect BoundsIn(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);
        void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        void Click(Button button)
        {
            Point point = BoundsIn(button, window).Center;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Settle();
        }
    });

    // Every reader row backed by a control is registered exactly once in the page (orphan check of the work-views smoke, statically).
    [Fact]
    public void EveryReaderRowHasItsControlInTheReaderPage()
    {
        string[] ids = Page().Descendants().Select(Id).OfType<string>().Where(id => id.StartsWith("reader.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ReaderRows().Select(entry => entry.Id).Order(StringComparer.Ordinal), ids.Order(StringComparer.Ordinal));
    }

    // Owner defaults keep navigation, reading state, errors and tabs on the surface.
    [Fact]
    public void WayBackStateErrorsAndDataAreNeverReduced()
    {
        string[] required =
        [
            "reader.header.back", "reader.toolbar.close", "reader.toolbar.fullscreen", "reader.toolbar.unread-return",
            "reader.toolbar.gallery-return", "reader.toolbar.media-return", "reader.toolbar.skip-unavailable",
            "reader.status.capture", "reader.status.follow-live", "reader.status.new-posts", "reader.status.show-new-posts",
            "reader.status.group-availability", "reader.media.rating-error"
        ];
        foreach (string id in required)
            Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Required, WorkViewPolicy.Resolve(id, view)));
        foreach (string id in new[] { "reader.status.capture", "reader.status.follow-live", "reader.status.new-posts", "reader.media.rating-error" })
            Assert.True(WorkViewPolicy.Get(id).Safety, id);
        foreach (string tab in new[] { "reader.toolbar.thread", "reader.tabs.posts", "reader.tabs.media", "reader.tabs.references" })
            Assert.All(WorkViewSetting.All, view => Assert.True(WorkViewPolicy.OnSurface(WorkViewPolicy.Resolve(tab, view)), tab));
        // Reducing means moving (R1): no reader row leaves its surface, everything not on the bar sits under its "More".
        Assert.DoesNotContain(ReaderRows(), entry => WorkViewSetting.All.Any(view => entry.For(view) == Presence.Hidden));
    }

    [Fact]
    public void ViewsFollowThePlanMatrix()
    {
        (string Id, Presence Barebones, Presence Simple, Presence Advanced)[] matrix =
        [
            ("reader.toolbar.gallery", Presence.Direct, Presence.Direct, Presence.Direct),
            ("reader.toolbar.read", Presence.Direct, Presence.Direct, Presence.Direct),
            ("reader.toolbar.media-sidebar", Presence.Required, Presence.Required, Presence.Required),
            ("reader.toolbar.thread-list", Presence.Required, Presence.Required, Presence.Required),
            ("reader.toolbar.find", Presence.Direct, Presence.Direct, Presence.Direct),
            ("reader.toolbar.copy-post-link", Presence.Direct, Presence.Direct, Presence.Direct),
            ("reader.toolbar.tags", Presence.Overflow, Presence.Overflow, Presence.Overflow),
            ("reader.toolbar.thread-favorite", Presence.Overflow, Presence.Overflow, Presence.Overflow),
            ("reader.toolbar.thread-info", Presence.Overflow, Presence.Overflow, Presence.Overflow),
            ("reader.toolbar.thread-day", Presence.Overflow, Presence.Overflow, Presence.Overflow),
            ("reader.toolbar.settings", Presence.Direct, Presence.Direct, Presence.Direct),
            ("reader.toolbar.export", Presence.Overflow, Presence.Overflow, Presence.Overflow),
            ("reader.toolbar.fullscreen", Presence.Required, Presence.Required, Presence.Required),
            ("reader.toolbar.thread", Presence.Direct, Presence.Direct, Presence.Direct),
            ("reader.media.sort", Presence.Direct, Presence.Direct, Presence.Direct),
            ("reader.media.layout-tiles", Presence.Overflow, Presence.Direct, Presence.Direct),
            ("reader.media.layout-table", Presence.Overflow, Presence.Direct, Presence.Direct),
            ("reader.media.favorites-filter", Presence.Overflow, Presence.Direct, Presence.Direct),
            ("reader.media.rating-filter", Presence.Overflow, Presence.Direct, Presence.Direct),
            ("reader.media.columns", Presence.Overflow, Presence.Overflow, Presence.Direct),
            ("reader.media.version-scope", Presence.Overflow, Presence.Overflow, Presence.Direct),
            ("reader.media.thread-media-menu", Presence.Overflow, Presence.Direct, Presence.Direct),
            ("reader.media.selection.gallery", Presence.Required, Presence.Required, Presence.Required),
            ("reader.media.edit-rating", Presence.Required, Presence.Required, Presence.Required),
        ];
        foreach (var row in matrix)
        {
            WorkViewEntry entry = WorkViewPolicy.Get(row.Id);
            Assert.Equal((row.Barebones, row.Simple, row.Advanced), (entry.Barebones, entry.Simple, entry.Advanced));
        }
    }

    // R6: an active favourites or rating filter, or the latest-versions-only scope, stays on the bar in Barebones.
    [Fact]
    public void ActiveMediaFiltersStayOnTheBar()
    {
        // Policy only: a registered control here would join the window-wide id registry from a test thread.
        foreach (string id in new[] { "reader.media.favorites-filter", "reader.media.rating-filter", "reader.media.version-scope" })
        {
            Assert.Equal(OverflowMode.Always, WorkViewPresenter.ToolBarMode(WorkViewPolicy.Resolve(id, WorkView.Barebones)));
            Assert.Equal(OverflowMode.AsNeeded, WorkViewPresenter.ToolBarMode(WorkViewPolicy.Resolve(id, WorkView.Barebones, nonDefaultState: true)));
        }
    }

    // FLK-01: at T4 the width-dependent actions leave from the end of the keep-visible order.
    [Fact]
    public void ToolbarKeepVisibleOrderIsTheOverflowOrderAndEndsWithTheRarelyUsedActions()
    {
        IReadOnlyList<string> order = WorkViewPolicy.ReaderToolbarKeepVisibleOrder;
        Assert.Equal(order.Count, order.Distinct().Count());
        WorkViewEntry[] tools = ReaderRows().Where(entry => entry.Id.StartsWith("reader.toolbar.", StringComparison.Ordinal)
            && entry.Barebones != Presence.Required).ToArray();
        Assert.Equal(order.Order(StringComparer.Ordinal), tools.Select(entry => entry.Id).Order(StringComparer.Ordinal));
        Assert.Equal(order, tools.OrderBy(entry => entry.OverflowOrder).Select(entry => entry.Id));
        Assert.All(tools, entry => Assert.True(entry.OverflowOrder > 0, entry.Id));
        Assert.Equal(["reader.toolbar.copy-post-link", "reader.toolbar.history-forward", "reader.toolbar.history-back", "reader.toolbar.settings", "reader.toolbar.thread",
                "reader.toolbar.find", "reader.toolbar.read", "reader.toolbar.gallery"],
            order.Where(id => WorkViewPolicy.Get(id).Advanced == Presence.Direct).Reverse());
        Assert.DoesNotContain("reader.toolbar.fullscreen", order);
        Assert.DoesNotContain("reader.toolbar.view", order);
        Assert.DoesNotContain("reader.toolbar.capture", order);
        // Required tool rows never take part in the width race.
        Assert.All(ReaderRows().Where(entry => entry.Id.StartsWith("reader.toolbar.", StringComparison.Ordinal) && !tools.Contains(entry)),
            entry => Assert.All(WorkViewSetting.All, view => Assert.Equal(OverflowMode.Never, WorkViewPresenter.ToolBarMode(entry.For(view)))));
    }

    // Distinct fixed widths exercise the priority independently of fonts and toolbar templates.
    private static readonly (string Name, string Id, double Width)[] ReaderBar =
    [
        ("ArchiveCurrentThreadFavorite", "reader.toolbar.thread-favorite", 46),
        ("ArchiveReadPosts", "reader.toolbar.read", 150), ("ArchiveOpenGallery", "reader.toolbar.gallery", 158),
        ("ReaderFindOpen", "reader.toolbar.find", 100),
        ("ReaderThreadInfoOpen", "reader.toolbar.thread-info", 140), ("ReaderThreadDayOpen", "reader.toolbar.thread-day", 104),
        ("ReaderTagsOpen", "reader.toolbar.tags", 92), ("ExportArchiveButton", "reader.toolbar.export", 172),
        ("ReaderThreadOpen", "reader.toolbar.thread", 104), ("ReaderSettingsOpen", "reader.toolbar.settings", 130),
        ("ArchiveHistoryBack", "reader.toolbar.history-back", 56), ("ArchiveHistoryForward", "reader.toolbar.history-forward", 56),
        ("ArchiveReaderFullscreen", "reader.toolbar.fullscreen", 32), ("ArchiveThreadListToggle", "reader.toolbar.thread-list", 32),
        ("ReaderMediaSidebarToggle", "reader.toolbar.media-sidebar", 32)
    ];

    private static string[] MovedAt(double available, WorkView view = WorkView.Advanced)
    {
        var bar = ReaderBar;
        bool[] overflow = ActionOverflowLayout.Resolve(bar.Select(item => item.Width).ToArray(),
            bar.Select(item => WorkViewPresenter.ToolBarMode(WorkViewPolicy.Resolve(item.Id, view))).ToArray(),
            bar.Select(_ => true).ToArray(), available, 40, bar.Select(item => WorkViewPolicy.Get(item.Id).OverflowOrder).ToArray());
        return bar.Where((_, index) => overflow[index]).Select(item => item.Name).ToArray();
    }

    [Fact]
    public void RequiredControlsRemainInlineEvenWhenEveryWidthDependentActionOverflows()
    {
        Assert.DoesNotContain("ReaderFindOpen", MovedAt(900, WorkView.Barebones));
        string[] moved = MovedAt(240, WorkView.Barebones);
        Assert.Contains("ReaderFindOpen", moved);
        Assert.Contains("ReaderThreadOpen", moved);
        Assert.DoesNotContain("ArchiveReaderFullscreen", moved);
        Assert.DoesNotContain("ArchiveThreadListToggle", moved);
        Assert.DoesNotContain("ReaderMediaSidebarToggle", moved);
        Assert.Contains("ArchiveOpenGallery", moved);
        Assert.Contains("ArchiveReadPosts", moved);
        Assert.Equal("Primary+F", CommandCatalog.Get("reader.find").Shortcut);
    }

    [Theory]
    [InlineData(900, 0)]
    [InlineData(880, 1)]
    [InlineData(820, 2)]
    [InlineData(760, 3)]
    [InlineData(630, 4)]
    [InlineData(480, 5)]
    [InlineData(400, 6)]
    [InlineData(240, 7)]
    public void WidthDependentActionsOverflowInTheDeclaredOrder(double available, int count)
    {
        string[] moved = MovedAt(available);
        Assert.Contains("ExportArchiveButton", moved);
        string[] responsive = ["ArchiveHistoryForward", "ArchiveHistoryBack", "ReaderSettingsOpen", "ReaderThreadOpen",
            "ReaderFindOpen", "ArchiveReadPosts", "ArchiveOpenGallery"];
        Assert.Equal(responsive.Take(count), responsive.Where(moved.Contains));
    }

    // The pure overflow resolver stays conservative. ActionToolBarFitTests covers the adaptive projection.
    [Theory]
    [InlineData(WorkView.Barebones)]
    [InlineData(WorkView.Simple)]
    [InlineData(WorkView.Advanced)]
    public void TheNarrowReaderKeepsThreadInfoAndDateJumpReachableUnderMore(WorkView view)
    {
        string[] moved = MovedAt(760, view);
        Assert.Contains("ReaderThreadInfoOpen", moved);
        Assert.Contains("ReaderThreadDayOpen", moved);
        Assert.DoesNotContain(ReaderBar, item => item.Name is "ArchiveCloseReader" or "ArchiveGalleryReturn" or "ArchiveMediaReturn" or "ArchiveBackButton");
    }

    [Fact]
    public void BarebonesPutsEveryReducedReaderToolUnderMoreAndKeepsItsShortcutCommand()
    {
        foreach (WorkViewEntry entry in ReaderRows().Where(entry => entry.Barebones == Presence.Overflow))
        {
            Assert.Equal(OverflowMode.Always, WorkViewPresenter.ToolBarMode(entry.Barebones));
            if (entry.CommandId != null) Assert.Equal(entry.CommandId, CommandCatalog.Get(entry.CommandId).Id);
        }
        Assert.Equal(["thread.tags", "thread.favorite-toggle", "export.open-html-dialog"],
            ReaderRows().Where(entry => entry.Barebones == Presence.Overflow && entry.CommandId != null
                && entry.Id.StartsWith("reader.toolbar.", StringComparison.Ordinal) && CommandCatalog.Get(entry.CommandId).DefaultGestures.Count > 0)
                .OrderBy(entry => entry.OverflowOrder).Select(entry => entry.CommandId!));
        Assert.Equal("reader.thread-menu", WorkViewPolicy.Get("reader.toolbar.thread").CommandId);
        Assert.Equal(OverflowMode.AsNeeded, WorkViewPresenter.ToolBarMode(WorkViewPolicy.Resolve("reader.toolbar.thread", WorkView.Barebones)));
    }

    private static string Root(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));
}
