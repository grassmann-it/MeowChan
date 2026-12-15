using MeowChan.Desktop;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PageHeaderToolbarTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>An overflow-capable bar: it needs <see cref="MinimumInline"/> dip (primary action plus More) and shows what it is given.</summary>
    private sealed class FakeOverflowBar : Border, IPageHeaderOverflowActions
    {
        internal double MinimumInline { get; init; } = 120;
        internal double NaturalWidth { get; init; } = 520;

        public double MeasureMinimumInlineWidth() => MinimumInline;

        protected override Size MeasureOverride(Size availableSize) =>
            new(Math.Min(NaturalWidth, double.IsInfinity(availableSize.Width) ? NaturalWidth : availableSize.Width), 32);
    }

    private static Border Box(double width, double height = 24) => new() { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left };

    private static PageHeader Header(out FakeOverflowBar bar, bool inline = true)
    {
        PageHeader header = new() { InlineOverflow = inline };
        Border title = Box(180, 28);
        bar = new FakeOverflowBar();
        PageHeader.SetRole(bar, PageHeaderRole.Actions);
        header.Children.Add(title);
        header.Children.Add(bar);
        return header;
    }

    private static void Layout(PageHeader header, double width)
    {
        header.Measure(new Size(width, double.PositiveInfinity));
        header.Arrange(new Rect(0, 0, width, header.DesiredSize.Height));
    }

    [Fact]
    public void TheTitleRoomHasDefaultMinimumAndMaximumAndClamps()
    {
        Assert.Equal(PageHeader.DefaultTitleMinWidth, Config.PageHeaderTitleMinWidthDefault);
        Assert.Equal(PageHeader.MinimumTitleMinWidth, Config.PageHeaderTitleMinWidthMinimum);
        Assert.Equal(PageHeader.MaximumTitleMinWidth, Config.PageHeaderTitleMinWidthMaximum);
        Assert.Equal(Config.PageHeaderTitleMinWidthDefault, new Config().PageHeaderTitleMinWidth);
        Assert.Equal(PageHeader.MinimumTitleMinWidth, PageHeader.ClampTitleMinWidth(0));
        Assert.Equal(PageHeader.MinimumTitleMinWidth, PageHeader.ClampTitleMinWidth(-50));
        Assert.Equal(PageHeader.MaximumTitleMinWidth, PageHeader.ClampTitleMinWidth(5000));
        Assert.Equal(300, PageHeader.ClampTitleMinWidth(300));
        Assert.Equal(PageHeader.DefaultTitleMinWidth, PageHeader.ClampTitleMinWidth(double.NaN));
        Assert.Equal(PageHeader.DefaultTitleMinWidth, PageHeader.ClampTitleMinWidth(double.PositiveInfinity));
    }

    [Fact]
    public void InlineOverflowKeepsTheBarBesideTheTitleWhereTheFullBarWouldStack()
    {
        // Natural bar 520 + title 180 + gap 12 needs 712; the title room is 180 (its natural width), so the minimum bar (120) fits down to ~312.
        PageHeader plain = Header(out _, inline: false);
        Layout(plain, 600);
        Assert.True(plain.IsStacked, "without inline overflow the full 520 dip bar stacks under the title");

        PageHeader inline = Header(out FakeOverflowBar bar, inline: true);
        Layout(inline, 600);
        Assert.False(inline.IsStacked);
        Assert.Equal(0, Grid.GetRow(bar));
        Assert.True(bar.Bounds.Width >= 120 - 0.5, $"the bar keeps its minimum, got {bar.Bounds.Width}");
        Assert.True(bar.Bounds.Right <= 600 + 0.5);
        Assert.True(bar.Bounds.Left >= inline.Children[0].Bounds.Right - 0.5, "the bar never overlaps the title");
    }

    [Theory]
    [InlineData("en", 1280)]
    [InlineData("en", 1920)]
    [InlineData("de", 1280)]
    [InlineData("de", 1920)]
    public void ArchiveSidebarsStartAtTheContentTopAndKeepThePageActions(string language, double width) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage(language);
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        Window window = new() { Width = width, Height = 800, Content = page };
        try
        {
            window.Show();
            BooruReviewTestPlatform.Resize(window, width);
            Button postLink = Find<Button>("ArchivePostLinkOpen");
            Button refresh = Find<Button>("RefreshArchiveButton");
            Assert.False(postLink.IsEnabled);
            Assert.False(refresh.IsEnabled);
            page.OpenPostLinkReader = (_, _) => true;
            page.IsReadable = true;
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                Sidebar = true, SidebarAlways = true, SidebarRight = true,
                SidebarWidth = ReaderDisplayPreferences.MediaSidebarWidthMinimum,
                SidebarMinimumReaderWidth = ReaderDisplayPreferences.MediaSidebarReaderWidthMinimum
            });
            Settle();

            Grid root = Find<Grid>("ArchiveRoot");
            Grid list = Find<Grid>("ArchiveListPane");
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            Assert.Equal(width, page.Bounds.Width, precision: 0);
            Assert.True(list.IsEffectivelyVisible && sidebar.IsEffectivelyVisible);
            Assert.Equal(0d, list.TranslatePoint(default, root)!.Value.Y, precision: 1);
            Assert.Equal(0d, sidebar.TranslatePoint(default, root)!.Value.Y, precision: 1);

            var heading = Find<TextBlock>("ArchiveAccessibleHeading");
            string pageName = Texts.T("nav.archive");
            Assert.Equal(pageName, AutomationProperties.GetName(root));
            Assert.Same(heading, Assert.Single(page.GetVisualDescendants().OfType<Control>(), child =>
                child.IsEffectivelyVisible && AutomationProperties.GetHeadingLevel(child) == 1));
            var peer = ControlAutomationPeer.CreatePeerForElement(heading);
            Assert.True(peer.IsControlElement());
            Assert.Equal(pageName, peer.GetName());
            Assert.Equal(0, heading.Opacity);
            Assert.Equal(0, heading.Bounds.Height);

            ActionToolBar bar = Find<ActionToolBar>("ReaderToolbar");
            Assert.Contains(postLink, bar.Items);
            Assert.Contains(refresh, bar.Items);
            Assert.True(postLink.IsEnabled);
            Assert.True(refresh.IsEnabled);
            Assert.False(ActionToolBar.GetOmitted(postLink));
            Assert.False(ActionToolBar.GetOmitted(refresh));
            foreach (Button action in new[] { postLink, refresh })
            {
                bool inline = bar.DirectHost!.Children.Contains(action);
                Assert.True(inline || bar.OverflowHost!.Children.Contains(action) && bar.More!.IsEffectivelyVisible);
                int itemIndex = Array.IndexOf(bar.GeneratedItems, action);
                int labelStep = bar.Steps.ToList().IndexOf(new(itemIndex, ToolbarSpaceOperation.Label)) + 1;
                Assert.True(labelStep > 0, action.Name);
                if (width == 1920) Assert.True(inline && bar.SpaceStep >= labelStep);
                if (inline)
                {
                    Assert.True(action.IsEffectivelyVisible && action.IsEffectivelyEnabled);
                    Assert.Equal(bar.SpaceStep >= labelStep, Assert.IsType<IconLabel>(action.Content).Label.IsEffectivelyVisible);
                }
            }
            Assert.Equal(CommandBindings.Tooltip("archive.refresh", keyContext: "archive"), ToolTip.GetTip(refresh));
            Assert.NotNull(CommandCatalog.ShortcutTooltipDisplay("archive.refresh", "archive"));

            Button more = Find<Button>("ArchivePageMenu");
            Button readerMore = Find<Button>("ArchiveReaderPageMenu");
            Assert.True(more.IsEffectivelyVisible);
            Assert.False(readerMore.IsEffectivelyVisible);
            AssertMenu(more, listOnly: false);

            page.ArchiveThreadListHiddenPreference = true;
            Settle();
            Assert.False(more.IsEffectivelyVisible);
            Assert.Equal(Texts.T("archive.header.actions"), AutomationProperties.GetName(readerMore));
            if (!bar.More!.IsEffectivelyVisible)
            {
                Assert.Contains(readerMore, bar.DirectHost!.Children);
                Assert.Same(readerMore, page.ActionOriginFocusTarget(readerMore));
                AssertMenu(readerMore, listOnly: false);
                // Force a second overflow entry to exercise the shared opener at wide widths too.
                Ursa.Controls.ToolBar.SetOverflowMode(refresh, Ursa.Controls.OverflowMode.Always);
                Settle();
            }
            Assert.True(bar.More.IsEffectivelyVisible);
            Assert.True(bar.IsInOverflow(readerMore));
            Assert.DoesNotContain(readerMore, bar.DirectHost!.Children);
            Assert.Same(bar.More, page.ActionOriginFocusTarget(readerMore));
            bar.More.IsChecked = true;
            Settle();
            CascadingMenu cascade = Assert.IsType<CascadingMenu>(bar.OverflowPresentation(readerMore));
            Assert.True(cascade.Row.IsEffectivelyVisible);
            ContextGestures.Click(cascade.Row);
            Assert.True(cascade.Row.IsSubMenuOpen);
            Assert.Same(window, TopLevel.GetTopLevel(cascade.Row));
            Assert.Equal("archive", MenuIcons.KeyOf(cascade.Row));
            Assert.Equal(Texts.T("archive.header.actions"), AutomationProperties.GetName(cascade.Row));
            AssertCommands(cascade.Row, listOnly: false);
            var table = Assert.Single(cascade.Row.Items.OfType<MenuItem>(), item => (string?)item.Tag == "archive.view.table");
            ContextGestures.Click(table);
            Settle();
            Assert.False(bar.More.IsChecked == true);
            Assert.True(Find<Control>("ArchiveThreadTable").IsVisible);

            page.ArchiveThreadListHiddenPreference = false;
            BooruReviewTestPlatform.Resize(window, 800);
            Settle();
            Assert.False(bar.IsEffectivelyVisible);
            Assert.True(more.IsEffectivelyVisible);
            AssertMenu(more, listOnly: true);

            T Find<T>(string name) where T : Control => Assert.IsAssignableFrom<T>(page.FindControl<Control>(name));
            void Settle()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            static void AssertMenu(Button opener, bool listOnly)
            {
                opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextMenu menu = Assert.IsType<ContextMenu>(opener.ContextMenu);
                Assert.Equal(Texts.T("archive.header.actions"), AutomationProperties.GetName(menu));
                AssertCommands(menu, listOnly);
                menu.Close();
            }

            static void AssertCommands(ItemsControl menu, bool listOnly)
            {
                var commands = menu.Items.OfType<MenuItem>().Select(item => item.Tag as string).ToArray();
                Assert.Contains("archive.transfer-preview", commands);
                Assert.Contains("archive.transfer-export", commands);
                Assert.Contains("archive.cleanup", commands);
                Assert.Contains("archive.view.table", commands);
                Assert.Contains("toolbar.customize", commands);
                Assert.Equal(listOnly, commands.Contains("archive.post-link"));
                Assert.Equal(listOnly, commands.Contains("archive.refresh"));
            }
        }
        finally
        {
            window.Close();
            page.EndLifetime();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void PinnedLegacyArchiveActionsMoveToTheReaderToolbar() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ToolbarLayoutSet previousLayouts = ToolbarCustomization.Current;
        string[] ids = ["archive.header.transfer-preview", "archive.header.transfer-export", "archive.header.cleanup"];
        ToolbarItemChoice[] pinned = ids.Select(id => new ToolbarItemChoice(id, ToolbarPlacement.Bar, true)).ToArray();
        ToolbarCustomization.Load(ToolbarLayoutSet.Empty.With("ArchiveHeaderActions",
            new(ToolbarLabels.Icons, ids, pinned)).Format());
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        Window window = new() { Width = 1920, Height = 800, Content = page };
        try
        {
            window.Show();
            BooruReviewTestPlatform.Resize(window, 1920);
            Assert.DoesNotContain("ArchiveHeaderActions", ToolbarCustomization.Current.BarKeys);
            ToolbarLayout reader = ToolbarCustomization.Current.For("ReaderToolbar");
            Assert.Equal(ids, reader.Order);
            Assert.All(pinned, choice => Assert.Equal(choice, reader.Choice(choice.Id)));
            ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
            Control[] actions = bar.Items.OfType<Control>().Where(item => ids.Contains(WorkViewElement.GetId(item))).ToArray();
            Assert.Equal(ids.Length, actions.Length);
            Assert.All(actions, action => Assert.Contains(action, bar.DirectHost!.Children));
            var commands = page.BuildArchivePageMenu()!.Items.OfType<MenuItem>().Select(item => item.Tag).ToArray();
            Assert.DoesNotContain("archive.transfer-preview", commands);
            Assert.DoesNotContain("archive.transfer-export", commands);
            Assert.DoesNotContain("archive.cleanup", commands);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
            ToolbarCustomization.Load(previousLayouts.Format());
        }
    });

    [Fact]
    public void TheArchiveDescriptionAndActionsAreTranslatedAndTheOldSubtitleKeyIsRemoved()
    {
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        try
        {
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Assert.Equal(language.Code, Texts.Language);
                Assert.Null(Texts.Own("archive.subtitle"));
                foreach (string key in new[] { "archive.description", "archive.header.actions", "archive.header.postLink", "archive.refresh",
                    "command.archive.refresh", "archive.postLink.open", "command.post.copy-link", "media.provenance.providerMismatch" })
                    Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{language.Code}: {key}");
                Assert.Contains(Texts.T("archive.description"), CommandBindings.Tooltip("navigation.archive"));
            }
        }
        finally { Texts.SetLanguage(previousLanguage); }
    }

    [Theory]
    [InlineData("archive.post-link", "⌃⌘L", "Control+Primary+L")]
    [InlineData("archive.refresh", "⌃⌘R", "Control+Primary+R")]
    public void ArchiveHeaderActionsHaveMacShortcutsThatYieldToSavedBindings(string id, string display, string gesture)
    {
        var defaults = EffectiveShortcutBindings.Build(null, ShortcutPlatform.MacOS);
        Assert.Equal(display, CommandCatalog.ShortcutTooltipDisplay(id, macOS: true, "archive", defaults));

        var saved = new ShortcutBindingsSection().Set("archive.select-page", [ShortcutGesture.Parse(gesture)]);
        var custom = EffectiveShortcutBindings.Build(saved, ShortcutPlatform.MacOS);
        Assert.Empty(custom.For(id));
        Assert.Equal(display, custom.Display("archive.select-page"));
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    public void ArchiveRefreshHasAChordDistinctFromWatchCheck(ShortcutPlatform platform)
    {
        ShortcutGesture refresh = Assert.Single(EffectiveShortcutBindings.Build(null, platform).For("archive.refresh"));
        Assert.Equal(ShortcutGesture.Parse("Primary+F5").Resolve(platform), refresh.Resolve(platform));
        Assert.Null(EffectiveShortcutBindings.InvalidReason(refresh, platform));
        Assert.DoesNotContain(EffectiveShortcutBindings.Build(null, platform).For("watch.check"),
            check => check.Resolve(platform).Equals(refresh.Resolve(platform)));
    }

    [Fact]
    public void TheWindowTitleNamesTheArchiveWithOrWithoutAnOpenThread()
    {
        Assert.Equal("Archive – MeowChan", MainWindow.WorkspaceWindowTitle(MainWindow.WorkspacePage.Archive, "Archive", null));
        Assert.Equal("Cosplay – Archiv – MeowChan", MainWindow.WorkspaceWindowTitle(MainWindow.WorkspacePage.Archive, "Archiv", "Cosplay"));
    }

    [Fact]
    public void WhenEvenTheMinimumBarDoesNotFitTheHeaderStacksAsBefore()
    {
        PageHeader header = Header(out FakeOverflowBar bar);
        Layout(header, 250);
        Assert.True(header.IsStacked);
        Assert.Equal(2, Grid.GetRow(bar));
        Assert.Equal(HorizontalAlignment.Left, bar.HorizontalAlignment);
    }

    [Fact]
    public void TheConfiguredTitleRoomMovesTheStackingThresholdWithinItsBounds()
    {
        try
        {
            Border title = Box(600, 28); // longer than every allowed room, so the room is the limit
            PageHeader narrowRoom = new() { InlineOverflow = true };
            FakeOverflowBar bar = new() { MinimumInline = 120 };
            PageHeader.SetRole(bar, PageHeaderRole.Actions);
            narrowRoom.Children.Add(title);
            narrowRoom.Children.Add(bar);

            PageHeader.Configure(PageHeader.MinimumTitleMinWidth); // 160 + 120 + 12 = 292
            Layout(narrowRoom, 300);
            Assert.False(narrowRoom.IsStacked);

            PageHeader.Configure(PageHeader.MaximumTitleMinWidth); // 480 + 120 + 12 = 612
            Layout(narrowRoom, 600);
            Assert.True(narrowRoom.IsStacked);
            Layout(narrowRoom, 620);
            Assert.True(narrowRoom.IsStacked);
            Layout(narrowRoom, 628);
            Assert.False(narrowRoom.IsStacked);

            PageHeader.Configure(99999); // clamped to the maximum
            Layout(narrowRoom, 600);
            Assert.True(narrowRoom.IsStacked);

            // A header with its own TitleMinWidth (the tagging stamp editor) ignores the setting.
            PageHeader own = new() { InlineOverflow = true, TitleMinWidth = 160 };
            own.Children.Add(Box(400, 28));
            FakeOverflowBar ownBar = new() { MinimumInline = 120 };
            PageHeader.SetRole(ownBar, PageHeaderRole.Actions);
            own.Children.Add(ownBar);
            Layout(own, 300);
            Assert.False(own.IsStacked);
        }
        finally
        {
            PageHeader.Configure(PageHeader.DefaultTitleMinWidth);
        }
    }

    [Theory]
    [InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginsPageHeader")]
    [InlineData("Desktop/Views/Status/StatusPage.axaml", "StatusPageHeader")]
    public void WorkspacePagesUseTheToolbarHeaderPattern(string file, string name)
    {
        XElement header = Assert.Single(XDocument.Load(Root(file)).Descendants(), e => (string?)e.Attribute(X + "Name") == name);
        Assert.Contains(PageHeader.ToolbarHeaderClass, ((string?)header.Attribute("Classes") ?? "").Split(' '));
        Assert.Equal("36", (string?)header.Attribute("MaxHeight"));
    }

    [Fact]
    public void PluginsNameExactlyOnePrimaryActionAtATime()
    {
        string plugins = File.ReadAllText(Root("Desktop/Views/Plugins/PluginsPage.Actions.cs"));
        Assert.Contains("selectCandidate.IsVisible = view.CandidateChoiceRequired && !view.NeedsRepairReview && !view.HasAutomaticSdkTransition", plugins);
        Assert.Contains("sdkTransition.IsVisible = view.HasAutomaticSdkTransition && !view.NeedsRepairReview;", plugins);
        Assert.Contains("reviewRepair.IsVisible = view.NeedsRepairReview;", plugins);
        Assert.Contains("""bool saveIsPrimary = C<Border>("PluginDraftFooter").IsVisible && C<Button>("PluginSave").Classes.Contains("primary");""", plugins);
        foreach (string action in new[] { "selectCandidate", "sdkTransition", "reviewRepair" })
            Assert.Contains($"""{action}.Classes.Set("primary", !saveIsPrimary && {action}.IsEnabled);""", plugins);
        Assert.Contains("""C<Button>("PluginEnabled").Classes.Set("primary", !saveIsPrimary && !C<WrapPanel>("PluginStatusActions").IsVisible""", plugins);
        string header = File.ReadAllText(Root("Desktop/Views/Plugins/PluginsPage.axaml"));
        Assert.Contains("x:Name=\"PluginsMoreButton\" controls:PageHeader.Role=\"More\"", header);
        Assert.Contains("""Click="OnPluginsMoreClick" />""", header);
        Assert.Contains("IPageHeaderOverflowActions", File.ReadAllText(Root("Desktop/ActionToolBar.cs")));
    }

    [Fact]
    public void TheMediaTitleRowUsesTheSharedPageHeaderAndOnePageMenu() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("The header does not need archive data."));
        Window window = new() { Content = page, Width = 1280, Height = 720 };
        try
        {
            page.AttachManagedImages(() => Task.CompletedTask,
                (_, _, _) => throw new InvalidOperationException("This test only inspects the header."));
            page.AttachMediaTrash(() => Task.CompletedTask, (_, _, _) => Task.CompletedTask, delete: null);
            page.IsAvailable = true;
            window.Show();
            window.UpdateLayout();
            PageHeader header = Assert.Single(page.GetVisualDescendants().OfType<PageHeader>(), control => control.Name == "MediaTitleBar");
            Assert.Contains(PageHeader.ToolbarHeaderClass, header.Classes);
            Assert.Equal(PageHeaderRole.Context, PageHeader.GetRole(Assert.Single(header.Children.OfType<TrimTipTextBlock>())));
            Assert.Equal("MediaMore", Assert.Single(header.Children.Where(control => PageHeader.GetRole(control) == PageHeaderRole.More)).Name);

            StackPanel actions = Assert.Single(header.Children.OfType<StackPanel>(), control => control.Name == "MediaHeaderActions");
            Assert.Equal(PageHeaderRole.Actions, PageHeader.GetRole(actions));
            // View and the dock switches are after the page menu. Library upkeep stays in that menu.
            Assert.Empty(actions.Children.Where(control => control.IsVisible));
            StackPanel viewTools = Assert.Single(page.ToolbarRow.Children.OfType<StackPanel>(), control => control.Name == "MediaToolbarEnd");
            Assert.Equal(new[] { "MediaLayout", "MediaSidebarToggles" }, viewTools.Children.Select(control => control.Name));
            Assert.True(page.ToolbarRow.Children.IndexOf(header) < page.ToolbarRow.Children.IndexOf(viewTools));
            Assert.Same(page.ToolbarRow, header.Parent);
            Button managed = Assert.Single(actions.Children.OfType<Button>(), control => control.Name == "MediaManagedImages");
            Assert.Contains(managed, actions.Children);
            Assert.False(managed.IsVisible);
            Assert.Contains("media.toolbar.managed-images", page.HeaderMoreIds);
            Button trash = Assert.Single(actions.Children.OfType<Button>(), control => control.Name == "OpenMediaTrash");
            Assert.Contains(trash, actions.Children);
            Assert.False(trash.IsVisible);
            Assert.Equal(Texts.T("legacyTrash.title"), trash.Content);
            Assert.Contains("media.toolbar.trash", page.HeaderMoreIds);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void StatusKeepsItsSegmentsAtTheStartAndCopiesTheSummaryDirectlyAtTheEnd(double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        StatusPage page = new();
        Window window = new() { Width = width, Height = 760, Content = page };
        try
        {
            string? copied = null;
            page.CopySummaryRequested += text => copied = text;
            page.ApplyCounts(0, 0, 0);
            window.Show();
            BooruReviewTestPlatform.Resize(window, width);

            PageHeader header = page.FindControl<PageHeader>("StatusPageHeader")!;
            Button more = page.FindControl<Button>("StatusMoreButton")!;
            Assert.DoesNotContain(header.Children, child => PageHeader.GetRole(child) == PageHeaderRole.Context);
            Assert.Equal(PageHeaderRole.LeadingTabs, PageHeader.GetRole(page.Segments));
            Assert.Equal(PageHeaderRole.More, PageHeader.GetRole(more));
            Assert.False(header.IsStacked);
            Assert.InRange(header.Bounds.Height, 1, 36);
            Assert.Equal(header.Bounds.Width, more.Bounds.Right, precision: 0);
            Assert.Equal(0, page.Segments.Bounds.Left, precision: 1);
            Assert.True(page.Segments.Bounds.Right <= more.Bounds.Left);
            if (width >= 1280)
            {
                foreach (TabItem tab in new[] { page.StatisticsTab, page.DiagnosticsTab, page.PerformanceTab })
                {
                    Assert.True(tab.IsEffectivelyVisible && tab.Bounds.Width > 0);
                    double x = tab.TranslatePoint(default, header)!.Value.X;
                    Assert.True(x >= 0 && x < header.Bounds.Width / 3, $"{tab.Name} starts at {x} in a header {header.Bounds.Width} wide.");
                }
            }
            Assert.Equal(0, page.Segments.SelectedIndex);
            Assert.Equal(Texts.T("status.copySummary"), AutomationProperties.GetName(more));
            Assert.True(more.Focusable && more.IsTabStop);
            Assert.DoesNotContain(header.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Texts.T("nav.status"));
            Assert.Equal(StatusPage.ComposeStrip(0, 0, 0, null), AutomationProperties.GetHelpText(more));
            Assert.Contains(page.StripText, Assert.IsType<string>(ToolTip.GetTip(more)));
            page.ApplyCounts(12, 812, 3);
            Assert.Equal(StatusPage.ComposeStrip(12, 812, 3, null), AutomationProperties.GetHelpText(more));
            Assert.Null(more.Flyout);
            Assert.Equal("copy", IconButtons.KeyOf(more));
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(page.StripText, copied);
        }
        finally { window.Close(); page.EndLifetime(); }
    });

    [Fact]
    public void MigratedDescriptionsAndPageActionsExistInEveryPack()
    {
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        try
        {
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Assert.Equal(language.Code, Texts.Language);
                foreach (string key in new[] { "media.subtitle", "sources.subtitle", "status.hint", "rules.subtitle", "settings.subtitle",
                             "media.layout.subtitle", "media.toolbar.pageMenu" })
                    Assert.Null(Texts.Own(key));
                foreach (string key in new[] { "nav.media.hint", "nav.sources.hint", "nav.status.hint", "rules.precedence.hint", "settings.save.hint",
                             "workview.pageActions", "status.copySummary" })
                    Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{language.Code}: {key}");
                Assert.Contains(Texts.T("nav.media.hint"), CommandBindings.Tooltip("navigation.media"));
                Assert.Contains(Texts.T("nav.sources.hint"), CommandBindings.Tooltip("navigation.sources"));
                Assert.Contains(Texts.T("nav.status.hint"), CommandBindings.Tooltip("navigation.status"));
                Assert.Contains("PAGE", Texts.T("workview.pageActions", "PAGE"));
            }
        }
        finally { Texts.SetLanguage(previousLanguage); }
    }

    [Fact]
    public void TheTitleRoomSettingIsInEveryLanguagePackAndReachesTheSettingsAndTheSession()
    {
        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(stream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach ((string key, string english, string german) in PageHeaderCatalog.Entries)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} lacks {key}");
                string translated = value.GetString() ?? string.Empty;
                Assert.False(string.IsNullOrWhiteSpace(translated));
                Assert.False(string.IsNullOrWhiteSpace(english) || string.IsNullOrWhiteSpace(german));
                Assert.NotEqual(english, translated);
                foreach (string placeholder in new[] { "{0}", "{1}", "{2}" })
                    if (english.Contains(placeholder, StringComparison.Ordinal)) Assert.Contains(placeholder, translated);
            }
        }
        Assert.Contains("PageHeaderTitleMinWidth", File.ReadAllText(Root("Desktop/Settings/SettingsTransfer.cs")));
        Assert.Contains("PageHeader.Configure(Config.PageHeaderTitleMinWidth)", File.ReadAllText(Root("Desktop/DesktopSessionHost.Favorites.cs")));
        Assert.Contains("Config.PageHeaderTitleMinWidthDefault", File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Limits.cs")));
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
