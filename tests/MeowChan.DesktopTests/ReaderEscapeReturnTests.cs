using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderEscapeReturnTests
{
    [Fact]
    public void LargeReaderEscapeReturnsFromSidebarSplitterAndThreadStripWhileOpenFlyoutOrInputAbsorbsFirst() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            page.ReaderLargeThreadListShownPreference = true;
            page.ArchiveThreadListEdgePreference = ThreadListEdge.Bottom;
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
            {
                ReaderMediaSidebar = true,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarSide = Config.ReaderMediaSidebarSideRight,
                ReaderMediaSidebarWidth = 420
            }));

            ResourceId threadId = new("4chan", "an", "5179475");
            ArchivedThreadView view = new(
                new ArchiveThreadSummary(threadId, "https://boards.4chan.org/an/thread/5179475", "Reader escape test", "",
                    ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 3, 1),
                [
                    new CapturedPost("5179475", 0, PostFieldPresence.All, Html: "OP body", Author: "anon",
                        Attachments: [new CapturedAttachment(0, "m0", OriginalFileName: "cat.jpg")]),
                    new CapturedPost("5179476", 1, PostFieldPresence.All, Html: "Reply body", Author: "anon")
                ],
                decimalPostOrder: true);

            ContentControl host = new();
            Window window = new() { Content = new Grid { Children = { page, host } }, Width = 1920, Height = 1080 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.LoadThreadAsync(view.Summary.Id, true, view);
                await page.MediaLoadTask;
                page.HostLargeReader(host, () => page.IsVisible = false, () => page.SetReaderScope([threadId]));
                ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
                posts.SelectedIndex = 0;
                ContextGestures.Settle(window);
                await page.MediaSidebarTask;

                ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                PanelResizeGrip splitter = Assert.IsType<PanelResizeGrip>(page.MediaSidebarResizeGrip);
                ListBox threads = page.FindControl<ListBox>("ArchiveThreads")!;
                SearchBox searchBox = page.FindControl<SearchBox>("ArchiveSearchText")!;
                ToggleButton filtersToggle = page.FindControl<ToggleButton>("ArchiveFilters")!;
                ToggleButton threadListToggle = page.FindControl<ToggleButton>("ArchiveThreadListToggle")!;
                sidebar.Describe("No. 5179475", "cat.jpg", "1280×720", canOpen: true, mediumKey: "m0");
                ContextGestures.Settle(window);

                int closeRequests = 0;
                page.CloseReaderRequested = () => closeRequests++;

                // Focus in Media sidebar (after docking right): TryDismissOverlay does NOT swallow Escape,
                // allowing shell Escape to return to Media / close the large reader without turning off the sidebar.
                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                Assert.False(page.TryDismissOverlay(sidebar.Frame));
                KeyEventArgs sidebarEsc = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = sidebar.Frame };
                sidebar.Frame.RaiseEvent(sidebarEsc);
                Assert.True(sidebarEsc.Handled);
                Assert.Equal(1, closeRequests);
                Assert.True(page.ReaderMedia.Sidebar);

                // Focus on Media sidebar splitter: Escape does not trap focus either.
                Assert.False(page.TryDismissOverlay(splitter));
                KeyEventArgs splitterEsc = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = splitter };
                splitter.RaiseEvent(splitterEsc);
                Assert.True(splitterEsc.Handled);
                Assert.Equal(2, closeRequests);

                // Focus in bottom Thread strip (cards, toolbar toggle, empty search box): Escape returns instead of staying trapped.
                Assert.False(page.TryDismissOverlay(threads));
                Assert.False(page.TryDismissOverlay(threadListToggle));
                searchBox.Text = string.Empty;
                Assert.False(SearchBox.OwnsEscape(searchBox));
                Assert.False(page.TryDismissOverlay(searchBox));

                // Open input with text owns Escape first (clears search text before reader can return).
                searchBox.Text = "cat";
                Assert.True(SearchBox.OwnsEscape(searchBox));
                searchBox.Text = string.Empty;

                // Open Media sidebar flyouts (settings menu and facts flyout) absorb the first Escape; the next Escape can return.
                FlyoutBase settingsFlyout = Assert.IsAssignableFrom<FlyoutBase>(sidebar.SettingsButton.Flyout);
                settingsFlyout.ShowAt(sidebar.SettingsButton);
                ContextGestures.Settle(window);
                Assert.True(settingsFlyout.IsOpen);
                Assert.True(page.TryDismissOverlay(sidebar.Frame));
                Assert.False(settingsFlyout.IsOpen);
                Assert.False(page.TryDismissOverlay(sidebar.Frame));

                sidebar.FactsFlyout.Toggle(sidebar.SettingsButton, sidebar, null, maximumShare: 100);
                ContextGestures.Settle(window);
                Assert.True(sidebar.FactsFlyout.IsOpen);
                Assert.True(page.TryDismissOverlay(sidebar.Frame));
                Assert.False(sidebar.FactsFlyout.IsOpen);
                Assert.False(page.TryDismissOverlay(sidebar.Frame));

                // Open Filter surface absorbs the first Escape; the next Escape can return.
                filtersToggle.IsChecked = true;
                ContextGestures.Settle(window);
                Assert.True(page.IsFilterSurfaceOpen);
                Assert.True(page.TryDismissOverlay(threads));
                Assert.False(page.IsFilterSurfaceOpen);
                Assert.False(page.TryDismissOverlay(threads));
            }
            finally
            {
                if (host.Content is Control hosted)
                {
                    host.Content = null;
                    page.AttachReader(hosted);
                }
                window.Content = null;
                window.Close();
                page.EndLifetime();
            }
        });

    [Fact]
    public void EmbeddedArchiveEscapeInMediaSidebarStillMovesFocusToPosts() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
            {
                ReaderMediaSidebar = true,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarWidth = 420
            }));

            ResourceId threadId = new("4chan", "an", "5179475");
            ArchivedThreadView view = new(
                new ArchiveThreadSummary(threadId, "https://boards.4chan.org/an/thread/5179475", "Embedded escape test", "",
                    ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 2, 1),
                [
                    new CapturedPost("5179475", 0, PostFieldPresence.All, Html: "OP body", Author: "anon",
                        Attachments: [new CapturedAttachment(0, "m0", OriginalFileName: "cat.jpg")]),
                    new CapturedPost("5179476", 1, PostFieldPresence.All, Html: "Reply body", Author: "anon")
                ],
                decimalPostOrder: true);

            Window window = new() { Content = page, Width = 1600, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.LoadThreadAsync(view.Summary.Id, true, view);
                ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
                posts.SelectedIndex = 0;
                ContextGestures.Settle(window);
                await page.MediaLoadTask;
                await page.MediaSidebarTask;

                ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                sidebar.Describe("No. 5179475", "cat.jpg", "1280×720", canOpen: true, mediumKey: "m0");
                ContextGestures.Settle(window);

                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                Assert.True(page.TryDismissOverlay(sidebar.Frame));
                Assert.True(posts.IsKeyboardFocusWithin);
                Assert.True(page.IsMediaSidebarShown);
            }
            finally
            {
                window.Content = null;
                window.Close();
                page.EndLifetime();
            }
        });
}
