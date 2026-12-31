using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

// The media panel of the Media page (smoke id media-page, after the page journey; its own profile with the three saved files of SeedAsync).
// The panel is on by default and stands right of the grid on a wide page. It follows the grid's selection: a real click, a programmatic
// selection each make it show the selected tile, with the header naming that medium (post number, file name) and the position
// at the start of the file line. Filtering updates the position of a retained selection. A single click selects the tile,
// and "Open in gallery" opens the gallery at the panel's medium.
internal static partial class MediaPageChecks
{
    internal static async Task RunPanelSelectionAsync(MainWindow owner)
    {
        string language = Texts.Language;
        try
        {
            Texts.SetLanguage("en");
            string profile = TemporaryWorkspacePaths.CreateDirectory("media-page-panel-");
            new Config().SaveConfig(profile);
            await SeedAsync(profile, incomingReply: true);
            await PanelFollowsSelectionAsync(owner, profile);
        }
        finally { Texts.SetLanguage(language); }
    }

    internal static async Task RunPanelMixedFormatsAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("media-page-mixed-stage-");
        new Config().SaveConfig(profile);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await using var catalog = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile, lease);
            foreach ((string number, string file) in new[] { ("800", "stage-landscape.png"), ("801", "stage-portrait.png"), ("802", "stage-clip.webm") })
            {
                ResourceId id = new("media-fixture", "g", number);
                string directory = Path.Combine(profile, "media", number);
                CapturedAttachment attachment = await WriteAsync(directory, id, (file, number, number));
                await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://offline.invalid/" + number, number,
                    ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory,
                    [new CapturedPost(number, 0, PostFieldPresence.All, Html: "Stage geometry", Attachments: [attachment])]));
            }
        }

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        MediaPage page = new(host.OpenArchiveReaderAsync) { ReadUserData = () => UserData(host), IsAvailable = true };
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelWidth = 420, TagList = false }, save: false);
        Window window = new() { Width = 1400, Height = 900, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show(owner);
            await page.ActivateAsync().WaitAsync(Deadline);
            await SelectAsync("stage-landscape.png");
            ReaderMediaSidebar sidebar = page.Panel!;
            MediaStagePostSection dock = page.PostDock!;
            Rect BarBounds() => new(dock.StageBar.TranslatePoint(default, sidebar)!.Value, dock.StageBar.Bounds.Size);
            Rect initial = BarBounds();
            Control frame = sidebar.Frame;
            int detaches = 0;
            frame.DetachedFromVisualTree += (_, _) => detaches++;

            await SelectAsync("stage-portrait.png");
            Require(BarBounds() == initial, "The bar moved when the stage changed from landscape to portrait.");
            await SelectAsync("stage-clip.webm", needsPicture: false);
            ReaderInlineVideoSlot slot = page.PanelVideo!;
            await PanelUntilAsync(() => slot.IsOffered, () => "The stage did not offer the selected WebM.");
            await slot.PlayAsync().WaitAsync(Deadline);
            await PanelUntilAsync(() => slot.Player?.IsPlayingNow == true && dock.HasPost, () => "The stage video or its post did not appear.");
            GalleryVideoPlayer player = slot.Player!;
            dock.Disclosure.IsChecked = false;
            window.UpdateLayout();
            dock.Disclosure.IsChecked = true;
            window.UpdateLayout();
            Require(BarBounds() == initial, "The bar moved when switching to video or toggling the post.");
            Require(ReferenceEquals(sidebar.Frame, frame) && detaches == 0
                && ReferenceEquals(slot.Player, player) && player.IsPlayingNow,
                "Toggling the post retired the stage frame or interrupted its player.");
        }
        finally { page.EndLifetime(); window.Close(); }

        async Task SelectAsync(string file, bool needsPicture = true)
        {
            page.Grid.SelectedIndex = page.Tiles.ToList().FindIndex(tile => tile.Entry.Name == file);
            await PanelUntilAsync(() => page.PanelRow?.Entry.Name == file && page.PanelTask.IsCompleted
                && (!needsPicture || page.PostDock is { HasPost: true }), () => "The stage did not publish " + file);
            window.UpdateLayout();
        }
    }

    private static async Task PanelFollowsSelectionAsync(MainWindow owner, string profile)
    {
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        List<(IReadOnlyList<MediaLibraryEntry> Window, int Start)> opened = new();
        MediaPage page = new(host.OpenArchiveReaderAsync)
        {
            ReadUserData = () => UserData(host),
            ShowInThread = _ => Task.CompletedTask,
            OpenGallery = (window, start) => { opened.Add((window, start)); return Task.CompletedTask; }
        };
        Window window = new() { Width = 1400, Height = 900, Content = page, Title = "Synthetic media panel", ShowInTaskbar = false };
        try
        {
            window.Show(owner);
            page.IsAvailable = true;
            await page.ActivateAsync().WaitAsync(Deadline);
            Require(page.ShownEntries.Count == 3, "The panel fixture must show the three saved files: " + page.ShownEntries.Count);
            Require(page.PageLayout.Panel, "The media panel must be on in the standard layout.");

            // On a wide page the panel is on screen, right of the grid, and shows nothing until a tile is selected.
            await PanelUntilAsync(() => page.IsPanelShown && page.Panel is { IsEffectivelyVisible: true } && page.Panel.Bounds.Width > 0,
                () => "the panel never appeared on a 1400 dip page: shown " + page.IsPanelShown + ", collapsed " + page.IsPanelCollapsedByWidth);
            ReaderMediaSidebar panel = page.Panel!;
            Control surface = C<Control>(page, "MediaGridSurface");
            double gridRight = surface.TranslatePoint(new Point(surface.Bounds.Width, 0), page)!.Value.X, panelLeft = panel.TranslatePoint(default, page)!.Value.X;
            Require(panelLeft >= gridRight - 0.5 && page.PanelHandle.IsEffectivelyVisible,
                "The panel must stand right of the grid with its drag handle: panel at " + panelLeft + ", grid ends at " + gridRight);
            Require(page.PanelRow == null && panel.HeaderLine == Texts.T("media.panel.title"),
                "Without a selection the panel must show nothing: row " + page.PanelRow?.Name + ", header '" + panel.HeaderLine + "'");

            MediaLibraryTileRow[] rows = (MediaLibraryTileRow[])page.Grid.ItemsSource!;
            // By thread: B's post file (200), A's post file (100), A's file without a post.
            Require(rows.Length == 3 && rows[0].Entry.PostId == "200" && rows[1].Entry.PostId == "100" && rows[2].Entry.PostId == null,
                "The panel fixture's order is wrong: " + string.Join(",", rows.Select(row => row.Name + ":" + row.Entry.PostId)));
            T FindPanel<T>(string id) where T : Control => panel.GetVisualDescendants().OfType<T>()
                .Single(control => AutomationProperties.GetAutomationId(control) == id);
            Control headerRow = FindPanel<Control>("ReaderMediaSidebarHeaderRow");
            TextBlock title = FindPanel<TextBlock>("ReaderMediaSidebarHeading");
            TextBlock position = FindPanel<TextBlock>("MediaStagePosition");
            InlineLinkRow location = FindPanel<InlineLinkRow>("ReaderMediaSidebarOriginLinks");
            Rect InHeader(Control control) => new(control.TranslatePoint(default, headerRow)!.Value, control.Bounds.Size);

            // The position counter belongs to the stage's navigation group.
            async Task CheckPositionAsync(int number, int count, string how)
            {
                // During a re-presentation the old image cannot carry the new counter.
                await PanelUntilAsync(() => page.PanelTask.IsCompleted && panel.IsLocalPictureExposed && !panel.IsShowingStalePicture,
                    () => how + ": the selected picture was not exposed.");
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                string expected = $"{number} / {count}";
                Require(position.IsEffectivelyVisible && position.Bounds.Width > 0 && position.Text == expected,
                    $"{how}: expected visible position '{expected}', got '{position.Text}' (visible: {position.IsEffectivelyVisible}, width: {position.Bounds.Width}).");
                Require(!panel.PositionPill.IsEffectivelyVisible, how + ": the old position pill is visible.");
                MediaStageBar bar = page.PostDock!.StageBar;
                Button previous = bar.Previous;
                Button next = bar.Next;
                Require(bar.Name == "MediaPostStageBar" && previous.Name == "MediaStagePrevious" && next.Name == "MediaStageNext"
                    && ReferenceEquals(position, bar.Position),
                    $"{how}: the Media stage bar lost its named navigation parts.");
                Require(position.GetVisualAncestors().Contains(bar) && previous.Bounds.Right <= position.Bounds.Left + 1
                    && position.Bounds.Right <= next.Bounds.Left + 1,
                    $"{how}: the stage counter must sit between its navigation arrows.");
                Require(previous.IsEnabled == number > 1 && next.IsEnabled == number < count,
                    $"{how}: the stage arrows must be available exactly where a neighbour exists.");
                Require(!panel.FactsFlyout.IsOpen && !panel.Details.IsEffectivelyVisible,
                    $"{how}: file details or tag editing occupy the closed dock.");
            }

            // The panel shows exactly this row: its header names the medium, the picture is named after it.
            async Task<Bitmap?> ShowsAsync(int index, string how, bool picture)
            {
                MediaLibraryTileRow row = rows[index];
                await PanelUntilAsync(() => page.PanelRow?.Entry == row.Entry && page.PanelTask.IsCompleted && (!picture || panel.Shown != null),
                    () => how + ": the panel did not follow to " + row.Name + " (shows " + page.PanelRow?.Name + ", load done " + page.PanelTask.IsCompleted
                        + ", picture " + (panel.Shown != null) + ", status '" + panel.StatusText + "')");
                string header = panel.HeaderLine;
                Require(header.Contains(row.Name, StringComparison.Ordinal) && header != Texts.T("media.panel.title"),
                    how + ": the header must name " + row.Name + ": '" + header + "'");
                foreach (MediaLibraryTileRow other in rows.Where(other => other != row))
                    Require(!header.Contains(other.Name, StringComparison.Ordinal), how + ": the header still names " + other.Name + ": '" + header + "'");
                Require(row.Entry.PostId is { } post ? header.Contains(Texts.T("reader.postNumber", post), StringComparison.Ordinal)
                        : rows.All(other => other.Entry.PostId is not { } otherPost || !header.Contains(Texts.T("reader.postNumber", otherPost), StringComparison.Ordinal)),
                    how + ": the header's post line does not match " + row.Name + " (post " + (row.Entry.PostId ?? "none") + "): '" + header + "'");
                await CheckPositionAsync(index + 1, rows.Length, how);
                // Navigation stays in the grid, with the position in the header.
                string[] overlay = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(panel).OfType<Control>().Select(control => control.Name ?? string.Empty)
                    .Where(name => name is "ReaderMediaSidebarPrevious" or "ReaderMediaSidebarNext" or "ReaderMediaSidebarCounter" or "ReaderMediaSidebarCounterText").ToArray();
                Require(overlay.Length == 0, how + ": the panel must have no overlay arrows or counter: " + string.Join(",", overlay));
                Require(AutomationProperties.GetName(panel.Picture) == row.Name, how + ": the picture must be named after " + row.Name + ": " + AutomationProperties.GetName(panel.Picture));
                return panel.Shown;
            }

            // 1. A real click on the first tile only selects it (the gallery stays closed); the panel shows it.
            await ClickTileAsync(page, window, 0);
            Require(page.Grid.SelectedIndex == 0 && opened.Count == 0, "A single click must select the tile and not open the gallery: " + page.Grid.SelectedIndex + "/" + opened.Count);
            Bitmap? first = await ShowsAsync(0, "click", picture: true);
            // The divider spans both rows. The panel fills the work area between the page insets.
            Control panelHost = (Control)panel.Parent!;
            double bottomInset = DesignTokenRuntime.Current(page.ActualThemeVariant).Layout.PageInset.Bottom;
            const double topInset = WorkspacePageGrid.TopInset;
            await PanelUntilAsync(() => Math.Abs(panel.Bounds.Height + topInset + bottomInset - panelHost.Bounds.Height) <= 1,
                () => $"the media sidebar does not fill the work area: {panel.Bounds}, host {panelHost.Bounds}, insets {topInset}/{bottomInset}");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            double TopOf(Control control) => control.TranslatePoint(default, page)!.Value.Y;
            double panelTop = TopOf(panel), hostTop = TopOf(panelHost);
            Require(Math.Abs(panelTop - hostTop - topInset) <= 1 && Math.Abs(panel.Bounds.Bottom + bottomInset - panelHost.Bounds.Height) <= 1
                && Math.Abs(TopOf(page.PanelHandle) - hostTop) <= 1 && Math.Abs(page.PanelHandle.Bounds.Height - panelHost.Bounds.Height) <= 1
                && Grid.GetRowSpan(panel) == 2 && Grid.GetRowSpan(page.PanelHandle) == 2,
                "The divider must reach both host edges and the panel must respect both page insets.");
            // The detail head keeps the filename and origin on separate lines, with the favorite in the stage bar.
            Rect titleBounds = InHeader(title), locationBounds = InHeader(location);
            double headerInset = TopOf(headerRow) - panelTop;
            Require(Math.Abs(headerRow.Bounds.Height - 48) <= 1 && headerInset >= 0
                && titleBounds.Bottom <= locationBounds.Top + 1 && title.Text == rows[0].Name
                && location.Children.OfType<InlineLinkText>().Where(link => link.IsVisible).Select(link => link.Text)
                    .SequenceEqual(new[] { "#" + rows[0].Entry.PostId, "/" + rows[0].Entry.Thread.Board + "/", rows[0].Entry.ThreadTitle })
                && ToolTip.GetTip(title)?.ToString() == rows[0].Name,
                $"Expected a 48 DIP detail head with the filename and origin on separate lines ({titleBounds}, {locationBounds}): "
                + $"{title.Text}, {string.Join(", ", location.Children.OfType<InlineLinkText>().Where(link => link.IsVisible).Select(link => link.Text))}.");
            Rect closeBounds = InHeader(FindPanel<Button>("ReaderMediaSidebarClose"));
            Require(Math.Abs(titleBounds.Left) <= 1 && Math.Abs(closeBounds.Right - headerRow.Bounds.Width) <= 1
                && FindPanel<Button>("ReaderMediaSidebarFavorite").GetVisualAncestors().Contains(page.PostDock!.StageBar),
                "The close action stays on the right, and favorite is in the stage bar.");
            Require(Math.Abs(headerInset) <= 1 && Math.Abs(TopOf(panel.Card) - panelTop) <= 1
                && Math.Abs(panel.Card.Bounds.Height - panel.Bounds.Height) <= 1
                && Math.Abs(TopOf(page.PostDock!) + page.PostDock!.Bounds.Height - panelTop - panel.Bounds.Height) <= 1,
                "The stage must fill the sidebar with its header overlaid at the top and the post dock flush at the bottom.");
            // A fit change refreshes the current medium without announcing it again.
            TextBlock live = panel.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "ReaderMediaSidebarLive");
            await PanelUntilAsync(() => live.Text?.Contains(rows[0].Name, StringComparison.Ordinal) == true,
                () => "the initial medium was not announced");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                live.Text = null;
                page.ConfigurePanel(ReaderInlineVideoOptions.From(host.Config), new GalleryFitPreferences(Limit: true));
            });
            await Task.Delay(2 * ReaderMediaSidebarRules.AnnounceDelayMs);
            await Dispatcher.UIThread.InvokeAsync(() => Require(live.Text is null,
                "The panel announced the same medium after a fit change."), DispatcherPriority.Background);

            // 2. Another selection (the grid's own selection, as an arrow key makes it): the content changes with it.
            await Dispatcher.UIThread.InvokeAsync(() => page.Grid.SelectedIndex = 1);
            Bitmap? second = await ShowsAsync(1, "selection", picture: true);
            await PanelUntilAsync(() => live.Text?.Contains(rows[1].Name, StringComparison.Ordinal) == true,
                () => "the new medium was not announced: " + live.Text);
            Console.WriteLine("SMOKE media panel announcements: the fit refresh stayed silent and the next medium was announced.");
            Require(!ReferenceEquals(first, second), "The panel's picture must change with the selected tile.");

            // 3. The grid's own selection moves on (as an arrow key in the list does), and the panel follows (the file without a post: no post line).
            page.Grid.SelectedIndex = 2;
            await ShowsAsync(2, "grid selection", picture: false);
            Require(!page.PostDock!.Disclosure.IsEffectivelyVisible, "A saved file without a post has no disclosure row.");
            await CheckMediaPostDockAsync(page, window, rows);

            // Filename filtering keeps the selected file and renumbers it in the visible results.
            page.NameFilter.Text = rows[2].Name;
            await PanelUntilAsync(() => page.ShownEntries.Count == 1 && page.ShownEntries[0] == rows[2].Entry
                    && page.Grid.SelectedItem is MediaLibraryTileRow selected && selected.Entry == rows[2].Entry
                    && page.PanelRow?.Entry == rows[2].Entry,
                () => "filtering did not retain the selected file as the sole result: " + page.PanelRow?.Name);
            await CheckPositionAsync(1, 1, "filtered");
            page.NameFilter.Text = string.Empty;
            await PanelUntilAsync(() => page.ShownEntries.Count == rows.Length && page.Grid.SelectedIndex == 2
                    && page.PanelRow?.Entry == rows[2].Entry,
                () => "clearing the filter did not restore the results with the same file selected: " + page.PanelRow?.Name);
            await CheckPositionAsync(3, 3, "filter cleared");
            Console.WriteLine("SMOKE media panel position: the visible file line followed clicks, grid selection and filename filtering.");

            // 4. Back to the start by selection, then "Open in gallery" opens the gallery at the panel's medium.
            page.Grid.SelectedIndex = 0;
            await ShowsAsync(0, "back", picture: true);
            page.SetBooruMode(true, save: false);
            TextBlock tagsTitle = C<TextBlock>(page.TagSidebar, "MediaTagSidebarTitle");
            double CentreY(Control control) => TopOf(control) + control.Bounds.Height / 2;
            await PanelUntilAsync(() => tagsTitle.IsEffectivelyVisible && tagsTitle.Bounds.Height > 0
                    && Math.Abs(CentreY(tagsTitle) - CentreY(title)) <= 2,
                () => $"Tags and Media header centres: {CentreY(tagsTitle)} and {CentreY(title)}, tags visible: {tagsTitle.IsEffectivelyVisible}.");
            page.SetBooruMode(false, save: false);

            panel.Open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await PanelUntilAsync(() => opened.Count == 1, () => "'Open in gallery' did not open the gallery");
            Require(opened[0].Window[opened[0].Start] == rows[0].Entry, "'Open in gallery' must start at the panel's medium: " + opened[0].Window[opened[0].Start].Name);
            Program.CaptureWindow(window, "smoke-media-panel.png");
            await VerifyPanelKeysAsync(window, page, panel, rows[0]);
            Texts.SetLanguage("de");
            await PanelUntilAsync(() => page.PanelRow?.Entry == rows[0].Entry && title.IsEffectivelyVisible && title.Text == rows[0].Name
                    && AutomationProperties.GetName(page.PostDock!.Disclosure) == Texts.T("media.sections.post")
                    && Equals(page.PostDock.Read.Content, Texts.T("media.post.read"))
                    && AutomationProperties.GetName(position) == Texts.T("tags.quick.gallery.position", 1, 3),
                () => "The post tab, read command or position did not follow the language change.");
            await CheckPositionAsync(1, 3, "German header");
            Console.WriteLine("SMOKE media panel [en]: on by default right of the grid with its handle; sidebar/divider fill the host independently of the grid, title/actions at the top inside the sidebar; empty without a selection; follows a click (which only selects) and the grid's selection; header names the selected medium (post number, file name), picture named after it and changed with the tile; no overlay arrows or counter; Open in gallery starts at the panel's medium.");
        }
        finally { page.EndLifetime(); window.Close(); }
    }

    private static async Task CheckMediaPostDockAsync(MediaPage page, Window window, MediaLibraryTileRow[] rows)
    {
        MediaStagePostSection dock = page.PostDock!;
        int saved = 0;
        Config config = new();
        page.SavePanelSetting = update => { update(config); ++saved; };
        page.RestorePanelSections(new() { InfoVisible = true, AutoExpand = false, OpenSection = MediaInfoSectionKind.None });
        page.Grid.SelectedIndex = 1;
        await PanelUntilAsync(() => page.PanelRow?.Entry == rows[1].Entry && dock.Disclosure.IsEffectivelyVisible
            && AutomationProperties.GetName(dock.Disclosure) == Texts.T("media.sections.post")
            && dock.AutomaticCapture?.Post.PostId == "100",
            () => "The collapsed Post tab did not load the summary for #100.");
        Require(!dock.IsExpanded && dock.Disclosure.Bounds.Height == DockStageMetrics.TabHeight && dock.Replies.Opening == null
            && dock.Replies.LoadTask == null, "The closed post must use only its compact tab without loading the reply list.");
        bool SavedPost(bool expanded) => config.MediaSections is { InfoVisible: true, AutoExpand: false }
            && config.MediaSections.OpenSection == (expanded ? MediaInfoSectionKind.Post : MediaInfoSectionKind.None);

        void Press(Control source, Key key) =>
            source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

        Press(page.NameFilter, Key.P);
        Require(!dock.IsExpanded && saved == 0, "A P typed in the media filter must stay there.");
        Press(page.Grid, Key.P);
        Require(dock.IsExpanded && saved == 1 && SavedPost(true), "P should open the post and save the layout preference.");
        await PanelUntilAsync(() => dock.Replies.Opening?.Post.PostId == "100", () => "Post 100 did not load.");
        InspectorRecentPostList replies = dock.Replies.Children.OfType<InspectorRecentPostList>().Single();
        // The compact tab names the section. The opening post carries the reply count.
        await PanelUntilAsync(() => dock.Replies.VisibleReplies == 1 && replies.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Text == Texts.Count("media.post.replyCount", 1)),
            () => $"The opening post did not show its one reply: {replies.ReplyHeading}.");
        Require(replies.Items.OfType<InspectorRecentPost>().Select(post => post.ReplyNumber).SequenceEqual(new[] { "#100", "#101" }),
            "The post should show only incoming replies, in addition to its own text.");
        Require(replies.TryRevealPost("0"), "The incoming reply should expand in place.");
        Press(replies, Key.Escape);
        Require(dock.IsExpanded && replies.OpenPostId == "opening", "The first Escape should close the reply.");
        Press(dock.Disclosure, Key.Escape);
        Require(!dock.IsExpanded && saved == 2 && SavedPost(false), "The second Escape should close the post.");
        Require(dock.StageBar.More!.IsFocused, "Closing the post should hand focus back to More.");
        Press(dock.StageBar.More, Key.Escape);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Require(page.Grid.IsKeyboardFocusWithin && page.Grid.SelectedIndex == 1, "The third Escape should focus the same grid tile.");

        dock.Disclosure.IsChecked = dock.Disclosure.IsChecked != true;
        Require(dock.IsExpanded && saved == 3 && SavedPost(true), "Clicking the disclosure should open it.");
        for (int i = 0; i < 20; i++)
        {
            page.Grid.SelectedIndex = i % 2;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(dock.Replies.Opening == null || dock.Replies.Opening.Post.PostId == page.PanelRow?.Entry.PostId,
                "The post view showed data belonging to a different stage image.");
        }
        page.Grid.SelectedIndex = 0;
        await PanelUntilAsync(() => dock.Replies.Opening?.Post.PostId == "200", () => "The panel kept a stale post after the navigation burst.");
        Require(replies.Items.OfType<InspectorRecentPost>().Select(post => post.ReplyNumber).SequenceEqual(new[] { "#200" }),
            "The last image should have its own reply list.");
        page.Grid.SelectedIndex = 1;
        await PanelUntilAsync(() => dock.Replies.Opening?.Post.PostId == "100", () => "The fixture reply did not come back.");
        foreach (int width in new[] { 320, 360, 420 })
        {
            page.ApplyLayout(page.PageLayout with { PanelWidth = width, ManualPanelWidth = true }, save: false);
            window.UpdateLayout();
            Require(Math.Abs(dock.Bounds.Width - width) <= 1 && dock.Disclosure.Bounds.Height == DockStageMetrics.TabHeight
                && dock.Replies.Bounds.Width > 0 && dock.Replies.Bounds.Height > 0,
                $"The post and stage must fit at {width} DIP.");
        }
        page.ApplyLayoutChoice(new MediaPageLayoutChoice(page.PageLayout, MediaSidebarPlacement.Bottom, 280), save: false);
        Rect InDock(Control element) => new(element.TranslatePoint(default, dock)!.Value, element.Bounds.Size);
        await PanelUntilAsync(() => page.IsPanelAtBottom && dock.Child is MediaStageLayout { Sections.Horizontal: false }
            && dock.Replies.IsEffectivelyVisible && dock.Replies.Bounds is { Width: >= 316, Height: > 0 }
            && Same(InDock(dock.Disclosure).Bottom, InDock(dock.StageBar).Top),
            () => $"The bottom drawer must fit above its tab and actions: {InDock(dock.Replies)}, {InDock(dock.Disclosure)}, {InDock(dock.StageBar)}.");
        ScrollViewer drawer = dock.Replies.GetVisualAncestors().OfType<ScrollViewer>().First();
        Rect tab = InDock(dock.Disclosure);
        Require(drawer.ClipToBounds && drawer.Viewport.Height > 0 && InDock(drawer).Bottom <= tab.Top + 1
            && InDock(dock.Replies).Top >= InDock(drawer).Top - 1 && InDock(dock.Replies).Top < tab.Top,
            $"The first reply row must be visible inside the clipped drawer: {InDock(drawer)}, replies {InDock(dock.Replies)}.");
        drawer.Offset = new Vector(0, Math.Max(0, drawer.Extent.Height - drawer.Viewport.Height));
        window.UpdateLayout();
        Require(InDock(dock.Replies).Bottom <= tab.Top + 1 && InDock(dock.Replies).Bottom > InDock(drawer).Top
            && InDock(dock.Disclosure) == tab, "Scrolling must expose the end of the replies without displacing the post tab.");
        drawer.Offset = default;
        // The default switches from a drawer to columns at 1600 DIP. The wide
        // window leaves the post reader at least 316 DIP beside the other columns.
        await SetHeaderWindowWidthAsync(window, page, 1920);
        await PanelUntilAsync(() => page.IsPanelAtBottom && dock.Replies.IsEffectivelyVisible && dock.Replies.Bounds.Width >= 316
            && dock.Replies.Bounds.Height > 0 && dock.Child is MediaStageLayout { Sections.Horizontal: true } stage
            && InDock(stage.Sections).Left > InDock(page.Panel!.Card).Right
            && InDock(drawer).Bottom <= InDock(dock.StageBar).Top,
            () => $"Post must fit beside the bottom stage and above its action bar. Replies {dock.Replies.Bounds}, bar {dock.StageBar.Bounds}.");
        await SetHeaderWindowWidthAsync(window, page, 1400);
        page.ApplyLayoutChoice(new MediaPageLayoutChoice(page.PageLayout with { PanelWidth = 480 }, MediaSidebarPlacement.Right, 280), save: false);
        dock.Disclosure.IsChecked = dock.Disclosure.IsChecked != true;
        Require(!dock.IsExpanded && dock.Replies.Opening == null, "Closing by click must release the current post.");
        page.Grid.SelectedIndex = 2;
        await PanelUntilAsync(() => page.PanelRow?.Entry == rows[2].Entry, () => "The loose item was not restored.");
        page.SavePanelSetting = null;
    }

    private static async Task VerifyPanelKeysAsync(Window window, MediaPage page, ReaderMediaSidebar panel, MediaLibraryTileRow row)
    {
        List<(string Command, MediaLibraryEntry Entry)> actions = new();
        page.ExecuteMediaMenuActionAsync = (id, entry, current) =>
        {
            Require(current(), "A focused panel command must have a current media page.");
            actions.Add((id, entry));
            return Task.CompletedTask;
        };
        panel.RefreshFavorite();

        async Task PressAsync(Control target, string shortcut, string command)
        {
            Require(target.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), target),
                "The panel control must take focus for " + shortcut);
            KeyGesture gesture = ShortcutGesture.Parse(shortcut).Resolve(EffectiveShortcutBindings.CurrentPlatform);
            KeyEventArgs key = new() { RoutedEvent = InputElement.KeyDownEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers };
            target.RaiseEvent(key);
            Require(key.Handled, "The focused panel must handle " + shortcut + ".");
            await PanelUntilAsync(() => actions.Count > 0, () => command + " did not reach the displayed medium.");
            Require(actions.Count == 1 && actions[0] == (command, row.Entry),
                "The focused panel must run " + command + " once on its displayed medium.");
            actions.Clear();
        }

        Control frame = panel.GetVisualDescendants().OfType<Control>().Single(control =>
            control.IsEffectivelyVisible && AutomationProperties.GetAutomationId(control) == "ReaderMediaSidebarFrame");
        await PressAsync(frame, "I", "media.details");
        await PressAsync(frame, "Primary+E", "media.export-original");
        await PressAsync(frame, "Primary+O", "media.show-in-folder");
        await PressAsync(frame, "Primary+Shift+C", "media.copy-path");
        await PressAsync(frame, "Shift+0", "media.rating.clear");
        for (int rating = 1; rating <= 5; rating++)
            await PressAsync(frame, "Shift+" + rating, "media.rating.set-" + rating);
        Console.WriteLine("SMOKE media panel shortcuts: the focused frame routed all four menu commands and direct ratings 0 through 5.");
    }

    private static async Task PanelUntilAsync(Func<bool> condition, Func<string> describe)
    {
        DateTime deadline = DateTime.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Media panel: " + describe());
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }
}
