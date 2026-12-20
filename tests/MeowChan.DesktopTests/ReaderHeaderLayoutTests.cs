using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderHeaderLayoutTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("en", "8 posts · 29 s ago", "1 post · 29 s ago")]
    [InlineData("de", "8 Beiträge · vor 29 Sek.", "1 Beitrag · vor 29 Sek.")]
    public void TheHeaderUsesLocalizedCountsAndTheCaptureAge(string language, string plural, string singular)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            foreach (string key in new[] { "archive.posts", "archive.columns.posts", "bottomDock.tab.posts", "view.posts", "detail.postsTab" })
                Assert.Equal(language == "de" ? "Beiträge" : "Posts", Texts.T(key));
            DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);
            Assert.Equal(plural, ArchivePage.ReaderHeaderMetadata(8, now.AddSeconds(-29), now));
            Assert.Equal(singular, ArchivePage.ReaderHeaderMetadata(1, now.AddSeconds(-29), now));
            Assert.Equal(Texts.T("archive.mediaOnly"), ArchivePage.ReaderHeaderMetadata(0, null, now));
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData("reader.find", "⌘F")]
    [InlineData("reader.sidebar.toggle", "⇧⌘M")]
    [InlineData("gallery.return", "⌘←")]
    [InlineData("media.return", "⌘←")]
    [InlineData("window.fullscreen", "⌃⌘F")]
    public void ReaderCommandsKeepTheirMacShortcuts(string command, string expected)
    {
        ShortcutGesture primary = EffectiveShortcutBindings.Defaults(CommandCatalog.Get(command), ShortcutPlatform.MacOS)[0];
        Assert.Equal(expected, primary.Display(ShortcutPlatform.MacOS));
    }

    [Fact]
    public void TheReaderDropsMetadataBeforeTrimmingTheTitleAndKeepsTheStatus() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchiveThreadFavoriteButton favorite = new() { UseTitlePresentation = true, Margin = new Thickness(0, 0, 4, 0) };
        TrimTipTextBlock title = new() { Text = new string('W', 80), MaxLines = 1 };
        Border metadata = new() { Width = 120 };
        ThreadStatus status = new();
        status.Present(1L, new(ThreadStatusKind.Watching, ThreadStatusTone.Quiet, ThreadStatusPresenter.Dot, "Watching", "64 of 64 saved"));
        ReaderHeaderDetails row = new() { Children = { favorite, title, metadata, status } };
        Size available = new(200, 32);
        // ThreadStatus hosts a templated button. Measure it with the workspace theme attached.
        using TestWindows windows = TestWindows.Enter();
        Window host = new() { Content = row, Width = available.Width, Height = available.Height };
        host.Show();
        host.UpdateLayout();

        Assert.Equal(24, favorite.Bounds.Width);
        Assert.Equal(28, title.Bounds.Left);
        Assert.InRange(title.Bounds.Width, ReaderHeaderDetails.MinimumTitleWidth - 1, ReaderHeaderDetails.MinimumTitleWidth + 1);
        Assert.True(title.IsTrimmed);
        Assert.False(row.MetadataFits);
        Assert.Equal(title.Bounds.Right, status.Bounds.Left);
        Assert.InRange(status.Bounds.Right, title.Bounds.Right + 28, available.Width);
    });

    [Theory]
    [InlineData("en", "Saved media (1)")]
    [InlineData("de", "Gespeicherte Medien (1)")]
    public void TheReaderTitleStartsTheRowAndTheTabsAndPanelSwitchesReachTheRight(string language, string mediaLabel) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previous = Texts.Language;
        Texts.SetLanguage(language);
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        Window window = new() { Content = page, Width = 2160, Height = 820 };
        try
        {
            window.Show();
            page.IsReadable = true;
            page.ArchiveLayoutPreference = "List";
            page.ArchiveSplitPreference = 330;
            page.ArchiveThreadListHiddenPreference = false;
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { Sidebar = false, WideSidebarAutoOpen = false });
            ResourceId id = new("fixture", "g", "42");
            string subject = "A long thread title " + new string('W', 220);
            ArchivedThreadView fixture = new(
                new(id, "https://fixture.invalid/g/thread/42", subject, "", ThreadSourceState.Archived, true,
                    DateTimeOffset.UnixEpoch, null, 1, 1),
                [new CapturedPost("42", 1, PostFieldPresence.All, Subject: subject, Html: "A post",
                    Attachments: [new CapturedAttachment(0, "test-image")])], decimalPostOrder: false);
            BooruComponentDispatcher.RecordPhase($"reader header ({language}): loading prepared thread");
            await page.LoadThreadAsync(id, preparedThread: fixture).WaitAsync(BooruComponentDispatcher.Cancellation);
            BooruComponentDispatcher.RecordPhase($"reader header ({language}): waiting for reader media load");
            await page.MediaLoadTask.WaitAsync(BooruComponentDispatcher.Cancellation);

            T Find<T>(string name) where T : Control => Assert.IsAssignableFrom<T>(page.FindControl<Control>(name));
            Grid pane = Find<Grid>("ArchiveReaderPane");
            StackPanel rows = Find<StackPanel>("ReaderHeaderRows");
            HeaderBar header = Find<HeaderBar>("ReaderHeaderBar");
            ArchiveThreadFavoriteButton favorite = Find<ArchiveThreadFavoriteButton>("ArchiveReaderTitleFavorite");
            TrimTipTextBlock title = Find<TrimTipTextBlock>("ArchiveReaderTitle");
            TextBlock metadata = Find<TextBlock>("ArchiveReaderStatus");
            ThreadStatus status = Find<ThreadStatus>("ArchiveReaderThreadStatus");
            var headerDetails = Assert.IsType<ReaderHeaderDetails>(status.Parent);
            ActionToolBar toolbar = Find<ActionToolBar>("ReaderToolbar");
            TabControl tabs = Find<TabControl>("ArchiveContentTabs");
            TabItem posts = Find<TabItem>("ArchivePostsTab"), media = Find<TabItem>("ArchiveMediaTab");
            ContentPresenter body = Find<ContentPresenter>("ReaderTabContent");
            SidebarToggleGroup panels = Find<SidebarToggleGroup>("ReaderSidebarToggles");
            ToggleButton threads = Find<ToggleButton>("ArchiveThreadListToggle");
            ToggleButton sidebar = Find<ToggleButton>("ReaderMediaSidebarToggle");
            Button fullscreen = Find<Button>("ArchiveReaderFullscreen");
            Button view = Find<Button>("ReaderSettingsOpen");
            Button back = Find<Button>("ArchiveBackButton");

            Assert.Equal(Texts.T("archive.posts"), posts.Header);
            Assert.Equal(mediaLabel, media.Header);
            Assert.Equal(CommandCatalog.Label("archive.back-to-list"), AutomationProperties.GetName(back));
            Assert.Contains("reader-origin-button", back.Classes);
            Assert.Equal(Texts.T("nav.archive"), Assert.IsType<IconLabel>(back.Content).Label.Text);
            Assert.Empty(header.EndChildren);
            PageHeader tabRow = Assert.IsType<PageHeader>(tabs.Parent);
            Assert.Equal(PageHeaderRole.TrailingTabs, PageHeader.GetRole(tabs));
            Assert.True(header.BackSlotIsFirst && header.EndSlotIsLast);
            Assert.Equal(new Control[] { threads, sidebar }, panels.Children);
            TextBlock dot = status.Children.OfType<TextBlock>().Single(child => child.Classes.Contains("thread-status-separator"));
            Assert.Equal(WorkspaceMetrics.Space4, dot.Margin.Left);
            Assert.Equal(dot.Margin.Left, status.MenuButton.Padding.Left);
            Assert.Equal(dot.Margin.Left, status.Children.OfType<Border>().Single().Padding.Left);
            Assert.Equal(dot.Margin.Left, Find<DockPanel>("ReaderHeaderMetadataLine").Margin.Left);
            int previousStep = 0;
            double? panelWidth = null;
            foreach (double width in new[] { 400d, 500d, 760d, 776d, 800d, 906d, 940d, 1280d, 1920d })
            {
                pane.Width = width;
                back.IsVisible = width <= 800;
                Layout($"pane width {width} DIP");
                if (back.IsVisible)
                {
                    Assert.Equal(new Thickness(0), back.BorderThickness);
                    Assert.True(back.TryFindResource("Workspace.Layout.ControlHeight.Compact", out object? height));
                    Assert.Equal(Assert.IsType<double>(height), back.Bounds.Height);
                }
                Rect titleBox = Within(title, header), statusBox = Within(status, header);
                Rect tabsBox = Within(tabs, header);
                if (width >= 776) Assert.False(tabRow.IsStacked);
                if (!tabRow.IsStacked)
                    Assert.True(header.Bounds.Height == WorkspaceMetrics.InputHeight,
                        $"{language}, {width} DIP: header {header.Bounds.Height}, back {back.Bounds.Height}, title {titleBox.Height}, status {statusBox.Height}, tabs {tabsBox.Height}");
                Assert.Single(title.TextLayout.TextLines);
                Assert.Single(status.LabelControl.TextLayout.TextLines);
                double contentStart = back.IsVisible ? Within(back, header).Right + HeaderBar.BackGap : 0;
                AssertHeartBeforeTitle(contentStart);
                Assert.InRange(tabsBox.Right, header.Bounds.Width - 1, header.Bounds.Width + 1);
                Assert.True(titleBox.Right <= statusBox.Left + 1 && statusBox.Width > 0
                    && (tabRow.IsStacked ? statusBox.Bottom <= tabsBox.Top : statusBox.Right <= tabsBox.Left + 1));
                if (width >= 1280)
                {
                    foreach (TabItem tab in new[] { posts, media })
                    {
                        Assert.True(tab.IsEffectivelyVisible && tab.Bounds.Width > 0);
                        Assert.True(Within(tab, header).Left >= tabsBox.Left - 1);
                    }
                    Assert.InRange(Within(media, header).Right, header.Bounds.Width - 1, header.Bounds.Width + 1);
                }
                Assert.All(new[] { titleBox, statusBox, tabsBox }, box =>
                {
                    Assert.True(box.Top >= 0);
                    Assert.True(box.Bottom <= header.Bounds.Height + 1);
                });
                Assert.True(title.IsTrimmed);
                Assert.StartsWith(title.Text!, Assert.IsType<string>(ToolTip.GetTip(title)));

                Rect bodyBox = Within(body, pane), toolbarBox = Within(toolbar, pane);
                Assert.Equal(header.Bounds.Height + rows.Spacing, toolbarBox.Top, precision: 1);
                Assert.InRange(bodyBox.Top - toolbarBox.Bottom, pane.RowSpacing, pane.RowSpacing + 2);
                // In the old layout the title, toolbar, and metadata were three rows, with a separate tab header below.
                double oldHeight = Math.Max(titleBox.Height, back.Bounds.Height) + statusBox.Height + tabsBox.Height
                    + toolbarBox.Height + 2 * rows.Spacing + pane.RowSpacing;
                Assert.True(oldHeight - bodyBox.Top >= 8);
                Assert.Same(posts.Content, body.Child);
                AssertUnderline(posts, media);

                Rect groupBox = Within(panels, toolbar);
                panelWidth ??= groupBox.Width;
                Assert.Equal(panelWidth.Value, groupBox.Width, precision: 1);
                Assert.False(panels.ShowLabels);
                Assert.Equal(toolbar.Bounds.Width, groupBox.Right, precision: 1);
                Assert.InRange(Within(view, toolbar).Left - Within(fullscreen, toolbar).Right,
                    ActionToolBarPanel.ItemGap - 1, ActionToolBarPanel.ItemGap + 1);
                Assert.InRange(groupBox.Left - Within(view, toolbar).Right,
                    ActionToolBarPanel.ItemGap - 1, ActionToolBarPanel.ItemGap + 1);
                Assert.Contains("segment-first", threads.Classes);
                Assert.Contains("segment-last", sidebar.Classes);
                Assert.InRange(Within(sidebar, panels).Left - Within(threads, panels).Right, -1, 0);

                var state = ToolbarState();
                Assert.True(state.Step >= previousStep);
                if (width == 400) Assert.True(state.Step < toolbar.Steps.Count);
                if (width == 1280) Assert.Equal(toolbar.Steps.Count, state.Step);
                previousStep = state.Step;
                int passes = toolbar.DirectHost!.MeasurePassCount;
                int fits = toolbar.DirectHost.FitPassCount;
                toolbar.DirectHost.InvalidateMeasure();
                Layout($"pane width {width} DIP relayout");
                Assert.Equal(state, ToolbarState());
                Assert.Equal(fits, toolbar.DirectHost.FitPassCount);
                Assert.InRange(toolbar.DirectHost.MeasurePassCount - passes, 1, 2);
                Assert.Equal(bodyBox, Within(body, pane));
            }

            pane.ClearValue(Layoutable.WidthProperty);
            foreach (int width in new[] { 1280, 1920 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Layout($"window width {width} DIP");
                Assert.InRange(window.ClientSize.Width, width - 1, width + 1);
                AssertHeartBeforeTitle(0);
                Assert.InRange(Within(media, pane).Right, pane.Bounds.Width - 1, pane.Bounds.Width + 1);
                Rect groupBox = Within(panels, toolbar);
                Assert.InRange(groupBox.Right, toolbar.Bounds.Width - 1, toolbar.Bounds.Width + 1);
                Assert.InRange(Within(view, toolbar).Left - Within(fullscreen, toolbar).Right,
                    ActionToolBarPanel.ItemGap - 1, ActionToolBarPanel.ItemGap + 1);
                Assert.InRange(groupBox.Left - Within(view, toolbar).Right,
                    ActionToolBarPanel.ItemGap - 1, ActionToolBarPanel.ItemGap + 1);
                if (width == 1920)
                {
                    Assert.Equal(toolbar.Steps.Count, toolbar.SpaceStep);
                    foreach (string name in new[] { "ArchiveOpenGallery", "ReaderFindOpen", "ArchiveReadPosts",
                        "ReaderThreadOpen", "ReaderSettingsOpen", "ArchivePostLinkOpen", "RefreshArchiveButton" })
                    {
                        Button action = Find<Button>(name);
                        Assert.Contains(action, toolbar.DirectHost!.Children);
                        Assert.Contains(action.GetVisualDescendants().OfType<TextBlock>(), label =>
                            label.IsEffectivelyVisible && label.Bounds.Width > 0 && !string.IsNullOrEmpty(label.Text));
                    }
                }
            }

            BooruReviewTestPlatform.Resize(window, 906);
            Layout("906 DIP archive window");
            Assert.False(page.IsLargeReader);
            AssertHeartBeforeTitle(back.IsVisible ? Within(back, header).Right + HeaderBar.BackGap : 0);
            Assert.True(title.IsTrimmed);
            BooruReviewTestPlatform.Resize(window, 1920);
            Layout("restore wide archive window");

            Select(media);
            Assert.Same(media, tabs.SelectedItem);
            Assert.Same(media.Content, body.Child);
            AssertUnderline(media, posts);
            Assert.True(page.ReaderArrowBelongsToNativeControl(media, Key.Left));
            Select(posts);
            Assert.Same(posts, tabs.SelectedItem);
            Assert.Same(posts.Content, body.Child);

            title.Text = "Fixture";
            Layout("short title");
            Assert.False(title.IsTrimmed);
            Assert.StartsWith("Fixture", Assert.IsType<string>(ToolTip.GetTip(title)));
            Assert.True(headerDetails.MetadataFits);
            Assert.InRange(Within(metadata, header).Left - Within(title, header).Right, WorkspaceMetrics.Space4 - 1, WorkspaceMetrics.Space4 + 1);
            Assert.True(Within(status, header).Left >= Within(metadata, header).Right);
            title.Text = subject;

            pane.Width = 400;
            back.IsVisible = true;
            page.ShowGalleryReturn(true);
            TabItem references = Find<TabItem>("ArchiveReferencesTab");
            references.Header = Texts.T("archive.referencesCount", 100);
            references.IsVisible = true;
            Select(references);
            Button galleryReturn = Find<Button>("ArchiveGalleryReturn");
            Rect narrowTabs = Within(tabs, header);
            Assert.True(Within(galleryReturn, header).Right < Within(title, header).Left);
            Assert.True(narrowTabs.Width > 0 && narrowTabs.Right <= header.Bounds.Width + 1);
            Assert.Same(references.Content, body.Child);

            Select(posts);
            page.ShowGalleryReturn(false);
            pane.ClearValue(Layoutable.WidthProperty);
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                Sidebar = true, SidebarAlways = true, SidebarRight = true, SidebarWidth = 480
            });
            foreach (int width in new[] { 1920, 1280, 940, 760 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Layout($"media sidebar 480 DIP at {width} DIP");
                ActionToolBarPanel inline = toolbar.DirectHost!;
                output.WriteLine($"{language} · {width} DIP · scale {window.RenderScaling} · slot {toolbar.LabelDecisionWidth} · "
                    + $"step {toolbar.SpaceStep} · needs [{string.Join(", ", toolbar.StepNeeds)}] · "
                    + $"inline [{string.Join(", ", inline.Children.Where(item => item.IsVisible).Select(Id))}] · "
                    + $"menu [{string.Join(", ", toolbar.OverflowHost!.Children.Select(Id))}]");
                Assert.InRange(toolbar.LabelDecisionWidth, inline.Bounds.Width - 0.5, inline.Bounds.Width + 0.5);
                Assert.All(inline.Children.Where(item => item.IsVisible), item => Assert.True(item.Bounds.Right <= inline.Bounds.Width + 0.5));
                foreach ((ToolbarSpaceStep step, int index) in toolbar.Steps.Select((step, index) => (step, index)))
                {
                    if (step.Operation != ToolbarSpaceOperation.Label) continue;
                    Control item = toolbar.GeneratedItems[step.Item];
                    if (index < toolbar.SpaceStep)
                        Assert.True(HasInlineLabel(item), item.Name);
                    else if (HasInlineLabel(item))
                        Assert.True(toolbar.CanBackfillStep(index), item.Name);
                    else if (toolbar.CanBackfillStep(index) && inline.Children.Contains(item))
                    {
                        var widths = toolbar.GetActionWidths(window.RenderScaling)[step.Item];
                        Assert.True(toolbar.UnusedWidth < widths.Text - widths.Icon + ToolbarLabelTiers.LabelReturnRoom + 0.5,
                            item.Name);
                    }
                }
                if (width != 1920) continue;
                Assert.Equal(330, Find<Grid>("ArchiveListPane").Bounds.Width, precision: 1);
                Assert.Equal(480, Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar).Bounds.Width, precision: 1);
                Assert.Contains(pane.Children, item => item is GridSplitter { IsEffectivelyVisible: true });
                Assert.All(new[] { "ArchiveOpenGallery", "ArchiveReadPosts", "ReaderThreadOpen" },
                    name => Assert.True(HasInlineLabel(Find<Button>(name)), name));
                Button find = Find<Button>("ReaderFindOpen");
                Assert.Contains(find, inline.Children);
                Assert.Equal(CommandCatalog.Label("reader.find"), AutomationProperties.GetName(find));
                Assert.Contains(Find<Button>("ReaderSettingsOpen"), inline.Children);
            }

            // Dogfood INT-R26: keep the archive list and the media sidebar open at
            // a fixed window width, and change only the space granted to the posts.
            BooruReviewTestPlatform.Resize(window, 1920);
            Layout("posts-width sweep base 1920 DIP");
            Grid toolbarRow = Find<Grid>("ReaderToolbarRow");
            double paneWidth = pane.Bounds.Width;
            double divider = ReaderMediaSidebarRules.SplitterWidth + ReaderMediaSidebarRules.Gaps(largeReader: false);
            Button reader = Find<Button>("ArchiveReadPosts"), gallery = Find<Button>("ArchiveOpenGallery");
            foreach (int width in new[] { 560, 600, 700, 940, 700, 600, 560 })
            {
                int sidebarWidth = (int)Math.Round(paneWidth - divider - width);
                page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarWidth = sidebarWidth });
                BooruComponentDispatcher.RecordPhase($"reader header ({language}): settling posts width {width} DIP (sidebar {sidebarWidth} DIP)");
                ContextGestures.Settle(window);
                Assert.True(page.IsMediaSidebarShown);
                Assert.True(Find<Grid>("ArchiveListPane").IsEffectivelyVisible);
                Assert.True(panels.IsEffectivelyVisible && threads.IsEffectivelyVisible && sidebar.IsEffectivelyVisible);
                Assert.InRange(toolbarRow.Bounds.Width, width - 0.5, width + 0.5);
                Assert.InRange(toolbar.LabelDecisionWidth, width - 0.5, width + 0.5);
                Assert.Contains(reader, toolbar.DirectHost!.Children);
                Assert.Contains(gallery, toolbar.DirectHost.Children);
                if (width >= 600)
                {
                    Assert.True(HasInlineLabel(reader), $"Reader label missing at {width} DIP ({language}).");
                    Assert.True(HasInlineLabel(gallery), $"Gallery label missing at {width} DIP ({language}).");
                }
                ToolbarWidthRegressionTests.CheckFit(toolbar);
            }

            static string Id(Control item) => WorkViewElement.GetId(item) ?? item.Name ?? item.GetType().Name;
            bool HasInlineLabel(Control item) => toolbar.DirectHost!.Children.Contains(item)
                && item.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Bounds.Width > 0 && !string.IsNullOrEmpty(label.Text));

            (int Step, bool More, string Overflow) ToolbarState() => (toolbar.SpaceStep, toolbar.More!.IsVisible,
                string.Join(",", toolbar.OverflowHost!.Children.Select(item => item.Name)));

            void AssertHeartBeforeTitle(double contentStart)
            {
                Assert.True(favorite.IsEffectivelyVisible);
                Rect heart = Within(favorite, header);
                Assert.InRange(heart.Left, contentStart - 1, contentStart + 1);
                Assert.Equal(24, heart.Width, precision: 1);
                Assert.InRange(Within(title, header).Left - heart.Right, 3, 5);
            }

            void Select(TabItem tab)
            {
                Assert.IsAssignableFrom<ISelectionItemProvider>(ControlAutomationPeer.CreatePeerForElement(tab)).Select();
                Layout($"selecting tab {tab.Name ?? tab.GetType().Name}");
            }

            void Layout(string step)
            {
                BooruComponentDispatcher.RecordPhase($"reader header ({language}): {step} · updating layout (1)");
                window.UpdateLayout();
                BooruComponentDispatcher.RecordPhase($"reader header ({language}): {step} · draining UI jobs");
                BooruComponentDispatcher.DrainJobs();
                BooruComponentDispatcher.RecordPhase($"reader header ({language}): {step} · updating layout (2)");
                window.UpdateLayout();
            }
        }
        finally
        {
            BooruComponentDispatcher.RecordPhase($"reader header ({language}): ending ArchivePage lifetime");
            page.EndLifetime();
            BooruComponentDispatcher.RecordPhase($"reader header ({language}): closing window");
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    private static void AssertUnderline(TabItem selected, TabItem inactive)
    {
        Thickness line = selected.BorderThickness;
        Assert.Equal(new Thickness(0, 0, 0, line.Bottom), line);
        Assert.True(line.Bottom > 0);
        Assert.NotEqual(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(selected.BorderBrush).Color);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(inactive.BorderBrush).Color);
    }

    private static Rect Within(Control item, Control container) => new(item.TranslatePoint(default, container)!.Value, item.Bounds.Size);
}
