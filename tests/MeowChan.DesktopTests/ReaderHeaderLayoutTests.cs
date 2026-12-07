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
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderHeaderLayoutTests
{
    [Theory]
    [InlineData("en", "8 posts · 29 s ago", "1 post · 29 s ago")]
    [InlineData("de", "8 Posts · vor 29 Sek.", "1 Post · vor 29 Sek.")]
    public void TheHeaderUsesLocalizedCountsAndTheCaptureAge(string language, string plural, string singular)
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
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
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { Sidebar = false });
            ResourceId id = new("fixture", "g", "42");
            string subject = "A long thread title " + new string('W', 220);
            ArchivedThreadView fixture = new(
                new(id, "https://fixture.invalid/g/thread/42", subject, "", ThreadSourceState.Archived, true,
                    DateTimeOffset.UnixEpoch, null, 1, 1),
                [new CapturedPost("42", 1, PostFieldPresence.All, Subject: subject, Html: "A post",
                    Attachments: [new CapturedAttachment(0, "test-image")])], decimalPostOrder: false);
            await page.LoadThreadAsync(id, preparedThread: fixture);
            await page.MediaLoadTask;

            T Find<T>(string name) where T : Control => Assert.IsAssignableFrom<T>(page.FindControl<Control>(name));
            Grid pane = Find<Grid>("ArchiveReaderPane");
            StackPanel rows = Find<StackPanel>("ReaderHeaderRows");
            HeaderBar header = Find<HeaderBar>("ReaderHeaderBar");
            TrimTipTextBlock title = Find<TrimTipTextBlock>("ArchiveReaderTitle");
            TextBlock status = Find<TextBlock>("ArchiveReaderStatus");
            ActionToolBar toolbar = Find<ActionToolBar>("ReaderToolbar");
            TabControl tabs = Find<TabControl>("ArchiveContentTabs");
            TabItem posts = Find<TabItem>("ArchivePostsTab"), media = Find<TabItem>("ArchiveMediaTab");
            ContentPresenter body = Find<ContentPresenter>("ReaderTabContent");
            SidebarToggleGroup panels = Find<SidebarToggleGroup>("ReaderSidebarToggles");
            ToggleButton threads = Find<ToggleButton>("ArchiveThreadListToggle");
            ToggleButton sidebar = Find<ToggleButton>("ReaderMediaSidebarToggle");
            Button fullscreen = Find<Button>("ArchiveReaderFullscreen");
            Button back = Find<Button>("ArchiveBackButton");

            Assert.Equal(Texts.T("archive.posts"), posts.Header);
            Assert.Equal(mediaLabel, media.Header);
            Assert.Equal(CommandCatalog.Label("archive.back-to-list"), AutomationProperties.GetName(back));
            Assert.Empty(header.EndChildren);
            PageHeader tabRow = Assert.IsType<PageHeader>(tabs.Parent);
            Assert.Equal(PageHeaderRole.TrailingTabs, PageHeader.GetRole(tabs));
            Assert.True(header.BackSlotIsFirst && header.EndSlotIsLast);
            Assert.Equal(new Control[] { threads, sidebar }, panels.Children);
            int previousTier = int.MaxValue;
            foreach (double width in new[] { 400d, 500d, 776d, 800d, 1280d, 1920d })
            {
                pane.Width = width;
                back.IsVisible = width <= 800;
                Layout();
                Rect titleBox = Within(title, header), statusBox = Within(status, header);
                Rect tabsBox = Within(tabs, header);
                if (width >= 776) Assert.False(tabRow.IsStacked);
                if (!tabRow.IsStacked) Assert.InRange(header.Bounds.Height, 28, 40);
                double contentStart = back.IsVisible ? Within(back, header).Right + HeaderBar.BackGap : 0;
                Assert.InRange(titleBox.Left, contentStart - 1, contentStart + 1);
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
                Assert.Equal(title.Text, ToolTip.GetTip(title));

                Rect bodyBox = Within(body, pane), toolbarBox = Within(toolbar, pane);
                Assert.Equal(header.Bounds.Height + rows.Spacing, toolbarBox.Top, precision: 1);
                Assert.InRange(bodyBox.Top - toolbarBox.Bottom, pane.RowSpacing, pane.RowSpacing + 2);
                // In the old layout the title, toolbar, and metadata were three rows, with a separate tab header below.
                double oldHeight = Math.Max(titleBox.Height, back.Bounds.Height) + statusBox.Height + tabsBox.Height
                    + toolbarBox.Height + 2 * rows.Spacing + pane.RowSpacing;
                Assert.True(oldHeight - bodyBox.Top >= 24);
                Assert.Same(posts.Content, body.Child);
                AssertUnderline(posts, media);

                Rect groupBox = Within(panels, toolbar);
                Assert.Equal(toolbar.Bounds.Width, groupBox.Right, precision: 1);
                Assert.InRange(groupBox.Left - Within(fullscreen, toolbar).Right,
                    ActionToolBarPanel.ItemGap - 1, ActionToolBarPanel.ItemGap + 1);
                Assert.Contains("segment-first", threads.Classes);
                Assert.Contains("segment-last", sidebar.Classes);
                Assert.InRange(Within(sidebar, panels).Left - Within(threads, panels).Right, -1, 0);

                var state = ToolbarState();
                Assert.True(state.Tier <= previousTier);
                if (width == 400) Assert.True(state.Tier > 0);
                if (width == 1280) Assert.Equal(0, state.Tier);
                previousTier = state.Tier;
                int passes = toolbar.DirectHost!.MeasurePassCount;
                toolbar.DirectHost.InvalidateMeasure();
                Layout();
                Assert.Equal(state, ToolbarState());
                Assert.InRange(toolbar.DirectHost.MeasurePassCount - passes, 1, 2);
                Assert.Equal(bodyBox, Within(body, pane));
            }

            pane.ClearValue(Layoutable.WidthProperty);
            foreach (int width in new[] { 1280, 1920 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Layout();
                Assert.InRange(window.ClientSize.Width, width - 1, width + 1);
                Assert.InRange(Within(title, pane).Left, -1, 1);
                Assert.InRange(Within(media, pane).Right, pane.Bounds.Width - 1, pane.Bounds.Width + 1);
                Rect groupBox = Within(panels, toolbar);
                Assert.InRange(groupBox.Right, toolbar.Bounds.Width - 1, toolbar.Bounds.Width + 1);
                Assert.InRange(groupBox.Left - Within(fullscreen, toolbar).Right,
                    ActionToolBarPanel.ItemGap - 1, ActionToolBarPanel.ItemGap + 1);
                if (width == 1920)
                {
                    Assert.Equal(0, toolbar.LabelTier);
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

            Select(media);
            Assert.Same(media, tabs.SelectedItem);
            Assert.Same(media.Content, body.Child);
            AssertUnderline(media, posts);
            Assert.True(page.ReaderArrowBelongsToNativeControl(media, Key.Left));
            Select(posts);
            Assert.Same(posts, tabs.SelectedItem);
            Assert.Same(posts.Content, body.Child);

            title.Text = "Fixture";
            Layout();
            Assert.False(title.IsTrimmed);
            Assert.Null(ToolTip.GetTip(title));
            Assert.InRange(Within(status, header).Left - Within(title, header).Right, 7, 9);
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

            (int Tier, bool More, string Overflow) ToolbarState() => (toolbar.LabelTier, toolbar.More!.IsVisible,
                string.Join(",", toolbar.OverflowHost!.Children.Select(item => item.Name)));

            void Select(TabItem tab)
            {
                Assert.IsAssignableFrom<ISelectionItemProvider>(ControlAutomationPeer.CreatePeerForElement(tab)).Select();
                Layout();
            }

            void Layout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
        finally
        {
            page.EndLifetime();
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    private static void AssertUnderline(TabItem selected, TabItem inactive)
    {
        Thickness line = selected.BorderThickness;
        Assert.Equal(new Thickness(0, 0, line.Bottom, 0), line);
        Assert.True(line.Bottom > 0);
        Assert.NotEqual(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(selected.BorderBrush).Color);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(inactive.BorderBrush).Color);
    }

    private static Rect Within(Control item, Control container) => new(item.TranslatePoint(default, container)!.Value, item.Bounds.Size);
}
