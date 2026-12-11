using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;
using MeowChan.Tests.Shared;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

// The same private reader exercises the command surfaces in the archive split and the detached host.
internal static class ReaderToolbarChecks
{
    private const string ThreadId = "7400";

    private static readonly string[] Views = ["Barebones", "Simple", "Advanced"];

    internal static async Task RunAsync(MainWindow owner)
    {
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-reader-toolbar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            await CheckToolbarAsync(owner, profile, catalog);
        }
        finally
        {
            Directory.Delete(profile, recursive: true);
        }
    }

    private static async Task CheckToolbarAsync(MainWindow owner, string profile, ArchiveCatalog catalog)
    {
        ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
        ResourceId id = new("4chan", "g", ThreadId);
        Window? window = null;
        ArchivePage? page = null;
        try
        {
            CapturedPost[] posts = Enumerable.Range(0, 12).Select(index => new CapturedPost((7400 + index).ToString(), index, PostFieldPresence.All,
                PostedAt: DateTimeOffset.UnixEpoch.AddMinutes(index), Html: "<p>Reader toolbar post " + (7400 + index) + ".</p>",
                Attachments: index % 2 == 0 ? new[] { new CapturedAttachment(0, "media-" + (7400 + index), OriginalFileName: "picture-" + (7400 + index) + ".png") } : null)).ToArray();
            posts = await BindReaderMediaAsync(profile, id, posts);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://boards.4chan.org/g/thread/" + ThreadId, "Reader toolbar " + ThreadId,
                ThreadSourceState.Active, DateTimeOffset.UtcNow, profile, posts));
            page = new ArchivePage(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { });
            page.OpenGallery = (_, _, _) => Task.CompletedTask;
            page.OpenMediaGallery = (_, _, _) => Task.CompletedTask;
            Config config = new();
            page.QuickSettingsHost = ReaderSettingsProbe.StandIn(config);
            window = new Window { Width = 1380, Height = 820, Content = page, Title = "Private reader toolbar" };
            window.Show(owner);
            page.IsAvailable = true;
            await page.LoadThreadAsync(id);
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread != null);
            foreach (int width in new[] { 800, 1280, 1920 })
            {
                await SizeAsync(page, window, "Advanced", width);
                Grid root = page.FindControl<Grid>("ArchiveRoot")!;
                Grid reader = page.FindControl<Grid>("ArchiveReaderPane")!;
                Grid list = page.FindControl<Grid>("ArchiveListPane")!;
                ActionToolBar toolbar = Bar(page);
                Require(toolbar.Items.Contains(Named(page, "ArchivePostLinkOpen"))
                    && toolbar.Items.Contains(Named(page, "RefreshArchiveButton")),
                    $"The archive commands are missing from the reader at {width} DIP.");
                Require((!list.IsEffectivelyVisible || list.TranslatePoint(default, root)?.Y == 0)
                    && reader.TranslatePoint(default, root)?.Y == 0,
                    $"The archive panes do not start at the content top at {width} DIP.");
                Button archiveMenu = Named(page, "ArchiveReaderPageMenu");
                Require(Named(page, "ArchivePageMenu").IsEffectivelyVisible != archiveMenu.IsVisible
                    && (!archiveMenu.IsVisible || OnBar(toolbar, archiveMenu) != (UnderMore(toolbar, archiveMenu)
                        && toolbar.More?.IsEffectivelyVisible == true)), $"The archive needs one page menu at {width} DIP.");
                Require(page.FindControl<TrimTipTextBlock>("ArchiveReaderTitle")?.Text == page.CurrentThread!.DisplayTitle,
                    $"The reader has no thread title at {width} DIP.");
            }
            await SizeAsync(page, window, "Advanced", 1380);
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1")
            {
                await CheckPostReferenceAsync(page, window, catalog, id, profile, posts);
                page.AttachPrivateTags(owner.SessionHost);
            }

            await CheckReaderToolsAsync(page, window);
            await CheckMediaSelectionAsync(page, window, owner, posts);
            await CheckOrderAsync(page, window);
            Console.WriteLine("SMOKE reader-toolbar-order: actions and separators follow their groups, with Full screen and the sidebar switches docked at the right in all three views.");
            CheckReadIcon(page);
            Console.WriteLine("SMOKE reader-toolbar-read-icon: Large reader carries external-link; the gear, Tags and Thread carry their icons.");
            await CheckLocalizedResizeAsync(page, window);
            await CheckSectionsAsync(page, config);
            Console.WriteLine("SMOKE reader-settings-sections: sections, session rows, media rows and the conditional side row passed.");
            await CheckSessionDotAsync(page, window);
            Console.WriteLine("SMOKE reader-settings-session-dot: an active view filter marks the gear (dot, tip, accessible name), switching it off clears it.");
            await CheckNarrowAsync(page, window);
            Console.WriteLine("SMOKE reader-toolbar-narrow: Find and Thread stay reachable, and the display popover opens from a saved menu slot.");
            await CheckPanelToggleStabilityAsync(page, window);
            await CheckSidebarHostTransitionsAsync(page, window);
            await CheckResizeStabilityAsync(page, window);
            await CheckSidebarCollapseOnResizeAsync(page, window);
            await CheckReaderToolsAsync(page, window);
            Console.WriteLine("SMOKE reader-toolbar-right-edge: Full screen precedes Media with the thread list shown, hidden or unavailable, including the detached reader and a wide media sidebar.");
            await SizeAsync(page, window, "Advanced", 1380);
            ActionToolBar bar = Bar(page);
            Require(Named(page, "ArchiveThreadListToggle").IsVisible && !Named(page, "ArchiveReadPosts").IsVisible,
                "The wide large reader did not offer the Threads switch or retained the expand action.");
            CheckSeparators(bar, Named(page, "ArchiveOpenGallery"), () => "detached Reader at 1380");
            string headerState = "sidebar hidden";
            await Program.WaitUntilAsync(() => page.MediaSidebar is { IsEffectivelyVisible: true } sidebar
                && ReaderMediaSidebarChecks.HeaderControlsReachable(sidebar, out headerState),
                () => "The detached reader's media header controls are missing their top inset or are unreachable. " + headerState);
            await CaptureThemesAsync(window, "smoke-reader-toolbar-detached-1380-advanced");
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = theme;
            page?.EndLifetime();
            window?.Close();
        }
    }

    private static async Task<CapturedPost[]> BindReaderMediaAsync(string directory, ResourceId thread, CapturedPost[] posts)
    {
        Dictionary<string, object> entries = new();
        foreach (CapturedAttachment attachment in posts.SelectMany(post => post.Attachments ?? []))
        {
            string file = attachment.OriginalFileName!;
            byte[] png = BooruUiFixtures.Png(entries.Count + 1);
            await File.WriteAllBytesAsync(Path.Combine(directory, file), png);
            entries.Add(file, new
            {
                MediaIdentifier = attachment.MediaId, Variant = attachment.Variant, SourceUrl = "https://offline.invalid/" + file,
                FileName = file, OriginalFileName = file, Length = png.Length, Md5 = Convert.ToBase64String(MD5.HashData(png)),
                Sha256 = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant()
            });
        }
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        return await StrictMediaFixture.BindAsync(directory, thread, posts);
    }

    private static async Task CheckMediaSelectionAsync(ArchivePage page, Window window, MainWindow owner, IReadOnlyList<CapturedPost> posts)
    {
        await SizeAsync(page, window, "Simple", 800);
        await page.MediaLoadTask;
        var tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
        var tiles = page.FindControl<ListBox>("ArchiveMediaTiles")!;
        var status = page.FindControl<TextBlock>("ArchiveMediaSelectionStatus")!;
        var strip = page.FindControl<Control>("ArchiveMediaSelectionStrip")!;
        Button gallery = Named(page, "ArchiveMediaSelectionGallery"), queue = Named(page, "ArchiveMediaSelectionQueue");
        var originalOpen = page.OpenMediaGallery;
        var originalQueue = page.AddToTagQueue;
        List<(int Count, GalleryEntryKey Start)> requests = new();
        List<IReadOnlyList<GalleryEntry>> opened = new();
        List<int> queued = new();
        var galleryHost = owner.FindControl<ContentControl>("GalleryHost")!;
        ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderMediaActions")!;
        double originalMaximum = bar.MaxWidth;
        page.OpenMediaGallery = async (entries, start, origin) =>
        {
            requests.Add((entries.Count, start));
            IReadOnlyList<GalleryEntry>? visible = await owner.OpenMediaGalleryAsync(entries, start, origin,
                stillRequested: () => window.IsVisible);
            if (visible != null) opened.Add(visible);
        };
        page.AddToTagQueue = entries => { queued.Add(entries.Count); return Task.FromResult(string.Empty); };
        try
        {
            tabs.SelectedItem = page.FindControl<TabItem>("ArchiveMediaTab");
            await Program.WaitUntilAsync(() => tiles.IsEffectivelyVisible && tiles.ItemCount >= 3);
            page.ClearMediaSelection();
            Require(!strip.IsVisible, "The media selection strip occupies space without a selection.");
            tiles.Selection.Select(0);
            Require(strip.IsVisible && gallery.IsVisible && queue.IsVisible && status.Text == Texts.T("media.selection.count", 1),
                "A single file must offer Gallery, Queue and an explicit selection count.");
            ArchiveAssetRow file = page.SelectedMediaRows().Single();
            GalleryAssetKey asset = ArchiveMediaSelection.KeyOf(page.CurrentThread!.Summary, file);
            CapturedPost post = posts.Single(post => post.Attachments?.Any(attachment =>
                attachment.MediaId == file.Asset.MediaIdentifier && attachment.Variant == file.Asset.Variant) == true);
            CapturedAttachment attachment = post.Attachments!.Single();
            GalleryEntryKey expected = new(asset, post.PostId, attachment.Position);
            await OpenSelectionAsync(1);
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            Require(requests.SequenceEqual(new[] { (1, expected) }) && opened.Single().Single().EntryKey == expected
                && viewer.CurrentEntry?.EntryKey == expected,
                $"The single-file Gallery action opened {viewer.CurrentEntry?.EntryKey} instead of {expected}.");
            await CloseSelectionAsync();
            Console.WriteLine($"SMOKE reader-toolbar single file: {expected.PostId}/{expected.AttachmentPosition}, {expected.Asset.AssetId}, 1 visible entry.");

            tiles.Selection.Select(1);
            Require(status.Text == Texts.T("media.selection.count", 2) && gallery.IsVisible && queue.IsVisible,
                "Two selected files must keep Gallery and Queue available with the new count.");
            bar.MaxWidth = 180;
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                return bar.Bounds.Width is > 0 and <= 180 && bar.More?.IsEffectivelyVisible == true
                    && bar.OverflowHost?.Children.Count > 0;
            });
            ToggleButton more = bar.More ?? throw new InvalidOperationException("The media selection toolbar has no overflow control.");
            Require(more.IsEffectivelyVisible && bar.OverflowHost?.Children.Count > 0, "Actions must fit under More in the constrained toolbar.");
            more.IsChecked = true;
            await Program.WaitUntilAsync(() => bar.OverflowHost!.Children.OfType<Control>()
                .All(action => action.IsEffectivelyVisible && action.IsAttachedToVisualTree() && action.Bounds.Width > 0 && action.Bounds.Height > 0));
            await Program.WaitUntilAsync(() => queue.IsEffectivelyVisible && queue.IsEffectivelyEnabled
                && queue.IsAttachedToVisualTree() && queue.Bounds.Width > 0,
                () => "Queue cannot be reached on the constrained selection bar.");
            SmokeActionClick.Execute(queue);
            await Program.WaitUntilAsync(() => queued.Count > 0, () => "Queue did not receive the selection.");
            Require(queued.SequenceEqual(new[] { 2 }), "The queue action did not use both selected files.");

            more.IsChecked = true;
            Require(more.IsChecked == true, "The selection overflow did not open.");
            tiles.Selection.Select(2);
            Require(more.IsChecked == false && status.Text == Texts.T("media.selection.count", 3), "An outdated menu survived a selection change.");
            await OpenSelectionAsync(2);
            Require(requests.Select(request => request.Count).SequenceEqual(new[] { 1, 3 })
                && opened.Select(entries => entries.Count).SequenceEqual(new[] { 1, 3 }),
                "Selection as gallery did not use the updated scope.");
            await CloseSelectionAsync();
            SmokeActionClick.Execute(Named(page, "ArchiveMediaSelectionClear"));
            Require(page.SelectedMediaRows().Count == 0 && !strip.IsVisible, "Clear selection did not restore the zero-selection state.");
        }
        finally
        {
            if (requests.Count > 0 && galleryHost.IsEffectivelyVisible && galleryHost.Content is GalleryViewer viewer)
                GalleryViewerChecksAccess.Click(viewer, "GalleryClose");
            bar.MaxWidth = originalMaximum;
            page.OpenMediaGallery = originalOpen;
            page.AddToTagQueue = originalQueue;
            tabs.SelectedIndex = 0;
        }

        async Task OpenSelectionAsync(int expectedCalls)
        {
            await Program.WaitUntilAsync(() => gallery.IsEffectivelyVisible && gallery.IsEffectivelyEnabled && gallery.Bounds.Width > 0,
                () => "The selected-files Gallery action is not ready.");
            SmokeActionClick.Execute(gallery);
            await Program.WaitUntilAsync(() => opened.Count >= expectedCalls && galleryHost.IsEffectivelyVisible
                && galleryHost.Content is GalleryViewer viewer
                && viewer.GetGalleryVisualDescendants().OfType<Image>().Any(image =>
                    image.Name == "GalleryImage" && image.IsEffectivelyVisible && image.Source != null),
                () => $"Selected-files Gallery calls {opened.Count}/{expectedCalls}, visible host {galleryHost.IsEffectivelyVisible}.");
        }

        async Task CloseSelectionAsync()
        {
            GalleryViewerChecksAccess.Click((GalleryViewer)galleryHost.Content!, "GalleryClose");
            await Program.WaitUntilAsync(() => !galleryHost.IsEffectivelyVisible, () => "The selected-files Gallery did not close.");
        }
    }

    private static async Task CheckReaderToolsAsync(ArchivePage page, Window window)
    {
        await SizeAsync(page, window, "Simple", 1280);
        var posts = page.FindControl<ListBox>("ArchivePosts")!;
        var find = page.FindControl<Control>("ReaderFindBar")!;
        var query = page.FindControl<TextBox>("ReaderFindQuery")!;
        var optionRows = page.FindControl<Control>("ReaderFindFilters")!;
        Button thread = Named(page, "ReaderThreadOpen");
        KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        KeyEventArgs Press(Control source, Key key) => new()
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = primary, Source = source
        };

        await page.FocusPostAsync("7402");
        Require(page.TryOpenReaderFindByKey(Press(posts, Key.F)) && find.IsVisible && query.IsFocused,
            "Primary+F did not open Find and focus its editor.");
        query.Text = "Reader toolbar post";
        query.SelectionStart = 0;
        query.SelectionEnd = 6;
        await page.ThreadFindTask;
        Require(query.IsFocused && query.SelectionStart == 0 && query.SelectionEnd == 6,
            "Searching moved focus or changed the selected text in the editor.");
        Require(!optionRows.IsEffectivelyVisible, "Find starts with its filters exposed.");
        Button options = find.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetAutomationId(button) == "ReaderSearchOptions");
        SmokeActionClick.Execute(options);
        Require(optionRows.IsEffectivelyVisible, "Search options did not reveal the filters.");
        var media = page.FindControl<ToggleButton>("ReaderFindFilterMedia")!;
        var replies = page.FindControl<ToggleButton>("ReaderFindFilterReplies")!;
        var ownTags = page.FindControl<ToggleButton>("ReaderFindFilterOwnTags")!;
        media.IsChecked = replies.IsChecked = ownTags.IsChecked = true;
        Require(page.CurrentThreadFindOptions() is { HasMedia: true, HasReplies: true, OwnTagsOnly: true },
            "The three Find filters did not coexist.");
        replies.IsChecked = false;
        Require(page.CurrentThreadFindOptions() is { HasMedia: true, HasReplies: false, OwnTagsOnly: true },
            "Clearing one Find filter changed another.");
        media.IsChecked = ownTags.IsChecked = false;
        Require(page.TryDismissOverlay(options) && find.IsVisible && !optionRows.IsEffectivelyVisible && options.IsFocused,
            "Escape did not close the options and return to their opener inside Find.");
        Require(page.TryOpenReaderFindByKey(Press(query, Key.F)) && !find.IsVisible,
            "Primary+F did not close Find from its editor.");
        var findToggle = page.FindControl<ToggleButton>("ReaderFindOpen")!;
        SmokeActionClick.Execute(findToggle);
        Require(find.IsVisible && findToggle.IsChecked == true, "The Find opener did not show its active state.");
        SmokeActionClick.Execute(Named(page, "ReaderFindClose"));
        Require(!find.IsVisible && findToggle.IsChecked == false, "Find's close button left the opener active.");
        SmokeActionClick.Execute(findToggle);
        SmokeActionClick.Execute(findToggle);
        Require(!find.IsVisible && findToggle.IsChecked == false, "The active Find toggle could not close its bar.");

        Require(thread.Focus(), "Thread cannot receive keyboard focus.");
        SmokeActionClick.Execute(thread);
        Require(thread.ContextMenu is { IsOpen: true }, "Thread did not open its menu.");
        SmokeActionClick.Execute(thread);
        Require(thread.ContextMenu?.IsOpen != true, "A second Thread activation did not close the menu.");
        foreach (string command in new[] { "reader.thread-info", "reader.jump-to-day" })
        {
            SmokeActionClick.Execute(thread);
            ContextMenu menu = thread.ContextMenu ?? throw new InvalidOperationException("The Thread menu is missing.");
            MenuItem[] entries = menu.Items.OfType<MenuItem>().ToArray();
            foreach (string id in new[] { "reader.thread-info", "reader.jump-to-day", "thread.tags", "thread.favorite-toggle", "export.open-html-dialog" })
                Require(entries.Count(item => Equals(item.Tag, id)) == 1, $"Thread must offer {id} exactly once.");
            Require(!entries.Any(item => Equals(item.Tag, "archive.delete-permanently")), "Thread offers a permanent-delete command.");
            CommandBindings.InvokeAction(entries.Single(item => Equals(item.Tag, command)));
            await Program.WaitUntilAsync(() => page.IsReaderThreadInfoOpen && !menu.IsOpen,
                () => command + " opened no tool or left its menu underneath.");
            var surface = page.ReaderThreadInfoContent!;
            var presenter = surface.GetVisualAncestors().OfType<FlyoutPresenter>().First();
            var popup = TopLevel.GetTopLevel(presenter)!;
            await Program.WaitUntilAsync(() => presenter.IsArrangeValid && presenter.Bounds.Width > 0);
            double outerWidth = popup.Bounds.Width, innerWidth = surface.Bounds.Width, presenterWidth = presenter.Bounds.Width;
            Require(presenter.MaxWidth == 440 && innerWidth >= (command == "reader.thread-info" ? 435 : 379),
                "Thread info was measured below its configured first-open width.");
            presenter.InvalidateMeasure();
            await Dispatcher.UIThread.InvokeAsync(popup.UpdateLayout, DispatcherPriority.Background);
            Require(Math.Abs(popup.Bounds.Width - outerWidth) < 1 && Math.Abs(presenter.Bounds.Width - presenterWidth) < 1
                && Math.Abs(surface.Bounds.Width - innerWidth) < 1,
                "Thread info changed width on a second layout pass without a resize.");
            Require(page.TryDismissOverlay(), command + " could not be dismissed.");
            await Program.WaitUntilAsync(() => !page.IsReaderThreadInfoOpen && thread.IsFocused,
                () => command + " did not return focus to Thread.");
        }
        Require(page.TryRouteReaderThreadKey(Press(posts, Key.T)) && page.FindControl<Control>("ReaderTagBar")!.IsVisible,
            "Primary+T did not open tags for the reader's thread.");
        Require(page.TryRouteReaderThreadKey(Press(posts, Key.T)) && !page.FindControl<Control>("ReaderTagBar")!.IsVisible,
            "Primary+T did not close the tag tool.");
        Require(page.TryRouteReaderThreadKey(Press(posts, Key.T)), "The tag tool did not reopen.");
        SmokeActionClick.Execute(Named(page, "ReaderTagClose"));
        Require(!page.FindControl<Control>("ReaderTagBar")!.IsVisible, "Tags' close button left the tag bar open.");

        await page.MediaLoadTask;
        await page.FocusPostAsync("7402");
        ArchiveAttachmentView? attachment = null;
        await Program.WaitUntilAsync(() =>
        {
            window.UpdateLayout();
            attachment = posts.GetVisualDescendants().OfType<ArchiveAttachmentView>()
                .FirstOrDefault(view => view.GetVisualAncestors().OfType<ListBoxItem>()
                    .Any(card => card.DataContext is ArchivePostRow { Id: "7402" }));
            return attachment is { IsEffectivelyVisible: true };
        });
        attachment!.PreviewButton.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps });
        await Program.WaitUntilAsync(() => page.ArchiveMediaMenu is { IsOpen: true });
        ContextMenu attachmentMenu = page.ArchiveMediaMenu!;
        Require(page.ArchiveMediaMenuSession?.Target?.PostId == "7402" && attachmentMenu.Items.OfType<MenuItem>()
            .Any(item => Equals(item.Tag, "gallery.open") && item.IsEnabled), "The attachment menu lost its exact post or Gallery action.");
        attachmentMenu.Close();
    }

    private static async Task CheckPostReferenceAsync(ArchivePage page, Window window, ArchiveCatalog catalog,
        ResourceId thread, string profile, CapturedPost[] posts)
    {
        const string pinPost = "7401";
        const string updatedText = "Updated reference after a local reload.";
        var layout = page.FindControl<Grid>("ReaderReferenceLayout")!;
        var pane = page.FindControl<Border>("ReaderReferencePane")!;
        var body = page.FindControl<ReaderBodyTextBlock>("ReaderReferenceBody")!;
        var toggle = page.FindControl<Button>("ReaderReferenceToggle")!;
        var postSurface = page.FindControl<Grid>("ReaderPostSurface")!;
        var list = page.FindControl<ListBox>("ArchivePosts")!;
        using MediaNativeInput input = new(window);
        bool ThreadSelected(string post) => list.SelectedItem is ArchivePostRow row && row.Id == post;
        bool ReferenceTextIs(string text) => body.Document?.Text.Trim() == text;

        await UsePostMenuAsync(expectedLabel: "reader.reference.pin");
        await Program.WaitUntilAsync(() => pane.IsEffectivelyVisible && ReferenceTextIs("Reader toolbar post 7401."));
        Require(layout.Bounds.Width >= 760 && Grid.GetColumn(pane) == 1 && pane.Bounds.Width > 0
            && list.IsEffectivelyEnabled && postSurface.Bounds.Width > 0 && !toggle.IsEffectivelyVisible,
            "The wide reference does not sit alongside an enabled thread.");
        await page.FocusPostAsync("7402");
        await Program.WaitUntilAsync(() => ThreadSelected("7402") && ReferenceTextIs("Reader toolbar post 7401."));
        Program.CaptureWindow(window, "smoke-reader-post-reference-wide.png");

        await SizeAsync(page, window, "Advanced", 760);
        await Program.WaitUntilAsync(() => layout.Bounds.Width < 760 && toggle.IsEffectivelyVisible && !pane.IsEffectivelyVisible);
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => pane.IsEffectivelyVisible && Grid.GetColumn(pane) == 0
            && !postSurface.IsEffectivelyEnabled && ReferenceTextIs("Reader toolbar post 7401."));
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => !pane.IsEffectivelyVisible && postSurface.IsEffectivelyEnabled);

        CapturedPost[] updated = [.. posts.Select(post => post.PostId == pinPost ? post with { Html = "<p>" + updatedText + "</p>" } : post)];
        await catalog.CaptureAsync(new CapturedThreadSnapshot(thread, "https://boards.4chan.org/g/thread/" + ThreadId,
            "Reader toolbar " + ThreadId, ThreadSourceState.Active, DateTimeOffset.UtcNow, profile, updated));
        await page.LoadThreadAsync(thread, resetPage: false);
        await Program.WaitUntilAsync(() => !page.IsBusy && toggle.IsEffectivelyVisible);
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => pane.IsEffectivelyVisible && ReferenceTextIs(updatedText));
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => !pane.IsEffectivelyVisible && postSurface.IsEffectivelyEnabled);

        await UsePostMenuAsync(expectedLabel: "reader.reference.unpin");
        await Program.WaitUntilAsync(() => !toggle.IsEffectivelyVisible && !pane.IsEffectivelyVisible && body.Document == null);
        await SizeAsync(page, window, "Advanced", 1380);
        Console.WriteLine("SMOKE reader-post-reference: native post menu pin/unpin, wide pane beside a different selected post, compact switch, renewed text after catalog reload.");

        async Task UsePostMenuAsync(string expectedLabel)
        {
            await page.FocusPostAsync(pinPost);
            Control? card = null;
            await Program.WaitUntilAsync(() => ThreadSelected(pinPost)
                && list.SelectedItem is { } row && (card = list.ContainerFromItem(row) as Control) is { IsEffectivelyVisible: true });
            ReaderBodyTextBlock source = card!.GetVisualDescendants().OfType<ReaderBodyTextBlock>().First();
            await input.RightClickAsync(source);
            await Program.WaitUntilAsync(() => page.PostMenu?.IsOpen == true);
            MenuItem action = page.PostMenu!.Items.OfType<MenuItem>()
                .Single(item => AutomationProperties.GetAutomationId(item) == "post.pin-reference");
            Require(Equals(action.Header, Texts.T(expectedLabel)), "The actual post menu offered the wrong reference action.");
            await input.ClickAsync(action);
        }
    }

    // Use the real shell for the existing open/close delegates and focus return, with managed input only.
    internal static async Task CheckContinueFromHiddenListAsync(MainWindow window, ResourceId thread)
    {
        await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        ContentControl host = window.FindControl<ContentControl>("ReaderHost")!;
        Control list = page.FindControl<Control>("ArchiveListPane")!;
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        Button open = Named(page, "ArchiveReadPosts"), close = Named(page, "ArchiveCloseReader"), back = Named(page, "ArchiveBackButton");
        ActionToolBar bar = Bar(page);
        string language = Texts.Language;
        bool hidden = page.ArchiveThreadListHiddenPreference;
        async Task ResizeAsync(double width)
        {
            window.Width = width;
            window.Height = 920;
            await Program.WaitUntilAsync(() => { window.UpdateLayout(); return PresentationChecks.MatchesRequestedSize(window, width, 920); });
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        bool LabelIs(string label) => OnBar(Bar(page), open)
            && open.Content is IconLabel { Icon: Border } content && content.Text == label
            && AutomationProperties.GetName(open) == label;
        bool OnReadingPost() => page.CurrentThread?.Summary.Id == thread && posts.SelectedItem is ArchivePostRow { Id: "1005" };

        try
        {
            Texts.SetLanguage("en");
            await page.ReaderLocalizationTask;
            page.ArchiveLayoutPreference = "List";
            page.ArchiveThreadListHiddenPreference = false;
            await ResizeAsync(1520);
            await Program.WaitUntilAsync(() => !page.IsBusy && list.IsEffectivelyVisible);
            await page.LoadThreadAsync(thread);
            await page.MediaLoadTask;
            await page.FocusPostAsync("1005");
            await Program.WaitUntilAsync(() => OnReadingPost() && LabelIs("Reader"),
                () => "The shown list did not retain the compact reader action and selected post.");

            double originalBarWidth = bar.Width;
            try
            {
                // Keep the post-column budget constant to isolate the switch from responsive label changes.
                bar.Width = bar.LabelDecisionWidth;
                window.UpdateLayout();
                int step = bar.SpaceStep;
                Button toggle = Named(page, "ArchiveThreadListToggle");
                var widths = bar.DirectHost!.Children
                    .SelectMany(item => item is SidebarToggleGroup group ? group.Children.AsEnumerable() : new[] { item })
                    .OfType<Button>().Where(button => button != toggle && OnBar(bar, button))
                    .ToDictionary(button => button, button => button.Bounds.Width);
                string tip = CommandBindings.Tooltip("reader.expand", visibleLabel: "Continue in the large reader", keyContext: "reader");
                Require(widths.ContainsKey(open) && Equals(ToolTip.GetTip(open), tip), "The shown list lost the Reader label or continuation tooltip.");
                foreach (bool hide in new[] { true, false, true })
                {
                    page.ArchiveThreadListHiddenPreference = hide;
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Require(page.IsThreadListHiddenBySwitch == hide && bar.SpaceStep == step && LabelIs("Reader")
                        && Equals(ToolTip.GetTip(open), tip)
                        && widths.All(item => OnBar(bar, item.Key) && Math.Abs(item.Key.Bounds.Width - item.Value) <= 0.5),
                        "Threads changed an action's width or the Reader presentation at a fixed toolbar width.");
                }
            }
            finally { bar.Width = originalBarWidth; }
            foreach ((string code, string continuation) in new[] { ("en", "Continue in the large reader"), ("de", "Im großen Reader weiterlesen") })
            {
                Texts.SetLanguage(code);
                await page.ReaderLocalizationTask;
                await Program.WaitUntilAsync(() => LabelIs("Reader"));
                string tip = CommandBindings.Tooltip("reader.expand", visibleLabel: continuation, keyContext: "reader");
                Require(page.IsThreadListHiddenBySwitch && !list.IsEffectivelyVisible && !back.IsEffectivelyVisible
                    && Equals(ToolTip.GetTip(open), tip) && AutomationProperties.GetHelpText(open) == tip,
                    $"The {code} reader action did not match its hidden-list presentation.");
            }

            Require(open.Focus(), "Could not focus the existing reader action.");
            SmokeActionClick.Execute(open);
            await Program.WaitUntilAsync(() => host.IsVisible && page.IsLargeReader && !page.IsBusy && OnReadingPost(),
                () => "The existing reader action did not open the same post in the large reader.");
            var galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
            SmokeActionClick.Execute(Named(page, "ArchiveOpenGallery"));
            await Program.WaitUntilAsync(() => galleryHost.IsVisible && galleryHost.Content is GalleryViewer,
                () => "Gallery did not open from the large reader's toolbar.");
            GalleryViewerChecksAccess.Click((GalleryViewer)galleryHost.Content!, "GalleryClose");
            await Program.WaitUntilAsync(() => !galleryHost.IsVisible && host.IsVisible && OnReadingPost(),
                () => "Leaving the gallery did not return to the exact post in the large reader.");
            Require(!open.IsVisible && close.IsEffectivelyVisible && close.Focus(), "The detached reader did not offer just its own way back.");
            SmokeActionClick.Execute(close);
            await Program.WaitUntilAsync(() => !host.IsVisible && !page.IsLargeReader && OnReadingPost()
                && LabelIs("Reader") && ReferenceEquals(window.FocusManager?.GetFocusedElement(), open),
                () => "Closing the large reader did not restore the post and focus to the existing action.");
            Require(page.IsThreadListHiddenBySwitch && !list.IsEffectivelyVisible, "Closing the reader reopened the thread list.");

            await ResizeAsync(760);
            Require(LabelIs("Reader") && back.IsEffectivelyVisible && !page.CanToggleThreadList,
                "The narrow reader did not keep its compact action and separate way back.");
            SmokeActionClick.Execute(back);
            await Program.WaitUntilAsync(() => list.IsEffectivelyVisible && !open.IsEffectivelyVisible);
        }
        finally
        {
            page.ArchiveThreadListHiddenPreference = hidden;
            Texts.SetLanguage(language);
            await page.ReaderLocalizationTask;
        }
        Console.WriteLine("SMOKE reader-continue-hidden-list: EN/DE action, same post in the large reader, focus back to the action and narrow list navigation.");
    }

    private static async Task SizeAsync(ArchivePage page, Window window, string view, double width)
    {
        page.ArchiveColumnModePreference = view;
        window.Width = width; window.Height = 820;
        await Program.WaitUntilAsync(() => { window.UpdateLayout(); return PresentationChecks.MatchesRequestedSize(window, width, 820); },
            () => "window " + window.Bounds.Size + " is not " + width + " x 820");
        for (int pass = 0; pass < 3; pass++) await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Require(page.ReaderWorkView.ToString() == view, "The reader is laid out for " + page.ReaderWorkView + ", not " + view + ".");
    }

    private static ActionToolBar Bar(ArchivePage page) => page.FindControl<ActionToolBar>("ReaderToolbar")!;
    private static Button Named(ArchivePage page, string name) => page.FindControl<Button>(name)!;

    private static bool OnBar(ActionToolBar bar, Control item)
    {
        Control slot = item.GetVisualParent() is SidebarToggleGroup group ? group : item;
        return bar.DirectHost?.Children.Contains(slot) == true && item.IsEffectivelyVisible && item.Bounds.Width > 0;
    }

    private static bool UnderMore(ActionToolBar bar, Control item) => bar.IsInOverflow(item);

    private static async Task CheckSidebarHostTransitionsAsync(ArchivePage page, Window window)
    {
        ReaderMediaPreferences preferences = page.ReaderMedia;
        Button threads = Named(page, "ArchiveThreadListToggle");
        Control list = page.FindControl<Control>("ArchiveListPane")!;
        try
        {
            page.ApplyReaderMediaPreferences(preferences with { Sidebar = true, SidebarAlways = true, SidebarRight = true, SidebarWidth = 800 });
            foreach ((double width, bool hideList, bool listAvailable) in new[]
            {
                (1920d, true, true), (1380d, false, true), (1080d, false, true), (760d, false, false), (1920d, false, true)
            })
            {
                page.ArchiveThreadListHiddenPreference = hideList;
                await SizeAsync(page, window, "Advanced", width);
                string context = $"embedded Reader at {width} DIP, thread list {(hideList ? "hidden by switch" : "automatic")}";
                Require(OnBar(Bar(page), threads) == listAvailable && list.IsEffectivelyVisible == (listAvailable && !hideList),
                    $"Unexpected thread list or Threads switch visibility in the {context}.");
                CheckRightEdge(page, context);
            }

            // Both sidebars reduce the reader's measured width before detaching it into a larger host.
            Require(page.IsMediaSidebarShown && list.IsEffectivelyVisible && OnBar(Bar(page), Named(page, "ReaderFindOpen")),
                "The reduced embedded Reader did not keep Find reachable alongside both sidebars.");
            window.Content = page.DetachReader();
            foreach (double width in new[] { 1920d, 760d, 1920d })
            {
                await SizeAsync(page, window, "Advanced", width);
                Require(Named(page, "ArchiveThreadListToggle").IsVisible == (width == 1920d)
                    && list.IsEffectivelyVisible == (width == 1920d)
                    && page.IsMediaSidebarShown && page.IsMediaSidebarAtBottom == (width != 1920d),
                    $"Unexpected sidebar placement or Threads switch visibility in the detached Reader at {width} DIP.");
                CheckRightEdge(page, $"detached Reader at {width} DIP");
            }
            Program.CaptureWindow(window, "smoke-reader-toolbar-detached-1920-media-right.png");
        }
        finally
        {
            page.ArchiveThreadListHiddenPreference = false;
            page.ApplyReaderMediaPreferences(preferences);
        }
    }

    internal static void CheckRightEdge(ArchivePage page, string context)
    {
        ActionToolBar bar = Bar(page);
        Button fullscreen = Named(page, "ArchiveReaderFullscreen");
        Button media = Named(page, "ReaderMediaSidebarToggle");
        Require(OnBar(bar, fullscreen) && OnBar(bar, media), $"Full screen and Media must both be on the toolbar at {context}.");
        string tip = CommandBindings.Tooltip("window.fullscreen");
        Require(fullscreen.Content is Border { OpacityMask: ImageBrush icon }
            && ReferenceEquals(icon.Source, CommandBindings.IconMask("maximize"))
            && Math.Abs(fullscreen.Bounds.Width - fullscreen.Bounds.Height) <= 0.5
            && AutomationProperties.GetName(fullscreen) == CommandCatalog.Label("window.fullscreen")
            && Equals(ToolTip.GetTip(fullscreen), tip) && AutomationProperties.GetHelpText(fullscreen) == tip,
            $"Full screen must stay square and retain its icon, accessible name and shortcut at {context}.");
        ActionToolBarPanel panel = PanelOf(bar, fullscreen);
        Require(media.Parent is SidebarToggleGroup group && panel.Children.Contains(group)
            && Math.Abs(group.Bounds.Left - fullscreen.Bounds.Right - ActionToolBarPanel.ItemGap) <= 1
            && Math.Abs(group.Bounds.Center.Y - fullscreen.Bounds.Center.Y) <= 1
            && media.TranslatePoint(new Point(media.Bounds.Width, 0), bar) is { } edge
            && Math.Abs(edge.X - bar.Bounds.Width) <= 1,
            $"Full screen must immediately precede the sidebar group and Media must end the row at {context}. "
            + $"Toolbar: {string.Join(", ", panel.Children.Where(item => item.IsVisible).Select(item => $"{item.Name} {item.Bounds}"))}.");
        Button threads = Named(page, "ArchiveThreadListToggle");
        Require(ReferenceEquals(threads.Parent, media.Parent) && (!threads.IsVisible
            || threads.Classes.Contains("segment-first") && media.Classes.Contains("segment-last")
            && Math.Abs(threads.Bounds.Right - media.Bounds.Left) <= 1),
            $"The Threads and Media switches need a shared edge when both are shown at {context}.");
    }

    private static async Task CheckOrderAsync(ArchivePage page, Window window)
    {
        ActionToolBar bar = Bar(page);
        Button find = Named(page, "ReaderFindOpen"), thread = Named(page, "ReaderThreadOpen");
        Button gallery = Named(page, "ArchiveOpenGallery");
        string[] moved = ["ReaderTagsOpen", "ArchiveCurrentThreadFavorite", "ExportArchiveButton", "ReaderThreadInfoOpen", "ReaderThreadDayOpen"];
        foreach (string view in Views)
        {
            string[]? first = null;
            foreach (double width in new[] { 800d, 1280d, 1920d, 800d })
            {
                await SizeAsync(page, window, view, width);
                string Describe() => $"{view} at {width} DIP, toolbar {bar.Bounds.Width:0.##} DIP";
                Require(new[] { gallery, find, thread }.All(item => OnBar(bar, item) || UnderMore(bar, item)),
                    "A Reader action is missing at " + Describe());
                void CheckThreadChevron()
                {
                    bool threadLabel = thread.GetVisualDescendants().OfType<IconLabel>().Any(content => content.Label.IsEffectivelyVisible);
                    double chevronSlot = threadLabel ? WorkspaceMetrics.ChevronNormal : WorkspaceMetrics.ChevronCompact;
                    Require(thread.GetVisualDescendants().OfType<IconGlyph>()
                        .Any(chevron => chevron.IsEffectivelyVisible && chevron.Role == WorkspaceIcons.ChevronDown
                            && chevron.Bounds.Size == new Size(chevronSlot, chevronSlot)),
                        "The Thread menu lost its chevron at " + Describe());
                }
                Require(moved.All(name => ActionToolBar.GetOmitted(Named(page, name)) && !UnderMore(bar, Named(page, name))),
                    "A grouped action still competes with the Thread menu at " + Describe());
                Control[] offered = bar.Items.OfType<Control>().Where(item => item.IsVisible && !ActionToolBar.GetOmitted(item)).ToArray();
                await CheckReachabilityAsync(bar, offered, Describe, thread, CheckThreadChevron);
                ActionToolBarPanel panel = PanelOf(bar, Named(page, "ArchiveReaderFullscreen"));
                Control[] inline = panel.Children.Where(item => item.IsVisible).ToArray();
                Require(inline.All(item => item.Bounds.Width > 0 && item.Bounds.Left >= -0.5 && item.Bounds.Right <= panel.Bounds.Width + 0.5),
                    "A visible control is clipped at " + Describe());
                if (width == 1920)
                    Require(new[] { gallery, find, thread }.All(button => button.GetVisualDescendants().OfType<IconLabel>()
                            .Any(content => content.Label.IsEffectivelyVisible)),
                        "Gallery, Find or Thread lacks its label at " + Describe());
                if (width == 800)
                {
                    string[] arrangement = inline.Select(item => item.Name ?? item.GetType().Name).ToArray();
                    if (first == null) first = arrangement;
                    else Require(first.SequenceEqual(arrangement), "The 800 DIP placement changed after resizing back.");
                }
                CheckRightEdge(page, Describe());
                CheckSeparators(bar, find, Describe);
                if (width == 1280) await CaptureThemesAsync(window, "smoke-reader-toolbar-1280-" + view.ToLowerInvariant());
            }
        }
        await SizeAsync(page, window, "Advanced", 1380);
    }

    private static async Task CheckReachabilityAsync(ActionToolBar bar, Control[] offered, Func<string> describe,
        Control thread, Action checkThreadChevron)
    {
        Control[] overflow = offered.Where(item => UnderMore(bar, item)).ToArray();
        Require(offered.All(item => OnBar(bar, item) != UnderMore(bar, item)),
            $"An offered action must appear on exactly one surface in {describe()}.");
        ToggleButton more = bar.More!;
        Require(more.IsEffectivelyVisible == (overflow.Length > 0),
            $"More visibility does not match the offered overflow actions in {describe()}.");
        if (OnBar(bar, thread)) checkThreadChevron();
        if (overflow.Length == 0) return;

        Require(more.Focus(), $"Could not focus More in {describe()}.");
        more.IsChecked = true;
        Control[] targets = overflow.Select(bar.OverflowPresentation)
            .Select(presentation => presentation is CascadingMenu cascade ? cascade.Row : presentation).ToArray();
        await Program.WaitUntilAsync(() => targets.All(item => item.IsEffectivelyVisible && item.Bounds.Width > 0),
            () => $"An action was not shown in the open More in {describe()}: "
                + string.Join(", ", targets.Where(item => !item.IsEffectivelyVisible || item.Bounds.Width <= 0).Select(item => item.Name)));
        if (overflow.Contains(thread))
            Require(bar.OverflowPresentation(thread) is CascadingMenu { Row.HasSubMenu: true },
                $"The Thread menu has no submenu in More in {describe()}.");
        Control? focused = null;
        foreach (Control item in targets.Where(item => item.IsEffectivelyEnabled))
        {
            Require(item.Focusable && item.Focus(NavigationMethod.Directional) && item.IsFocused,
                $"The enabled overflow action {item.Name} cannot receive keyboard focus in {describe()}.");
            focused = item;
        }
        if (focused == null)
        {
            more.IsChecked = false;
            return;
        }
        focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => more.IsChecked != true && more.IsFocused,
            () => $"Escape did not close More and return focus in {describe()}.");
    }

    private static ActionToolBarPanel PanelOf(ActionToolBar bar, Control onBar) =>
        bar.GetVisualDescendants().OfType<ActionToolBarPanel>().First(panel => panel.Children.Contains(onBar));

    // Check the docked edge and the separators between adjacent visible groups.
    private static void CheckSeparators(ActionToolBar bar, Control anchor, Func<string> describe)
    {
        ActionToolBarPanel panel = PanelOf(bar, anchor);
        Control[] shown = panel.Children.Where(child => child.IsVisible && child.Bounds.Width > 0).ToArray();
        if (ActionToolBar.IsEnd(shown[^1]))
            Require(Math.Abs(panel.Bounds.Width - shown[^1].Bounds.Right) <= 1, "The view group is off the right edge in " + describe());
        IReadOnlyList<int> starts = ActionToolBarPanel.GroupStarts(shown.Select(ActionToolBar.GetGroup).ToArray(), shown.Select(_ => true).ToArray());
        int[] separated = starts.Where(index => !ActionToolBar.IsEnd(shown[index])
            || shown[index].Bounds.Left - shown[index - 1].Bounds.Right <= ActionToolBarPanel.GroupGap + 0.5).ToArray();
        Require(panel.GroupSeparators.Count == separated.Length, "The bar draws " + panel.GroupSeparators.Count + " lines for " + separated.Length + " adjacent group changes in " + describe()
            + ": " + string.Join(", ", shown.Select(item => item.Name + "/" + ActionToolBar.GetGroup(item))));
        for (int index = 0; index < separated.Length; index++)
        {
            Rect line = panel.GroupSeparators[index];
            Control before = shown[separated[index] - 1], after = shown[separated[index]];
            Require(line.X >= before.Bounds.Right - 1 && line.Right <= after.Bounds.X + 1, "A line is not between " + before.Name + " and " + after.Name + " in " + describe() + ": " + line);
        }
    }

    private static void CheckReadIcon(ArchivePage page)
    {
        Require(Named(page, "ArchiveReadPosts").Content is IconLabel { Icon: Border { OpacityMask: ImageBrush icon }, Text.Length: > 0 }
            && ReferenceEquals(icon.Source, CommandBindings.IconMask("external-link")), "Large reader does not show its external-link icon before its text.");
        Require(IconButtons.KeyOf(Named(page, "ReaderSettingsOpen")) == "settings", "The gear does not carry the settings icon.");
        Require(IconButtons.KeyOf(Named(page, "ReaderTagsOpen")) == "tag", "Tags do not carry the tag icon: " + IconButtons.KeyOf(Named(page, "ReaderTagsOpen")));
        ActionToolBar bar = Bar(page);
        string[] twins = bar.Items.OfType<Button>().Where(button => IconButtons.KeyOf(button) == "external-link").Select(button => button.Name ?? "?").ToArray();
        Require(twins.Length == 0, "A reader bar button still carries the external-link of 'Open source in browser': " + string.Join(", ", twins));
        Require(Named(page, "ArchiveOpenGallery").Content is IconLabel { Icon: Border { OpacityMask: ImageBrush gallery }, Text.Length: > 0 }
            && !ReferenceEquals(gallery.Source, CommandBindings.IconMask("external-link")), "Read and Gallery carry the same icon.");
    }

    private static async Task CheckSectionsAsync(ArchivePage page, Config config)
    {
        QuickSettingsSurface surface = await ReaderSettingsProbe.OpenAsync(page);
        // R15: the sections sit on three tabs; a heading stands only over rows that are shown, and only on the tab that is shown.
        // The Thread section holds the live switch, which the page offers for a watched thread.
        string[] Headings() => surface.SectionHeadings.Where(heading => heading.IsVisible).Select(heading => heading.Text ?? "").ToArray();
        void RequireHeadings(string tab, string[] keys)
        {
            string[] expectedHeadings = keys.Select(key => Texts.T("quicksettings.reader.section." + key)).ToArray();
            string[] shown = Headings();
            Require(shown.SequenceEqual(expectedHeadings), "The popover's sections on the " + tab + " tab are " + string.Join(" | ", shown) + ", expected " + string.Join(" | ", expectedHeadings));
        }
        Require(surface.TabButtons.Select(tab => tab.Id).SequenceEqual(new[] { "display", "media", "video" }) && surface.ActiveTabId == "display",
            "The popover does not open on its first tab of three.");
        RequireHeadings("display", new[] { "view", "text" }
            .Concat(ReaderSettingsProbe.Row(surface, "watch.follow-live").IsEffectivelyVisible ? new[] { "thread" } : []).ToArray());
        Require(surface.SessionCommandIds.Take(3).SequenceEqual(new[] { "reader.view.media-only", "reader.view.hide-media", "reader.view.conversation" })
            && surface.SessionCommandIds.Contains("watch.follow-live"), "The session rows are " + string.Join(", ", surface.SessionCommandIds));
        Require(surface.EditorOf(ReaderQuickSettings.MediaClickFieldId) != null, "The popover has no row for what a click on a medium does.");
        Require(surface.EditorOf(SettingsFieldId.ReaderMediaSidebar) != null && surface.EditorOf(SettingsFieldId.ReaderPostWidth) != null, "Media sidebar or post width row is missing.");
        Require(ReaderQuickSettings.Fields.Count == surface.Editors.Count, "The popover has " + surface.Editors.Count + " setting rows, the layout " + ReaderQuickSettings.Fields.Count + ".");
        Require(surface.SelectTab("media"), "The media tab is missing.");
        RequireHeadings("media", new[] { "media" });
        // A row that depends on another switch is shown only while it is on.
        config.ReaderMediaSidebar = false; surface.SyncFromConfig();
        Require(!surface.IsRowShown(SettingsFieldId.ReaderMediaSidebarSide), "The sidebar side row is shown while the sidebar is off.");
        config.ReaderMediaSidebar = true; surface.SyncFromConfig();
        Require(surface.IsRowShown(SettingsFieldId.ReaderMediaSidebarSide), "The sidebar side row is hidden while the sidebar is on.");
        config.ReaderMediaSidebar = false; surface.SyncFromConfig();
        Require(surface.SelectTab("video"), "The video tab is missing.");
        RequireHeadings("video", new[] { "postVideo", "sidebarVideo" });
        Require(surface.SelectTab("display") && surface.ActiveTabId == "display", "The popover did not return to its first tab.");
        await CaptureThemesAsync(TopLevel.GetTopLevel(page) as Window, "smoke-reader-settings-popover");
        await ReaderSettingsProbe.CloseAsync(page);
    }

    private static async Task CheckSessionDotAsync(ArchivePage page, Window window)
    {
        Button gear = Named(page, "ReaderSettingsOpen");
        Avalonia.Controls.Shapes.Ellipse? Dot() => gear.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().FirstOrDefault(dot => dot.Name == "ReaderSettingsDot");
        Require(!page.IsReaderSettingsMarked && Dot() is not { IsVisible: true }, "The gear is marked without a view filter.");
        QuickSettingsSurface surface = await ReaderSettingsProbe.OpenAsync(page);
        CheckBox onlyMedia = ReaderSettingsProbe.Switch(surface, "reader.view.media-only");
        onlyMedia.IsChecked = true;
        await Program.WaitUntilAsync(() => page.IsReaderSettingsMarked && !page.IsProjectionPending, () => "the gear was not marked after 'Only posts with media'");
        await page.WaitForReaderViewAsync();
        await ReaderSettingsProbe.CloseAsync(page);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Require(Dot() is { IsVisible: true } dot && dot.Bounds.Width > 0, "The gear shows no accent dot while a view filter is on.");
        string active = Texts.T("reader.settings.active");
        Require(ToolTip.GetTip(gear) is string tip && tip.Contains(active, StringComparison.Ordinal)
            && Avalonia.Automation.AutomationProperties.GetName(gear).Contains(active, StringComparison.Ordinal),
            "The marked gear does not say why in its tip and accessible name.");
        await CaptureThemesAsync(window, "smoke-reader-settings-dot");
        // The same switch from the shortcut route clears it again, and the open popover would follow.
        Require(page.ToggleReaderViewOption("reader.view.media-only"), "The view option is not registered.");
        await Program.WaitUntilAsync(() => !page.IsReaderSettingsMarked && !page.IsProjectionPending, () => "the gear stayed marked after switching the filter off");
        await page.WaitForReaderViewAsync();
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Require(Dot() is not { IsVisible: true } && !(ToolTip.GetTip(gear) as string ?? "").Contains(active, StringComparison.Ordinal), "The gear is still marked after the filter went off.");
    }

    private static async Task CheckNarrowAsync(ArchivePage page, Window window)
    {
        const string key = "ReaderToolbar";
        ToolbarLayoutSet original = ToolbarCustomization.Current;
        ActionToolBar bar = Bar(page);
        Button settings = Named(page, "ReaderSettingsOpen");
        Button tags = Named(page, "ReaderTagsOpen");
        try
        {
            // Supply a saved layout with one thread tool pinned on the bar and one display tool always in More.
            ToolbarLayout layout = new(ToolbarLabels.Icons, ["reader.toolbar.history-forward", "reader.toolbar.history-back"],
                [new("reader.toolbar.tags", ToolbarPlacement.Bar, true), new("reader.toolbar.settings", ToolbarPlacement.Menu, false)]);
            ToolbarCustomization.Load(original.With(key, layout).Format());
            page.ApplyToolbarLayouts();
            Button back = Named(page, "ArchiveHistoryBack"), forward = Named(page, "ArchiveHistoryForward");
            Require(bar.Items.IndexOf(forward) < bar.Items.IndexOf(back)
                && ActionToolBar.GetOverflowPriority(forward) > ActionToolBar.GetOverflowPriority(back)
                && ActionToolBar.GetOverflowPriority(tags) < ActionToolBar.GetOverflowPriority(back),
                "A visual reorder changed history overflow priority or removed an explicit pin.");
            foreach (double width in new[] { 800d, 1280d, 1920d, 800d })
            {
                await SizeAsync(page, window, "Barebones", width);
                Require(OnBar(bar, tags) && UnderMore(bar, settings) && bar.More?.IsEffectivelyVisible == true,
                    $"The saved placements did not survive at {width} DIP.");
                Require(!page.BuildReaderThreadMenu().Items.OfType<MenuItem>().Any(item => Equals(item.Tag, "thread.tags")),
                    "The pinned Tags action is duplicated in Thread.");
            }
            bar.More!.IsChecked = true;
            await Program.WaitUntilAsync(() => settings.IsAttachedToVisualTree() && settings.Bounds.Width > 0);
            Require(settings.Focus(NavigationMethod.Directional), "The display tool cannot receive keyboard focus under More.");
            SmokeActionClick.Execute(settings);
            await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen && bar.More.IsChecked != true
                && ReferenceEquals(page.ReaderQuickSettings?.Flyout.Target, bar.More),
                () => "Display did not replace More with its popover at the same anchor.");
            await ReaderSettingsProbe.CloseAsync(page);
        }
        finally
        {
            ToolbarCustomization.Load(original.Format());
            page.ApplyToolbarLayouts();
            await SizeAsync(page, window, "Advanced", 1380);
        }
    }

    private static async Task CheckLocalizedResizeAsync(ArchivePage page, Window window)
    {
        string language = Texts.Language;
        ReaderMediaPreferences mediaPreferences = page.ReaderMedia;
        ActionToolBar bar = Bar(page);
        Button media = Named(page, "ReaderMediaSidebarToggle");
        try
        {
            // Keep the sidebar narrow so the post column gets enough room for the translated labels on resize.
            page.ApplyReaderMediaPreferences(mediaPreferences with { SidebarWidth = Config.ReaderMediaSidebarWidthMinimum });
            Texts.SetLanguage("pl");
            await page.ReaderLocalizationTask;
            foreach (double width in new[] { 1520d, 500d, 1520d })
            {
                await SizeAsync(page, window, "Advanced", width);
                string Describe() => $"Polish at {width}";
                ReaderWorkViewChecks.RequireOverflowFollowsPolicy(page, bar, Describe);
                CheckSeparators(bar, Named(page, "ArchiveOpenGallery"), Describe);
                Require(media.Content is "Multimedia" && OnBar(bar, media), "The translated Media action is missing in " + Describe());
                Require(media.Parent is SidebarToggleGroup { ShowLabels: false },
                    "The fixed sidebar controls did not remain icon-only in " + Describe());
                CheckRightEdge(page, Describe());
                if (width == 500) Program.CaptureWindow(window, "smoke-reader-toolbar-500-advanced-pl.png");
            }
        }
        finally
        {
            page.ApplyReaderMediaPreferences(mediaPreferences);
            Texts.SetLanguage(language);
            await page.ReaderLocalizationTask;
        }
    }

    private static async Task CheckPanelToggleStabilityAsync(ArchivePage page, Window window)
    {
        ReaderMediaPreferences preferences = page.ReaderMedia;
        string language = Texts.Language;
        ActionToolBar bar = Bar(page);
        try
        {
            Texts.SetLanguage("de");
            await page.ReaderLocalizationTask;
            page.ApplyReaderMediaPreferences(preferences with
            {
                Sidebar = true, SidebarAlways = false, SidebarWidth = 480,
                SidebarMinimumReaderWidth = ReaderDisplayPreferences.MediaSidebarReaderWidthMinimum
            });
            await SizeAsync(page, window, "Advanced", 1280);
            ActionToolBarPanel inline = bar.DirectHost!;
            string closed = ToolbarState(bar);
            var archiveList = ArchiveListState(page);
            var readerHeader = ReaderHeaderRowsState(page);
            string? open = null;
            for (int toggle = 0; toggle < 40; toggle++)
            {
                bool show = toggle % 2 == 0;
                int fitsBefore = inline.FitPassCount;
                int cyclesBefore = Program.LayoutCycleCount;
                string initial = ToolbarState(bar);
                var states = new List<string> { initial };
                List<string> widths = [$"{bar.Bounds.Width:F0} DIP, bottom={page.IsMediaSidebarAtBottom}"];
                void Observe(object? sender, EventArgs e)
                {
                    Require(ArchiveListState(page) == archiveList, "Toggling the media panel changed the thread list geometry.");
                    Require(ReaderHeaderRowsState(page) == readerHeader, "Toggling the media panel changed the Reader header rows.");
                    string state = ToolbarState(bar);
                    if (states[^1] == state) return;
                    states.Add(state);
                    widths.Add($"{bar.Bounds.Width:F0} DIP, bottom={page.IsMediaSidebarAtBottom}");
                }
                window.LayoutUpdated += Observe;
                try
                {
                    page.ToggleMediaSidebar();
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    for (int frame = 0; frame < 3; frame++)
                    {
                        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        window.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() =>
                        {
                            Observe(null, EventArgs.Empty);
                            rendered.TrySetResult();
                        }, DispatcherPriority.Background));
                        await rendered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        Require(page.IsMediaSidebarShown == show, $"Media panel toggle {toggle + 1}: expected visible={show} in frame {frame + 1}.");
                    }
                }
                finally { window.LayoutUpdated -= Observe; }

                if (show) open ??= ToolbarState(bar);
                string expected = show ? open! : closed;
                Require(initial != expected && states.SequenceEqual(new[] { initial, expected }),
                    $"Media panel toggle {toggle + 1} produced {string.Join(" -> ", states)} ({string.Join(" -> ", widths)}).");
                int fits = inline.FitPassCount - fitsBefore;
                int cycles = Program.LayoutCycleCount - cyclesBefore;
                Require(fits is >= 1 and <= 2 && cycles == 0 && Math.Abs(bar.LabelDecisionWidth - inline.Bounds.Width) <= 0.5,
                    $"Media panel toggle {toggle + 1}: {fits} plans, {cycles} layout cycles, "
                    + $"plan width {bar.LabelDecisionWidth:0.##} DIP / slot {inline.Bounds.Width:0.##} DIP.");
                if (toggle < 2)
                    Program.CaptureWindow(window, $"smoke-aff-01-reader-1280-media-{(show ? "open" : "closed")}.png");
            }
            Console.WriteLine("SMOKE reader toolbar: 20 media panel open/close cycles, one transition per toggle across three frames.");
        }
        finally
        {
            page.ApplyReaderMediaPreferences(preferences);
            Texts.SetLanguage(language);
            await page.ReaderLocalizationTask;
        }
    }

    private static (Rect List, Rect Search, Rect Menu) ArchiveListState(ArchivePage page) =>
        (page.FindControl<Grid>("ArchiveListPane")!.Bounds,
            page.FindControl<Grid>("ArchiveSearchRow")!.Bounds,
            Named(page, "ArchivePageMenu").Bounds);

    private static async Task CheckResizeStabilityAsync(ArchivePage page, Window window)
    {
        ReaderMediaPreferences preferences = page.ReaderMedia;
        ActionToolBar bar = Bar(page);
        var byWidth = new Dictionary<double, string>();
        try
        {
            // In the detached reader the panel stays open throughout the sweep. The list and the automatic
            // panel-collapse threshold are separate layout changes, so this measures continuous post-column resizing.
            page.ApplyReaderMediaPreferences(preferences with { Sidebar = true, SidebarRight = true, SidebarWidth = 400 });
            await SizeAsync(page, window, "Advanced", 800);
            int previous = bar.SpaceStep;
            foreach (int direction in new[] { 1, -1 })
            {
                byWidth.Clear();
                for (int width = direction > 0 ? 800 : 1920; width >= 800 && width <= 1920; width += 4 * direction)
                {
                    window.Width = width;
                    await Program.WaitUntilAsync(() => { window.UpdateLayout(); return PresentationChecks.MatchesRequestedSize(window, width, 820); });
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Require(page.IsMediaSidebarShown && (bar.SpaceStep - previous) * direction >= 0,
                        $"Reader toolbar reversed its step at window width {width}, toolbar width {bar.LabelDecisionWidth}.");
                    AssertStableAtWidth();
                    previous = bar.SpaceStep;
                }
            }
            if (Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1"
                || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_NATIVE_ALLOWED") == "1")
            {
                await SizeAsync(page, window, "Advanced", 1000);
                GridSplitter splitter = page.MediaSidebar!.Parent is Grid host
                    ? host.Children.OfType<GridSplitter>().Single(child => child.Name == "ReaderMediaSidebarSplitter")
                    : throw new InvalidOperationException("The detached media sidebar has no splitter host.");
                Point point = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
                double before = bar.LabelDecisionWidth;
                previous = bar.SpaceStep;
                byWidth.Clear();
                using MediaNativeInput native = new(window);
                await native.MoveAsync(splitter);
                await native.ButtonAsync(true);
                try
                {
                    for (int dx = 4; dx <= 80; dx += 4)
                    {
                        await native.MoveAsync(window, new Point(point.X - dx, point.Y), requireHitTest: false);
                        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                        Require(bar.SpaceStep <= previous, "The reader toolbar reversed its step during the splitter drag.");
                        AssertStableAtWidth();
                        previous = bar.SpaceStep;
                    }
                }
                finally { await native.ButtonAsync(false); }
                Require(bar.LabelDecisionWidth < before - 4, "Dragging the media splitter did not narrow the post column.");
            }
            Console.WriteLine("SMOKE reader toolbar: 800–1920–800 DIP in 4-DIP steps, monotonic steps and stable repeated widths.");
        }
        finally { page.ApplyReaderMediaPreferences(preferences); }

        void AssertStableAtWidth()
        {
            string state = ToolbarState(bar);
            double width = bar.LabelDecisionWidth;
            var header = ReaderHeaderRowsState(page);
            window.UpdateLayout();
            Require(state == ToolbarState(bar), $"Repeat layout changed the toolbar at {width} DIP.");
            Require(header == ReaderHeaderRowsState(page), $"Repeat layout changed the Reader header at {width} DIP.");
            Require(byWidth.TryAdd(width, state) || byWidth[width] == state, $"The toolbar changed state at the same width ({width} DIP).");
        }
    }

    private static (double HeaderHeight, double ToolbarTop, double ContentTop) ReaderHeaderRowsState(ArchivePage page)
    {
        Control pane = page.FindControl<Control>("ArchiveReaderPane")!;
        Control header = page.FindControl<Control>("ReaderHeaderBar")!;
        Control tabs = page.FindControl<Control>("ArchiveContentTabs")!;
        Control title = page.FindControl<Control>("ArchiveReaderTitle")!;
        PageHeader tabRow = (PageHeader)tabs.Parent!;
        Rect tabBox = new(tabs.TranslatePoint(default, header)!.Value, tabs.Bounds.Size);
        Rect titleBox = new(title.TranslatePoint(default, header)!.Value, title.Bounds.Size);
        Require(tabs.IsEffectivelyVisible && tabBox.Width > 0 && tabBox.Height > 0 && tabBox.Top >= 0
            && tabBox.Bottom <= header.Bounds.Height + 1 && Math.Abs(tabBox.Right - header.Bounds.Width) <= 1
            && Math.Abs(titleBox.Left - tabRow.TranslatePoint(default, header)!.Value.X) <= 1
            && (tabRow.IsStacked ? titleBox.Bottom <= tabBox.Top : titleBox.Right <= tabBox.Left + 1),
            "The Reader title and tabs did not reach their respective edges.");
        return (header.Bounds.Height, Bar(page).TranslatePoint(default, pane)!.Value.Y,
            page.FindControl<Control>("ReaderTabContent")!.TranslatePoint(default, pane)!.Value.Y);
    }

    private static string ToolbarState(ActionToolBar bar) =>
        $"Step {bar.SpaceStep}/More={bar.More?.IsVisible}/{string.Join(",", bar.OverflowHost?.Children.Select(item => item.Name) ?? [])}";

    private static async Task CheckSidebarCollapseOnResizeAsync(ArchivePage page, Window window)
    {
        ReaderMediaPreferences preferences = page.ReaderMedia;
        try
        {
            page.ApplyReaderMediaPreferences(preferences with { Sidebar = true, SidebarWidth = 550, SidebarMinimumReaderWidth = 900 });
            await SizeAsync(page, window, "Advanced", 960);
            Require(page.IsMediaSidebarShown && !page.IsMediaSidebarAtBottom, "The media panel must start expanded on the side above the width band.");
            ReaderMediaSidebar sidebar = page.MediaSidebar!;
            int transitions = 0;
            bool lastBottom = page.IsMediaSidebarAtBottom;
            foreach ((int width, bool atBottom, int expectedTransitions) in new[]
            {
                (904, false, 0), (896, false, 0), (904, false, 0), (872, false, 0), (864, true, 1),
                (896, true, 1), (904, true, 1), (928, true, 1), (936, false, 2), (904, false, 2), (896, false, 2)
            })
            {
                await SizeAsync(page, window, "Advanced", width);
                if (page.IsMediaSidebarAtBottom != lastBottom)
                {
                    lastBottom = page.IsMediaSidebarAtBottom;
                    transitions++;
                }
                Require(page.IsMediaSidebarShown && sidebar.IsEffectivelyVisible
                    && page.IsMediaSidebarAtBottom == atBottom && transitions == expectedTransitions,
                    $"Media panel at {width} DIP: bottom={page.IsMediaSidebarAtBottom}, transitions={transitions}, expected {atBottom}/{expectedTransitions}.");
                string state = ToolbarState(Bar(page));
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                if (page.IsMediaSidebarAtBottom != lastBottom)
                {
                    lastBottom = page.IsMediaSidebarAtBottom;
                    transitions++;
                }
                Require(state == ToolbarState(Bar(page)) && transitions == expectedTransitions,
                    $"Repeat layout changed the toolbar or media panel at {width} DIP.");
            }
            Console.WriteLine("SMOKE reader sidebar: one automatic side/bottom transition per direction across the width band.");
        }
        finally { page.ApplyReaderMediaPreferences(preferences); }
    }

    private static async Task CaptureThemesAsync(Window? window, string name)
    {
        if (window == null) return;
        foreach ((ThemeVariant variant, string suffix) in new[] { (ThemeVariant.Dark, "dark"), (ThemeVariant.Light, "light") })
        {
            Application.Current!.RequestedThemeVariant = variant;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Program.CaptureWindow(window, name + "-" + suffix + ".png");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
