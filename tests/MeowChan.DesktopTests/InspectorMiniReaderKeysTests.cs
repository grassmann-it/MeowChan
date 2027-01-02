using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Shared;
using Semi.Avalonia.DataGrid;
using Xunit.Abstractions;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

/// <summary>
/// MR-04, the keys of the mini-reader: details opened by keyboard land in the post list, Space opens a reply and then its image in the
/// gallery, Esc walks back one level at a time, the arrows move the opening with the selection, Left and Right switch the images, Tab leaves
/// the list toward the tabs of the Details panel. The window runs on the real shell with a captured thread of six images.
/// </summary>
[Collection("Localization")]
public sealed class InspectorMiniReaderKeysTests : IDisposable
{
    // Both first frames include control creation, layout and the compositor's
    // acknowledgement. Cached thumbnails still have to appear synchronously.
    private const double FirstPostBudgetMs = 1000;
    private const double FirstStageBudgetMs = 750;
    private const double WarmThumbnailBudgetMs = 100;
    private readonly ITestOutputHelper _output;

    public InspectorMiniReaderKeysTests(ITestOutputHelper output)
    {
        _output = output;
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static int StageKeyStep(double span) => Math.Max(1, (int)Math.Round(800 / Math.Max(1, span - 8)));

    [Fact]
    public void TheKeysAreNamedTheWayThePlatformSpellsThem()
    {
        Assert.Equal(new[] { "Space", "Enter", "Escape", "Left", "Right" }, InspectorPostKeys.Keys(ShortcutPlatform.Windows));
        Assert.Equal(new[] { "Space", "Enter", "Escape", "Left", "Right" }, InspectorPostKeys.Keys(ShortcutPlatform.Linux));
        // macOS shows its glyphs for the same keys.
        Assert.Equal(new[] { "␣", "↩", "⎋", "←", "→" }, InspectorPostKeys.Keys(ShortcutPlatform.MacOS));
        Texts.SetLanguage("de");
        Assert.Equal(new[] { "Leertaste", "Enter", "Escape", "Pfeil links", "Pfeil rechts" }, InspectorPostKeys.Keys(ShortcutPlatform.Linux));
    }

    [Fact]
    public void TheHelpTextsNameTheLadderAndLeaveNoPlaceholderInAnyLanguage()
    {
        const ShortcutPlatform windows = ShortcutPlatform.Windows;
        Assert.Equal("Space expands the post. Enter opens it in the reader.", InspectorPostKeys.RowHelp(false, 3, windows));
        Assert.Equal("Escape collapses the post. Enter opens it in the reader.", InspectorPostKeys.RowHelp(true, 0, windows));
        Assert.Equal("Space shows the image in the gallery. Escape collapses the post. Enter opens it in the reader.",
            InspectorPostKeys.RowHelp(true, 1, windows));
        Assert.Equal("Space shows the image in the gallery. Left and Right switch the image. Escape collapses the post. Enter opens it in the reader.",
            InspectorPostKeys.RowHelp(true, 3, windows));
        Assert.Equal("Space or a click shows this image in the gallery.", InspectorPostKeys.ImageHelp(1, windows));
        Assert.Equal("Space or a click shows this image in the gallery. Left and Right switch the image.", InspectorPostKeys.ImageHelp(3, windows));
        Assert.Equal("␣ shows the image in the gallery. ← and → switch the image. ⎋ collapses the post. ↩ opens it in the reader.",
            InspectorPostKeys.RowHelp(true, 2, ShortcutPlatform.MacOS));
        Texts.SetLanguage("de");
        Assert.Equal("Leertaste zeigt das Bild in der Galerie. Pfeil links und Pfeil rechts wechseln das Bild. Escape klappt den Post zu. Enter öffnet ihn im Reader.",
            InspectorPostKeys.RowHelp(true, 2, windows));

        foreach (string language in Texts.Languages.Select(language => language.Code))
        {
            Texts.SetLanguage(language);
            foreach (string text in new[]
            {
                InspectorPostKeys.RowHelp(false, 0), InspectorPostKeys.RowHelp(true, 0), InspectorPostKeys.RowHelp(true, 1),
                InspectorPostKeys.RowHelp(true, 4), InspectorPostKeys.ImageHelp(1), InspectorPostKeys.ImageHelp(4),
                InspectorPostKeys.OpeningRowHelp(0), InspectorPostKeys.OpeningRowHelp(3)
            })
            {
                Assert.DoesNotContain("{", text, StringComparison.Ordinal);
                Assert.DoesNotContain("}", text, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(text));
            }
        }
    }

    [Theory]
    [InlineData(0, new int[0])]
    [InlineData(1, new[] { 0 })]
    [InlineData(2, new[] { 0, 1 })]
    [InlineData(3, new[] { 0, 1, 2 })]
    [InlineData(5, new[] { 0, 1, 2, 3, 4 })]
    public void TheFilmstripListsEveryMediumOfThePostInOrder(int count, int[] expected) =>
        Assert.Equal(expected, PostMediaView.FilmstripOrder(count));

    [Fact]
    public void ClickingRepliesKeepsTheOpeningImageLargeAndRemembersTheReplyPerThread() =>
        RunAsync(async (window, downloads, recent) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            await CheckOpeningAsync("43", hasImage: true);
            long first = window.UrlList.Single(row => row.Snapshot.Id.Thread == "43").WatchId;
            long second = window.UrlList.Single(row => row.Snapshot.Id.Thread == "44").WatchId;

            TapPost("104");
            Assert.True(recent.IsPostExpanded("104"));
            await CheckOpeningAsync("43", hasImage: true);
            TapPost("105");
            Assert.False(recent.IsPostExpanded("104"));
            Assert.True(recent.IsPostExpanded("105"));
            await CheckOpeningAsync("43", hasImage: true);
            TapPost("43");
            Assert.True(recent.IsPostExpanded("105"));

            Assert.True(window.TryRunDownloadsDockPlacement(MediaPanelKeys.PlacementBottomCommandId));
            downloads.Layout();
            Assert.Same(downloads.Find<TabItem>("InspectorPostTab"), downloads.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
            Assert.True(recent.IsPostExpanded("105"));
            Assert.Equal(2, Grid.GetRow(downloads.Find<Border>("WorkspaceInspector")));
            Assert.True(window.TryRunDownloadsDockPlacement(MediaPanelKeys.PlacementRightCommandId));
            downloads.Layout();
            Assert.Equal(0, Grid.GetRow(downloads.Find<Border>("WorkspaceInspector")));
            Assert.True(recent.IsPostExpanded("105"));

            downloads.Select(second);
            await CheckOpeningAsync("44", hasImage: false);
            Assert.False(recent.IsPostExpanded("105"));
            Assert.False(recent.IsPostExpanded("201"));
            TapPost("201");
            Assert.True(recent.IsPostExpanded("201"));

            downloads.Select(first);
            await CheckOpeningAsync("43", hasImage: true);
            Assert.True(recent.IsPostExpanded("105"));
            Assert.False(recent.IsPostExpanded("104"));
            downloads.Select(second);
            await CheckOpeningAsync("44", hasImage: false);
            Assert.True(recent.IsPostExpanded("201"));

            async Task CheckOpeningAsync(string id, bool hasImage)
            {
                await UntilAsync(downloads, () => recent.Items.OfType<InspectorRecentPost>().FirstOrDefault()?.Id == id,
                    $"post {id} at the top");
                recent.ScrollIntoView(0);
                await UntilAsync(downloads, () => recent.ContainerFromIndex(0) is ListBoxItem row
                    && Details(row).IsEffectivelyVisible && Thumbnail(row).IsEffectivelyVisible == hasImage
                    && (!hasImage || Thumbnail(row).Bounds.Height > 44), $"post {id} still expanded with its thumbnail");
                Assert.False(Part<Panel>(Row(recent, id), "RecentPostDisclosure").IsVisible);
                Assert.Empty(Row(recent, id).GetVisualDescendants().OfType<PostMediaView>());
            }

            void TapPost(string id)
            {
                recent.ScrollIntoView(Index(recent, id));
                downloads.Layout();
                ContextGestures.Click(Part<Grid>(Row(recent, id), "RecentPostSummary"));
            }
        }, configure: config => config.InspectorSplitMode = InspectorSplitMode.Off, openingHasMedia: true, twoThreads: true);

    [Fact]
    public void PostAndTileActionsUseTheSameLabelsAndTargetTheSelectedAttachment() =>
        RunAsync(async (window, downloads, recent) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            ColumnDefinition width = downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2];
            width.Width = new GridLength(580);
            await UntilAsync(downloads, () => recent.ItemCount == 6, "the Downloads posts");
            Assert.True(recent.TryRevealPost("43"));
            await UntilAsync(downloads, () => Part<Button>(Row(recent, "43"), "RecentPostMore").IsEffectivelyVisible,
                "the selected opening post actions");
            ListBoxItem opening = Row(recent, "43");
            Assert.True(Part<Button>(opening, "RecentPostRead").IsEffectivelyVisible);
            Assert.False(Part<Button>(opening, "RecentPostGallery").IsVisible);
            Assert.False(Part<Button>(opening, "RecentPostQueue").IsVisible);
            Button copyLink = Part<Button>(opening, "RecentPostMore");
            string? copied = null;
            window.CopyTextForTests = value => { copied = value; return Task.CompletedTask; };
            Assert.Equal(Texts.T("reader.thread.copyLink"), AutomationProperties.GetName(copyLink));
            Assert.Equal(CommandCatalog.Get("post.copy-link").Icon, IconButtons.KeyOf(copyLink));
            copyLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("https://boards.4chan.org/g/thread/43#p43", copied);
            Assert.False(copyLink.ContextMenu?.IsOpen == true);
            ActionLabelRow openingActions = Part<ActionLabelRow>(opening, "RecentPostActions");
            openingActions.Measure(new Size(240, double.PositiveInfinity));
            Assert.Equal(new[] { true }, openingActions.ShownLabels);
            openingActions.InvalidateMeasure();
            Func<string, bool>? canCopyPostLink = recent.CanCopyPostLink;
            recent.CanCopyPostLink = _ => false;
            recent.LocalizeActions();
            Assert.False(Part<Button>(opening, "RecentPostMore").IsVisible);
            recent.CanCopyPostLink = canCopyPostLink;
            recent.LocalizeActions();

            GalleryEntry expected = await FindPostAttachmentAsync(downloads, "104", 2);
            await UntilAsync(downloads, () => recent.ItemCount == 6 && !recent.DecodePaused, "the restored Posts list");
            Assert.True(recent.TryRevealPost("104", expected.EntryKey));
            await UntilAsync(downloads, () => recent.ContainerFromIndex(Index(recent, "104")) is ListBoxItem post
                && Part<Button>(post, "RecentPostGallery").IsEffectivelyVisible, "the selected reply actions");
            ListBoxItem reply = Row(recent, "104");
            Assert.Empty(reply.GetVisualDescendants().OfType<PostMediaView>());
            ActionLabelRow actions = Part<ActionLabelRow>(reply, "RecentPostActions");
            Button read = Part<Button>(reply, "RecentPostRead");
            Button galleryButton = Part<Button>(reply, "RecentPostGallery");
            Button queue = Part<Button>(reply, "RecentPostQueue");
            Button more = Part<Button>(reply, "RecentPostMore");
            Assert.Equal(new[] { true, true, true }, actions.ShownLabels);
            Assert.Equal(new[] { "Open in reader", "Open in gallery", "Add to tagging queue" },
                new[] { read, galleryButton, queue }.Select(button => AutomationProperties.GetName(button)));

            AssertActionLabelStages(actions);
            width.Width = new GridLength(425);
            await UntilAsync(downloads, () => actions.ShownLabels.SequenceEqual(new[] { true, true, false }),
                "the reader and gallery labels with an icon for the queue");
            width.Width = new GridLength(320);
            await UntilAsync(downloads, () => actions.ShownLabels.SequenceEqual(new[] { true, false, false }),
                "the reader label with icons for gallery and queue");
            Assert.All(new[] { read, galleryButton, queue, more }, button =>
                Assert.Equal(AutomationProperties.GetName(button), ToolTip.GetTip(button)));

            copied = null;
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            downloads.Layout();
            ContextMenu overflow = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.True(overflow.IsOpen);
            Assert.Equal(new[] { "post.copy-link", "media.show-in-folder" }, MenuProbe.Entries(overflow).Select(entry => entry.Id));
            MenuProbe.Entries(overflow)[0].Activate();
            Assert.Equal("https://boards.4chan.org/g/thread/43#p104", copied);

            queue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(downloads, () => window.SessionHost.GetTagQueue()?.Items.Count == 1, "one saved tagging queue item");
            Assert.Equal(expected.Attachment!.Position, Assert.Single(window.SessionHost.GetTagQueue()!.Items).Position);

            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
            Assert.True(reply.Focus());
            galleryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer { CurrentEntry: { } entry }
                && entry.EntryKey == expected.EntryKey, "the gallery at the current attachment");
            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && gallery.Content == null, "the closed gallery");
            await window.GalleryCleanupTask.WaitAsync(BooruComponentDispatcher.Cancellation);

            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid tiles = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => tiles.ItemCount == 6, "the media tiles");
            int index = tiles.Items.OfType<GalleryEntry>().ToList().FindIndex(entry => entry.EntryKey == expected.EntryKey);
            Assert.True(index >= 0);
            tiles.ScrollIntoView(index);
            downloads.Layout();
            ListBoxItem tile = Assert.IsType<ListBoxItem>(tiles.ContainerFromIndex(index));
            Point pointer = MediaPointer(window, tile);
            window.MouseDown(pointer, MouseButton.Right);
            window.MouseUp(pointer, MouseButton.Right);
            downloads.Layout();
            ContextMenu context = Assert.IsType<ContextMenu>(tile.ContextMenu);
            Assert.True(context.IsOpen);
            MenuProbe.Entry[] options = MenuProbe.Entries(context).SelectMany(MenuCommands).ToArray();
            AssertInspectorMenuCommands(options.Where(entry => entry.Enabled));
            MenuProbe.Entry tileGallery = Assert.Single(options, entry => entry.Id == "gallery.open");
            MenuProbe.Entry tileQueue = Assert.Single(options, entry => entry.Id == "media.queue.add");
            Assert.Equal(AutomationProperties.GetName(galleryButton), AutomationProperties.GetName(tileGallery.Item));
            Assert.Equal(AutomationProperties.GetName(queue), AutomationProperties.GetName(tileQueue.Item));
            tileGallery.Activate();
            await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer { CurrentEntry: { } entry }
                && entry.EntryKey == expected.EntryKey, "the tile opening the same attachment as the post action");
            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && gallery.Content == null, "the closed tile gallery");
            await window.GalleryCleanupTask.WaitAsync(BooruComponentDispatcher.Cancellation);

            tiles.ScrollIntoView(index);
            downloads.Layout();
            tile = Assert.IsType<ListBoxItem>(tiles.ContainerFromIndex(index));
            pointer = MediaPointer(window, tile);
            window.MouseDown(pointer, MouseButton.Right);
            window.MouseUp(pointer, MouseButton.Right);
            downloads.Layout();
            MenuProbe.Entries(Assert.IsType<ContextMenu>(tile.ContextMenu))
                .Single(entry => entry.Id == "gallery.show-in-thread").Activate();
            ContentControl reader = downloads.Find<ContentControl>("ReaderHost");
            ListBox readerPosts = window.ArchivePage.FindControl<ListBox>("ArchivePosts")!;
            TabControl previewTabs = downloads.Find<TabControl>("InspectorPreviewTabs");
            await UntilAsync(downloads, () => ReferenceEquals(previewTabs.SelectedItem, downloads.Find<TabItem>("InspectorPostTab"))
                && recent.IsPostExpanded("104") && recent.ContainerFromIndex(Index(recent, "104")) is ListBoxItem { IsFocused: true } row
                && IsVisibleInPostViewport(recent, row) && !recent.DecodePaused && !window.SessionRowsApplying
                && Part<Button>(row, "RecentPostGallery") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "the tile's post and its gallery action in the Downloads dock");
            Assert.False(reader.IsVisible);
            Part<Button>(Row(recent, "104"), "RecentPostGallery").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer { CurrentEntry: { } entry }
                && entry.EntryKey == expected.EntryKey, "the attachment carried from the tile to the post");
            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && gallery.Content == null, "the closed gallery after opening from the post");
            await window.GalleryCleanupTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Part<Button>(Row(recent, "104"), "RecentPostRead").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(downloads, () => reader.IsVisible && readerPosts.SelectedItem is ArchivePostRow { Id: "104" },
                "the post action opening the reader");
        }, configure: config => config.InspectorSplitMode = InspectorSplitMode.Off);

    [Fact]
    public Task GermanOpeningPostAt470DipShowsReaderAndGalleryLabelsInOneGroup() => RunAsync(async (window, downloads, recent) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        ColumnDefinition dock = downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2];
        dock.Width = new GridLength(500);
        GalleryEntry entry = await FindPostAttachmentAsync(downloads, "43", 1);
        await UntilAsync(downloads, () => recent.ItemCount == 6 && !recent.DecodePaused, "the Posts list");
        Assert.True(recent.TryRevealPost("43"));
        await UntilAsync(downloads, () => recent.ContainerFromIndex(0) is ListBoxItem post
            && Part<Button>(post, "RecentPostQueue").IsEffectivelyVisible, "the selected opening post with saved media");

        ListBoxItem opening = Row(recent, "43");
        ActionLabelRow actions = Part<ActionLabelRow>(opening, "RecentPostActions");
        dock.Width = new GridLength(dock.Width.Value + (470 - actions.Bounds.Width));
        downloads.Layout();

        Assert.InRange(actions.Bounds.Width, 469, 471);
        Assert.Equal(new[] { true, true, false }, actions.ShownLabels);
        Button[] buttons = actions.Children.OfType<Button>().ToArray();
        Assert.Equal(new[] { "Im Reader öffnen", "In der Galerie öffnen", "Zur Tagging-Warteschlange", "Weitere Aktionen" },
            buttons.Select(button => AutomationProperties.GetName(button)));
        Assert.All(buttons, button => Assert.True(button.IsEffectivelyVisible));
        Assert.Equal(Thumbnail(opening).TranslatePoint(default, opening)!.Value.X,
            buttons[0].TranslatePoint(default, opening)!.Value.X, 1);
        for (int i = 1; i < buttons.Length; i++)
            Assert.Equal(ActionLabelRow.ItemGap, buttons[i].Bounds.Left - buttons[i - 1].Bounds.Right, 1);

        Assert.Empty(opening.GetVisualDescendants().OfType<PostMediaView>());
        string folder = Assert.IsType<string>(Path.GetDirectoryName(entry.Asset.Path));
        string? openedFolder = null;
        window.OpenLocationForTests = path => { openedFolder = path; return Task.CompletedTask; };
        Button more = Part<Button>(opening, "RecentPostMore");
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        downloads.Layout();
        ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
        Assert.True(menu.IsOpen);
        var showInFolder = Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "media.show-in-folder");
        Assert.True(showInFolder.Enabled);
        showInFolder.Activate();
        await UntilAsync(downloads, () => openedFolder == folder, "the opening post's media folder");
    }, openingHasMedia: true, configure: config =>
    {
        config.Language = "de";
        config.InspectorSplitMode = InspectorSplitMode.Off;
    });

    [Fact]
    public Task BlockedQueueExplainsWhyItIsUnavailableInTheThumbnailMenu() => RunAsync(async (_, downloads, recent) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        GalleryEntry entry = await FindPostAttachmentAsync(downloads, "43", 1);
        await UntilAsync(downloads, () => recent.ItemCount == 6 && !recent.DecodePaused, "the Posts list");
        Assert.True(recent.TryRevealPost("43"));
        ListBoxItem opening = Row(recent, "43");
        GalleryEntry blocked = entry with { Key = entry.Key with { Thread = BooruMediaIdentity.Thread("43") }, LocalTagEligible = false };
        recent.PreviewAllowed = _ => true;
        recent.SetThumbnails(new Dictionary<string, IReadOnlyList<GalleryEntry>> { ["43"] = [blocked] });
        downloads.Layout();

        Assert.False(Part<Button>(opening, "RecentPostQueue").IsEffectivelyVisible);
        Assert.True(Part<Button>(opening, "RecentPostRead").IsEffectivelyVisible);
        Assert.True(Part<Button>(opening, "RecentPostGallery").IsEffectivelyVisible);
        Border frame = Assert.IsType<Border>(Assert.IsType<Grid>(Thumbnail(opening).Parent).Parent);
        ContextGestures.RightClick(frame);
        ContextMenu menu = Assert.IsType<ContextMenu>(frame.ContextMenu);
        Assert.True(menu.IsOpen);
        MenuProbe.Entry queue = Assert.Single(MenuProbe.Entries(menu).SelectMany(MenuCommands), option => option.Id == "media.queue.add");
        Assert.False(queue.Enabled);
        Assert.Contains(Texts.T("booru.media.tags.unavailable"), queue.DisabledReason, StringComparison.Ordinal);
        Assert.Equal(CommandCatalog.Label("media.queue.add"), queue.Item.Header);
    }, openingHasMedia: true, configure: config => config.InspectorSplitMode = InspectorSplitMode.Off);

    [Fact]
    public void SpaceOpensTheReplyThenTheGalleryAndEscapeWalksBackToTheClosedRow() => RunAsync(async (window, downloads, recent) =>
    {
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await OpenByKeyboardAsync(window, downloads, recent, panel);
        Assert.True(Row(recent, "43").IsFocused);
        Press(window, Key.Down);
        ListBoxItem row = Row(recent, "105");
        Assert.True(row.IsFocused);
        // Rows carry no tooltip; screen readers get the keys as help text.
        Assert.Null(ToolTip.GetTip(row));
        string rowHelp = OperatingSystem.IsMacOS() ? "␣ expands the post. ↩ opens it in the reader."
            : "Space expands the post. Enter opens it in the reader.";
        Assert.StartsWith(rowHelp, AutomationProperties.GetHelpText(row) ?? string.Empty,
            StringComparison.Ordinal);
        Press(window, Key.Space);
        Assert.True(panel.IsVisible);
        Assert.True(Details(row).IsEffectivelyVisible);
        Assert.True(row.IsFocused);
        await UntilAsync(downloads, () => Thumbnail(row).IsEffectivelyVisible, "the opened reply's thumbnail");
        Assert.Empty(row.GetVisualDescendants().OfType<PostMediaView>());

        // The second Space is the second step of the ladder: the gallery at exactly this image, limited to the thread.
        Press(window, Key.Space);
        await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer
            { CurrentEntry: { Post.PostId: "105", Attachment.Position: 1 } }, "the gallery at the image of the reply");
        Assert.Equal(6, Assert.IsType<GalleryViewer>(gallery.Content).Filmstrip.Count);

        // Esc walks back one level at a time: gallery, opened reply, panel.
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => !gallery.IsVisible && row.IsFocused, "the closed gallery and the focus back on the reply");
        Assert.True(panel.IsVisible);
        Assert.True(Details(row).IsEffectivelyVisible);
        Assert.True(Thumbnail(row).IsEffectivelyVisible);
        Press(window, Key.Escape);
        Assert.False(Details(row).IsVisible);
        Assert.True(panel.IsVisible);
        Assert.True(row.IsFocused);
        Press(window, Key.Escape);
        Assert.False(panel.IsVisible);
        Assert.True(downloads.Threads.IsKeyboardFocusWithin);
    }, configure: config => config.InspectorSplitMode = InspectorSplitMode.Off);

    [Fact]
    public void PagingWithinOnePostRevealsItsRowWithoutMovingStageFocus() => RunAsync(async (window, downloads, recent) =>
    {
        await OpenByKeyboardAsync(window, downloads, recent, downloads.Find<Border>("WorkspaceInspector"));
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the Posts split");
        recent.MaxHeight = 128;
        Assert.True(recent.TryRevealPost("104"));
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Post?.PostId == "104"
            && window.InspectorSplitMediaCount == 3, "the three attachments");
        Assert.True(window.InspectorSplitMedia.Focus(NavigationMethod.Tab));
        ScrollViewer scroll = recent.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => viewer.Name == "PART_ScrollViewer");
        await UntilAsync(downloads, () => recent.ContainerFromIndex(Index(recent, "104")) is ListBoxItem row
            && FullyShown(row) && scroll.Offset.Y > 0, "the initially revealed post");
        scroll.Offset = default;
        await UntilAsync(downloads, () => recent.ContainerFromIndex(Index(recent, "104")) is not ListBoxItem row
            || !FullyShown(row), "the row scrolled out of view");
        Press(window, Key.Right);
        await UntilAsync(downloads, () => window.InspectorSplitPosition == 2
            && recent.ContainerFromIndex(Index(recent, "104")) is ListBoxItem row && FullyShown(row),
            "the selected post fully visible or aligned at the top if taller than the viewport");
        Assert.True(window.InspectorSplitMedia.IsFocused);
        Assert.Equal("104", window.InspectorSplitCurrent?.Post?.PostId);

        bool FullyShown(ListBoxItem row) => row.TranslatePoint(default, scroll) is { } top
            && top.Y >= -1 && top.Y + Math.Min(row.Bounds.Height, scroll.Viewport.Height) <= scroll.Viewport.Height + 1;
    }, configure: config => config.InspectorSplitMode = InspectorSplitMode.On);

    [Fact]
    public void LeftAndRightStepThroughThePostsStageAndUpAndDownFollowTheSelectedPost() => RunAsync(async (window, downloads, recent) =>
    {
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await OpenByKeyboardAsync(window, downloads, recent, panel);
        await UntilAsync(downloads, () => recent.SplitMode, "the shared Posts stage layout");
        Press(window, Key.Down);
        Press(window, Key.Down);
        ListBoxItem row = Row(recent, "104");
        Assert.True(row.IsFocused);
        Assert.True(recent.IsPostExpanded("104"));
        Assert.Empty(row.GetVisualDescendants().OfType<PostMediaView>());
        await AtAttachmentAsync("104", 1, 3);
        GalleryEntryKey first = window.InspectorSplitCurrent!.EntryKey;
        Press(window, Key.Right);
        await AtAttachmentAsync("104", 2, 3);
        GalleryEntryKey second = window.InspectorSplitCurrent!.EntryKey;
        Press(window, Key.Right);
        await AtAttachmentAsync("104", 3, 3);
        GalleryEntryKey third = window.InspectorSplitCurrent!.EntryKey;
        Assert.Equal(3, new[] { first, second, third }.Distinct().Count());
        Press(window, Key.Right);
        await AtAttachmentAsync("102", 1, 2);
        Assert.True(window.InspectorSplitMedia.Focus(NavigationMethod.Tab));
        Press(window, Key.Left);
        await AtAttachmentAsync("104", 3, 3);
        Assert.Equal(third, window.InspectorSplitCurrent!.EntryKey);
        Assert.True(row.Focus());
        Press(window, Key.Left);
        await AtAttachmentAsync("104", 2, 3);
        Assert.Equal(second, window.InspectorSplitCurrent!.EntryKey);

        Press(window, Key.Space);
        await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer { CurrentEntry: { } shown }
            && shown.EntryKey == second, "the gallery at the switched attachment");
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => !gallery.IsVisible && row.IsFocused, "focus back at the post");
        await AtAttachmentAsync("104", 2, 3);
        Assert.Equal(second, window.InspectorSplitCurrent!.EntryKey);

        Press(window, Key.Down);
        ListBoxItem below = Row(recent, "103");
        Assert.Equal("103", Assert.IsType<InspectorRecentPost>(recent.SelectedItem).Id);
        Assert.True(below.IsFocused);
        Assert.False(Details(row).IsVisible);
        Assert.True(Details(below).IsVisible);
        Press(window, Key.Up);
        Assert.True(row.IsFocused);
        Assert.False(Details(below).IsVisible);
        await AtAttachmentAsync("104", 1, 3);
        Assert.Equal(first, window.InspectorSplitCurrent!.EntryKey);
        Press(window, Key.Tab);
        Assert.True(Part<InlineLinkText>(row, "RecentPostNumber").IsFocused);
        Press(window, Key.Tab);
        Assert.True(Assert.IsType<Border>(Assert.IsType<Grid>(Thumbnail(row).Parent).Parent).IsFocused);
        Press(window, Key.Tab);
        Assert.True(window.InspectorSplitMedia.IsFocused);
        AssertInspectorMenuKeepsNoFocus(downloads);

        Task AtAttachmentAsync(string post, int position, int count) => UntilAsync(downloads,
            () => recent.SelectedItem is InspectorRecentPost selected && selected.Id == post
                && window.InspectorSplitCurrent is { } entry && entry.Post?.PostId == post && entry.Attachment?.Position == position
                && window.InspectorSplitMediaCount == count && window.InspectorSplitMedia is
                    { IsEffectivelyVisible: true, Shown: not null, IsShowingStalePicture: false },
            $"attachment {position} of {count} of post {post} on the Posts stage");
    }, configure: config => config.InspectorSplitMode = InspectorSplitMode.On);

    [Fact]
    public void InlineQuotePreviewsMissingPostsAndSavedImagesAndJumpsOnClick() => RunAsync(async (window, downloads, recent) =>
    {
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        await OpenByKeyboardAsync(window, downloads, recent, panel);
        Assert.True(recent.TryRevealPost("103"));
        downloads.Layout();
        ListBoxItem quoting = Row(recent, "103");
        ReaderBodyTextBlock body = Part<ReaderBodyTextBlock>(quoting, "RecentPostText");
        var preview = downloads.Find<MiniReaderQuotePreview>("InspectorQuotePreview");
        TextBlock Text(string name) => preview.Child!.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == name);
        Point QuotePoint(string id)
        {
            downloads.Layout();
            ReaderBodySegment segment = Assert.Single(body.Document!.Segments, item => item.Quote?.Quote.Target?.PostId == id);
            Point point = body.TextLayout.HitTestTextRange(segment.Start, segment.Length).First(rect => rect.Width > 2).Center
                + new Vector(body.Padding.Left, body.Padding.Top);
            Assert.Same(segment, body.QuoteAt(point));
            return body.TranslatePoint(point, window)!.Value;
        }

        Point missing = QuotePoint("999");
        window.MouseMove(missing);
        downloads.Layout();
        Assert.True(preview.IsPending);
        Assert.False(preview.IsOpen);
        Assert.Null(ToolTip.GetTip(body));
        await UntilAsync(downloads, () => preview.IsOpen, "the missing post preview");
        PopupContentAssertions.Rendered(preview, "Inspector quote preview");
        Assert.Equal(Texts.T("archive.quoteMissingPost"), Text("MiniReaderQuoteBody").Text);
        Assert.False(preview.Media.ShowsMedium);

        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;
        Task<bool>[] held = Enumerable.Range(0, ThumbnailDecodeGate.InspectorPostMediaSlots).Select(_ => recent.PreviewGate.RunAsync(
            ThumbnailDecodePriority.Image, async () =>
            {
                Interlocked.Increment(ref entered);
                await release.Task;
                return true;
            }, CancellationToken.None)).ToArray();
        Point image = QuotePoint("102");
        try
        {
            await UntilAsync(downloads, () => Volatile.Read(ref entered) == held.Length, "all the inspector decode slots");
            window.MouseMove(image);
            downloads.Layout();
            Assert.True(preview.IsPending);
            Assert.False(preview.IsOpen);
            await UntilAsync(downloads, () => preview.IsOpen && preview.Media.ShowsMedium, "the quoted post and its loading frame");
            Assert.Same(body, preview.PlacementTarget);
            Assert.Null(preview.Media.Shown);
            Assert.Equal(3, Text("MiniReaderQuoteBody").MaxLines);
            Assert.Equal("Two images\nsecond line\nthird line…", Text("MiniReaderQuoteBody").Text);
            Assert.Contains("102", Text("MiniReaderQuoteHeader").Text);
            Assert.Contains("Quote author", Text("MiniReaderQuoteHeader").Text);
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(held);
        }
        await UntilAsync(downloads, () => preview.Media.Shown != null, "the quoted image decoded through the inspector gate");
        Assert.Equal(Texts.T("reader.sidebar.position", 1, 2), preview.Media.CountLabel);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        downloads.Layout();
        Rect card = WorkspaceToolTipTests.Bounds(Assert.IsType<Border>(preview.Child), window);
        window.MouseMove(card.Center);
        downloads.Layout();
        Assert.True(preview.Child!.IsPointerOver);
        Assert.True(preview.IsOpen);
        ContextGestures.RightClick(preview.Media.Frame);
        ContextMenu menu = Assert.IsType<ContextMenu>(preview.Media.Frame.ContextMenu);
        Assert.True(menu.IsOpen && preview.IsOpen);
        menu.Close();
        window.MouseMove(image);
        downloads.Layout();

        window.MouseDown(image, MouseButton.Left);
        window.MouseUp(image, MouseButton.Left);
        await UntilAsync(downloads, () => recent.OpenPostId == "102", "the jump to the quoted post");
        Assert.Equal("102", Assert.IsType<InspectorRecentPost>(recent.SelectedItem).Id);
        Assert.False(preview.IsOpen);
        Assert.Null(preview.Media.Shown);
        Assert.True(panel.IsVisible);

        Assert.DoesNotContain(recent.Items.OfType<InspectorRecentPost>(), post => post.Id == "100");
        Assert.True(recent.TryRevealPost("103"));
        downloads.Layout();
        quoting = Row(recent, "103");
        body = Part<ReaderBodyTextBlock>(quoting, "RecentPostText");
        Point outside = QuotePoint("100");
        window.MouseMove(outside);
        window.MouseDown(outside, MouseButton.Left);
        window.MouseUp(outside, MouseButton.Left);
        await UntilAsync(downloads, () => downloads.Find<ContentControl>("ReaderHost").IsVisible
            && window.ArchivePage.FindControl<ListBox>("ArchivePosts")!.SelectedItem is ArchivePostRow { Id: "100" },
            "the quote outside the recent list opening in the Reader");
    }, configure: config =>
    {
        config.InspectorPostLimit = 5;
        config.ReaderPreviewDelayMs = 400;
        config.ReaderPreviewLines = 3;
    }, extraQuoteCases: true);

    [Fact]
    public void ReplyRowOpensItsPostInTheReader() => RunAsync(async (window, downloads, recent) =>
    {
        await OpenByKeyboardAsync(window, downloads, recent, downloads.Find<Border>("WorkspaceInspector"));
        Assert.True(recent.TryRevealPost("102"));
        downloads.Layout();
        StackPanel replies = Part<StackPanel>(Row(recent, "102"), "RecentPostReplies");
        await UntilAsync(downloads, () => replies.IsVisible, "the reply rows of post 102");
        Button reply = Assert.Single(replies.Children.OfType<Button>());
        Assert.Equal("103", reply.Tag);
        reply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(downloads, () => downloads.Find<ContentControl>("ReaderHost").IsVisible
            && window.ArchivePage.FindControl<ListBox>("ArchivePosts")!.SelectedItem is ArchivePostRow { Id: "103" },
            "the reader at the selected reply");
    }, configure: config => config.InspectorSplitMode = InspectorSplitMode.Off);

    [Fact]
    public void ReplyLinksOpenCompactPostsAndKeepTheirKeyboardStops() => RunAsync(async (window, downloads, recent) =>
    {
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        await OpenByKeyboardAsync(window, downloads, recent, panel);
        Assert.True(recent.TryRevealPost("102"));
        downloads.Layout();
        ListBoxItem answered = Row(recent, "102");
        StackPanel replies = Part<StackPanel>(answered, "RecentPostReplies");
        await UntilAsync(downloads, () => replies.IsVisible, "the replies of the opened post");
        Button entry = replies.Children.OfType<Button>().Single();
        Assert.Equal("103", entry.Tag);
        Assert.Contains(entry.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Third reply") == true);
        Assert.IsType<MenuItem>(Assert.Single(entry.ContextMenu!.Items)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Border shown = Part<Border>(answered, "RecentPostNested");
        await UntilAsync(downloads, () => shown.IsVisible, "the answer inside the post");
        Assert.Contains("Third reply", Part<ReaderBodyTextBlock>(answered, "RecentPostNestedText").Document!.Text);

        Border thumbnail = Thumbnail(answered);
        await UntilAsync(downloads, () => thumbnail.IsEffectivelyVisible, "the post thumbnail keyboard stop");
        Control thumbnailStop = Assert.IsType<Border>(Assert.IsType<Grid>(thumbnail.Parent).Parent);
        Assert.Empty(answered.GetVisualDescendants().OfType<PostMediaView>());
        Assert.True(answered.Focus());
        Press(window, Key.Tab);
        Assert.True(Part<InlineLinkText>(answered, "RecentPostNumber").IsFocused);
        Press(window, Key.Tab);
        Assert.True(thumbnailStop.IsFocused);
        Press(window, Key.Tab);
        Assert.True(Part<Button>(answered, "RecentPostNestedOpen").IsFocused);
        Press(window, Key.Tab);
        Assert.True(Part<Button>(answered, "RecentPostNestedClose").IsFocused);
        Press(window, Key.Tab);
        Assert.True(entry.IsFocused);
        Press(window, Key.Tab);
        Assert.True(Part<Button>(answered, "RecentPostRead").IsFocused);
        Press(window, Key.Tab, KeyModifiers.Shift);
        Assert.True(entry.IsFocused);
        Press(window, Key.Tab, KeyModifiers.Shift);
        Press(window, Key.Tab, KeyModifiers.Shift);
        Assert.True(Part<Button>(answered, "RecentPostNestedOpen").IsFocused);
        Press(window, Key.Tab, KeyModifiers.Shift);
        Assert.True(thumbnailStop.IsFocused);
        Press(window, Key.Tab, KeyModifiers.Shift);
        Assert.True(Part<InlineLinkText>(answered, "RecentPostNumber").IsFocused);
        Press(window, Key.Tab, KeyModifiers.Shift);
        Assert.True(answered.IsFocused);

        Assert.Equal(3, downloads.Find<TabControl>("InspectorPreviewTabs").Items.OfType<TabItem>().Count(tab => tab.IsVisible));
        Press(window, Key.Escape);
        Assert.False(shown.IsVisible);
        Assert.True(Details(answered).IsVisible);
        Press(window, Key.Escape);
        Assert.False(recent.IsPostExpanded("102"));
        Assert.False(Part<ReaderBodyTextBlock>(answered, "RecentPostText").IsEffectivelyVisible);
        Assert.True(answered.IsFocused);
        Assert.True(panel.IsVisible);
    }, configure: config => config.InspectorSplitMode = InspectorSplitMode.Off);

    [Fact]
    public void SpaceOnTheDetailsToggleOpensThePanelAndDoesNotCloseItAgain() => RunAsync(async (window, downloads, recent) =>
    {
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        ToggleButton toggle = downloads.Find<ToggleButton>("DetailsToggleButton");
        // The panel may be open from the profile; close it with the same key first.
        KeyGesture details = CommandBindings.Gesture("thread.details")!;
        if (panel.IsVisible) Press(window, details.Key, details.KeyModifiers);
        Assert.False(panel.IsVisible);

        TaskCompletionSource releaseRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.InspectorReads.Dispose();
        using InspectorThreadReads reads = new(async (thread, token) =>
        {
            await releaseRead.Task.WaitAsync(token);
            await using ArchiveReader reader = await window.SessionHost.OpenArchiveReaderAsync(token);
            return await reader.ReadThreadAsync(thread, token);
        }, async (thread, limit, token) =>
        {
            await releaseRead.Task.WaitAsync(token);
            await using ArchiveReader reader = await window.SessionHost.OpenArchiveReaderAsync(token);
            return await reader.ReadThreadExcerptAsync(thread, limit, token);
        });
        typeof(MainWindow).GetField("_inspectorThreadReads", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(window, reads);
        try
        {
            Assert.True(toggle.Focus());
            Press(window, Key.Space);
            Assert.True(panel.IsVisible);
            Assert.False(toggle.IsFocused);
            Assert.True(DetailsTabFocused(downloads));
            Assert.Empty(recent.Items);
            Press(window, Key.Space);
            Assert.True(panel.IsVisible);
        }
        finally { releaseRead.TrySetResult(); }
        await UntilAsync(downloads, () => recent.ItemCount == 6 && recent.IsKeyboardFocusWithin, "the focus in the post list");
        Assert.True(Row(recent, "43").IsFocused);
        Press(window, Key.Down);
        ListBoxItem row = Row(recent, "105");
        Assert.True(row.IsFocused);
        Press(window, Key.Space);
        Press(window, Key.Space);
        Assert.True(panel.IsVisible && Details(row).IsVisible);
    });

    [Fact]
    public void TheReadingLayoutFollowsThePostAndOpensItsCurrentMedia() => RunAsync(async (window, downloads, recent) =>
    {
        BooruReviewTestPlatform.Resize(window, 1920);
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        if (!panel.IsVisible) downloads.CallWindow("OpenWorkspaceDetails");
        downloads.Layout();
        ColumnDefinition width = downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2];
        width.Width = new GridLength(880);
        ReaderMediaSidebar media = window.InspectorSplitMedia;
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        List<string?> followed = new();
        recent.CurrentPostChanged += (post, _) => followed.Add(post?.Id);
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "six posts in the reading layout");
        Assert.Equal("43", recent.OpenPostId);
        Assert.Same(recent.PreviewGate, window.InspectorSplitPreviewGate);
        Assert.Equal(0, window.InspectorSplitMediaCount);
        Assert.False(media.Open.IsEnabled);
        Assert.True(recent.FocusPosts());
        downloads.Layout();

        Press(window, Key.Down);
        Assert.Equal("105", recent.OpenPostId);
        Press(window, Key.Down);
        Assert.Equal("104", recent.OpenPostId);
        Assert.True(recent.IsPostExpanded("43"));
        Assert.Contains("105", followed);
        Assert.Contains("104", followed);
        await UntilAsync(downloads, () => window.InspectorSplitMediaCount == 3 && window.InspectorSplitCurrent?.Post?.PostId == "104", "the media of the selected post");
        ListBoxItem row = Row(recent, "104");
        Assert.True(row.IsFocused && Details(row).IsEffectivelyVisible);
        Assert.Empty(row.GetVisualDescendants().OfType<PostMediaView>());
        Assert.False(Part<ActionLabelRow>(row, "RecentPostActions").IsVisible);
        Assert.DoesNotContain(Row(recent, "43").GetVisualDescendants().OfType<ActionLabelRow>(),
            actions => actions.Name == "RecentPostActions" && actions.IsEffectivelyVisible);
        Grid split = downloads.Find<Grid>("InspectorSplitPane");
        Assert.Empty(split.Children.OfType<ActionLabelRow>());
        MediaStageLayout splitLayout = Assert.IsType<MediaStageLayout>(Assert.Single(split.Children));
        MediaStageBar splitBar = AssertSplitBar(split, media);
        Assert.DoesNotContain(splitLayout.GetLogicalDescendants().OfType<MediaInfoSection>(), section => section.Kind == MediaInfoSectionKind.Post);
        bool CurrentPictureShown() => media.Shown != null && media.IsLocalPictureExposed && !media.IsShowingStalePicture
            && media.DescribedMediumKey != null && media.Load.ShownKey == media.DescribedMediumKey;
        await UntilAsync(downloads, CurrentPictureShown, "the first picture of post 104");
        Assert.True(media.HeaderRow.IsEffectivelyVisible);
        Assert.False(media.StripVisible);
        AssertStageDecisions(splitBar);
        Assert.Equal("1 / 3", splitBar.Position.Text);
        AssertStageBarLayout(splitBar);
        // Reader and Queue are no longer on the row; "…" carries the complete media menu with both.
        Button splitMore = Assert.IsType<Button>(splitBar.More);
        splitMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ContextMenu splitMenu = Assert.IsType<ContextMenu>(splitMore.ContextMenu);
        Assert.True(splitMenu.IsOpen);
        Assert.True(StageMenuItem(splitMenu, "gallery.show-in-thread").IsEnabled);
        Assert.True(StageMenuItem(splitMenu, "media.queue.add").IsEnabled);
        Assert.True(StageMenuItem(splitMenu, "gallery.open").IsEnabled);
        splitMenu.Close();
        Assert.True(row.Focus());
        downloads.Layout();
        Assert.False(media.Details.IsEffectivelyVisible);
        Assert.False(media.InfoToggle.IsChecked);
        media.InfoToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        downloads.Layout();
        Assert.False(media.Details.IsEffectivelyVisible);
        Assert.True(media.FactsFlyout.IsOpen);
        Assert.True(media.InfoToggle.IsChecked);
        media.InfoToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        downloads.Layout();
        Assert.False(media.Details.IsEffectivelyVisible);
        Assert.False(media.FactsFlyout.IsOpen);

        GalleryEntryKey first = window.InspectorSplitCurrent!.EntryKey;
        Press(window, Key.Right);
        Assert.Equal(2, window.InspectorSplitPosition);
        Assert.NotEqual(first, window.InspectorSplitCurrent!.EntryKey);
        // The position follows the exposed picture. While the previous bitmap is
        // still visible the bar must not label it with the new attachment number.
        if (media.IsShowingStalePicture || !media.IsLocalPictureExposed)
            Assert.Equal(string.Empty, splitBar.Position.Text);
        await UntilAsync(downloads, CurrentPictureShown, "the second picture of post 104");
        Assert.Equal("2 / 3", splitBar.Position.Text);
        Press(window, Key.Left);
        Assert.Equal(first, window.InspectorSplitCurrent!.EntryKey);
        Press(window, Key.Right);
        GalleryEntryKey second = window.InspectorSplitCurrent!.EntryKey;
        // r87: the shared stage has no filmstrip; ‹ › in the bar step through the post's files.
        await UntilAsync(downloads, () => CurrentPictureShown() && media.Picture.Source != null
            && !media.StripVisible && media.StripIndexes.Count == 0, "the split picture without a filmstrip");
        Assert.Equal("2 / 3", splitBar.Position.Text);
        Press(window, Key.Space);
        await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer { CurrentEntry: { } entry }
            && entry.EntryKey == second, "the gallery at the second image");
        Assert.Null(media.Picture.Source);
        Assert.Empty(media.StripIndexes);
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => !gallery.IsVisible && window.InspectorSplitCurrent?.EntryKey == second && row.IsFocused,
            "the same image after closing the gallery");
        await UntilAsync(downloads, () => media.Picture.Source != null
            && !media.StripVisible && media.StripIndexes.Count == 0, "the restored split picture without a filmstrip");

        width.Width = new GridLength(320);
        downloads.Layout();
        // r93: at 320 DIP the stage is not beside the posts; with room it stands over the list (same stage, same bar),
        // otherwise the post shows its media in the row as before.
        if (window.InspectorSplitStacked)
            await UntilAsync(downloads, () => recent.SplitMode && window.InspectorSplitMediaCount == 3, "the stage over the list at 320 pixels");
        else
        {
            Assert.False(recent.SplitMode);
            await UntilAsync(downloads, () => Media(row).IsEffectivelyVisible && Media(row).ImageCount == 3, "inline media at 320 pixels");
            Assert.Same(recent.PreviewGate, Media(row).PreviewGate);
        }
        width.Width = new GridLength(880);
        await UntilAsync(downloads, () => recent.SplitMode && window.InspectorSplitMediaCount == 3, "separate media at reading width");
        // The current bitmap can precede the compositor frame for the wider split.
        Point? hit = null;
        await UntilAsync(downloads, () =>
        {
            if (media.Shown == null || media.IsShowingStalePicture) return false;
            ContextGestures.CommitRender(window);
            Rect visible = PopupContentAssertions.VisibleBounds(media.Picture, window);
            return media.Shown != null && !media.IsShowingStalePicture && visible.Width > 0 && visible.Height > 0
                && (hit = FindMediaPointer(window, media.Picture, visible)).HasValue;
        }, "the current split picture to receive the context click");
        Point picture = hit!.Value;
        window.MouseDown(picture, MouseButton.Right);
        window.MouseUp(picture, MouseButton.Right);
        ContextGestures.Settle(window);
        ContextMenu staleMenu = Assert.IsType<ContextMenu>(media.FrameArea.ContextMenu);
        MenuProbe.Entry staleGallery = Assert.Single(MenuProbe.Entries(staleMenu), item => item.Id == "gallery.open");
        Assert.True(staleMenu.IsOpen && staleGallery.Enabled);
        var staleCommand = Assert.IsAssignableFrom<System.Windows.Input.ICommand>(staleGallery.Item.Command);
        Assert.True(recent.TryRevealPost("105"));
        Assert.False(staleCommand.CanExecute(staleGallery.Item.CommandParameter));
        staleCommand.Execute(staleGallery.Item.CommandParameter);
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Post?.PostId == "105", "the next post's split picture");
        Assert.False(staleMenu.IsOpen);
        Assert.False(gallery.IsVisible);
        Assert.True(recent.TryRevealPost("104"));
        Assert.True(recent.FocusPosts());
        downloads.Layout();
        Press(window, Key.Escape);
        Assert.False(panel.IsVisible);
        Assert.Equal("104", recent.OpenPostId);
    });

    private static bool DetailsTabFocused(DownloadWindowFixture downloads) =>
        downloads.Find<TabControl>("InspectorPreviewTabs").IsKeyboardFocusWithin;

    private static void AssertActionLabelStages(ActionLabelRow row)
    {
        row.Measure(Size.Infinity);
        double width = row.DesiredSize.Width;
        double[] labelWidths = row.Children.OfType<Button>().Select(button => button.Content)
            .OfType<GalleryToolbarActionContent>().Select(content => content.LabelWidth).ToArray();
        Assert.Equal(3, labelWidths.Length);
        Assert.Equal(new[] { true, true, true }, row.ShownLabels);
        for (int shown = labelWidths.Length - 1; shown >= 0; shown--)
        {
            width -= labelWidths[shown];
            // Measure halfway to the next label so rounding at the boundary cannot affect the result.
            row.Measure(new Size(width + labelWidths[shown] / 2, double.PositiveInfinity));
            Assert.Equal(Enumerable.Range(0, labelWidths.Length).Select(index => index < shown), row.ShownLabels);
            Assert.All(row.Children, button => Assert.True(button.IsEffectivelyVisible));
        }
        row.Measure(Size.Infinity);
        Assert.Equal(new[] { true, true, true }, row.ShownLabels);
        row.InvalidateMeasure();
    }

    private static void AssertInspectorMenuKeepsNoFocus(DownloadWindowFixture downloads)
    {
        Button more = downloads.Find<Button>("InspectorMoreActions");
        MenuFlyout menu = Assert.IsType<MenuFlyout>(more.Flyout);
        Assert.False(menu.IsOpen);
        Assert.False(more.IsKeyboardFocusWithin);
        Assert.False(Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorRemoveButton").IsFocused);
    }

    private static Point MediaPointer(MainWindow window, Control target)
    {
        ContextGestures.Settle(window);
        target.BringIntoView();
        ContextGestures.Settle(window);
        ContextGestures.CommitRender(window);
        Rect visible = PopupContentAssertions.VisibleBounds(target, window);
        Assert.True(visible.Width > 0 && visible.Height > 0, $"Media target has no visible hit area: {target.Bounds}.");
        return FindMediaPointer(window, target, visible)
            ?? throw new Xunit.Sdk.XunitException($"Media target {target.GetType().Name} has no hit in the visible area {visible}.");
    }

    private static Point? FindMediaPointer(MainWindow window, Control target, Rect visible)
    {
        // A stage control can cover the center of the visible area without covering the whole tile.
        Point[] candidates = [visible.Center, new(visible.X + visible.Width / 4, visible.Center.Y),
            new(visible.Right - visible.Width / 4, visible.Center.Y), new(visible.Center.X, visible.Y + visible.Height / 4)];
        foreach (Point point in candidates)
            if (window.InputHitTest(point) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(target)) return point;
        return null;
    }

    private static Task UntilAsync(DownloadWindowFixture downloads, Func<bool> condition, string what, int milliseconds = 5000) =>
        BooruTestSupport.WaitAsync(() => { downloads.Layout(); return condition(); }, what, milliseconds);

    private static Task UntilSavedAsync(DownloadWindowFixture downloads, string profile, Func<Config, bool> matches, string what) =>
        UntilAsync(downloads, () =>
        {
            Config saved;
            try { saved = Config.LoadConfig(profile); }
            // A Windows writer can own the file between the gesture and publication.
            // Only a sharing violation means we have no snapshot to check yet.
            catch (IOException error) when (OperatingSystem.IsWindows() && error.HResult == unchecked((int)0x80070020))
            {
                return false;
            }
            return matches(saved);
        }, what);

    private static void Press(MainWindow window, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        RawInputModifiers raw = (RawInputModifiers)modifiers;
        window.KeyPress(key, raw, PhysicalKey.None, null);
        window.KeyRelease(key, raw, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task EscapeVideoGalleryAsync(MainWindow window, DownloadWindowFixture downloads,
        ContentControl gallery, GalleryEntryKey? expected = null)
    {
        Window? previous = null;
        try
        {
            await UntilAsync(downloads, () =>
            {
                ContextGestures.CommitRender(window);
                if (!gallery.IsVisible || gallery.Content is not GalleryViewer viewer
                    || viewer.CurrentEntry is not { Kind: SavedMediaKind.Video } entry
                    || (expected != null && entry.EntryKey != expected)
                    || viewer.GetVisualDescendants().OfType<GalleryVideoPlayer>().SingleOrDefault()
                        ?.InspectPlaybackLifecycle().Generation is not > 0)
                {
                    previous = null;
                    return false;
                }
                // Attaching the Windows video surface can transfer focus or
                // retire the temporary overlay on the next dispatcher turn.
                Window? target = ContextGestures.FocusedGalleryWindow(window, viewer);
                if (target == null || !ReferenceEquals(target, previous))
                {
                    previous = target;
                    return false;
                }
                ContextGestures.PressGalleryEscape(window, target);
                return true;
            }, "keyboard focus in the selected video gallery or its native overlay", milliseconds: BooruTestSupport.SlowCiWaitMs);
        }
        catch (TimeoutException error)
        {
            var viewer = gallery.Content as GalleryViewer;
            throw new TimeoutException($"Gallery visible={gallery.IsVisible}, entry={viewer?.CurrentEntry?.Kind}, " +
                $"focused={viewer?.IsKeyboardFocusWithin}, owner active={window.IsActive}, " +
                $"focus={window.FocusManager?.GetFocusedElement()?.GetType().Name}, " +
                $"active overlays={window.OwnedWindows.Count(w => w.IsActive && viewer?.OwnsOverlayWindow(w) == true)}.", error);
        }
        downloads.Layout();
        Assert.False(gallery.IsVisible, "The focused gallery did not close on a single Escape.");
        await window.GalleryCleanupTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        Assert.Null(gallery.Content);
    }

    private static async Task<(InspectorMediaGrid Grid, MediaStageBar Bar)> OpenStageBarAsync(DownloadWindowFixture downloads)
    {
        downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2].Width = new GridLength(560);
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        await UntilAsync(downloads, () => media.ItemCount == 6, "the stage bar media fixtures");
        media.SelectAndReveal(1);
        Grid host = downloads.Find<Grid>("InspectorMediaStageHost");
        await UntilAsync(downloads, () => host.GetVisualDescendants().OfType<MediaStageBar>()
            .Any(bar => bar.More is { IsEffectivelyVisible: true, Bounds.Width: > 0 }), "the measured stage bar");
        return (media, StageBarOf(host));
    }

    [Theory]
    [InlineData(ThreadPreviewPlacement.Right)]
    [InlineData(ThreadPreviewPlacement.Bottom)]
    public Task DownloadsDockRendersItsFirstPostAndMediaStageWithinBudget(ThreadPreviewPlacement placement) =>
        RunAsync(async (window, downloads, recent) =>
        {
            // 1920 DIP is a wide page: with the automatic opening on, the dock would already be open here. The budget measures the opening by hand.
            window.SessionHost.Config.WideSidebarAutoOpen = false;
            window.PlatformImpl!.Resize(new Size(1920, 1040), WindowResizeReason.Application);
            downloads.Layout();
            await RenderDownloadsFrameAsync(window);
            Button toggle = downloads.Find<Button>("DetailsToggleButton");
            Border dock = downloads.Find<Border>("WorkspaceInspector");
            Assert.False(dock.IsEffectivelyVisible);

            long opened = Stopwatch.GetTimestamp();
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            double toggleMs = Stopwatch.GetElapsedTime(opened).TotalMilliseconds;
            // Observe the first arranged row directly. A delayed poll can miss its composition batch.
            bool FirstPostVisible() => recent.ContainerFromIndex(0) is ListBoxItem
                { IsMeasureValid: true, IsArrangeValid: true, DataContext: InspectorRecentPost } row
                && PopupContentAssertions.VisibleBounds(row, window).Height > 0;
            if (!FirstPostVisible())
            {
                TaskCompletionSource arranged = new(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnLayout(object? sender, EventArgs args)
                {
                    if (FirstPostVisible()) arranged.TrySetResult();
                }
                window.LayoutUpdated += OnLayout;
                try { await arranged.Task.WaitAsync(TimeSpan.FromSeconds(5), BooruComponentDispatcher.Cancellation); }
                finally { window.LayoutUpdated -= OnLayout; }
            }
            double postsArrangedMs = Stopwatch.GetElapsedTime(opened).TotalMilliseconds;
            double postsMs = Stopwatch.GetElapsedTime(opened, await RenderDownloadsFrameAsync(window)).TotalMilliseconds;
            Assert.True(FirstPostVisible(), "The first bound Downloads post must still be visible in the rendered frame.");
            int rows = recent.GetVisualDescendants().OfType<ListBoxItem>().Count();
            int details = recent.GetVisualDescendants().OfType<Panel>().Count(panel => panel.Name == "RecentPostDetails");

            bool HasThumbnail() => recent.GetVisualDescendants().OfType<Border>().Any(border =>
                border.Name == "RecentPostThumbnail" && border.Background is Avalonia.Media.ImageBrush { Source: Bitmap }
                && PopupContentAssertions.VisibleBounds(border, window).Height > 0);
            await BooruTestSupport.WaitAsync(HasThumbnail, "the first visible local Posts thumbnail");
            double thumbnailMs = Stopwatch.GetElapsedTime(opened, await RenderDownloadsFrameAsync(window)).TotalMilliseconds;

            recent.SetDecodePaused(true);
            Assert.False(HasThumbnail());
            var elapsed = Stopwatch.StartNew();
            recent.SetDecodePaused(false);
            bool synchronous = HasThumbnail();
            await BooruTestSupport.WaitAsync(HasThumbnail, "the visible Posts thumbnail from the warmed cache");
            double warmThumbnailMs = elapsed.Elapsed.TotalMilliseconds;

            elapsed.Restart();
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => media.ItemCount == 6, "local Media tiles");
            double mediaItemsMs = elapsed.Elapsed.TotalMilliseconds;
            Assert.Null(window.InspectorMediaStage);
            long selected = Stopwatch.GetTimestamp();
            media.SelectAndReveal(1);
            double selectMs = Stopwatch.GetElapsedTime(selected).TotalMilliseconds;
            Assert.Same(media.Items[1], media.PreviewSelection);
            await BooruTestSupport.WaitAsync(() => window.InspectorMediaStage is { Shown: not null, IsShowingStalePicture: false } stage
                && PopupContentAssertions.VisibleBounds(stage.Frame, window).Height > 0, "the current Downloads stage picture");
            double stageMs = Stopwatch.GetElapsedTime(selected, await RenderDownloadsFrameAsync(window)).TotalMilliseconds;

            _output.WriteLine($"{placement}: Posts frame {postsMs:F1} ms ({rows} rows, {details} detail panels; "
                + $"click returned {toggleMs:F1} ms, arranged {postsArrangedMs:F1} ms); "
                + $"thumbnail frame {thumbnailMs:F1} ms, warm restore {warmThumbnailMs:F1} ms (synchronous: {synchronous}); "
                + $"Media items {mediaItemsMs:F1} ms; stage frame {stageMs:F1} ms (selection returned {selectMs:F1} ms)");
            Assert.True(postsMs <= FirstPostBudgetMs, $"First Downloads post frame {postsMs:F1} ms > {FirstPostBudgetMs} ms.");
            Assert.True(stageMs <= FirstStageBudgetMs, $"First Downloads Media stage frame {stageMs:F1} ms > {FirstStageBudgetMs} ms.");
            Assert.True(synchronous, "Restoring the visible Posts thumbnail from memory should complete on the calling UI turn.");
            Assert.True(warmThumbnailMs <= WarmThumbnailBudgetMs, $"Warm thumbnail restore {warmThumbnailMs:F1} ms > {WarmThumbnailBudgetMs} ms.");
        }, configure: config =>
        {
            config.ThreadPreviewPlacement = placement;
            config.WideSidebarAutoOpen = false; // also for the start, not only after the resize
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        });

    private static async Task<long> RenderDownloadsFrameAsync(MainWindow window)
    {
        Compositor compositor = Assert.IsType<Compositor>(ElementComposition.GetElementVisual(window)?.Compositor);
        Task<long> rendered = ReadTimestampAsync(compositor.RequestCompositionBatchCommitAsync().Rendered);
        await BooruTestSupport.WaitAsync(() =>
        {
            BooruComponentDispatcher.DrainJobs(DispatcherPriority.Render);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return rendered.IsCompleted;
        }, "the Downloads composition batch to render");
        return await rendered;

        static async Task<long> ReadTimestampAsync(Task rendered)
        {
            // Sample the renderer's completion independently of the test continuation and screen readback.
            await rendered.ConfigureAwait(false);
            return Stopwatch.GetTimestamp();
        }
    }

    [Fact]
    public Task BottomPostsDockReservesTheSplitBeforeTheFirstManifestReturns() =>
        RunAsync(async (window, downloads, recent) =>
        {
            window.PlatformImpl!.Resize(new Size(1920, 1040), WindowResizeReason.User);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.InspectorReads.Dispose();
            using InspectorThreadReads reads = new(async (thread, token) =>
            {
                await using ArchiveReader reader = await window.SessionHost.OpenArchiveReaderAsync(token);
                return await reader.ReadThreadAsync(thread, token);
            }, async (thread, limit, token) =>
            {
                await using ArchiveReader reader = await window.SessionHost.OpenArchiveReaderAsync(token);
                return await reader.ReadThreadExcerptAsync(thread, limit, token);
            }, async (directory, profile, token) =>
            {
                await release.Task.WaitAsync(token);
                return await MediaAssetReader.OpenAsync(directory, profile, token);
            });
            typeof(MainWindow).GetField("_inspectorThreadReads", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(window, reads);

            downloads.CallWindow("OpenWorkspaceDetails");
            Grid posts = downloads.Find<Grid>("InspectorRecentPosts");
            double before;
            double postWidth;
            try
            {
                await UntilAsync(downloads, () => recent.ContainerFromIndex(0) is ListBoxItem { Bounds.Width: > 0 }
                    && reads.ManifestReads == 1, "the opening post with its manifest held");
                Assert.False(recent.SelectedPostHasPreview);
                before = posts.ColumnDefinitions[2].Width.Value;
                postWidth = recent.Bounds.Width;
            }
            finally { release.TrySetResult(); }

            await UntilAsync(downloads, () => window.InspectorSplitMedia is { IsEffectivelyVisible: true, Shown: not null },
                "the verified opening image");
            double after = posts.ColumnDefinitions[2].Width.Value;
            _output.WriteLine($"Split column {before:F1} → {after:F1} DIP, post list {postWidth:F1} → {recent.Bounds.Width:F1} DIP.");
            Assert.True(before > 0);
            Assert.Equal(before, after, precision: 1);
            Assert.Equal(postWidth, recent.Bounds.Width, precision: 1);
        }, openingHasMedia: true, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        });

    [Theory]
    [InlineData(ThreadPreviewPlacement.Right)]
    [InlineData(ThreadPreviewPlacement.Bottom)]
    public Task LocalMediaStageDecodesWhileBothPostsPreviewSlotsAreOccupied(ThreadPreviewPlacement placement) =>
        RunAsync(async (window, downloads, _) =>
        {
            window.PlatformImpl!.Resize(new Size(1920, 1040), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => media.ItemCount == 6, "local Media tiles");
            TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ThumbnailDecodeGate gate = window.InspectorSplitPreviewGate;
            Task<bool>[] held = Enumerable.Range(0, ThumbnailDecodeGate.InspectorPostMediaSlots)
                .Select(slot => gate.RunAsync(ThumbnailDecodePriority.Image, () => release.Task, CancellationToken.None)).ToArray();
            try
            {
                Assert.Equal(0, gate.Free);
                const int budget = 750;
                var elapsed = Stopwatch.StartNew();
                media.SelectAndReveal(1);
                await UntilAsync(downloads, () => window.InspectorMediaStage is { Shown: not null, IsShowingStalePicture: false },
                    "the selected local image while the Posts preview queue remains full", milliseconds: budget);
                _output.WriteLine($"{placement}: current Media picture {elapsed.Elapsed.TotalMilliseconds:F1} ms");
                Assert.True(elapsed.ElapsedMilliseconds < budget, $"Clicked local file after {elapsed.ElapsedMilliseconds} ms (limit {budget} ms)");
            }
            finally
            {
                release.TrySetResult(true);
                await Task.WhenAll(held);
            }
        }, configure: config => config.ThreadPreviewPlacement = placement);

    private static MediaStageBar StageBarOf(Control stageHost)
    {
        MediaStageBar bar = Assert.Single(stageHost.GetVisualDescendants().OfType<MediaStageBar>());
        Assert.Equal("InspectorStageBar", bar.Name);
        return bar;
    }

    private static ToggleButton StageFavorite(MediaStageBar bar) => Assert.IsAssignableFrom<ToggleButton>(bar.Favorite);

    /// <summary>A slot control the bar shows (a slot that does not fit steps back: transparent and not hit-testable).</summary>
    private static bool OnBar(MediaStageBar bar, Control? control) => control != null && bar.VisibleControls().Contains(control)
        && control.IsHitTestVisible && control.Opacity > 0 && control.Bounds.Width > 0;

    private static void AssertStageBarLayout(MediaStageBar bar) =>
        MediaStageContractTests.AssertBarContract(bar, bar.Name ?? "Downloads stage");

    private static void AssertStageDecisions(MediaStageBar bar)
    {
        IReadOnlyList<Control> controls = bar.VisibleControls();
        Assert.Same(bar.Favorite, controls[3]);
        Assert.Equal(5, controls.Skip(4).Take(5).OfType<ToggleButton>().Count());
        Assert.All(controls.Skip(4).Take(5), star => Assert.StartsWith(bar.Name + "Rating", star.Name));
        Assert.Contains(bar.More, controls);
    }

    private static Task ClickStageControlAsync(MainWindow window, DownloadWindowFixture downloads, Control control,
        int milliseconds = 5000) =>
        ClickRenderedStageAsync(window, downloads, () => control, 0.5,
            hit => ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit),
            $"the pointer to reach {control.Name ?? control.GetType().Name} on the stage bar", milliseconds);

    private static Task ClickStagePictureAsync(MainWindow window, DownloadWindowFixture downloads,
        ReaderMediaSidebar stage, ReaderInlineVideoSlot slot, Func<Control> picture, double fraction) =>
        ClickRenderedStageAsync(window, downloads, picture, fraction,
            hit => !hit.GetSelfAndVisualAncestors().Contains(slot.Activator)
                && hit.GetSelfAndVisualAncestors().Any(control => control == stage.Frame || control == picture()),
            "the rendered stage picture outside the play button");

    private static async Task ClickRenderedStageAsync(MainWindow window, DownloadWindowFixture downloads,
        Func<Control> resolve, double fraction, Func<Visual, bool> accepts, string description, int milliseconds = 5000)
    {
        Point center = default;
        Control? hovered = null;
        await UntilAsync(downloads, () =>
        {
            ContextGestures.CommitRender(window);
            Control control = resolve();
            if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled
                || control.Bounds.Width <= 0 || control.Bounds.Height <= 0
                || control.TranslatePoint(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2), window) is not { } target
                || !PopupContentAssertions.VisibleBounds(control, window).Contains(target)
                || window.InputHitTest(target) is not Visual hit || !accepts(hit)) return false;
            if (ReferenceEquals(control, hovered) && center == target) return true;
            hovered = control;
            center = target;
            window.MouseMove(target);
            return false;
        }, description, milliseconds);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }

    private static async Task<ContextMenu> OpenPlayingStageMenuAsync(MainWindow window, DownloadWindowFixture downloads,
        ReaderMediaSidebar stage, MediaStageBar bar, int width, int height)
    {
        window.MouseMove(MediaPointer(window, stage.Frame));
        Button more = Assert.IsType<Button>(bar.More);
        Assert.False(more.ContextMenu?.IsOpen == true);
        Point? hovered = null;
        await UntilAsync(downloads, () =>
        {
            ContextGestures.CommitRender(window);
            // The controls can fade out during layout after closing a localized
            // menu. A stationary pointer cannot make them hit-testable again.
            if (!bar.IsHitTestVisible || bar.Opacity == 0)
            {
                hovered = null;
                Rect picture = PopupContentAssertions.VisibleBounds(stage.Frame, window);
                if (picture.Width > 0 && picture.Height > 0
                    && FindMediaPointer(window, stage.Frame, picture) is { } point)
                    window.MouseMove(point);
                return false;
            }
            if (!more.IsEffectivelyVisible || !more.IsEffectivelyEnabled
                || more.Bounds.Width <= 0 || more.Bounds.Height <= 0
                || more.TranslatePoint(new Rect(more.Bounds.Size).Center, window) is not { } center
                || !PopupContentAssertions.VisibleBounds(more, window).Contains(center)
                || window.InputHitTest(center) is not Visual hit
                || !hit.GetSelfAndVisualAncestors().Contains(more)) return false;
            if (hovered != center || !more.IsPointerOver)
            {
                hovered = center;
                window.MouseMove(center);
                return false;
            }
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            return true;
        }, $"the pointer to reach InspectorStageMore at {width}x{height}", BooruTestSupport.SlowCiWaitMs);
        ContextMenu opened = Assert.IsType<ContextMenu>(more.ContextMenu);
        Assert.True(opened.IsOpen);
        return opened;
    }

    private static MenuItem StageMenuItem(ContextMenu menu, string id) =>
        Assert.Single(MediaMenuBuilder.MenuItems(menu), item => Equals(item.Tag, id));

    private static IEnumerable<MenuProbe.Entry> MenuCommands(MenuProbe.Entry entry) =>
        entry.Children.Count == 0 ? [entry] : entry.Children.SelectMany(MenuCommands);

    private static void AssertInspectorMenuCommands(IEnumerable<MenuProbe.Entry> commands)
    {
        var model = MediaMenuComposition.Compose(new(MediaMenuSurface.Inspector, null));
        IReadOnlyList<Control> layout = MediaMenuLayout.Arrange(model.Items.Select(item => new MenuItem { Tag = item.Id }),
            MediaMenuSurface.Inspector, MediaMenuVariant.Standard);
        ContextMenu expected = new() { ItemsSource = layout };
        Assert.Equal(MenuProbe.Entries(expected).SelectMany(MenuCommands).Select(entry => entry.Id),
            commands.Select(entry => entry.Id));
    }

    private static void ConfigureStageBar(Config config) => config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public Task StageBar_ShowsActionsByWidth(string language) => RunAsync(async (window, downloads, _) =>
    {
        using DockLayoutCycleProbe cycles = new();
        string previousLanguage = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            window.PlatformImpl!.Resize(new Size(1700, 920), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => media.ItemCount == 6, "the stage bar media fixtures");
            media.SelectAndReveal(1);
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            await UntilAsync(downloads, () => stageHost.Bounds.Width >= 920 && window.InspectorMediaStage?.Shown != null, "the wide stage");
            MediaStageBar bar = StageBarOf(stageHost);
            MediaStageLayout layout = Assert.IsType<MediaStageLayout>(bar.Parent);
            Grid stageSurface = Assert.IsType<Grid>(layout.Parent);
            Assert.True(layout.IsOverlay);
            var stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
            Button gallery = Assert.IsType<Button>(bar.Gallery);
            Button more = Assert.IsType<Button>(bar.More);
            // r87: the bar has no Reader/Queue buttons and no action toolbar any more; both live in "…" (and the picture's menu).
            Assert.DoesNotContain(stageHost.GetVisualDescendants().OfType<Control>(),
                control => control.Name is "InspectorStageRead" or "InspectorStageQueue" or "InspectorStageActions");
            bar.SetPosition(9, 184, Texts.T("reader.sidebar.position", 9, 184));

            foreach (int width in new[] { 920, 500, 320, 240, 500, 920 })
            {
                stageHost.MaxWidth = width;
                await UntilAsync(downloads, () => Math.Abs(stageHost.Bounds.Width - width) <= 1, $"the {width} DIP stage slot to arrange");
                ContextGestures.Settle(window);
                cycles.AssertNoCycles($"Downloads stage at {width} DIP ({language})");
                // The compact controls span the overlay stage without reserving a separate column.
                Rect picture = StageBoundsIn(stage, stageSurface);
                Rect actions = StageBoundsIn(bar, stageSurface);
                Assert.InRange(Math.Abs(picture.Left - actions.Left), 0, 1);
                Assert.InRange(Math.Abs(picture.Right - actions.Right), 0, 1);
                Assert.InRange(Math.Abs(stageSurface.Bounds.Width - actions.Right), 0, 1);
                Assert.Equal(picture.Bottom, actions.Bottom, 0.5);
                Assert.DoesNotContain(stageSurface.GetVisualDescendants().OfType<ScrollViewer>(),
                    scroll => scroll.Name == "InspectorStagePost" && scroll.IsEffectivelyVisible);
                Assert.Equal("9 / 184", bar.Position.Text);
                if (width > 240) AssertStageDecisions(bar);
                else Assert.True(bar.IsOverflowed(MediaStageSlot.Rating));
                Assert.Equal(width >= 500, OnBar(bar, gallery));
                Assert.True(OnBar(bar, more));
                Assert.Equal(width >= 320, OnBar(bar, bar.RateAndTag));
                Assert.Equal(width < 500, bar.IsOverflowed(MediaStageSlot.Enlarge));
                Assert.Equal(width < 320, bar.IsOverflowed(MediaStageSlot.Rate));
                Assert.False(gallery.Content is IconLabel { Label.IsEffectivelyVisible: true });
                Assert.True(stage.HeaderRow.IsEffectivelyVisible);
                Assert.True(bar.IsVisualAncestorOf(StageFavorite(bar)));
                AssertStageBarLayout(bar);
            }

            stageHost.MaxWidth = 240;
            bar.SetPosition(1234, 1234, Texts.T("reader.sidebar.position", 1234, 1234));
            ContextGestures.Settle(window);
            Assert.InRange(bar.Bounds.Width, 239, 241);
            // The position keeps its full text for accessibility at narrow widths.
            Assert.Equal(Texts.Number(1234) + " / " + Texts.Number(1234), bar.Position.Text);
            AssertStageBarLayout(bar);
            Assert.True(more.Focus());
            Press(window, Key.Enter);
            ContextMenu overflow = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.True(overflow.IsOpen);
            // "…" is the complete stage menu: Reader and Queue, and also the actions the bar itself shows.
            Assert.True(StageMenuItem(overflow, "media.queue.add").IsEnabled);
            Assert.True(StageMenuItem(overflow, "gallery.show-in-thread").IsEnabled);
            Assert.Contains(overflow.Items.OfType<MenuItem>(), item => Equals(item.Tag, "favorites.toggle"));
            overflow.Close();
        }
        finally { Texts.SetLanguage(previousLanguage); }
    }, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
        config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        config.InspectorStageBottomPercent = Config.InspectorStagePercentMaximum;
        config.StatsHeaderGraph = "Off";
    });

    [Fact]
    public Task StageBar_FavoriteTogglesAndFollowsExternalChange() => RunAsync(async (window, downloads, _) =>
    {
        var (media, bar) = await OpenStageBarAsync(downloads);
        ToggleButton favorite = StageFavorite(bar);
        GalleryEntry entry = Assert.IsType<GalleryEntry>(media.PreviewSelection);
        ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
        await UntilAsync(downloads, () => stage.Shown != null && stage.IsLocalPictureExposed && !stage.IsShowingStalePicture
            && media.PreviewSelection?.EntryKey == entry.EntryKey && favorite.IsEffectivelyEnabled,
            "the verified selected image before clicking its favorite star");
        Assert.True(OnBar(bar, favorite));
        Assert.True(favorite.IsEffectivelyEnabled);
        Assert.False(favorite.IsChecked);
        await ContextGestures.ClickStageButtonAsync(window, favorite);
        try
        {
            await UntilAsync(downloads, () => window.SessionHost.IsFavorite(entry) && favorite.IsChecked == true,
                "the saved favorite and its stage star");
        }
        catch (TimeoutException error)
        {
            throw new TimeoutException($"Stage favorite after one click: saved={window.SessionHost.IsFavorite(entry)}, "
                + $"star={favorite.IsChecked}, enabled={favorite.IsEffectivelyEnabled}, applying={window.SessionRowsApplying}, "
                + $"same selection={media.PreviewSelection?.EntryKey == entry.EntryKey}, exposed={stage.IsLocalPictureExposed}, "
                + $"stale={stage.IsShowingStalePicture}.", error);
        }
        ListBoxItem tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(media.PreviewIndex));
        Assert.Contains(tile.GetVisualDescendants().OfType<MediaBadgeView>(),
            badge => badge.Name == "InspectorMediaTileFavorite" && badge.IsEffectivelyVisible);

        Assert.Null(stage.ContextMenu);
        Assert.True(stage.Focus());
        Press(window, Key.Enter);
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == entry.EntryKey
            && viewer.GetVisualDescendants().OfType<ToggleButton>().Any(button => button.Name == "GalleryFavoriteIndicator"
                && GalleryViewer.FavoriteBadgeState(button).Saved), "the gallery favorite for the staged medium");
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => !gallery.IsVisible && gallery.Content == null && favorite.IsEffectivelyVisible,
            "the stage after closing the gallery");
        await window.SessionHost.SetFavoriteAsync(entry, false);
        await UntilAsync(downloads, () => favorite.IsChecked == false, "the stage star after an external favorite write");
        Assert.DoesNotContain(tile.GetVisualDescendants().OfType<MediaBadgeView>(),
            badge => badge.Name == "InspectorMediaTileFavorite" && badge.IsEffectivelyVisible);
        Assert.True(stage.Focus());
        WindowState before = window.WindowState;
        Assert.NotEqual(WindowState.FullScreen, before);
        Press(window, Key.F);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.False(window.SessionHost.IsFavorite(entry));
        Assert.True(stage.Focus());
        Press(window, Key.F);
        Assert.Equal(before, window.WindowState);
        Assert.False(window.SessionHost.IsFavorite(entry));
        ContextGestures.CommitRender(window);
        await UntilAsync(downloads, () => stage.IsLocalPictureExposed && !stage.IsShowingStalePicture
            && favorite.IsEffectivelyEnabled && media.PreviewSelection?.EntryKey == entry.EntryKey,
            "the selected stage picture and its favorite action after leaving fullscreen");
        Assert.True(stage.Focus());
        Assert.True(stage.IsKeyboardFocusWithin);
        Press(window, Key.M);
        await UntilAsync(downloads, () => window.SessionHost.IsFavorite(entry) && favorite.IsChecked == true,
            "the stage favorite set by M");
        Press(window, Key.U);
        await UntilAsync(downloads, () => !window.SessionHost.IsFavorite(entry) && favorite.IsChecked == false,
            "the stage favorite removed by U");
    }, configure: ConfigureStageBar);

    [Fact]
    public Task StageFavoriteReflectsTheSavedSelectionAfterRowsAreReconciled() => RunAsync(async (window, downloads, _) =>
    {
        var (media, bar) = await OpenStageBarAsync(downloads);
        ToggleButton star = StageFavorite(bar);
        GalleryEntry entry = Assert.IsType<GalleryEntry>(media.PreviewSelection);
        await UntilAsync(downloads, () => !window.SessionRowsApplying && star.IsEffectivelyEnabled
            && window.InspectorMediaStage is { IsLocalPictureExposed: true, IsShowingStalePicture: false },
            "the ready stage before reconciling its rows");
        await window.SessionHost.SetFavoriteAsync(entry, true);
        await UntilAsync(downloads, () => !window.SessionRowsApplying && star.IsChecked == true && star.IsEffectivelyEnabled,
            "the selected favorite before the next row update");

        // A notification can refresh the star between two slices of a real row update.
        typeof(MainWindow).GetMethod("BeginSessionRows", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(window, [window.SessionHost.Projection]);
        Assert.True(window.SessionRowsApplying);
        downloads.CallWindow("RefreshInspectorMediaFavorites");
        Assert.False(star.IsEffectivelyEnabled);
        downloads.CallWindow("ContinueSessionRows");
        await UntilAsync(downloads, () => !window.SessionRowsApplying, "the reconciled Downloads rows");
        Assert.Equal(entry.EntryKey, media.PreviewSelection?.EntryKey);
        Assert.True(window.SessionHost.IsFavorite(entry));
        Assert.True(star.IsEffectivelyEnabled);
        Assert.True(star.IsChecked);
    }, configure: ConfigureStageBar);

    [Fact]
    public Task StageBar_UnreadableFavoriteShowsReason() => RunAsync(async (window, downloads, _) =>
    {
        var (_, bar) = await OpenStageBarAsync(downloads);
        ToggleButton favorite = StageFavorite(bar);
        Assert.True(window.SessionHost.FavoritesUnreadable);
        Assert.False(favorite.IsEnabled);
        Assert.False(favorite.IsChecked);
        Assert.Equal(Texts.T("archive.favoritesUnreadable"), ToolTip.GetTip(favorite));
        Assert.True(ToolTip.GetShowOnDisabled(favorite));
    }, configure: ConfigureStageBar, unreadableFavorites: true);

    [Fact]
    public Task StageBar_ReaderAndQueueLiveInTheMoreMenu() => RunAsync(async (window, downloads, _) =>
    {
        var (media, bar) = await OpenStageBarAsync(downloads);
        GalleryEntry entry = Assert.IsType<GalleryEntry>(media.PreviewSelection);
        Assert.NotNull(entry.Post);
        AssertStageDecisions(bar);
        Assert.Null(bar[MediaStageSlot.Post]);
        Assert.Null(bar.Occurrences);
        Assert.DoesNotContain(bar.GetVisualDescendants().OfType<Control>(),
            control => control.Name is "InspectorStageRead" or "InspectorStageQueue");
        Button more = Assert.IsType<Button>(bar.More);
        await ClickStageControlAsync(window, downloads, more);
        ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
        Assert.True(menu.IsOpen);
        MenuItem show = StageMenuItem(menu, "gallery.show-in-thread");
        Assert.Equal(CommandCatalog.Label("gallery.show-in-thread"), show.Header);
        Assert.True(show.IsEnabled);
        Assert.True(StageMenuItem(menu, "media.queue.add").IsEnabled);
        menu.Close();
        // The former sub-check "an entry without post hides Reader / a blocked queue shows its reason on the button" had a bar
        // seam (Present(entry)) that no longer exists; the menu's post and queue availability is covered by the media menu composition.
    }, configure: ConfigureStageBar);

    [Fact]
    public Task StageBar_MoreMenuIsTheCompleteStageMenu() => RunAsync(async (window, downloads, _) =>
    {
        var (_, bar) = await OpenStageBarAsync(downloads);
        var stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
        Assert.True(stage.Focus());
        Press(window, Key.Apps);
        ContextMenu context = Assert.IsType<ContextMenu>(stage.ContextMenu);
        object?[] complete = MediaMenuBuilder.MenuItems(context).Select(item => item.Tag).ToArray();
        context.Close();
        downloads.Layout();

        Button more = Assert.IsType<Button>(bar.More);
        await ClickStageControlAsync(window, downloads, more);
        ContextMenu overflow = Assert.IsType<ContextMenu>(more.ContextMenu);
        Assert.True(overflow.IsOpen);
        Assert.Null(stage.ContextMenu);
        // r87: "…" opens the same menu as the right click on the picture, complete and in the same order (★ ♡ ⤢ included).
        Assert.Equal(complete, MediaMenuBuilder.MenuItems(overflow).Select(item => item.Tag));
        Assert.Contains((object)"favorites.toggle", complete);
        Assert.Contains((object)"gallery.open", complete);
        Assert.Contains((object)"gallery.show-in-thread", complete);
        Assert.Contains((object)"media.queue.add", complete);
        Assert.True(StageMenuItem(overflow, "media.show-in-folder").IsEnabled);
        Assert.True(StageMenuItem(overflow, "media.copy-file-name").IsEnabled);
        Assert.True(StageMenuItem(overflow, "media.open-external").IsEnabled);
    }, configure: ConfigureStageBar);

    [Fact]
    public Task StageBar_ActionsTargetCurrentEntryAfterStepping() => RunAsync(async (window, downloads, _) =>
    {
        var (media, bar) = await OpenStageBarAsync(downloads);
        Button more = Assert.IsType<Button>(bar.More);
        await ClickStageControlAsync(window, downloads, more);
        ContextMenu overflow = Assert.IsType<ContextMenu>(more.ContextMenu);
        MenuItem oldLink = StageMenuItem(overflow, "booru.media.copyPost");
        Assert.True(oldLink.Command!.CanExecute(null));
        int next = media.PreviewIndex + 1;
        media.SelectAndReveal(next);
        downloads.Layout();
        Assert.False(overflow.IsOpen);
        Assert.False(oldLink.Command.CanExecute(null));
        GalleryEntry current = Assert.IsType<GalleryEntry>(media.Items[next]);
        await ClickStageControlAsync(window, downloads, more);
        MenuItem open = StageMenuItem(Assert.IsType<ContextMenu>(more.ContextMenu), "gallery.open");
        Assert.True(open.Command!.CanExecute(null));
        Assert.IsType<ContextMenu>(more.ContextMenu).Close();
        // ⤢ never steps back; it opens the gallery at the medium selected after stepping.
        Button enlarge = Assert.IsType<Button>(bar.Gallery);
        Assert.True(OnBar(bar, enlarge));
        await ClickStageControlAsync(window, downloads, enlarge);
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == current.EntryKey,
            "the gallery at the medium selected after stepping");
    }, configure: ConfigureStageBar);

    [Fact]
    public Task StageBar_TabOrderAndKeys() => RunAsync(async (window, downloads, _) =>
    {
        var (media, bar) = await OpenStageBarAsync(downloads);
        Button more = Assert.IsType<Button>(bar.More);
        ToggleButton favorite = StageFavorite(bar);
        Assert.True(bar.Previous.Focus(NavigationMethod.Tab));
        Control[] tabStops = bar.VisibleControls().Skip(1)
            .Where(control => control.IsEffectivelyEnabled && control.Focusable && control.IsTabStop).ToArray();
        Assert.Same(bar.Position, tabStops[0]);
        Assert.Equal(5, tabStops.Count(control => control.Name?.StartsWith("InspectorStageBarRating", StringComparison.Ordinal) == true));
        foreach (Control target in tabStops)
        {
            Press(window, Key.Tab);
            IInputElement? focused = window.FocusManager?.GetFocusedElement();
            Assert.True(ReferenceEquals(target, focused),
                $"Expected focus on {target.Name}, got {(focused as Control)?.Name ?? focused?.GetType().Name}.");
        }

        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        Assert.True(more.Focus(NavigationMethod.Tab));
        Press(window, Key.Space);
        Assert.True(Assert.IsType<ContextMenu>(more.ContextMenu).IsOpen);
        Assert.False(gallery.IsVisible);
        Press(window, Key.Escape);
        Assert.True(favorite.Focus(NavigationMethod.Tab));
        Press(window, Key.Enter);
        await UntilAsync(downloads, () => favorite.IsChecked == true, "the favorite set by Enter on the stage button");
        Assert.False(gallery.IsVisible);
        Assert.True(Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage).Focus());
        int index = media.PreviewIndex;
        Press(window, Key.Right);
        Assert.Equal(index + 1, media.PreviewIndex);
    }, configure: ConfigureStageBar);

    // The shortcut of "Show details" from the thread list: the panel opens and the focus lands in the post list once it has posts.
    private static async Task OpenByKeyboardAsync(MainWindow window, DownloadWindowFixture downloads, InspectorRecentPostList recent, Border panel)
    {
        KeyGesture details = CommandBindings.Gesture("thread.details")!;
        if (panel.IsVisible) Press(window, details.Key, details.KeyModifiers);
        Assert.False(panel.IsVisible);
        Assert.True(downloads.Threads.Focus());
        Press(window, details.Key, details.KeyModifiers);
        Assert.True(panel.IsVisible);
        await UntilAsync(downloads, () => recent.ItemCount == 6, "the recent posts");
        await UntilAsync(downloads, () => recent.IsKeyboardFocusWithin, "the keyboard focus in the post list");
        Assert.False(downloads.Threads.IsKeyboardFocusWithin);
        Assert.Equal("43", recent.OpenPostId);
        Assert.True(Details(Row(recent, "43")).IsVisible);
        Assert.True(panel.IsVisible);
    }

    [Fact]
    public Task GalleryEntryFocusFollowsTheDownloadsThreadToolbarMedium() => RunAsync(async (window, downloads, recent) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the Downloads thread stage");
        Assert.True(recent.TryRevealPost("102", null));
        ReaderMediaSidebar stage = window.InspectorSplitMedia;
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Post?.PostId == "102"
            && stage is { Shown: not null, IsLocalPictureExposed: true, IsShowingStalePicture: false }
            && stage.DescribedMediumKey != null && stage.Load.ShownKey == stage.DescribedMediumKey,
            "the displayed image of post 102");
        GalleryEntry expected = window.InspectorSplitCurrent!;
        Button open = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "InspectorSplitGallery");
        Assert.True(open.IsEffectivelyVisible && open.IsEnabled);
        await ContextGestures.ClickStageButtonAsync(window, open);

        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == expected.EntryKey,
            "the gallery at the Downloads stage image");
        GalleryFilmstrip strip = Assert.IsType<GalleryViewer>(gallery.Content).Filmstrip;
        int start = strip.CurrentIndex;
        Control tile = Assert.IsAssignableFrom<Control>(strip.TileControl(start));
        Assert.Same(tile, window.FocusManager!.GetFocusedElement());
        Press(window, Key.Right);
        await UntilAsync(downloads, () => strip.CurrentIndex == start + 1, "the next gallery image after Right");
    }, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
        config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        config.InspectorSplitMode = InspectorSplitMode.On;
    });

    [Fact]
    public void MediaGridEnterOpensTheExactAttachmentInTheGallery() => RunAsync(async (window, downloads, recent) =>
    {
        window.PlatformImpl!.Resize(new Size(1000, 730), WindowResizeReason.User);
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        await UntilAsync(downloads, () => downloads.Find<Grid>("WorkspaceBody").IsVisualAncestorOf(media) && media.IsEffectivelyVisible && media.ItemCount == 6,
            "the six media tiles in the bottom details panel");
        int index = media.Items.OfType<GalleryEntry>().ToList().FindIndex(entry => entry.Post?.PostId == "104" && entry.Attachment?.Position == 2);
        Assert.True(index >= 0);
        GalleryEntry expected = Assert.IsType<GalleryEntry>(media.Items[index]);
        Assert.True(media.SelectAndReveal(index));
        downloads.Layout();
        Assert.True(media.FocusCursorContainer(NavigationMethod.Tab));
        await UntilAsync(downloads, () => media.ContainerFromIndex(index) is { IsFocused: true }
            && media.PreviewSelection?.EntryKey == expected.EntryKey, "focus on the arranged second attachment");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == expected.EntryKey,
            "the gallery at the post’s second attachment");
        Assert.True(gallery.IsVisible);
    });

    [Fact]
    public Task MediaTabStartsUnselectedInFullGridAndCountsEveryTile() => RunAsync(async (window, downloads, _) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
        PanelResizeGrip grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
        TextBlock notice = downloads.Find<TextBlock>("InspectorMediaNotice");
        TabItem tab = downloads.Find<TabItem>("InspectorMediaTab");
        long firstWatch = Assert.Single(window.SelectedThreadsForTests()).WatchId;
        await UntilAsync(downloads, () => media.ItemCount == 7 && media.GetVisualDescendants().OfType<MediaTilePanel>().Any(),
            "all seven saved attachments in the full grid without initial selection");
        Assert.Equal(-1, media.SelectedIndex);
        Assert.Null(media.SelectedItem);
        Assert.Null(window.InspectorMediaStage);
        Assert.False(stageHost.IsEffectivelyVisible);
        Assert.False(grip.IsEffectivelyVisible);
        Assert.Equal(0, Grid.GetRow(media));
        Assert.Equal(0, Grid.GetColumn(media));
        Assert.Equal(Texts.T("detail.mediaCount", "7"), AutomationProperties.GetName(tab));
        Assert.False(notice.IsEffectivelyVisible);

        media.SelectAndReveal(0);
        await UntilAsync(downloads, () => window.InspectorMediaStage?.IsEffectivelyVisible == true && stageHost.IsEffectivelyVisible
            && grip.IsEffectivelyVisible && media.GetVisualDescendants().OfType<MediaTilePanel>().Any(),
            "the stage appearing above the multi-row grid on selection");
        Assert.DoesNotContain(media.GetVisualDescendants().OfType<VirtualizingStackPanel>(), _ => true);
        Assert.Equal(7, media.ItemCount);
        Assert.Equal(Texts.T("detail.mediaCount", "7"), AutomationProperties.GetName(tab));

        downloads.Select(window.VisibleThreads.Single(row => row.Snapshot.Id.Thread == "44").WatchId);
        await UntilAsync(downloads, () => notice.IsEffectivelyVisible && notice.Text == "No saved media to preview.",
            "the empty media notice on the second thread");
        Assert.False(stageHost.IsEffectivelyVisible);
        Assert.Equal(0, media.ItemCount);
        Assert.Equal(Texts.T("detail.mediaCount", "0"), AutomationProperties.GetName(tab));

        downloads.Select(firstWatch);
        await UntilAsync(downloads, () => media.ItemCount == 7 && media.IsEffectivelyVisible,
            "returning to the first thread without auto-selecting a tile");
        Assert.Equal(-1, media.SelectedIndex);
        Assert.False(stageHost.IsEffectivelyVisible);
        Assert.False(grip.IsEffectivelyVisible);
    }, extraMedia: true, twoThreads: true, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        config.InspectorTileCount = 6;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ProblemsRefreshAndSelectionShowStageAlongsideMultiRowGridInBothDockPlacements(bool bottom) =>
        RunAsync(async (window, downloads, _) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            PanelResizeGrip grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
            TabItem problems = downloads.Find<TabItem>("InspectorProblemsTab");
            Grid slot = downloads.Find<Grid>("InspectorPreviewSlot");
            await UntilAsync(downloads, () => MainWindow.InspectorStageFits(bottom, slot.Bounds.Width, slot.Bounds.Height)
                && media.ItemCount == 7 && media.GetVisualDescendants().OfType<MediaTilePanel>().Any(),
                "the seven images in the full grid before selection");
            Assert.Null(window.InspectorMediaStage);
            Assert.Equal(-1, media.SelectedIndex);
            Assert.Null(media.SelectedItem);
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.False(grip.IsEffectivelyVisible);

            ThreadRow row = Assert.Single(window.SelectedThreadsForTests());
            media.SelectedIndex = 0;
            downloads.ShowThreads(window.SessionHost.Projection.View.Threads.Select(entry => entry.WatchId == row.WatchId
                ? entry with { Snapshot = entry.Snapshot with { LastCheckFailure = new(FailureKind.Network, "Fixture failure") } }
                : entry).ToArray(), row.WatchId);
            downloads.CallWindow("RefreshWorkspaceInspector");

            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
            Assert.True(problems.IsEffectivelyVisible);
            Assert.Equal(0, media.SelectedIndex);
            Assert.Same(media.Items[0], media.SelectedItem);
            Assert.True(stage.Open.IsEnabled);
            Assert.True(grip.IsEffectivelyVisible);
            Assert.Equal(bottom ? Orientation.Vertical : Orientation.Horizontal, grip.Orientation);
            Assert.Equal(bottom ? 0 : 2, Grid.GetRow(media));
            Assert.Equal(0, Grid.GetColumn(media));
            Assert.True(double.IsNaN(media.Height));
            Assert.Equal(VerticalAlignment.Stretch, media.VerticalAlignment);
            MediaTilePanel panel = Assert.Single(media.GetVisualDescendants().OfType<MediaTilePanel>());
            Assert.DoesNotContain(media.GetVisualDescendants().OfType<VirtualizingStackPanel>(), _ => true);
            Assert.InRange(panel.Columns, 2, 5);
            await UntilAsync(downloads, () => stage.IsEffectivelyVisible && stage.Shown != null
                && media.ContainerFromIndex(0) is ListBoxItem, "the decoded stage picture and first grid tile");

            Rect firstTileBounds = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(0)).Bounds;
            Assert.InRange(firstTileBounds.Top, 0, 8);
            int nextRow = panel.Columns;
            media.ScrollIntoView(nextRow);
            await UntilAsync(downloads, () => media.ContainerFromIndex(nextRow) is ListBoxItem,
                "the second grid row after bringing it into view");
            Rect secondRowBounds = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(nextRow)).Bounds;
            Assert.True(secondRowBounds.Top >= firstTileBounds.Bottom - 2,
                $"Expected multi-row grid starting at top; first={firstTileBounds}, nextRow={secondRowBounds}");

            GridRowNavigationAssertions.CrossFirstRow(media, window);

            media.SelectedIndex = 1;
            await UntilAsync(downloads, () => stage.Shown != null && stage.DescribedMediumKey != null, "the second decoded picture");
            string? selectedKey = stage.DescribedMediumKey;
            Assert.NotNull(selectedKey);
            downloads.SelectInspectorTab("InspectorProblemsTab");
            Assert.False(stage.IsEffectivelyVisible);
            Assert.Null(stage.Shown);
            downloads.SelectInspectorTab("InspectorMediaTab");
            await UntilAsync(downloads, () => stage.IsEffectivelyVisible && stage.Shown != null, "the picture after returning from Problems");
            Assert.Equal(selectedKey, stage.DescribedMediumKey);
            Assert.Equal(1, media.SelectedIndex);

            downloads.Select(window.VisibleThreads.Single(thread => thread.Snapshot.Id.Thread == "44").WatchId);
            TextBlock notice = downloads.Find<TextBlock>("InspectorMediaNotice");
            await UntilAsync(downloads, () => notice.IsEffectivelyVisible && notice.Text == Texts.T("detail.previewEmpty"),
                "the empty state on a thread without saved media");
            Assert.False(stage.IsEffectivelyVisible);
            Assert.False(grip.IsEffectivelyVisible);
            Assert.Null(stage.Shown);
            Assert.Equal(0, media.ItemCount);
        }, extraMedia: true, twoThreads: true, configure: config =>
        {
            config.ThreadPreviewPlacement = bottom ? ThreadPreviewPlacement.Bottom : ThreadPreviewPlacement.Right;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.DownloadsInspectorDockWidth = 480;
            config.InspectorTileMinimumEdge = 180;
            config.InspectorTileMaximumEdge = 250;
        });

    [Fact]
    public Task FirstStageMountAfterMovingDownloadsToleratesAnInspectorRefreshDuringAttach() =>
        RunAsync(async (window, downloads, _) =>
        {
            using DockLayoutCycleProbe cycles = new();
            window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            var media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            var stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            await UntilAsync(downloads, () => media.ItemCount > 1, "the populated Downloads media grid");
            Assert.Null(window.InspectorMediaStage);

            Assert.True(window.TryRunDownloadsDockPlacement(MediaPanelKeys.PlacementBottomCommandId));
            downloads.Layout();
            int firstMount = 0;
            stageHost.Children.CollectionChanged += (_, e) =>
            {
                if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add) return;
                firstMount++;
                Assert.NotNull(window.InspectorMediaStage);
                Grid surface = Assert.IsType<Grid>(Assert.Single(stageHost.Children));
                MediaStageLayout content = Assert.Single(surface.Children.OfType<MediaStageLayout>());
                Assert.Contains(window.InspectorMediaStage, content.GetLogicalDescendants());
                Assert.Contains(content.GetLogicalDescendants(), child => child is MediaStageBar);
            };

            // A late live capture would erase the injected failure while the
            // first picture is decoding. This fixture owns the projection from here.
            await DownloadWindowFixture.StopLiveProjectionAsync(window.SessionHost);
            ThreadRow row = Assert.Single(window.SelectedThreadsForTests());
            downloads.ShowThreads(window.SessionHost.Projection.View.Threads.Select(entry => entry.WatchId == row.WatchId
                ? entry with { Snapshot = entry.Snapshot with { LastCheckFailure = new(FailureKind.Network, "Fixture failure") } }
                : entry).ToArray(), row.WatchId);
            media.SelectedIndex = 0;
            downloads.CallWindow("RefreshWorkspaceInspector");
            await UntilAsync(downloads, () => window.InspectorMediaStage is { IsEffectivelyVisible: true, Shown: not null },
                "the first stage picture after the Downloads move and problems refresh");

            Assert.Equal(1, firstMount);
            Assert.Equal(2, Grid.GetRow(downloads.Find<Border>("WorkspaceInspector")));
            Assert.NotNull(Assert.Single(window.SelectedThreadsForTests()).Snapshot.LastCheckFailure);
            Assert.True(downloads.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
            Assert.Same(media.Items[0], media.PreviewSelection);
            cycles.AssertNoCycles("Downloads first stage mount after a move");
        }, configure: config => config.DownloadsDetailsDockSize = DetailsDockSize.Large);

    [Fact]
    public Task StageDividerPersistsIndependentlyForRightAndBottomAndPreservesScrollOnOpenAndClose() =>
        RunAsync(async (window, downloads, _) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Grid mediaContent = downloads.Find<Grid>("InspectorMediaContent");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            PanelResizeGrip grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
            string profile = window.SessionHost.ProfileDirectory;
            await UntilAsync(downloads, () => media.ItemCount == 27 && media.GetVisualDescendants().OfType<ScrollViewer>().Any(),
                "the scrollable grid on the right");

            ScrollViewer viewer = media.GetVisualDescendants().OfType<ScrollViewer>().Single();
            await UntilAsync(downloads, () => viewer.Extent.Height > viewer.Viewport.Height + 200, "scrollable vertical extent");
            viewer.Offset = new Vector(0, 220);
            downloads.Layout();
            double beforeOpenOffset = viewer.Offset.Y;
            Assert.True(beforeOpenOffset >= 180);

            int visibleScrolledIndex = Enumerable.Range(0, media.ItemCount)
                .First(i => media.ContainerFromIndex(i) is ListBoxItem item
                    && item.TranslatePoint(default, viewer) is { Y: >= -2 and <= 240 });
            media.SelectedIndex = visibleScrolledIndex;
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible
                && window.InspectorMediaStage?.Shown != null, "the stage opening while scrolled");
            downloads.Layout();
            Assert.True(viewer.Offset.Y > 0, $"Opening the stage reset the grid scroll offset from {beforeOpenOffset} to {viewer.Offset.Y}.");
            Assert.Equal(DockStageMetrics.StackedStageWeight(mediaContent.Bounds.Height, Config.InspectorStageStackedPercentDefault), mediaContent.RowDefinitions[0].Height.Value, 3);
            double rightHeight = stageHost.Bounds.Height;

            Assert.True(grip.Focus(NavigationMethod.Tab));
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home });
            await UntilAsync(downloads, () => stageHost.Bounds.Height < rightHeight, "Home to move the stage away from the tile grid's minimum height");
            double smallerRightHeight = stageHost.Bounds.Height;
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            int expectedRight = Config.InspectorStagePercentMinimum + 2 * StageKeyStep(mediaContent.Bounds.Height);
            Assert.Equal(DockStageMetrics.StackedStageWeight(mediaContent.Bounds.Height, expectedRight), mediaContent.RowDefinitions[0].Height.Value, 3);
            await UntilAsync(downloads, () => stageHost.Bounds.Height > smallerRightHeight, "the stage to grow again after Down");
            await UntilSavedAsync(downloads, profile, saved => saved.InspectorStageStackedPercent == expectedRight
                    && saved.InspectorStageBottomPercent == Config.InspectorStageBottomPercentDefault,
                "the saved right stage divider share without touching bottom");

            await window.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
                config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            });
            window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
            downloads.CallWindow("UpdateWorkspaceLayout");
            Border dock = downloads.Find<Border>("WorkspaceInspector");
            await UntilAsync(downloads, () => Grid.GetRow(dock) == 2 && stageHost.IsEffectivelyVisible
                && grip.IsEffectivelyVisible && grip.Orientation == Orientation.Vertical && Grid.GetColumn(media) == 0,
                "the bottom dock showing the grid at left and stage at right");
            Assert.Equal(Config.InspectorStageBottomPercentDefault, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            double bottomWidth = stageHost.Bounds.Width;

            Assert.True(grip.Focus(NavigationMethod.Tab));
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            int expectedBottom = Config.InspectorStageBottomPercentDefault - 2 * StageKeyStep(mediaContent.Bounds.Width);
            Assert.Equal(expectedBottom, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            await UntilAsync(downloads, () => stageHost.Bounds.Width < bottomWidth, "the reduced bottom stage width");
            await UntilSavedAsync(downloads, profile, saved => saved.InspectorStageStackedPercent == expectedRight
                    && saved.InspectorStageBottomPercent == expectedBottom && saved.InspectorStageBottomPercentManual,
                "independent right and bottom divider shares persisted in profile");

            grip.ResetRequested!();
            Assert.Equal(Config.InspectorStageBottomPercentDefault, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            await UntilSavedAsync(downloads, profile, saved => saved.InspectorStageStackedPercent == expectedRight
                    && saved.InspectorStageBottomPercent == Config.InspectorStageBottomPercentDefault && !saved.InspectorStageBottomPercentManual,
                "the saved bottom reset with the right share preserved");

            await window.SessionHost.SaveViewPreferencesAsync(config => config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right);
            window.PlatformImpl!.Resize(new Size(1440, 920), WindowResizeReason.User);
            downloads.CallWindow("UpdateWorkspaceLayout");
            await UntilAsync(downloads, () => Grid.GetRow(dock) == 0 && stageHost.IsEffectivelyVisible
                && grip.Orientation == Orientation.Horizontal,
                "restored right dock stage");
            Assert.Equal(DockStageMetrics.StackedStageWeight(mediaContent.Bounds.Height, expectedRight), mediaContent.RowDefinitions[0].Height.Value, 3);

            viewer = media.GetVisualDescendants().OfType<ScrollViewer>().Single();
            viewer.Offset = new Vector(0, 220);
            downloads.Layout();
            Assert.True(viewer.Offset.Y >= 180);
            window.CloseInspectorMediaStage();
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.Equal(-1, media.SelectedIndex);
            Assert.True(viewer.Offset.Y > 0, "Closing the stage reset the grid scroll position to the top.");
        }, extraMedia: true, additionalImages: 20, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.InspectorTileMinimumEdge = 170;
            config.InspectorTileMaximumEdge = 220;
        });

    [Fact]
    public Task MediaStageClickSpaceArrowsCloseEscapeAndGalleryActivationWorkTogether() =>
        RunAsync(async (window, downloads, _) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            Border inspector = downloads.Find<Border>("WorkspaceInspector");
            await UntilAsync(downloads, () => media.ItemCount == 6 && media.ContainerFromIndex(1) is ListBoxItem,
                "the initial unselected media grid");
            Assert.Equal(-1, media.SelectedIndex);
            Assert.False(stageHost.IsEffectivelyVisible);

            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
            using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            void Tap(ListBoxItem item, RoutedEvent<TappedEventArgs> gesture) => item.RaiseEvent(new TappedEventArgs(gesture,
                new PointerEventArgs(InputElement.PointerReleasedEvent, item, pointer, item, default, 0,
                    PointerPointProperties.None, KeyModifiers.None)));

            // Single-click selects and opens the stage; clicking the selected tile again closes the stage.
            Tap(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(1)), InputElement.TappedEvent);
            await UntilAsync(downloads, () => window.InspectorMediaStage?.IsEffectivelyVisible == true && stageHost.IsEffectivelyVisible,
                "the stage opening on first click");
            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
            Assert.Equal(1, media.SelectedIndex);
            Assert.False(gallery.IsVisible);

            Tap(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(1)), InputElement.TappedEvent);
            downloads.Layout();
            Assert.Equal(-1, media.SelectedIndex);
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.Equal(0, Grid.GetRow(media));

            // Space toggles selection (opens and closes stage); arrow keys select and open the stage.
            ListBoxItem firstTile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(0));
            Assert.True(firstTile.Focus());
            Assert.Equal(-1, media.SelectedIndex);
            Press(window, Key.Space);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && media.SelectedIndex == 0, "stage opened via Space");
            Press(window, Key.Space);
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.Equal(-1, media.SelectedIndex);

            Press(window, Key.Right);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && media.SelectedIndex >= 0, "stage opened via arrow key");

            // Stepping on the stage updates n / N and brings offscreen tiles into view.
            Assert.True(stage.Focus());
            int beforeStep = media.SelectedIndex;
            Press(window, Key.Right);
            Assert.Equal(beforeStep + 1, media.SelectedIndex);
            MediaStageBar stageBar = StageBarOf(stageHost);
            Assert.Equal("InspectorStageBarPosition", stageBar.Position.Name);
            Assert.Equal($"{media.SelectedIndex + 1} / 6", stageBar.Position.Text);

            Button nextButton = stageBar.Next;
            Assert.Equal("InspectorStageBarNext", nextButton.Name);
            while (media.SelectedIndex < 5)
                nextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(downloads, () => media.SelectedIndex == 5 && media.ContainerFromIndex(5) is ListBoxItem,
                "stepping to the last medium and revealing its tile");

            // The stage menu closes the stage and returns focus to the grid without re-selecting.
            Assert.Same(stageBar, StageBarOf(stageHost));
            Assert.Equal("6 / 6", stageBar.Position.Text);
            Assert.False(stageBar.Next.IsEnabled);
            Button stageMore = Assert.IsType<Button>(stageBar.More);
            await ClickStageControlAsync(window, downloads, stageMore);
            var menu = Assert.IsType<ContextMenu>(stageMore.ContextMenu);
            MenuItem closeStage = StageMenuItem(menu, "detail.stageClose");
            Assert.True(closeStage.Command!.CanExecute(null));
            closeStage.Command.Execute(null);
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.Equal(-1, media.SelectedIndex);
            Assert.True(media.IsKeyboardFocusWithin);

            // Esc closes the stage first while keeping Details open; a second Esc closes Details.
            media.ScrollIntoView(2);
            downloads.Layout();
            Tap(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(2)), InputElement.TappedEvent);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && media.SelectedIndex == 2, "stage reopened at third tile");
            Assert.True(stage.Focus());
            Press(window, Key.Escape);
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.Equal(-1, media.SelectedIndex);
            Assert.True(inspector.IsVisible);
            Assert.True(media.IsKeyboardFocusWithin);

            // Space on a still-image stage stays passive; Enter on stage, double-click on tile, and single-click on stage picture open the gallery.
            media.ScrollIntoView(2);
            downloads.Layout();
            Tap(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(2)), InputElement.TappedEvent);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && stage.Shown != null, "stage ready for gallery open");
            Assert.True(stage.Focus());
            GalleryEntry expected = Assert.IsType<GalleryEntry>(media.SelectedItem);
            Press(window, Key.Space);
            Assert.False(gallery.IsVisible);
            Assert.True(stageHost.IsEffectivelyVisible);
            Assert.Equal(2, media.SelectedIndex);
            Press(window, Key.Enter);
            await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == expected.EntryKey,
                "the gallery at the staged attachment");
            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && stage.IsEffectivelyVisible && media.SelectedIndex == 2,
                "the preserved stage selection after closing the gallery");

            var doubleClicked = Assert.IsType<GalleryEntry>(media.Items[1]);
            await UntilAsync(downloads, () => media.ContainerFromIndex(1) is ListBoxItem, "the second tile after gallery return");
            Tap(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(1)), InputElement.DoubleTappedEvent);
            await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == doubleClicked.EntryKey,
                "the gallery at the double-clicked tile");
            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && stage.IsEffectivelyVisible && stage.Shown != null,
                "the image at the double-clicked position after closing the gallery");

            Point picture = stage.Frame.TranslatePoint(new Rect(stage.Frame.Bounds.Size).Center, window)!.Value;
            window.MouseDown(picture, MouseButton.Left);
            window.MouseUp(picture, MouseButton.Left);
            await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == doubleClicked.EntryKey,
                "the gallery at the clicked stage picture");
        }, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        });

    [Fact]
    public Task KeyboardOnlyThreadSelectionWalksTwentyMediaTilesAcrossRowsOpensGalleryAndRestoresExactFocusedTile() =>
        RunAsync(async (window, downloads, _) =>
        {
            using DockLayoutCycleProbe cycles = new();
            Border panel = downloads.Find<Border>("WorkspaceInspector");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");

            int startIndex = window.VisibleThreads.ToList().FindIndex(row => row.Snapshot.Id.Thread == "44");
            int targetIndex = window.VisibleThreads.ToList().FindIndex(row => row.Snapshot.Id.Thread == "43");
            Assert.InRange(startIndex, 0, 1);
            Assert.InRange(targetIndex, 0, 1);
            Assert.NotEqual(startIndex, targetIndex);
            downloads.Threads.SelectedIndex = startIndex;
            downloads.Threads.CurrentColumn = downloads.Threads.Columns.First(column => column.IsVisible);
            downloads.Layout();
            Assert.True(downloads.Threads.Focus(NavigationMethod.Tab));
            Assert.Equal("44", Assert.Single(window.SelectedThreadsForTests()).Snapshot.Id.Thread);

            Press(window, targetIndex < startIndex ? Key.Up : Key.Down);
            Assert.Equal("43", Assert.Single(window.SelectedThreadsForTests()).Snapshot.Id.Thread);

            KeyGesture details = CommandBindings.Gesture("thread.details")!;
            if (panel.IsVisible) Press(window, details.Key, details.KeyModifiers);
            Assert.False(panel.IsVisible);
            Assert.True(downloads.Threads.Focus(NavigationMethod.Tab));
            Press(window, details.Key, details.KeyModifiers);
            Assert.True(panel.IsVisible);

            await UntilAsync(downloads, () => media.IsEffectivelyVisible && media.ItemCount == 20
                && media.ContainerFromIndex(0) is ListBoxItem, "twenty saved images in the unselected Media grid");

            var stops = new HashSet<IInputElement>();
            while (!media.IsKeyboardFocusWithin)
            {
                var stop = Assert.IsAssignableFrom<IInputElement>(window.FocusManager?.GetFocusedElement());
                Assert.True(stops.Add(stop), $"Tab circled back to {stop} before reaching the Media grid.");
                Press(window, Key.Tab);
            }
            Assert.Same(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(0)), window.FocusManager?.GetFocusedElement());

            Press(window, Key.Space);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && window.InspectorMediaStage != null && media.SelectedIndex == 0,
                "stage opened on the first tile via Space");
            MediaTilePanel tilePanel = Assert.IsType<MediaTilePanel>(media.ItemsPanelRoot);
            Assert.InRange(tilePanel.Columns, 2, 6);

            int crossedRowBreaks = 0;
            for (int step = 1; step < 20; step++)
            {
                int columnsBefore = tilePanel.Columns;
                Press(window, Key.Right);
                Assert.Equal(step, media.SelectedIndex);
                Assert.Same(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(step)), window.FocusManager?.GetFocusedElement());
                if (step % columnsBefore == 0)
                {
                    crossedRowBreaks++;
                    Press(window, Key.Left);
                    Assert.Equal(step - 1, media.SelectedIndex);
                    Assert.Same(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(step - 1)), window.FocusManager?.GetFocusedElement());
                    Press(window, Key.Right);
                    Assert.Equal(step, media.SelectedIndex);
                    Assert.Same(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(step)), window.FocusManager?.GetFocusedElement());
                }
            }
            Assert.True(crossedRowBreaks >= 3, $"Expected multiple row-edge crossings across 20 images, got {crossedRowBreaks}.");

            GalleryEntry twentieth = Assert.IsType<GalleryEntry>(media.Items[19]);
            var beforeGallery = media.CaptureScrollAnchor();
            Assert.NotNull(beforeGallery);
            Press(window, Key.Enter);
            await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer viewer
                && viewer.CurrentEntry?.EntryKey == twentieth.EntryKey, "the gallery opened at the 20th image");

            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && stageHost.IsEffectivelyVisible
                && media.ContainerFromIndex(19) is ListBoxItem { IsFocused: true },
                "closing the gallery back to the Downloads Media grid");
            Assert.Equal(19, media.SelectedIndex);
            Assert.Equal(twentieth.EntryKey, Assert.IsType<GalleryEntry>(media.SelectedItem).EntryKey);
            Assert.Equal(twentieth.EntryKey, Assert.IsType<GalleryEntry>(Assert.IsType<ListBoxItem>(media.ContainerFromIndex(19)).DataContext).EntryKey);
            var afterGallery = media.CaptureScrollAnchor();
            Assert.NotNull(afterGallery);
            Assert.Equal(beforeGallery.Value.Index, afterGallery.Value.Index);
            Assert.InRange(Math.Abs(beforeGallery.Value.Offset - afterGallery.Value.Offset), 0, 1);
            cycles.AssertNoCycles("twenty-image keyboard walk and gallery return");
        }, twoThreads: true, additionalImages: 14, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            config.DownloadsInspectorDockWidth = 480;
            config.InspectorStartupTab = InspectorDetailTab.Media;
        });

    [Fact]
    public Task MediaStageKeepsActionsForAReplyOutsideTheFilteredRaster() => RunAsync(async (window, downloads, _) =>
    {
        window.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        // Apply the query while the index loads, so the first presentation already
        // has the intended filter. Verify that the missing reply really was indexed.
        page.NameFilter.Text = "a.png";
        page.NameFilter.FlushQuery();
        await page.BuildTask;
        await page.UserDataTask;
        await page.PresentTask;
        Assert.Contains(page.Snapshot!.Entries, entry => entry.PostId == "104");
        await UntilAsync(downloads, () => page.ShownEntries is [{ Name: "a.png" }], "the raster filtered to the original post's image");
        if (!page.IsPanelShown) page.TogglePanelByShortcut();
        page.Grid.SelectedIndex = 0;
        await UntilAsync(downloads, () => page.CanTogglePanelPost, "the selected image's post dock");
        MediaStagePostSection dock = Assert.IsType<MediaStagePostSection>(page.PostDock);
        page.RestorePanelPost(expanded: true);
        await UntilAsync(downloads, () => dock.Replies.Opening is not null, "the post and its replies");
        var opening = dock.Replies.Opening!;
        var content = await dock.Replies.Reader!.ReadAsync(new(opening.Thread.Summary.Id, opening.Post.PostId),
            dock.Replies.Options!.Invoke()!, CancellationToken.None);
        var reply = Assert.IsType<MediaPostReplies>(content);
        GalleryEntry medium = reply.Media.Values.SelectMany(entries => entries).First();
        Assert.Equal("104", medium.Post?.PostId);
        dock.Replies.MediaRequested!(medium);

        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
        await UntilAsync(downloads, () => page.PanelRow is { Index: -1, Entry.PostId: "104" }
            && sidebar.CanUseMediaActions && !sidebar.IsShowingStalePicture, "the verified reply image on stage");
        Assert.True(page.PanelRow!.State is { RatingKnown: true, CanEditMediaTags: true, LabelKnown: true, Favorite: MediaLibraryFlag.No });
        Assert.True(sidebar.Frame.Focus());
        RateAndTagWindowFixture.PressR(window);
        await UntilAsync(downloads, () => FocusedTagEditor() != null, "the focused tag input for the filtered-out reply");
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => QuickTagPopover.Current == null
            && !sidebar.GetVisualDescendants().OfType<QuickTagSurface>().Any(editor => editor.IsEffectivelyVisible), "the closed tag editor");

        FavoriteAssetKey key = FavoriteAssetKey.From(medium.Key.Thread, medium.Asset);
        Assert.True(sidebar.Frame.Focus());
        Press(window, Key.D3);
        await UntilAsync(downloads, () => window.SessionHost.GetMediaRating(key) == 3 && page.PanelRow?.State?.UserRating == 3,
            "the reply's saved rating on the stage");
        Press(window, Key.M);
        await UntilAsync(downloads, () => page.PanelRow?.State?.Favorite == MediaLibraryFlag.Yes, "the reply favorited on the stage");
        Assert.Equal("a.png", Assert.Single(page.ShownEntries).Name);

        Button more = Assert.IsType<Button>(dock.StageBar.More);
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
        MenuItem open = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "gallery.open"));
        Assert.True(open.Command!.CanExecute(null));
        ContextGestures.ClickMenuItem(open, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(open)));
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer viewer
            && viewer.CurrentEntry?.EntryKey == medium.EntryKey, "the gallery at the filtered-out reply");

        QuickTagSurface? FocusedTagEditor() => QuickTagPopover.Current is { IsOpen: true, Surface.Input.IsKeyboardFocusWithin: true } popup
            ? popup.Surface : sidebar.GetVisualDescendants().OfType<QuickTagSurface>()
                .SingleOrDefault(editor => editor.IsEffectivelyVisible && editor.Input.IsKeyboardFocusWithin);
    }, bindTags: true, mediaReplyToPost102: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SwitchingDownloadsTabsResumesTheCarriedVideoPastTheOldSelection(bool fromPosts) =>
        RunAsync(async (window, downloads, recent) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => media.Items.OfType<GalleryEntry>().Count(entry => entry.Kind == SavedMediaKind.Video) == 2,
                "the videos from both posts");
            GalleryEntry old = media.Items.OfType<GalleryEntry>().Single(entry => entry is { Kind: SavedMediaKind.Video, Post.PostId: "104" });
            GalleryEntry carried = media.Items.OfType<GalleryEntry>().Single(entry => entry is { Kind: SavedMediaKind.Video, Post.PostId: "105" });
            media.SelectedItem = old;
            await UntilAsync(downloads, () => window.InspectorMediaStageVideo?.IsOffered == true, "the old Media video on stage");
            downloads.SelectInspectorTab("InspectorPostTab");
            await UntilAsync(downloads, () => recent.SplitMode && window.InspectorSplitCurrent?.EntryKey == old.EntryKey,
                "the old video selected on Posts as well");

            ReaderInlineVideoSlot source;
            if (fromPosts)
            {
                Assert.True(recent.TryRevealPost("105", carried.EntryKey));
                source = window.InspectorSplitVideo;
                await UntilAsync(downloads, () => window.InspectorSplitCurrent?.EntryKey == carried.EntryKey && source.IsOffered
                    && !window.InspectorSplitMedia.IsShowingStalePicture, "the carried video offered on Posts");
                await source.PlayAsync();
            }
            else
            {
                downloads.SelectInspectorTab("InspectorMediaTab");
                media.SelectedItem = carried;
                source = Assert.IsType<ReaderInlineVideoSlot>(window.InspectorMediaStageVideo);
            }

            await UntilAsync(downloads, () => source.Player is { CanSeekNow: true, HasAudio: false }
                && source.CapturePlaybackHandoff() != null, "the playing silent video before the switch");
            GalleryVideoPlayer player = source.Player!;
            // Posts starts explicitly, Media autoplays muted. Neither needs an audio device.
            bool expectedMuted = !fromPosts;
            Assert.Equal(expectedMuted, player.Muted);
            Assert.True(player.SeekRelative(TimeSpan.FromSeconds(5)));
            await UntilAsync(downloads, () => source.CapturePlaybackHandoff() is { Position: >= 4500 } sourceState && sourceState.Muted == expectedMuted,
                "the running video after seeking");

            downloads.SelectInspectorTab(fromPosts ? "InspectorMediaTab" : "InspectorPostTab");
            ReaderInlineVideoSlot target = fromPosts ? window.InspectorMediaStageVideo! : window.InspectorSplitVideo;
            await UntilAsync(downloads, () => target.CapturePlaybackHandoff() is { Position: >= 4000 } targetState && targetState.Muted == expectedMuted,
                "playback at the carried position with the same mute setting in the other tab");
            Assert.Equal(carried.EntryKey, fromPosts ? media.PreviewSelection?.EntryKey : window.InspectorSplitCurrent?.EntryKey);
        }, videoOnNewestPost: true, mixedPost: true, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.InspectorSplitMode = InspectorSplitMode.On;
            config.Animations = MotionPolicy.On;
            config.VideoStartMuted = false;
            config.ReaderSidebarVideoStartMuted = false;
        });

    [Theory]
    [InlineData(ThreadPreviewPlacement.Right, 0)]
    [InlineData(ThreadPreviewPlacement.Bottom, 800)]
    [InlineData(ThreadPreviewPlacement.Bottom, 700)]
    public Task MediaStageVideoUsesTheSharedTransportInANarrowDock(ThreadPreviewPlacement placement, int height) => RunAsync(async (window, downloads, _) =>
    {
        if (placement == ThreadPreviewPlacement.Bottom)
            window.PlatformImpl!.Resize(new Size(800, height), WindowResizeReason.User);
        else downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2].Width = new GridLength(Config.DownloadsInspectorDockWidthMinimum);
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await UntilAsync(downloads, () => media.ItemCount == 6, "the unselected media grid", milliseconds: BooruTestSupport.SlowCiWaitMs);
        Assert.Null(window.InspectorMediaStage);
        GalleryEntry selected = Assert.Single(media.Items.OfType<GalleryEntry>(), entry => entry.Kind == SavedMediaKind.Video);
        media.SelectedItem = selected;
        await UntilAsync(downloads, () => window.InspectorMediaStageVideo?.Player is
            { IsPlaybackRequested: true, CanSeekNow: true, MinimalBar: { IsEffectivelyVisible: true, Bounds.Width: > 0 } },
            "the autoplaying video and its transport", milliseconds: BooruTestSupport.SlowCiWaitMs);
        ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
        ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(window.InspectorMediaStageVideo);
        GalleryVideoPlayer player = Assert.IsType<GalleryVideoPlayer>(slot.Player);
        InlineVideoBarPanel bar = Assert.IsType<InlineVideoBarPanel>(player.MinimalBar);
        Assert.False(slot.IsSilentPreview);
        Assert.True(player.Muted);
        Assert.False(slot.Activator.IsEffectivelyVisible);
        Assert.True(stage.VideoRow.IsVisualAncestorOf(player.TransportControl));
        Assert.Null(window.InspectorSplitVideo.Player);

        static Rect BoundsIn(Control child, Control parent) => new(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);
        Rect transport = BoundsIn(bar, stageHost);
        Assert.True(new Rect(stageHost.Bounds.Size).Inflate(1).Contains(transport));
        Rect picture = BoundsIn(stage.Frame, stageHost);
        MediaStageLayout layout = Assert.Single(stageHost.GetVisualDescendants().OfType<MediaStageLayout>());
        Assert.True(layout.IsCompactDock && layout.IsOverlay);
        // The bottom stage now extends beside the header. At 800 DIP the transport
        // fits below the video. At 700 DIP it must share the picture with the footer.
        if (placement == ThreadPreviewPlacement.Right || height == 800)
        {
            Assert.True(transport.Top > picture.Bottom);
            Assert.Equal(8, transport.Top - picture.Bottom, 0);
        }
        else
        {
            Assert.True(picture.Contains(transport), $"Picture {picture}, transport {transport}, host {stageHost.Bounds}");
            Assert.Equal(DockStageMetrics.CompactFooterHeight + 8, picture.Bottom - transport.Bottom, 0);
        }
        Assert.Equal(DockStageMetrics.TabHeight, layout.Sections.Bounds.Height, 0);
        Assert.True(transport.Bottom <= BoundsIn(layout.Sections, stageHost).Top - 8);
        Assert.Equal(8, transport.Left - picture.Left, 0);
        Assert.Equal(8, picture.Right - transport.Right, 0);
        Assert.Equal(32, transport.Height, 0);
        MediaStageBar navigation = StageBarOf(stageHost);
        Assert.False(stage.Open.IsEffectivelyVisible);
        Assert.True(transport.Bottom <= BoundsIn(navigation, stageHost).Top + 1);
        AssertStageBarLayout(navigation);
        Assert.True(bar.Seek.IsEffectivelyVisible);
        Assert.True(bar.Mute.IsEffectivelyVisible);
        // The shared transport reserves three 32 DIP buttons, three 8 DIP gaps
        // and 80 DIP for seeking. The time needs another 8 + 24 DIP.
        if (placement == ThreadPreviewPlacement.Bottom)
        {
            Assert.Equal(224, transport.Width, 0);
            Assert.False(bar.Current.Time);
            Assert.Equal(0, bar.Time.Bounds.Width);
            Assert.True(bar.Current.SeekWidth >= 80);
        }
        else
        {
            Assert.True(transport.Width >= 232);
            Assert.True(bar.Current.Time);
            Assert.True(bar.Time.Bounds.Width > 0);
        }

        void Click(Control control, double fraction = 0.5)
        {
            Point point = control.TranslatePoint(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        await ClickStageControlAsync(window, downloads, bar.Play);
        await UntilAsync(downloads, () => !player.IsPlaybackRequested, "pausing via the transport", milliseconds: BooruTestSupport.SlowCiWaitMs);
        Assert.False(gallery.IsVisible);
        Assert.True(stage.Focus());
        Press(window, Key.Space);
        await UntilAsync(downloads, () => player.IsPlaybackRequested, "resuming with Space on the stage", milliseconds: BooruTestSupport.SlowCiWaitMs);
        Press(window, Key.Space);
        await UntilAsync(downloads, () => !player.IsPlaybackRequested, "pausing with Space on the stage", milliseconds: BooruTestSupport.SlowCiWaitMs);
        Assert.Same(selected, media.SelectedItem);
        Assert.False(gallery.IsVisible);

        Click(bar.Seek, 0.75);
        await UntilAsync(downloads, () => player.PositionMs > 6_000 && !player.IsSeekInteracting, "the timeline jump", milliseconds: BooruTestSupport.SlowCiWaitMs);
        Assert.False(gallery.IsVisible);

        Assert.True(stage.Focus());
        Press(window, Key.Enter);
        await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == selected.EntryKey,
            "the gallery at the staged video via Enter", milliseconds: BooruTestSupport.SlowCiWaitMs);
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => !gallery.IsVisible && gallery.Content == null
            && slot.Player?.TransportControl.IsEffectivelyVisible == true,
            "the video and transport returning after Enter gallery close", milliseconds: BooruTestSupport.SlowCiWaitMs);

        // A hidden host retains the old video until native playback has stopped.
        await ClickStagePictureAsync(window, downloads, stage, slot, () => stage.Frame, 0.5);
        await EscapeVideoGalleryAsync(window, downloads, gallery, selected.EntryKey);
        await UntilAsync(downloads, () => !gallery.IsVisible && gallery.Content == null
            && slot.Player?.TransportControl.IsEffectivelyVisible == true,
            "the video and transport returning after gallery close", milliseconds: BooruTestSupport.SlowCiWaitMs);
        media.SelectedItem = media.Items.OfType<GalleryEntry>().First(entry => entry.Kind == SavedMediaKind.Image);
        await UntilAsync(downloads, () => slot.Player == null && !stage.VideoRow.IsEffectivelyVisible, "the image replacing the video and its transport", milliseconds: BooruTestSupport.SlowCiWaitMs);
        media.SelectedItem = selected;
        await UntilAsync(downloads, () => slot.Player?.TransportControl.IsEffectivelyVisible == true, "the transport after reselecting the video", milliseconds: BooruTestSupport.SlowCiWaitMs);
        downloads.SelectInspectorTab("InspectorPostTab");
        await UntilAsync(downloads, () => slot.Player == null && !slot.Below.IsEffectivelyVisible, "release on leaving Media", milliseconds: BooruTestSupport.SlowCiWaitMs);
    }, videoOnNewestPost: true, configure: config =>
    {
        config.ThreadPreviewPlacement = placement;
        config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        config.InspectorStageBottomPercent = Config.InspectorStagePercentMinimum;
        config.Animations = MotionPolicy.On;
        config.VideoStartMuted = false;
        config.ReaderSidebarVideoStartMuted = false;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PlayingDownloadsVideoAndFocusSurviveRedocking(bool manual) => RunAsync(async (window, downloads, _) =>
    {
        using DockLayoutCycleProbe cycles = new();
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.Application);
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        var media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        var dock = downloads.Find<Border>("WorkspaceInspector");
        await UntilAsync(downloads, () => media.ItemCount == 6, "the Downloads media grid");
        media.SelectedItem = Assert.Single(media.Items.OfType<GalleryEntry>(), entry => entry.Kind == SavedMediaKind.Video);
        await UntilAsync(downloads, () => window.InspectorMediaStageVideo?.Player is { IsPlaybackRequested: true, CanSeekNow: true },
            "the playing video in the side dock");
        var stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
        var player = Assert.IsType<GalleryVideoPlayer>(window.InspectorMediaStageVideo!.Player);
        Assert.True(stage.Focus(NavigationMethod.Tab));

        GalleryEntry selected = Assert.IsType<GalleryEntry>(media.PreviewSelection);
        foreach (bool bottom in new[] { true, false })
        {
            if (manual)
                Assert.True(window.TryRunDownloadsDockPlacement(bottom ? MediaPanelKeys.PlacementBottomCommandId : MediaPanelKeys.PlacementRightCommandId));
            else
                window.PlatformImpl!.Resize(new Size(bottom ? 950 : 1920, 1080), WindowResizeReason.User);
            downloads.Layout();
            downloads.Layout();
            Assert.Equal(bottom ? 2 : 0, Grid.GetRow(dock));
            Assert.True(stage.IsEffectivelyVisible && stage.IsFocused);
            Assert.Same(selected, media.PreviewSelection);
            Assert.Same(player, window.InspectorMediaStageVideo.Player);
            Assert.True(player.IsPlaybackRequested);
            cycles.AssertNoCycles($"Downloads playback after redocking, manual={manual}, bottom={bottom}");
        }
    }, videoOnNewestPost: true, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
        config.DownloadsDetailsDockSize = manual ? DetailsDockSize.Compact : DetailsDockSize.Large;
        config.Animations = MotionPolicy.On;
    });

    [Fact]
    public Task MediaStageImageContextFollowsTheStageWhileTheRasterSelectsAnotherTile() =>
        CheckStageContextMenuAsync(video: false);

    [Fact]
    public Task MediaStageVideoAndTransportUseTheStagedMediaContextMenu() =>
        CheckStageContextMenuAsync(video: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DownloadedTileMenuRunsEveryActionOnItsManifestEntry(bool video) => RunAsync(async (window, downloads, recent) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        var media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        await UntilAsync(downloads, () => media.ItemCount == 6, "downloaded tiles");
        var entry = media.Items.OfType<GalleryEntry>().First(item => item.Kind == (video ? SavedMediaKind.Video : SavedMediaKind.Image));
        int index = media.Items.IndexOf(entry);
        string postId = Assert.IsType<CapturedPost>(entry.Post).PostId;
        string postLink = $"https://boards.4chan.org/g/thread/43#p{postId}";
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");

        async Task<ContextMenu> OpenMenuAsync()
        {
            media.ScrollIntoView(index);
            await UntilAsync(downloads, () => media.ContainerFromIndex(index) is ListBoxItem, "the downloaded tile");
            ListBoxItem tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(index));
            Point pointer = MediaPointer(window, tile);
            window.MouseDown(pointer, MouseButton.Right);
            window.MouseUp(pointer, MouseButton.Right);
            downloads.Layout();
            var menu = Assert.IsType<ContextMenu>(tile.ContextMenu);
            Assert.True(menu.IsOpen);
            return menu;
        }

        async Task ActivateAsync(string command)
        {
            ContextMenu menu = await OpenMenuAsync();
            IReadOnlyList<MenuProbe.Entry> entries = MenuProbe.Entries(menu);
            var item = Assert.Single(entries.SelectMany(MenuCommands), item => item.Id == command);
            Assert.True(item.Enabled, $"{command}: {item.DisabledReason}");
            if (entries.SingleOrDefault(entry => entry.Children.Contains(item)) is { } parent)
            {
                parent.Item.IsSubMenuOpen = true;
                ContextGestures.Settle(window);
            }
            ContextGestures.ClickMenuItem(item.Item, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item.Item)));
        }

        var firstMenu = await OpenMenuAsync();
        var rows = MenuProbe.Entries(firstMenu).SelectMany(MenuCommands).ToArray();
        AssertInspectorMenuCommands(rows);
        Assert.All(rows, item => Assert.True(item.Enabled, $"{item.Id}: {item.DisabledReason}"));
        Assert.Single(rows, item => Equals(item.Item.Header, Texts.T("booru.media.copyPost")));
        var gestures = rows.Select(row => row.Item.InputGesture).OfType<KeyGesture>().ToArray();
        Assert.Equal(gestures.Length, gestures.Select(gesture => (gesture.Key, gesture.KeyModifiers)).Distinct().Count());
        Assert.Null(rows.Single(row => row.Id == "booru.media.copyPost").Item.InputGesture);
        firstMenu.Close();

        string? copiedText = null, copiedFile = null, openedFile = null, openedFolder = null;
        Uri? openedPost = null;
        window.CopyTextForTests = value => { copiedText = value; return Task.CompletedTask; };
        window.CopyFileForTests = value => { copiedFile = value; return Task.CompletedTask; };
        window.OpenFileForTests = value => { openedFile = value; return Task.CompletedTask; };
        window.OpenLocationForTests = value => { openedFolder = value; return Task.CompletedTask; };
        window.OpenProviderPageForTests = value => { openedPost = value; return Task.CompletedTask; };

        await ActivateAsync("media.copy-file");
        await UntilAsync(downloads, () => copiedFile == entry.Asset.Path, "the copied original file");
        await ActivateAsync("media.copy-path");
        Assert.Equal(entry.Asset.Path, copiedText);
        await ActivateAsync("media.copy-file-name");
        Assert.Equal(entry.Asset.OriginalFileName, copiedText);
        await ActivateAsync("media.show-in-folder");
        await UntilAsync(downloads, () => openedFolder == Path.GetDirectoryName(entry.Asset.Path), "the containing folder");
        await ActivateAsync("media.open-external");
        await UntilAsync(downloads, () => openedFile == entry.Asset.Path, "the file passed to the default program");
        await ActivateAsync("booru.media.openPost");
        Assert.Equal(postLink, openedPost?.AbsoluteUri);
        await ActivateAsync("booru.media.copyPost");
        Assert.Equal(postLink, copiedText);

        await ActivateAsync("favorites.toggle");
        await UntilAsync(downloads, () => window.SessionHost.IsFavorite(entry), "the persisted favorite");
        await ActivateAsync("media.queue.add");
        await UntilAsync(downloads, () => window.SessionHost.GetTagQueue()?.Items.Any(item =>
            item.AssetId == entry.Asset.AssetId && item.PostId == postId) == true, "the queued attachment");
        await ActivateAsync("media.rating.edit");
        await UntilAsync(downloads, () => window.ArchiveTagPopover != null, "the rate and tag editor");
        window.ArchiveTagPopover!.Close();
        await ActivateAsync("media.export-original");
        bool IsExport(Window dialog) => dialog.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "OriginalExportClose");
        await UntilAsync(downloads, () => window.OwnedWindows.Any(IsExport), "the original export dialog");
        Window export = Assert.Single(window.OwnedWindows, IsExport);
        Assert.True(export.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "OriginalExportBrowse").IsEnabled);
        export.Close();
        await ActivateAsync("media.details");
        await UntilAsync(downloads, () => window.OwnedWindows.Any(dialog => dialog.Name == "GalleryDetailsDialog"), "the media details dialog");
        Window details = Assert.Single(window.OwnedWindows, dialog => dialog.Name == "GalleryDetailsDialog");
        Assert.Contains(details.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains(entry.Asset.Sha256, StringComparison.Ordinal) == true);
        details.Close();

        await ActivateAsync("gallery.open");
        await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == entry.EntryKey,
            "the gallery at the downloaded attachment");
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => !gallery.IsVisible, "back to the Downloads dock");
        await ActivateAsync("gallery.show-in-thread");
        // r93: with the Posts stage over the list the post is the selected one and the stage shows its attachment.
        await UntilAsync(downloads, () => recent.OpenPostId == postId
            || window.InspectorSplitStacked && window.InspectorSplitCurrent?.EntryKey == entry.EntryKey
            || window.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "ArchivePosts"
                && list.IsEffectivelyVisible && list.SelectedItem is ArchivePostRow post && post.Id == postId),
            "the post belonging to the downloaded attachment");
    }, videoOnNewestPost: video, configure: ConfigureStageBar);

    [Fact]
    public Task AResolvedMediaTargetRefreshesTheSameOpenMenuAndAClosedMenuIsRetired() => RunAsync(async (window, downloads, _) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        var media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        await UntilAsync(downloads, () => media.ItemCount == 6, "downloaded tiles");
        var entry = Assert.IsType<GalleryEntry>(media.Items[0]);

        foreach (bool closeFirst in new[] { false, true })
        {
            var pending = new TaskCompletionSource<GalleryEntry?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var menu = MediaSurfaceMenu.Build(MediaMenuSurface.Watcher, null, () => true,
                new Dictionary<MediaMenuAction, Func<Task>>(), present: false,
                configure: facts => facts with { FileUnavailableReason = Texts.T("reader.sidebar.loading") }, showLocalRows: true);
            int refreshes = 0;
            CancellationToken lookupLifetime = default;
            MediaSurfaceMenu.ResolveWhenOpened(menu, () => true, token =>
            {
                lookupLifetime = token;
                return pending.Task;
            }, resolved =>
            {
                Assert.Same(entry, resolved);
                var actions = new Dictionary<MediaMenuAction, Func<Task>>();
                window.AddResolvedMediaActions(actions, entry, media, () => true);
                MediaSurfaceMenu.Build(MediaMenuSurface.Watcher, MediaMenuTarget.Of(entry), () => true, actions,
                    configure: facts => window.ResolvedMediaMenuFacts(facts, entry), existingMenu: menu);
                refreshes++;
            });
            menu.Open(media);
            var copy = Assert.Single(MenuProbe.Entries(menu).SelectMany(MenuCommands), item => item.Id == "media.copy-file");
            Assert.False(copy.Enabled);
            Assert.Contains(Texts.T("reader.sidebar.loading"), copy.DisabledReason!);
            Assert.True(ToolTip.GetShowOnDisabled(copy.Item));
            if (closeFirst) menu.Close();
            pending.SetResult(entry);
            if (closeFirst)
            {
                Assert.True(lookupLifetime.IsCancellationRequested);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal(0, refreshes);
            }
            else
            {
                await UntilAsync(downloads, () => refreshes == 1, "the menu updated on the same popup");
                Assert.True(menu.IsOpen);
                Assert.True(Assert.Single(MenuProbe.Entries(menu).SelectMany(MenuCommands), item => item.Id == "media.copy-file").Enabled);
                menu.Close();
            }
        }
    });

    private static Task CheckStageContextMenuAsync(bool video) => RunAsync(async (window, downloads, _) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        await UntilAsync(downloads, () => media.ItemCount == 6, "the media grid");
        var entries = media.Items.OfType<GalleryEntry>().ToArray();
        GalleryEntry staged = entries.First(entry => entry.Kind == (video ? SavedMediaKind.Video : SavedMediaKind.Image));
        GalleryEntry other = entries.First(entry => entry.Kind == SavedMediaKind.Image && !ReferenceEquals(entry, staged));
        int otherIndex = Array.IndexOf(entries, other);

        Point Center(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
        ContextMenu RightClick(Control hit, Control menuOwner)
        {
            Point point = MediaPointer(window, hit);
            window.MouseDown(point, MouseButton.Right);
            downloads.Layout();
            ContextMenu? openedOnPress = menuOwner.ContextMenu;
            if (ReferenceEquals(menuOwner, window.InspectorMediaStage)) Assert.NotNull(openedOnPress);
            window.MouseUp(point, MouseButton.Right);
            downloads.Layout();
            ContextMenu menu = Assert.IsType<ContextMenu>(menuOwner.ContextMenu);
            if (openedOnPress != null) Assert.Same(openedOnPress, menu);
            Assert.True(menu.IsOpen);
            Assert.False(gallery.IsVisible);
            return menu;
        }

        static (string Id, bool Enabled)[] Actions(ContextMenu menu) => menu.Items.OfType<MenuItem>()
            .Select(item => (Assert.IsType<string>(item.Tag), item.IsEnabled)).ToArray();

        static void AssertStageMenuMatchesTile((string Id, bool Enabled)[] tileActions, ContextMenu menu)
        {
            var actions = Actions(menu);
            Assert.Contains(("favorites.toggle", true), actions);
            Assert.Contains(("media.open-external", true), actions);
            Assert.Equal(tileActions.Prepend(("media.stage.video", true))
                .Append(("media.sections.info", true)).Append(("detail.stageClose", true)), actions);
        }

        media.ScrollIntoView(otherIndex);
        await UntilAsync(downloads, () => media.ContainerFromIndex(otherIndex) is ListBoxItem, "the raster tile");
        ListBoxItem tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(otherIndex));
        RightClick(tile, tile).Close();
        Assert.Same(other, media.SelectedItem);
        Assert.Null(media.PreviewSelection);
        Assert.Null(window.InspectorMediaStage);

        media.SelectAndReveal(Array.IndexOf(entries, staged));
        await UntilAsync(downloads, () => video
            ? window.InspectorMediaStageVideo?.Player is
                { CanSeekNow: true, MinimalBar: { IsEffectivelyVisible: true, Bounds.Width: > 0 } }
            : window.InspectorMediaStage is { Shown: not null },
            "the staged picture or playable video");
        ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
        media.ScrollIntoView(otherIndex);
        // A realized container can still belong to the previous compositor frame while
        // the video stage is appearing. Require the actual tile to accept pointer input.
        await UntilAsync(downloads, () =>
        {
            if (media.ContainerFromIndex(otherIndex) is not ListBoxItem otherTile) return false;
            ContextGestures.CommitRender(window);
            Rect visible = PopupContentAssertions.VisibleBounds(otherTile, window);
            return visible.Width > 0 && visible.Height > 0 && FindMediaPointer(window, otherTile, visible).HasValue;
        }, "the other raster tile beside the stage to receive the context click");
        tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(otherIndex));
        ContextMenu tileMenu = RightClick(tile, tile);
        var tileActions = Actions(tileMenu);
        tileMenu.Close();
        Assert.Same(other, media.SelectedItem);
        Assert.Same(staged, media.PreviewSelection);

        GalleryVideoPlayer? player = window.InspectorMediaStageVideo?.Player;
        Control picture = video ? Assert.IsType<GalleryVideoPlayer>(player) : stage.Frame;
        var stageMenu = RightClick(picture, stage);
        AssertStageMenuMatchesTile(tileActions, stageMenu);
        stageMenu.Close();
        if (video)
        {
            InlineVideoBarPanel bar = Assert.IsType<InlineVideoBarPanel>(player!.MinimalBar);
            AssertStageMenuMatchesTile(tileActions, RightClick(bar.Seek, stage));
            stage.ContextMenu!.Close();
            Assert.Same(player, window.InspectorMediaStageVideo?.Player);
        }

        foreach (var (key, modifiers) in new[] { (Key.Apps, KeyModifiers.None), (Key.F10, KeyModifiers.Shift) })
        {
            Assert.True(stage.Focus());
            Press(window, key, modifiers);
            ContextMenu menu = Assert.IsType<ContextMenu>(stage.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, menu.Placement);
            AssertStageMenuMatchesTile(tileActions, menu);
            menu.Close();
        }

        Assert.True(stage.Focus());
        string? copiedPath = null;
        window.CopyTextForTests = value => { copiedPath = value; return Task.CompletedTask; };
        KeyGesture copy = Assert.IsType<KeyGesture>(CommandBindings.Gesture("media.copy-path"));
        Press(window, copy.Key, copy.KeyModifiers);
        await UntilAsync(downloads, () => copiedPath != null, "the staged file path");
        Assert.Equal(staged.Asset.Path, copiedPath);

        if (!video)
        {
            string? openedFile = null;
            window.OpenFileForTests = path => { openedFile = path; return Task.CompletedTask; };
            Point center = Center(stage.Frame);
            window.MouseDown(center, MouseButton.Middle);
            window.MouseUp(center, MouseButton.Middle);
            await UntilAsync(downloads, () => openedFile != null, "the middle-clicked stage picture in its default program");
            Assert.Equal(staged.Asset.Path, openedFile);
            Assert.Same(other, media.SelectedItem);
            Assert.False(gallery.IsVisible);

            int index = media.PreviewIndex;
            int direction = index + 1 < media.ItemCount ? 1 : -1;
            window.MouseWheel(center, new Vector(0, -direction), RawInputModifiers.None);
            Assert.Equal(index + direction, media.PreviewIndex);
            window.MouseWheel(center, new Vector(0, direction), RawInputModifiers.None);
            Assert.Equal(index, media.PreviewIndex);
            Assert.False(gallery.IsVisible);
            media.ScrollIntoView(otherIndex);
            await UntilAsync(downloads, () => media.ContainerFromIndex(otherIndex) is ListBoxItem, "the other tile after wheel navigation");
            tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(otherIndex));
            RightClick(tile, tile).Close();
        }

        ContextMenu openMenu = RightClick(picture, stage);
        MenuItem open = Assert.Single(openMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "gallery.open"));
        Assert.True(open.Command!.CanExecute(null));
        open.Command.Execute(null);
        await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == staged.EntryKey,
            "the gallery at the staged medium despite the other selected tile");
    }, videoOnNewestPost: video, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        config.Animations = MotionPolicy.On;
    });

    [Fact]
    public Task LocalMediaPrivacyFollowsTheStageIntoTheBottomDockAndLeavesTheFullScreenPictureClear() =>
        RunAsync(async (window, downloads, _) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Button settings = downloads.Find<Button>("InspectorMediaSettings");
            StackPanel menu = downloads.Find<StackPanel>("InspectorMediaSettingsContent");

            settings.Flyout!.ShowAt(settings);
            Assert.DoesNotContain(menu.Children, IsPrivacyItem);
            settings.Flyout.Hide();
            await UntilAsync(downloads, () => media.ItemCount == 6, "the downloads media grid");
            media.SelectAndReveal(0);
            await UntilAsync(downloads, () => window.InspectorMediaStage?.Picture.Source is Bitmap
                && media.ContainerFromIndex(0) is ListBoxItem tile && TilePicture(tile) != null,
                "the selected tile and right-docked stage");
            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
            Assert.False(DownloadsLocalPreviewPrivacyTests.Masked(stage.Picture));

            window.LocalMediaPreviewPrivacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            settings.Flyout.ShowAt(settings);
            Assert.True(Assert.IsType<CheckBox>(Assert.Single(menu.Children, IsPrivacyItem)).IsChecked);
            settings.Flyout.Hide();
            downloads.Layout();
            CheckRevealFromStage();

            await window.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
                config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            });
            window.PlatformImpl!.Resize(new Size(800, 800), WindowResizeReason.User);
            downloads.CallWindow("UpdateWorkspaceLayout");
            await UntilAsync(downloads, () => Grid.GetColumn(media) == 0 && stage.IsEffectivelyVisible && stage.Picture.Source is Bitmap
                && media.ContainerFromIndex(0) is ListBoxItem tile && TilePicture(tile) != null, "the same stage and tile in the bottom dock");
            Assert.Same(stage, window.InspectorMediaStage);
            CheckRevealFromStage();

            Assert.True(stage.Focus(NavigationMethod.Tab));
            Press(window, Key.Enter);
            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
            await UntilAsync(downloads, () => gallery.Content is GalleryViewer viewer
                && viewer.Filmstrip.LiveTileIndices.Any(viewer.Filmstrip.IsTileLoaded)
                && viewer.GetGalleryVisualDescendants().OfType<Image>().Any(image => image.Name == "GalleryImage" && image.Source is Bitmap),
                "the local gallery picture and filmstrip");
            GalleryViewer openGallery = Assert.IsType<GalleryViewer>(gallery.Content);
            Image picture = Assert.Single(openGallery.GetGalleryVisualDescendants().OfType<Image>(), image => image.Name == "GalleryImage");
            GalleryFilmstrip strip = openGallery.Filmstrip;
            int index = strip.LiveTileIndices.First(strip.IsTileLoaded);
            Control preview = Assert.IsAssignableFrom<Control>(strip.TileControl(index));
            Assert.True(preview.Focus(NavigationMethod.Tab));
            Assert.True(GalleryLocalPreviewPrivacyTests.IsMasked(preview));
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(GalleryLocalPreviewPrivacyTests.IsMasked(preview));
            window.WindowState = WindowState.FullScreen;
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            Assert.True(GalleryLocalPreviewPrivacyTests.IsMasked(preview));
            Assert.False(DownloadsLocalPreviewPrivacyTests.Masked(picture));
            Assert.NotNull(picture.Source);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);

            void CheckRevealFromStage()
            {
                ListBoxItem tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(0));
                Image preview = Assert.IsType<Image>(TilePicture(tile));
                Assert.True(DownloadsLocalPreviewPrivacyTests.Masked(preview));
                Assert.True(DownloadsLocalPreviewPrivacyTests.Masked(stage.Picture));
                Assert.True(stage.Focus(NavigationMethod.Tab));
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.False(DownloadsLocalPreviewPrivacyTests.Masked(stage.Picture));
                Assert.False(DownloadsLocalPreviewPrivacyTests.Masked(preview));
                window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.True(DownloadsLocalPreviewPrivacyTests.Masked(stage.Picture));
                Assert.True(DownloadsLocalPreviewPrivacyTests.Masked(preview));
            }

            static Image? TilePicture(Control tile) =>
                tile.GetVisualDescendants().OfType<Image>().SingleOrDefault(image => image.Source is Bitmap);

            static bool IsPrivacyItem(Control control) => AutomationProperties.GetAutomationId(control) == "mediaPrivacy.session";
        }, configure: config => config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right);

    [Fact]
    public Task MediaStageAnimatesASavedGifWithTheSidebarPicturePlayer() => RunAsync(async (window, downloads, _) =>
    {
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        await UntilAsync(downloads, () => media.ItemCount == 6, "the media grid with a saved GIF");
        media.SelectedItem = Assert.Single(media.Items.OfType<GalleryEntry>(), entry => entry.Asset.OriginalFileName == "f.gif");
        await UntilAsync(downloads, () => window.InspectorMediaStage is { Shown: { } poster, Picture.Source: Bitmap frame }
            && !ReferenceEquals(poster, frame), "an animated GIF frame on the stage");
        Assert.Null(window.InspectorMediaStageVideo);
    }, gifOnNewestPost: true, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        config.Animations = MotionPolicy.On;
    });

    [Fact]
    public void ThePostsStagePictureMenuAndClickOpenTheSameAttachment() => RunAsync(async (window, downloads, recent) =>
    {
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        await OpenByKeyboardAsync(window, downloads, recent, panel);
        await UntilAsync(downloads, () => recent.SplitMode, "the shared Posts stage layout");
        Assert.True(recent.TryRevealPost("104"));
        await UntilAsync(downloads, () => window.InspectorSplitMediaCount == 3
            && window.InspectorSplitCurrent is { Post.PostId: "104", Attachment.Position: 1 }
            && window.InspectorSplitMedia is { Shown: not null, IsShowingStalePicture: false },
            "the first of three attachments on the Posts stage");
        Assert.Empty(Row(recent, "104").GetVisualDescendants().OfType<PostMediaView>());
        ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
        GalleryEntryKey expected = window.InspectorSplitCurrent!.EntryKey;
        ReaderMediaSidebar stage = window.InspectorSplitMedia;
        bool AtExpected() => gallery.IsVisible && gallery.Content is GalleryViewer viewer && viewer.CurrentEntry?.EntryKey == expected;

        ContextGestures.RightClick(stage.Picture);
        ContextMenu menu = Assert.IsType<ContextMenu>(stage.FrameArea.ContextMenu);
        Assert.True(menu.IsOpen);
        MenuProbe.Entry open = Assert.Single(MenuProbe.Entries(menu).SelectMany(MenuCommands), item => item.Id == "gallery.open");
        Assert.True(open.Enabled);
        open.Activate();
        await UntilAsync(downloads, AtExpected, "the gallery at the right-clicked attachment");
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => !gallery.IsVisible && window.InspectorSplitCurrent?.EntryKey == expected
            && stage is { IsEffectivelyVisible: true, Shown: not null, IsShowingStalePicture: false }, "the restored Posts stage");

        ContextGestures.Click(stage.Picture);
        await UntilAsync(downloads, AtExpected, "the gallery at the clicked attachment");
    }, configure: config => config.InspectorSplitMode = InspectorSplitMode.On);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SmallDockMarksSelectionWithoutStageAndOpensGalleryOnEnterOrDoubleClick(bool bottom) =>
        RunAsync(async (window, downloads, _) =>
        {
            window.PlatformImpl!.Resize(bottom ? new Size(800, 600) : new Size(1280, 480), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            Grid slot = downloads.Find<Grid>("InspectorPreviewSlot");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
            await UntilAsync(downloads, () => media.ItemCount == 7 && media.GetVisualDescendants().OfType<MediaTilePanel>().Any(),
                "all seven tiles in the small dock grid");
            Assert.False(MainWindow.InspectorStageFits(bottom, slot.Bounds.Width, slot.Bounds.Height));
            Assert.Null(window.InspectorMediaStage);
            Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(media));
            Assert.False(downloads.Find<TextBlock>("InspectorMediaNotice").IsEffectivelyVisible);

            Button settings = downloads.Find<Button>("InspectorMediaSettings");
            Assert.True(settings.IsEffectivelyVisible);
            Assert.True(downloads.Find<Border>("InspectorPreviewHeader").IsVisualAncestorOf(settings));

            await UntilAsync(downloads, () => media.ContainerFromIndex(1) is ListBoxItem, "the second tile in the small grid");
            using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            ListBoxItem secondTile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(1));
            secondTile.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent,
                new PointerEventArgs(InputElement.PointerReleasedEvent, secondTile, pointer, secondTile, default, 0,
                    PointerPointProperties.None, KeyModifiers.None)));
            downloads.Layout();
            Assert.Equal(1, media.SelectedIndex);
            Assert.Null(window.InspectorMediaStage);
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.False(gallery.IsVisible);

            GalleryEntry expected = Assert.IsType<GalleryEntry>(media.Items[1]);
            Assert.True(secondTile.Focus());
            Press(window, Key.Enter);
            await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer viewer
                && viewer.CurrentEntry?.EntryKey == expected.EntryKey, "Enter opening the gallery when the stage does not fit");
            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && media.IsEffectivelyVisible, "returning from gallery to the small grid");

            await UntilAsync(downloads, () => media.ContainerFromIndex(2) is ListBoxItem, "the third tile in the small grid");
            GalleryEntry doubleClicked = Assert.IsType<GalleryEntry>(media.Items[2]);
            ListBoxItem thirdTile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(2));
            thirdTile.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
                new PointerEventArgs(InputElement.PointerReleasedEvent, thirdTile, pointer, thirdTile, default, 0,
                    PointerPointProperties.None, KeyModifiers.None)));
            await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer viewer
                && viewer.CurrentEntry?.EntryKey == doubleClicked.EntryKey,
                "Double-click opening the gallery when the stage does not fit");
            Press(window, Key.Escape);
            await UntilAsync(downloads, () => !gallery.IsVisible && media.IsEffectivelyVisible, "returning from double-click gallery to the small grid");

            if (bottom)
            {
                media.SelectedIndex = 6;
                Button collapse = downloads.Find<Button>("DownloadsDetailsCollapse");
                collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await UntilAsync(downloads, () => !media.IsEffectivelyVisible && media.ItemCount == 6, "the capped collapsed bar");
                collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await UntilAsync(downloads, () => media.IsEffectivelyVisible && media.ItemCount == 7 && media.SelectedIndex == 6,
                    "the full compact grid and its restored selection");
            }
        }, extraMedia: true, configure: config =>
        {
            config.ThreadPreviewPlacement = bottom ? ThreadPreviewPlacement.Bottom : ThreadPreviewPlacement.Right;
            config.DownloadsDetailsDockSize = DetailsDockSize.Compact;
            config.InspectorTileCount = 6;
        });

    [Fact]
    public Task MediaStageEscapeChainOrderDismissesPreviewThenStageThenFullHeightThenDetails() =>
        RunAsync(async (window, downloads, _) =>
        {
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            PanelResizeGrip grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
            Border inspector = downloads.Find<Border>("WorkspaceInspector");
            Border table = downloads.Find<Border>("DownloadsPanel");
            await UntilAsync(downloads, () => media.ItemCount == 6 && media.ContainerFromIndex(1) is ListBoxItem,
                "the initial media grid for escape ordering");

            media.SelectAndReveal(1);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible
                && media.ContainerFromIndex(1) is ListBoxItem item
                && item.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap),
                "the open stage and decoded tile for keyboard preview");

            ListBoxItem tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(1));
            var tilePicture = Assert.Single(tile.GetVisualDescendants().OfType<Image>(), image => image.Source is Bitmap);
            // On a slow machine the delayed large preview can already cover the tile. This check is about the tile itself.
            MediaPictureHoverTests.AssertPictureSurvivesHover(window, tilePicture, dismissPreview: media.DismissLargePreview);
            media.DismissLargePreview();
            Assert.True(tile.Focus());
            Canvas? PreviewOverlay() => OverlayLayer.GetOverlayLayer(tile)?.Children.OfType<Canvas>()
                .SingleOrDefault(child => child.Name == "TileHoverPreviewOverlay");
            var previous = ShortcutService.CurrentSection;
            var route = media.RouteMediaShortcut;
            try
            {
                ShortcutService.Publish(previous.WithSingleKeyShortcuts(false));
                Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(tile)));
                Assert.DoesNotContain(Texts.T("detail.imagePreviewKeys"), ToolTip.GetTip(tile)?.ToString() ?? "");
                bool routed = false;
                media.RouteMediaShortcut = (e, _, _, _) => { routed = e.Key == Key.P; return false; };
                Press(window, Key.P);
                Assert.True(routed);
                Assert.Null(PreviewOverlay());
            }
            finally
            {
                media.RouteMediaShortcut = route;
                ShortcutService.Publish(previous);
            }
            Assert.Equal(Texts.T("detail.imagePreviewKeys"), AutomationProperties.GetHelpText(tile));
            Press(window, Key.P);
            Assert.NotNull(PreviewOverlay());

            // 1st Esc dismisses the P keyboard preview while keeping the stage open.
            Press(window, Key.Escape);
            downloads.Layout();
            Assert.Null(PreviewOverlay());
            Assert.True(stageHost.IsEffectivelyVisible);
            Assert.Equal(1, media.SelectedIndex);
            Assert.True(inspector.IsVisible);

            // 2nd Esc closes the stage and keeps Details open with focus in the grid (unselected).
            Press(window, Key.Escape);
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.False(grip.IsEffectivelyVisible);
            Assert.Equal(-1, media.SelectedIndex);
            Assert.True(inspector.IsVisible);
            Assert.True(media.IsKeyboardFocusWithin);

            // Esc while focused on the divider grip closes the stage and returns focus to the grid.
            media.SelectAndReveal(1);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible,
                "the reopened stage for grip escape");
            Assert.True(grip.Focus(NavigationMethod.Tab));
            Press(window, Key.Escape);
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.False(grip.IsEffectivelyVisible);
            Assert.Equal(-1, media.SelectedIndex);
            Assert.True(inspector.IsVisible);
            Assert.True(media.IsKeyboardFocusWithin);

            // Bottom full-height dock: Esc closes stage -> exits full-height -> closes Details.
            await window.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
                config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            });
            downloads.CallWindow("UpdateWorkspaceLayout");
            await UntilAsync(downloads, () => Grid.GetRow(inspector) == 2 && media.IsEffectivelyVisible,
                "bottom dock layout before full-height escape chain");

            Button fullHeight = downloads.Find<Button>("DownloadsDetailsFull");
            fullHeight.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(downloads, () => !table.IsVisible && inspector.IsVisible, "full-height bottom dock");

            media.SelectAndReveal(0);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && window.InspectorMediaStage != null,
                "stage opened in full-height bottom dock");
            Assert.True(window.InspectorMediaStage!.Focus());

            Press(window, Key.Escape);
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.Equal(-1, media.SelectedIndex);
            Assert.False(table.IsVisible);
            Assert.True(inspector.IsVisible);
            Assert.True(media.IsKeyboardFocusWithin);

            Press(window, Key.Escape);
            downloads.Layout();
            Assert.True(table.IsVisible);
            Assert.True(inspector.IsVisible);

            Press(window, Key.Escape);
            downloads.Layout();
            Assert.False(inspector.IsVisible);
        }, configure: config => config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right);

    [Fact]
    public Task MediaStageLifecycleResizeThresholdDragAndRowZeroScrollRemainSafe() =>
        RunAsync(async (window, downloads, _) =>
        {
            const int mediaCount = 19;
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Grid mediaContent = downloads.Find<Grid>("InspectorMediaContent");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            PanelResizeGrip grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
            Grid slot = downloads.Find<Grid>("InspectorPreviewSlot");
            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
            string profile = window.SessionHost.ProfileDirectory;
            await UntilAsync(downloads, () => media.ItemCount == mediaCount && media.GetVisualDescendants().OfType<ScrollViewer>().Any(),
                "scrollable grid before stage creation");

            // Dismissing or closing before the stage has ever been instantiated must be a safe no-op.
            Assert.Null(window.InspectorMediaStage);
            Assert.False(window.TryDismissInspectorMediaStage());
            window.CloseInspectorMediaStage();
            Assert.Null(window.InspectorMediaStage);

            // Opening a clipped tile reveals it. Closing the stage preserves a subsequent manual scroll.
            ScrollViewer viewer = media.GetVisualDescendants().OfType<ScrollViewer>().Single();
            await UntilAsync(downloads, () => viewer.Extent.Height > viewer.Viewport.Height + 200, "vertical extent for row-0 scroll");
            viewer.Offset = new Vector(0, 80);
            downloads.Layout();
            Assert.InRange(viewer.Offset.Y, 70, 90);

            media.SelectedIndex = 1;
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible
                && window.InspectorMediaStage?.Shown != null, "stage opened from row-0 partial scroll");
            downloads.Layout();
            Assert.Same(media.Items[1], media.PreviewSelection);
            Assert.InRange(viewer.Offset.Y, 0, 1);
            viewer.Offset = new Vector(0, 80);
            downloads.Layout();
            Assert.InRange(viewer.Offset.Y, 70, 90);

            window.CloseInspectorMediaStage();
            downloads.Layout();
            Assert.False(stageHost.IsEffectivelyVisible);
            Assert.True(viewer.Offset.Y >= 40, $"Closing the stage dropped row-0 scroll offset to {viewer.Offset.Y}.");

            // Pointer drag and Home/End keys clamp and persist the divider share.
            media.SelectedIndex = 1;
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible
                && window.InspectorMediaStage != null, "reopened stage for drag and threshold checks");
            grip.ResizeStarted!();
            grip.ResizeMoved!(10000);
            grip.ResizeCompleted!();
            Assert.Equal(DockStageMetrics.StackedStageWeight(mediaContent.Bounds.Height, Config.InspectorStagePercentMaximum), mediaContent.RowDefinitions[0].Height.Value, 3);
            await UntilSavedAsync(downloads, profile, saved => saved.InspectorStageStackedPercent == Config.InspectorStagePercentMaximum,
                "clamped maximum right stage percent persisted after drag");

            Assert.True(grip.Focus(NavigationMethod.Tab));
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home });
            Assert.Equal(DockStageMetrics.StackedStageWeight(mediaContent.Bounds.Height, Config.InspectorStagePercentMinimum), mediaContent.RowDefinitions[0].Height.Value, 3);
            await UntilSavedAsync(downloads, profile, saved => saved.InspectorStageStackedPercent == Config.InspectorStagePercentMinimum,
                "clamped minimum right stage percent persisted after Home");

            // Stopping the stage directly must hide both host and divider grip.
            downloads.CallWindow("StopInspectorMediaStage");
            Assert.False(stageHost.IsVisible);
            Assert.False(grip.IsVisible);
            downloads.CallWindow("RefreshWorkspaceInspector");
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible,
                "stage restored after direct stop");

            // Shrinking the dock below the height threshold keeps the selection marked and returns focus to the grid.
            Assert.True(window.InspectorMediaStage!.Focus());
            window.PlatformImpl!.Resize(new Size(1440, 480), WindowResizeReason.User);
            downloads.CallWindow("UpdateWorkspaceLayout");
            await UntilAsync(downloads, () => !MainWindow.InspectorStageFits(false, slot.Bounds.Width, slot.Bounds.Height)
                && !stageHost.IsEffectivelyVisible && !grip.IsEffectivelyVisible
                && Grid.GetRow(media) == 0 && Grid.GetColumn(media) == 0,
                "fallback to full grid when right dock shrinks below height threshold");
            Assert.Equal(1, media.SelectedIndex);
            Assert.True(media.IsKeyboardFocusWithin);

            window.PlatformImpl!.Resize(new Size(1440, 920), WindowResizeReason.User);
            downloads.CallWindow("UpdateWorkspaceLayout");
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible
                && Grid.GetRow(media) == 2, "stage returning when right dock grows above threshold");
            Assert.Equal(1, media.SelectedIndex);

            // A bottom dock that is tall enough but narrower than both minimum panes stays in the full grid.
            await window.SessionHost.SaveViewPreferencesAsync(config =>
            {
                config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
                config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            });
            window.PlatformImpl!.Resize(new Size(480, 900), WindowResizeReason.User);
            downloads.CallWindow("UpdateWorkspaceLayout");
            await UntilAsync(downloads, () => slot.Bounds.Height >= Config.InspectorStageBottomMinimumHeight
                && slot.Bounds.Width < Config.InspectorStageBottomMinimumWidth
                && !stageHost.IsEffectivelyVisible && !grip.IsEffectivelyVisible
                && Grid.GetRow(media) == 0 && Grid.GetColumn(media) == 0,
                "narrow bottom dock falling back to full grid despite sufficient height");
            Assert.Equal(1, media.SelectedIndex);

            await UntilAsync(downloads, () => media.ContainerFromIndex(1) is ListBoxItem, "second tile in narrow bottom dock");
            GalleryEntry expected = Assert.IsType<GalleryEntry>(media.Items[1]);
            using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            ListBoxItem tile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(1));
            tile.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
                new PointerEventArgs(InputElement.PointerReleasedEvent, tile, pointer, tile, default, 0,
                    PointerPointProperties.None, KeyModifiers.None)));
            await UntilAsync(downloads, () => gallery.IsVisible && gallery.Content is GalleryViewer viewer
                && viewer.CurrentEntry?.EntryKey == expected.EntryKey,
                "double-click opening gallery in narrow bottom dock");
        }, extraMedia: true, additionalImages: 12, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.InspectorTileMinimumEdge = 170;
            config.InspectorTileMaximumEdge = 220;
        });

    [Fact]
    public Task NarrowDockMediaStageFitsWithoutClippingAcrossThemesAndLanguages() =>
        RunAsync(async (window, downloads, _) =>
        {
            ThemeVariant? originalAppTheme = Application.Current!.RequestedThemeVariant;
            string originalLanguage = Texts.Language;
            try
            {
                Border inspector = downloads.Find<Border>("WorkspaceInspector");
                Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
                PanelResizeGrip grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
                InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
                downloads.CallWindow("OpenWorkspaceDetails");
                downloads.SelectInspectorTab("InspectorMediaTab");
                await UntilAsync(downloads, () => media.ItemCount == 7
                    && Math.Abs(inspector.Bounds.Width - Config.DownloadsInspectorDockWidthMinimum) <= 1,
                    "narrow right dock media grid");

                media.SelectAndReveal(0);
                await UntilAsync(downloads, () => window.InspectorMediaStage?.IsEffectivelyVisible == true
                    && stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible,
                    "stage in narrow right dock");

                static Rect BoundsIn(Control child, Control parent) =>
                    new(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);

                static bool Within(Control child, Control parent) =>
                    child.Bounds.Width > 0 && child.Bounds.Height > 0
                    && new Rect(parent.Bounds.Size).Inflate(1).Contains(BoundsIn(child, parent));

                foreach (bool bottom in new[] { false, true })
                {
                    if (bottom)
                    {
                        await window.SessionHost.SaveViewPreferencesAsync(config =>
                        {
                            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
                            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
                        });
                        window.PlatformImpl!.Resize(new Size(800, 800), WindowResizeReason.User);
                        downloads.CallWindow("UpdateWorkspaceLayout");
                        await UntilAsync(downloads, () => Grid.GetRow(inspector) == 2
                            && stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible
                            && grip.Orientation == Orientation.Vertical && Grid.GetColumn(media) == 0,
                            "minimum-width bottom dock stage");
                    }

                    ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
                    MediaStageBar bar = StageBarOf(stageHost);
                    Button more = Assert.IsType<Button>(bar.More);

                    foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                    {
                        Application.Current!.RequestedThemeVariant = variant;
                        window.RequestedThemeVariant = variant;
                        foreach (string language in new[] { "de", "en", "ru", "ko" })
                        {
                            Texts.SetLanguage(language);
                            Dispatcher.UIThread.RunJobs();
                            downloads.Layout();

                            Assert.Equal(Texts.T("detail.stage"), AutomationProperties.GetName(stage));
                            await ClickStageControlAsync(window, downloads, more);
                            ContextMenu stageMenu = Assert.IsType<ContextMenu>(more.ContextMenu);
                            Assert.Equal(Texts.T("detail.stageClose"), StageMenuItem(stageMenu, "detail.stageClose").Header);
                            stageMenu.Close();
                            Assert.Equal(Texts.T("detail.stageResize"), AutomationProperties.GetName(grip));

                            Assert.True(Within(stageHost, inspector), $"Stage overflowed dock in {language}/{variant} (bottom={bottom}).");
                            Assert.True(Within(grip, inspector), $"Divider overflowed dock in {language}/{variant} (bottom={bottom}).");
                            Assert.True(Within(media, inspector), $"Grid overflowed dock in {language}/{variant} (bottom={bottom}).");

                            Rect stageBounds = BoundsIn(stageHost, inspector);
                            Rect gripBounds = BoundsIn(grip, inspector);
                            Rect gridBounds = BoundsIn(media, inspector);
                            Assert.True(bottom
                                    ? gridBounds.Right <= gripBounds.Left + 1 && gripBounds.Right <= stageBounds.Left + 1
                                    : stageBounds.Bottom <= gripBounds.Top + 1 && gripBounds.Bottom <= gridBounds.Top + 1,
                                $"Stage, divider and grid overlapped in {language}/{variant} (bottom={bottom}).");

                            Assert.True(Within(bar, stageHost), $"Stage bar clipped in {language}/{variant} (bottom={bottom}).");
                            Assert.False(stage.Open.IsEffectivelyVisible);
                            AssertStageBarLayout(bar);
                        }
                    }
                }
            }
            finally
            {
                Texts.SetLanguage(originalLanguage);
                Application.Current!.RequestedThemeVariant = originalAppTheme;
                window.RequestedThemeVariant = originalAppTheme;
            }
        }, extraMedia: true, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.DownloadsInspectorDockWidth = Config.DownloadsInspectorDockWidthMinimum;
            config.InspectorStageBottomPercent = Config.InspectorStagePercentMinimum;
        });

    [Theory]
    [InlineData(ThreadPreviewPlacement.Right, false)]
    [InlineData(ThreadPreviewPlacement.Bottom, false)]
    [InlineData(ThreadPreviewPlacement.Bottom, true)]
    public Task PostsStageUsesTheAvailableSpaceAndKeepsPlayingAcrossDockPlacements(ThreadPreviewPlacement placement, bool video) =>
        RunAsync(async (window, downloads, recent) =>
        {
            using DockLayoutCycleProbe cycles = new();
            bool bottom = placement == ThreadPreviewPlacement.Bottom;
            window.PlatformImpl!.Resize(new Size(1440, 1080), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            Border dock = downloads.Find<Border>("WorkspaceInspector");
            Assert.Same(downloads.Find<Grid>("WorkspaceContentGrid"), dock.GetVisualParent());
            await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the Posts split");
            Assert.True(recent.TryRevealPost("105"));
            ReaderMediaSidebar stage = window.InspectorSplitMedia;
            Grid pane = downloads.Find<Grid>("InspectorSplitPane");
            await UntilAsync(downloads, () => window.InspectorSplitCurrent is { Post.PostId: "105", Attachment.Position: 1 }
                && stage is { IsEffectivelyVisible: true, Shown: not null, IsShowingStalePicture: false }, "the selected Posts stage picture");
            GalleryEntryKey key = window.InspectorSplitCurrent!.EntryKey;
            Assert.Equal(1, window.InspectorSplitMediaCount);
            GalleryVideoPlayer? player = null;
            AssertGeometry(bottom);

            ReaderInlineVideoSlot slot = window.InspectorSplitVideo;
            if (video)
            {
                Assert.True(slot.ForceSoftwareVideo);
                await slot.PlayAsync();
                await UntilAsync(downloads, () => slot.Player is { IsPlaybackRequested: true, CanSeekNow: true }, "playing on the Posts stage");
                player = Assert.IsType<GalleryVideoPlayer>(slot.Player);
                Assert.True(player.SeekRelative(TimeSpan.FromSeconds(4)));
                await UntilAsync(downloads, () => player.PositionMs >= 3000 && !player.IsSeekInteracting, "the new playback position");
                // The displayed seek target can precede the first native time
                // update. Require progress before moving the playing surface.
                long position = player.PositionMs;
                await UntilAsync(downloads, () => player.PositionMs > position && !player.IsSeekInteracting,
                    "the video advancing from its seek position");
                Assert.True((await player.InspectPlaybackAsync(cancellationToken: BooruComponentDispatcher.Cancellation)).Time >= 3000);
                Assert.True(stage.Focus(NavigationMethod.Tab));
            }

            Assert.True(window.TryRunDownloadsDockPlacement(bottom ? MediaPanelKeys.PlacementRightCommandId : MediaPanelKeys.PlacementBottomCommandId));
            await UntilAsync(downloads, () => Grid.GetRow(dock) == (bottom ? 0 : 2)
                && window.InspectorSplitCurrent?.EntryKey == key && stage.IsEffectivelyVisible, "the same attachment after redocking");
            AssertGeometry(!bottom);
            if (player != null)
            {
                Assert.Same(slot, window.InspectorSplitVideo);
                Assert.Same(player, slot.Player);
                // A partially clipped software frame must also retain playback on Windows.
                slot.ApplyViewport(intersects: true, fullyVisible: false);
                Assert.Same(player, slot.Player);
                Assert.True(player.IsPlaybackRequested);
                Assert.True(player.PositionMs >= 3000);
                Assert.True((await player.InspectPlaybackAsync(cancellationToken: BooruComponentDispatcher.Cancellation)).Time >= 3000);
                Assert.True(stage.IsKeyboardFocusWithin);
            }
            cycles.AssertNoCycles("Downloads Posts stage layout");

            void AssertGeometry(bool atBottom)
            {
                Assert.Equal(atBottom ? 2 : 0, Grid.GetRow(dock));
                ListBoxItem row = Row(recent, "105");
                Assert.Equal("105", Assert.IsType<InspectorRecentPost>(recent.SelectedItem).Id);
                Assert.True(IsVisibleInPostViewport(recent, row));
                Assert.True(Part<ReaderBodyTextBlock>(row, "RecentPostText").IsEffectivelyVisible);
                Assert.Empty(row.GetVisualDescendants().OfType<PostMediaView>());
                Rect list = StageBoundsIn(recent, dock), split = StageBoundsIn(pane, dock);
                Assert.True(window.InspectorSplitStacked ? split.Bottom <= list.Top + 1
                    : list.Right <= split.Left + 1 || split.Right <= list.Left + 1);
                Rect frame = StageBoundsIn(stage.Frame, pane);
                Rect picture = StageBoundsIn(stage.Picture, pane);
                Assert.True(frame.Width > 0 && frame.Height > 0);
                if (player == null)
                {
                    Assert.True(picture.Width > 0 && picture.Height > 0);
                    Assert.True(frame.Inflate(1).Contains(picture));
                    if (stage.Frame.GetVisualParent() is ReaderMediaSidebar.VideoFrame { Aspect: not null })
                    {
                        Assert.Equal(frame.Width, picture.Width, tolerance: 1);
                        Assert.Equal(frame.Height, picture.Height, tolerance: 1);
                    }
                    else
                    {
                        Size source = Assert.IsAssignableFrom<Bitmap>(stage.Picture.Source).Size;
                        double scale = Math.Min(1, Math.Min(frame.Width / source.Width, frame.Height / source.Height));
                        Assert.Equal(source.Width * scale, picture.Width, tolerance: 1);
                        Assert.Equal(source.Height * scale, picture.Height, tolerance: 1);
                    }
                    Assert.Equal(frame.Center.X, picture.Center.X, tolerance: 1);
                    Assert.Equal(frame.Center.Y, picture.Center.Y, tolerance: 1);
                }
            }
        }, videoOnNewestPost: video, configure: config =>
        {
            config.ThreadPreviewPlacement = placement;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.DownloadsInspectorDockWidth = 520;
            config.InspectorSplitMode = InspectorSplitMode.On;
        });

    [Theory]
    [InlineData(true, 943, 1030, ThreadPreviewPlacement.Bottom)]
    [InlineData(true, 750, 1030, ThreadPreviewPlacement.Auto)]
    [InlineData(false, 1920, 1080, ThreadPreviewPlacement.Right)]
    public Task DownloadsDockTabsKeepTagEditorsInTheFlyout(bool bottom, int width, int height, ThreadPreviewPlacement placement) => RunAsync(async (window, downloads, recent) =>
    {
        using DockLayoutCycleProbe cycles = new();
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        downloads.CallWindow("OpenWorkspaceDetails");
        Border inspector = downloads.Find<Border>("WorkspaceInspector");
        await UntilAsync(downloads, () => inspector.IsEffectivelyVisible && Grid.GetRow(inspector) == (bottom ? 2 : 0), "the Downloads dock");
        downloads.SelectInspectorTab("InspectorInfoTab");
        AssertNoEditor();
        downloads.SelectInspectorTab("InspectorPostTab");
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the Posts split");
        Assert.True(recent.TryRevealPost("104"));
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Post?.PostId == "104"
            && window.InspectorSplitMedia is { Shown: not null, CanUseMediaActions: true }, "the verified attachment of post 104");
        ReaderMediaSidebar postsPanel = window.InspectorSplitMedia;
        await DockedMediaFlyoutTests.CheckFactsAsync(postsPanel);
        GalleryEntry postEntry = Assert.IsType<GalleryEntry>(window.InspectorSplitCurrent);
        // r87: the Posts ★ sits in the shared stage bar under the picture, not inside the stage itself.
        Button postStar = SidePanelDesignTests.ById<Button>(downloads.Find<Grid>("InspectorSplitPane"), "InspectorSplitRateAndTag");
        MediaStageBar postsBar = Assert.Single(downloads.Find<Grid>("InspectorSplitPane").GetVisualDescendants().OfType<MediaStageBar>());
        Assert.Equal("InspectorSplitBar", postsBar.Name);
        Assert.Same(postStar, postsBar.RateAndTag);
        AssertNoEditor(postsBar);
        await CheckWritesAsync(postEntry, postStar, postsPanel.Frame, "downloads-posts");

        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
        await UntilAsync(downloads, () => media.ItemCount == 6, "the Media tab");
        media.SelectAndReveal(1);
        await UntilAsync(downloads, () => window.InspectorMediaStage is { Shown: not null }, "the Media stage");
        ReaderMediaSidebar stage = window.InspectorMediaStage!;
        // An automatic bottom dock has the same side-by-side stage as an explicitly bottom-docked panel.
        Assert.Equal(0, Grid.GetRow(media));
        Assert.Equal(0, Grid.GetRow(stageHost));
        Assert.Equal(0, Grid.GetColumn(media));
        Assert.Equal(2, Grid.GetColumn(stageHost));
        Assert.True(media.Bounds.Right <= stageHost.Bounds.Left);
        await DockedMediaFlyoutTests.CheckFactsAsync(stage);
        Assert.False(postsPanel.InfoToggle.IsChecked);
        MediaStageBar bar = StageBarOf(stageHost);
        AssertNoEditor(bar);
        Button stageRate = Assert.IsType<Button>(bar.RateAndTag);
        Grid popupArea = downloads.Find<Grid>("InspectorMediaContent");
        Assert.True(stage.Focus());
        int index = media.PreviewIndex;
        RateAndTagWindowFixture.PressR(window);
        await WaitForFlyoutAsync();
        Assert.Same(stageRate, QuickTagPopover.Current!.Anchor);
        Assert.Equal(PlacementMode.Custom, QuickTagPopover.Current.Flyout.Placement);
        DockedMediaFlyoutTests.AssertDockPopup(QuickTagPopover.Current.Frame, stageRate, popupArea, null,
            window.SessionHost.Config.TagDock.FlyoutWidth, extendOutsideDock: true);
        // The text box owns caret movement. The same key on a non-editing control steps the stage.
        QuickTagPopover editor = QuickTagPopover.Current!;
        await UntilAsync(downloads, () => editor.Surface?.Input.IsKeyboardFocusWithin == true, "the focused tag field");
        await editor.MetadataTask;
        GalleryDecisionRow previousRating = Assert.IsType<GalleryDecisionRow>(editor.DecisionRow);
        Assert.True(previousRating.View.Available);
        GalleryEntry previous = Assert.IsType<GalleryEntry>(media.PreviewSelection);
        FavoriteAssetKey previousKey = FavoriteAssetKey.From(previous.Key.Thread, previous.Asset);
        int? originalRating = window.SessionHost.GetMediaRating(previousKey);
        Press(window, Key.Right);
        Assert.Same(editor, QuickTagPopover.Current);
        Assert.Equal(index, media.PreviewIndex);
        Assert.True(editor.Surface!.CloseButton.Focus());
        Press(window, Key.Right);
        // MediaStageBar retires the old write target and resumes tagging when the next one is ready.
        Assert.False(editor.IsOpen);
        Assert.Equal(QuickTagPopoverCloseReason.Replaced, editor.Reason);
        Assert.Equal(index + 1, media.PreviewIndex);
        await WaitForFlyoutAsync();
        QuickTagPopover resumed = QuickTagPopover.Current!;
        Assert.NotSame(editor, resumed);
        Assert.Same(stageRate, resumed.Anchor);
        GalleryEntry next = Assert.IsType<GalleryEntry>(media.SelectedItem);
        Assert.Equal(next.Asset.OriginalFileName ?? Path.GetFileName(next.Asset.Path), resumed.Surface!.TargetLabel);
        // A late event from the retired editor must not write to either file.
        FavoriteAssetKey nextKey = FavoriteAssetKey.From(next.Key.Thread, next.Asset);
        Assert.NotEqual(previousKey, nextKey);
        int? nextRating = window.SessionHost.GetMediaRating(nextKey);
        previousRating.RequestRating(Enumerable.Range(1, 5).First(value => value != originalRating && value != nextRating));
        await editor.DecisionWrite;
        Assert.Equal(originalRating, window.SessionHost.GetMediaRating(previousKey));
        Assert.Equal(nextRating, window.SessionHost.GetMediaRating(nextKey));
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => QuickTagPopover.Current == null, "the dismissed replacement flyout");

        Assert.True(stage.Focus());
        Press(window, Key.T, OperatingSystem.IsMacOS() ? KeyModifiers.Meta | KeyModifiers.Shift : KeyModifiers.Control | KeyModifiers.Shift);
        await WaitForFlyoutAsync();
        Assert.Same(stageRate, QuickTagPopover.Current!.Anchor);
        Assert.Equal(PlacementMode.Custom, QuickTagPopover.Current.Flyout.Placement);
        DockedMediaFlyoutTests.AssertDockPopup(QuickTagPopover.Current.Frame, stageRate, popupArea, null,
            window.SessionHost.Config.TagDock.FlyoutWidth, extendOutsideDock: true);
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => QuickTagPopover.Current == null, "the dismissed flyout");
        GalleryEntry mediaEntry = Assert.IsType<GalleryEntry>(media.SelectedItem);
        await CheckWritesAsync(mediaEntry, stageRate, stage, "downloads-media");
        await ClickStageControlAsync(window, downloads, stageRate);
        await WaitForFlyoutAsync();
        Assert.Same(stageRate, QuickTagPopover.Current!.Anchor);
        Assert.Equal(PlacementMode.Custom, QuickTagPopover.Current.Flyout.Placement);
        DockedMediaFlyoutTests.AssertDockPopup(QuickTagPopover.Current.Frame, stageRate, popupArea, null,
            window.SessionHost.Config.TagDock.FlyoutWidth, extendOutsideDock: true);
        QuickTagPopover open = QuickTagPopover.Current!;
        if (placement == ThreadPreviewPlacement.Auto)
        {
            Press(window, Key.Escape);
            AssertNoEditor(bar);
            cycles.AssertNoCycles("Narrow Downloads rating flyout");
            return;
        }
        await open.MetadataTask;
        Assert.True(window.TryRunDownloadsDockPlacement(bottom ? MediaPanelKeys.PlacementRightCommandId : MediaPanelKeys.PlacementBottomCommandId));
        downloads.Layout();
        downloads.Layout();
        // The overlay host moves the open popup on the render tick after the dock's layout.
        ContextGestures.CommitRender(window);
        Assert.Equal(bottom ? 0 : 2, Grid.GetRow(inspector));
        Assert.Same(open, QuickTagPopover.Current);
        Assert.True(open.IsOpen && open.Surface?.IsKeyboardFocusWithin == true);
        Assert.Same(stageRate, open.Anchor);
        DockedMediaFlyoutTests.AssertDockPopup(open.Frame, stageRate, popupArea, null,
            window.SessionHost.Config.TagDock.FlyoutWidth, extendOutsideDock: true);
        Press(window, Key.Escape);
        AssertNoEditor(bar);
        cycles.AssertNoCycles("Downloads Media rating flyout");

        Task CheckWritesAsync(GalleryEntry entry, Button star, Control focus, string prefix) =>
            DockedMediaFlyoutTests.CheckWritesAsync(window.SessionHost, Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry)),
                FavoriteAssetKey.From(entry.Key.Thread, entry.Asset), star, focus, prefix);

        Task WaitForFlyoutAsync() => UntilAsync(downloads,
            () => QuickTagPopover.Current is { IsOpen: true, Surface: { IsKeyboardFocusWithin: true } }
                && QuickTagPopover.Current.Frame.GetVisualDescendants().OfType<MediaColorLabelEditor>().Any(),
            "the shared rating and tag flyout with the color label");
        void AssertNoEditor(MediaStageBar? activeBar = null)
        {
            Assert.DoesNotContain(inspector.GetVisualDescendants().OfType<Control>(), control =>
                control.IsEffectivelyVisible && control is QuickTagSurface or GalleryDecisionRow);
            var colors = inspector.GetVisualDescendants().OfType<MediaColorLabelEditor>()
                .Where(control => control.IsEffectivelyVisible && control.Opacity > 0 && control.Bounds.Width > 0);
            if (activeBar == null)
            {
                Assert.Empty(colors);
                return;
            }
            MediaColorLabelEditor dot = Assert.IsType<MediaColorLabelEditor>(activeBar.DirectColorEditor);
            Assert.False(dot.Flyout!.IsOpen);
            if (activeBar.IsOverflowed(MediaStageSlot.ColorLabel))
            {
                Assert.Empty(colors);
                Assert.False(dot.IsHitTestVisible);
                return;
            }
            Assert.Same(dot, Assert.Single(colors));
            Assert.True(OnBar(activeBar, dot));
            Assert.Equal(new Size(DockStageMetrics.CompactControl, WorkspaceMetrics.InputHeight), dot.Bounds.Size);
            Assert.Equal(new Size(11, 11), Assert.IsType<Avalonia.Controls.Shapes.Ellipse>(dot.Content).Bounds.Size);
            Assert.True(new Rect(activeBar.Bounds.Size).Contains(StageBoundsIn(dot, activeBar)));
        }
    }, configure: config =>
    {
        config.ThreadPreviewPlacement = placement;
        config.InspectorSplitFacts = true;
        config.DownloadsInspectorDockWidth = 880;
        config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        config.InspectorSplitMode = InspectorSplitMode.On;
    }, bindTags: true);

    [Fact]
    public Task WideRightDockPlacesStageOnRightMirrorsOrderAndDividerAndPreservesVideoAcrossRedock() =>
        RunAsync(async (window, downloads, _) =>
        {
            using DockLayoutCycleProbe cycles = new();
            string profile = window.SessionHost.ProfileDirectory;
            window.PlatformImpl!.Resize(new Size(1920, 920), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            downloads.SelectInspectorTab("InspectorMediaTab");
            Border dock = downloads.Find<Border>("WorkspaceInspector");
            Grid mediaContent = downloads.Find<Grid>("InspectorMediaContent");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            PanelResizeGrip grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => Grid.GetRow(dock) == 0 && media.ItemCount == 7,
                "the wide right dock media grid");

            media.SelectAndReveal(2);
            await UntilAsync(downloads, () => window.InspectorMediaStage is { Shown: not null }
                && stageHost.IsEffectivelyVisible && grip.IsEffectivelyVisible
                && stageHost.Bounds.Width > 0 && media.Bounds.Width > 0,
                "the wide right dock stage beside the grid");
            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);

            // Wide right dock (>= 640 DIP): grid on the left (Col 0), divider (Col 1), stage on the right (Col 2).
            Assert.Equal(0, Grid.GetRow(media));
            Assert.Equal(0, Grid.GetColumn(media));
            Assert.Equal(0, Grid.GetRow(grip));
            Assert.Equal(1, Grid.GetColumn(grip));
            Assert.Equal(0, Grid.GetRow(stageHost));
            Assert.Equal(2, Grid.GetColumn(stageHost));
            Assert.Equal(Orientation.Vertical, grip.Orientation);
            Rect mediaRightBounds = BoundsIn(media, mediaContent);
            Rect gripRightBounds = BoundsIn(grip, mediaContent);
            Rect stageRightBounds = BoundsIn(stageHost, mediaContent);
            Assert.True(stageRightBounds.X > mediaRightBounds.X,
                $"Expected stage to the right of grid in wide right dock: stage={stageRightBounds}, grid={mediaRightBounds}");
            Assert.True(mediaRightBounds.Right <= gripRightBounds.Left + 1 && gripRightBounds.Right <= stageRightBounds.Left + 1,
                $"Grid, divider and stage overlapped in wide right dock: grid={mediaRightBounds}, grip={gripRightBounds}, stage={stageRightBounds}");

            // Children, screenreader (AutomationPeer) and Tab order follow left-to-right: grid -> grip -> stage.
            Assert.Equal(new Control[] { media, grip, stageHost }, mediaContent.Children.ToArray());
            AutomationPeer contentPeer = ControlAutomationPeer.CreatePeerForElement(mediaContent);
            AutomationPeer mediaPeer = ControlAutomationPeer.CreatePeerForElement(media);
            AutomationPeer gripPeer = ControlAutomationPeer.CreatePeerForElement(grip);
            AutomationPeer stageHostPeer = ControlAutomationPeer.CreatePeerForElement(stageHost);
            Assert.Equal(new[] { mediaPeer, gripPeer, stageHostPeer }, contentPeer.GetChildren().ToArray());

            await UntilAsync(downloads, () => media.ContainerFromIndex(2) is ListBoxItem { IsEffectivelyVisible: true },
                "the selected tile for right-dock tab order");
            ListBoxItem selectedTile = Assert.IsType<ListBoxItem>(media.ContainerFromIndex(2));
            Assert.True(selectedTile.Focus(NavigationMethod.Tab));
            Press(window, Key.Tab);
            Assert.True(grip.IsFocused, "Tab from the left-side grid did not move to the divider.");
            Press(window, Key.Tab);
            Assert.True(stageHost.IsKeyboardFocusWithin, "Tab from the divider did not enter the right-side stage.");

            // Left/Right arrows on the stage still step to the previous/next medium.
            Assert.True(stage.Focus());
            Press(window, Key.Right);
            Assert.Equal(3, media.PreviewIndex);
            Press(window, Key.Left);
            Assert.Equal(2, media.PreviewIndex);

            // Stored InspectorStageRightPercent controls the stage column (Col 2), and divider keys/drag act in the visible direction.
            Assert.Equal(Config.InspectorStageRightPercentDefault, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            Assert.Equal(100 - Config.InspectorStageRightPercentDefault, mediaContent.ColumnDefinitions[0].Width.Value, 0);
            double initialStageWidth = stageHost.Bounds.Width;

            Assert.True(grip.Focus(NavigationMethod.Tab));
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            int rightStep = StageKeyStep(mediaContent.Bounds.Width);
            int expectedWider = Config.InspectorStageRightPercentDefault + 2 * rightStep;
            Assert.Equal(expectedWider, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            Assert.Equal(100 - expectedWider, mediaContent.ColumnDefinitions[0].Width.Value, 0);
            await UntilAsync(downloads, () => stageHost.Bounds.Width > initialStageWidth,
                "the widened right-side stage after Left arrow");
            await UntilSavedAsync(downloads, profile, saved => saved.InspectorStageRightPercent == expectedWider,
                "the persisted widened right stage share");

            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            int expectedNarrower = expectedWider - 3 * rightStep;
            Assert.Equal(expectedNarrower, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            await UntilAsync(downloads, () => stageHost.Bounds.Width < initialStageWidth,
                "the narrowed right-side stage after Right arrow");

            double beforeDragWidth = stageHost.Bounds.Width;
            grip.ResizeStarted!();
            grip.ResizeMoved!(-100);
            grip.ResizeCompleted!();
            downloads.Layout();
            Assert.True(stageHost.Bounds.Width > beforeDragWidth, "Dragging left must widen the right-side stage.");
            Assert.True(window.SessionHost.Config.InspectorStageRightPercent > expectedNarrower);

            double afterLeftDragWidth = stageHost.Bounds.Width;
            int afterLeftDragPercent = window.SessionHost.Config.InspectorStageRightPercent;
            grip.ResizeStarted!();
            grip.ResizeMoved!(100);
            grip.ResizeCompleted!();
            downloads.Layout();
            Assert.True(stageHost.Bounds.Width < afterLeftDragWidth, "Dragging right must narrow the right-side stage.");
            Assert.True(window.SessionHost.Config.InspectorStageRightPercent < afterLeftDragPercent);

            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home });
            Assert.Equal(Config.InspectorStagePercentMaximum, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End });
            Assert.Equal(Config.InspectorStagePercentMinimum, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Equal(Config.InspectorStageRightPercentDefault, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            downloads.Layout();

            // Start video playback, scroll the grid, focus the stage, and switch right -> bottom -> right without recreation.
            GalleryEntry videoEntry = Assert.Single(media.Items.OfType<GalleryEntry>(), entry => entry.Kind == SavedMediaKind.Video);
            media.SelectedItem = videoEntry;
            await UntilAsync(downloads, () => window.InspectorMediaStageVideo?.Player is { IsPlaybackRequested: true, CanSeekNow: true },
                "the playing video on the right-side stage");
            GalleryVideoPlayer player = Assert.IsType<GalleryVideoPlayer>(window.InspectorMediaStageVideo!.Player);

            ScrollViewer viewer = media.GetVisualDescendants().OfType<ScrollViewer>().Single();
            await UntilAsync(downloads, () => viewer.Extent.Height > viewer.Viewport.Height + 200,
                "scrollable vertical extent in the wide right dock");
            viewer.Offset = new Vector(0, Math.Min(560, viewer.Extent.Height - viewer.Viewport.Height));
            downloads.Layout();
            Assert.True(viewer.Offset.Y > 100);

            int stageDetaches = 0, gridDetaches = 0;
            stage.DetachedFromVisualTree += (_, _) => stageDetaches++;
            media.DetachedFromVisualTree += (_, _) => gridDetaches++;
            Assert.True(stage.Focus(NavigationMethod.Tab));

            // The stage stays on the right as the dock moves below the list.
            window.PlatformImpl!.Resize(new Size(950, 920), WindowResizeReason.User);
            await UntilAsync(downloads, () => Grid.GetRow(dock) == 2 && stageHost.IsEffectivelyVisible
                && Grid.GetColumn(stageHost) == 2 && Grid.GetColumn(media) == 0,
                "the bottom dock showing the grid on the left and stage on the right");
            Assert.True(BoundsIn(stageHost, mediaContent).X > BoundsIn(media, mediaContent).X);
            Assert.Equal(new Control[] { media, grip, stageHost }, mediaContent.Children.ToArray());
            Assert.Equal(new[] { mediaPeer, gripPeer, stageHostPeer }, contentPeer.GetChildren().ToArray());
            Assert.Equal(Config.InspectorStageBottomPercentDefault, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            Assert.Same(stage, window.InspectorMediaStage);
            Assert.Same(player, window.InspectorMediaStageVideo.Player);
            Assert.True(player.IsPlaybackRequested);
            Assert.Same(videoEntry, media.PreviewSelection);
            Assert.True(stage.IsFocused);
            Assert.True(viewer.Offset.Y > 0, "Switching right -> bottom reset the grid scroll position.");
            Assert.Equal(0, stageDetaches);
            Assert.Equal(0, gridDetaches);
            cycles.AssertNoCycles("Downloads media stage right -> bottom");

            Assert.True(grip.Focus(NavigationMethod.Tab));
            Press(window, Key.Tab);
            Assert.True(stageHost.IsKeyboardFocusWithin, "Tab from the bottom-dock divider did not enter the stage.");
            Assert.True(grip.Focus(NavigationMethod.Tab));
            Press(window, Key.Tab, KeyModifiers.Shift);
            Assert.True(media.IsKeyboardFocusWithin, "Shift+Tab from the bottom-dock divider did not enter the grid.");

            Assert.True(grip.Focus(NavigationMethod.Tab));
            double initialBottomStageWidth = stageHost.Bounds.Width;
            int bottomStep = StageKeyStep(mediaContent.Bounds.Width);
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            Assert.Equal(Config.InspectorStageBottomPercentDefault - bottomStep, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            await UntilAsync(downloads, () => stageHost.Bounds.Width < initialBottomStageWidth,
                "the narrowed bottom-dock stage after Right arrow");
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            Assert.Equal(Config.InspectorStageBottomPercentDefault + bottomStep, mediaContent.ColumnDefinitions[2].Width.Value, 0);
            await UntilAsync(downloads, () => stageHost.Bounds.Width > initialBottomStageWidth,
                "the widened bottom-dock stage after Left arrow");
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            downloads.Layout();

            // Switch back to wide right dock: stage returns to the right (X > grid X), keeping video, selection, scroll and focus.
            Assert.True(stage.Focus(NavigationMethod.Tab));
            window.PlatformImpl!.Resize(new Size(1920, 920), WindowResizeReason.User);
            await UntilAsync(downloads, () => Grid.GetRow(dock) == 0 && stageHost.IsEffectivelyVisible
                && Grid.GetColumn(media) == 0 && Grid.GetColumn(stageHost) == 2,
                "the wide right dock restored with stage on the right");
            Assert.True(BoundsIn(stageHost, mediaContent).X > BoundsIn(media, mediaContent).X);
            Assert.Equal(new Control[] { media, grip, stageHost }, mediaContent.Children.ToArray());
            Assert.Equal(new[] { mediaPeer, gripPeer, stageHostPeer }, contentPeer.GetChildren().ToArray());
            Assert.Same(stage, window.InspectorMediaStage);
            Assert.Same(player, window.InspectorMediaStageVideo.Player);
            Assert.True(player.IsPlaybackRequested);
            Assert.Same(videoEntry, media.PreviewSelection);
            Assert.True(stage.IsFocused);
            Assert.True(viewer.Offset.Y > 0, "Switching bottom -> right reset the grid scroll position.");
            Assert.Equal(0, stageDetaches);
            Assert.Equal(0, gridDetaches);
            cycles.AssertNoCycles("Downloads media stage bottom -> right");

            // Narrow right dock (< 640 DIP) stays stacked with the stage above the grid.
            downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2].Width = new GridLength(480);
            await UntilAsync(downloads, () => grip.Orientation == Orientation.Horizontal
                && Grid.GetRow(stageHost) == 0 && Grid.GetRow(media) == 2
                && Grid.GetColumn(stageHost) == 0 && Grid.GetColumn(media) == 0,
                "the narrow right dock stacked with stage above grid");
            Assert.True(BoundsIn(stageHost, mediaContent).Y < BoundsIn(media, mediaContent).Y);
            Assert.Equal(new Control[] { stageHost, grip, media }, mediaContent.Children.ToArray());
            Assert.Equal(new[] { stageHostPeer, gripPeer, mediaPeer }, contentPeer.GetChildren().ToArray());
            Assert.Same(stage, window.InspectorMediaStage);
            Assert.Same(player, window.InspectorMediaStageVideo.Player);
            Assert.Equal(0, stageDetaches);
            Assert.Equal(0, gridDetaches);

            static Rect BoundsIn(Control child, Control parent) =>
                new(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);
        }, videoOnNewestPost: true, extraMedia: true, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
            config.DownloadsInspectorDockWidth = 880;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.Animations = MotionPolicy.On;
            config.InspectorTileMinimumEdge = 220;
            config.InspectorTileMaximumEdge = 260;
        });

    [Fact]
    public Task WideRightDockPlacesTheStageOutsideInPostsAndMedia() => RunAsync(async (window, downloads, recent) =>
    {
        using DockLayoutCycleProbe cycles = new();
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
        downloads.CallWindow("OpenWorkspaceDetails");
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the wide Posts split");
        var dock = downloads.Find<Border>("WorkspaceInspector");
        Assert.Equal(2, Grid.GetColumn(dock));
        Assert.Equal(0, Grid.GetRow(dock));
        Assert.Equal(1000, dock.Bounds.Width, 0);

        Assert.True(recent.TryRevealPost("104"));
        await UntilAsync(downloads, () => window.InspectorSplitMedia.Shown != null, "the Posts stage picture");
        var postsGrip = downloads.Find<PanelResizeGrip>("InspectorSplitGrip");
        var postsStage = downloads.Find<Grid>("InspectorSplitPane");
        var postsListHost = downloads.Find<Grid>("InspectorPostListHost");
        Assert.False(window.InspectorSplitStacked);
        Assert.Equal(Orientation.Vertical, postsGrip.Orientation);
        AssertOrder(postsListHost, postsGrip, postsStage);
        double postsStageWidth = postsStage.Bounds.Width;
        int rightShare = window.SessionHost.Config.InspectorStageRightPercent;
        int postsShare = window.SessionHost.Config.InspectorSplitPostsPercent;
        postsGrip.ResizeStarted!();
        postsGrip.ResizeMoved!(-72);
        postsGrip.ResizeCompleted!();
        await UntilAsync(downloads, () => postsStage.Bounds.Width > postsStageWidth, "dragging left to widen the Posts stage");
        Assert.True(window.SessionHost.Config.InspectorStageRightPercent > rightShare);
        Assert.True(window.SessionHost.Config.InspectorSplitPostsPercent < postsShare);

        double widerPostsStage = postsStage.Bounds.Width;
        int widerRightShare = window.SessionHost.Config.InspectorStageRightPercent;
        Assert.True(postsGrip.Focus(NavigationMethod.Tab));
        Press(window, Key.Right);
        await UntilAsync(downloads, () => postsStage.Bounds.Width < widerPostsStage, "moving the divider right to narrow the Posts stage");
        int narrowedRightShare = window.SessionHost.Config.InspectorStageRightPercent;
        Assert.True(narrowedRightShare < widerRightShare);
        double finalPostsStageWidth = postsStage.Bounds.Width;

        downloads.SelectInspectorTab("InspectorMediaTab");
        var media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        var mediaStageHost = downloads.Find<Grid>("InspectorMediaStageHost");
        await UntilAsync(downloads, () => media.ItemCount == 6, "the wide Media raster");
        media.SelectAndReveal(2);
        await UntilAsync(downloads, () => window.InspectorMediaStage?.Shown != null && mediaStageHost.Bounds.Width > 0, "the Media stage picture");
        AssertOrder(media, downloads.Find<Control>("InspectorMediaStageGrip"), mediaStageHost);
        Assert.Equal(narrowedRightShare, window.SessionHost.Config.InspectorStageRightPercent);
        Assert.Equal(finalPostsStageWidth, mediaStageHost.Bounds.Width, 1d);
        cycles.AssertNoCycles("Downloads wide right dock in Posts and Media");

        static void AssertOrder(Control list, Control grip, Control stage)
        {
            Assert.True(list.IsEffectivelyVisible && grip.IsEffectivelyVisible && stage.IsEffectivelyVisible);
            Assert.True(list.Bounds.Width > 0 && grip.Bounds.Width > 0 && stage.Bounds.Width > 0);
            Assert.True(list.Bounds.Right <= grip.Bounds.Left && grip.Bounds.Right <= stage.Bounds.Left);
        }
    }, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        config.DownloadsInspectorDockWidth = 1000;
    });

    [Fact]
    public Task WideLeftDockStacksPostsStageInsteadOfPlacingItOnTheWrongSide() => RunAsync(async (window, downloads, recent) =>
    {
        using DockLayoutCycleProbe cycles = new();
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
        downloads.CallWindow("OpenWorkspaceDetails");
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the wide left Posts split");
        var dock = downloads.Find<Border>("WorkspaceInspector");
        Assert.Equal(0, Grid.GetColumn(dock));
        Assert.Equal(0, Grid.GetRow(dock));
        Assert.Equal(1000, dock.Bounds.Width, 0);

        Assert.True(recent.TryRevealPost("104"));
        await UntilAsync(downloads, () => window.InspectorSplitMedia.Shown != null, "the left-dock Posts stage picture");
        var postsGrip = downloads.Find<PanelResizeGrip>("InspectorSplitGrip");
        var postsStage = downloads.Find<Grid>("InspectorSplitPane");
        var postsListHost = downloads.Find<Grid>("InspectorPostListHost");
        Assert.True(window.InspectorSplitStacked);
        Assert.Equal(Orientation.Horizontal, postsGrip.Orientation);
        Assert.Equal(0, Grid.GetColumn(postsStage));
        Assert.Equal(0, Grid.GetRow(postsStage));
        Assert.True(postsStage.Bounds.Bottom <= postsGrip.Bounds.Top + 1 && postsGrip.Bounds.Bottom <= postsListHost.Bounds.Top + 1);
        cycles.AssertNoCycles("Downloads wide left dock Posts split");
    }, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Left;
        config.DownloadsInspectorDockWidth = 1000;
    });

    [Fact]
    public Task OrientationSwitchDuringPostsSplitDragCancelsGestureAndPreservesBothShares() => RunAsync(async (window, downloads, recent) =>
    {
        string profile = window.SessionHost.ProfileDirectory;
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
        downloads.CallWindow("OpenWorkspaceDetails");
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the right-dock Posts split");
        Assert.True(recent.TryRevealPost("104"));
        await UntilAsync(downloads, () => window.InspectorSplitMedia.Shown != null, "the initial Posts stage picture");

        Border dock = downloads.Find<Border>("WorkspaceInspector");
        Grid slot = downloads.Find<Grid>("InspectorPreviewSlot");
        Grid contentGrid = downloads.Find<Grid>("WorkspaceContentGrid");
        PanelResizeGrip postsGrip = downloads.Find<PanelResizeGrip>("InspectorSplitGrip");
        double chrome = dock.Bounds.Width - slot.Bounds.Width;

        async Task SetSlotWidthAsync(double targetSlotWidth)
        {
            contentGrid.ColumnDefinitions[2].Width = new GridLength(targetSlotWidth + chrome);
            downloads.Layout();
            bool expectStacked = targetSlotWidth < Config.InspectorStageRightSideBySideMinimumWidth;
            await UntilAsync(downloads, () => Math.Abs(slot.Bounds.Width - targetSlotWidth) <= 0.5
                && window.InspectorSplitStacked == expectStacked
                && postsGrip.Orientation == (expectStacked ? Orientation.Horizontal : Orientation.Vertical),
                $"Posts split slot width {targetSlotWidth} DIP");
        }

        async Task<Point> WaitForGripHitAsync()
        {
            Point center = default;
            await UntilAsync(downloads, () =>
            {
                ContextGestures.CommitRender(window);
                center = StageBoundsIn(postsGrip, window).Center;
                return window.InputHitTest(center) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(postsGrip);
            }, "the Posts resize grip to accept pointer capture");
            return center;
        }

        // 700 -> 697 -> 700 under pointer capture must permanently cancel the drag and leave both shares intact.
        await SetSlotWidthAsync(700);
        Point start = await WaitForGripHitAsync();
        window.MouseDown(start, MouseButton.Left);
        downloads.Layout();

        await SetSlotWidthAsync(697);
        Point draggedWhileStacked = new(start.X + 48, start.Y + 96);
        window.MouseMove(draggedWhileStacked, RawInputModifiers.LeftMouseButton);
        downloads.Layout();
        Assert.Equal(42, window.SessionHost.Config.InspectorSplitPostsPercent);
        Assert.Equal(58, window.SessionHost.Config.InspectorStageRightPercent);
        Assert.Equal(40, window.SessionHost.Config.InspectorPostsStageStackedPercent);

        await SetSlotWidthAsync(700);
        Point draggedBackBeside = new(start.X - 64, start.Y + 96);
        window.MouseMove(draggedBackBeside, RawInputModifiers.LeftMouseButton);
        window.MouseUp(draggedBackBeside, MouseButton.Left);
        downloads.Layout();
        await window.SessionHost.SaveViewPreferencesAsync(_ => { });
        Config afterRoundTrip = Config.LoadConfig(profile);
        Assert.Equal(42, window.SessionHost.Config.InspectorSplitPostsPercent);
        Assert.Equal(58, window.SessionHost.Config.InspectorStageRightPercent);
        Assert.Equal(40, window.SessionHost.Config.InspectorPostsStageStackedPercent);
        Assert.Equal(42, afterRoundTrip.InspectorSplitPostsPercent);
        Assert.Equal(58, afterRoundTrip.InspectorStageRightPercent);
        Assert.Equal(40, afterRoundTrip.InspectorPostsStageStackedPercent);

        // Releasing directly at 697 DIP after starting beside at 700 DIP must not copy 58% into the stacked height.
        Point secondStart = await WaitForGripHitAsync();
        window.MouseDown(secondStart, MouseButton.Left);
        downloads.Layout();
        await SetSlotWidthAsync(697);
        window.MouseUp(secondStart, MouseButton.Left);
        downloads.Layout();
        await window.SessionHost.SaveViewPreferencesAsync(_ => { });
        Config afterStackedRelease = Config.LoadConfig(profile);
        Assert.Equal(42, window.SessionHost.Config.InspectorSplitPostsPercent);
        Assert.Equal(58, window.SessionHost.Config.InspectorStageRightPercent);
        Assert.Equal(40, window.SessionHost.Config.InspectorPostsStageStackedPercent);
        Assert.Equal(42, afterStackedRelease.InspectorSplitPostsPercent);
        Assert.Equal(58, afterStackedRelease.InspectorStageRightPercent);
        Assert.Equal(40, afterStackedRelease.InspectorPostsStageStackedPercent);
    }, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        config.DownloadsInspectorDockWidth = 720;
        config.InspectorSplitMode = InspectorSplitMode.On;
        config.InspectorSplitPostsPercent = 42;
        config.InspectorStageRightPercent = 58;
        config.InspectorPostsStageStackedPercent = 40;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SideBySideArrowKeysFollowActualGripPositionAtMinimumAndNarrowWidths(bool mediaTab) =>
        RunAsync(async (window, downloads, recent) =>
        {
            string profile = window.SessionHost.ProfileDirectory;
            window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");

            PanelResizeGrip grip;
            Control container;
            if (mediaTab)
            {
                downloads.SelectInspectorTab("InspectorMediaTab");
                InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
                Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
                await UntilAsync(downloads, () => media.ItemCount == 6, "the Downloads media grid");
                media.SelectAndReveal(2);
                await UntilAsync(downloads, () => window.InspectorMediaStage?.Shown != null && stageHost.IsEffectivelyVisible,
                    "the Media stage picture");
                grip = downloads.Find<PanelResizeGrip>("InspectorMediaStageGrip");
                container = downloads.Find<Grid>("InspectorMediaContent");
            }
            else
            {
                await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the right-dock Posts split");
                Assert.True(recent.TryRevealPost("104"));
                await UntilAsync(downloads, () => window.InspectorSplitMedia.Shown != null, "the Posts stage picture");
                grip = downloads.Find<PanelResizeGrip>("InspectorSplitGrip");
                container = downloads.Find<Grid>("InspectorRecentPosts");
            }

            Border dock = downloads.Find<Border>("WorkspaceInspector");
            Grid slot = downloads.Find<Grid>("InspectorPreviewSlot");
            Grid contentGrid = downloads.Find<Grid>("WorkspaceContentGrid");
            double chrome = dock.Bounds.Width - slot.Bounds.Width;

            async Task SetSlotWidthAsync(double targetSlotWidth)
            {
                contentGrid.ColumnDefinitions[2].Width = new GridLength(targetSlotWidth + chrome);
                downloads.Layout();
                await UntilAsync(downloads, () => Math.Abs(slot.Bounds.Width - targetSlotWidth) <= 0.5
                    && Math.Abs(container.Bounds.Width - targetSlotWidth) <= 0.5
                    && grip.Orientation == Orientation.Vertical,
                    $"side-by-side slot width {targetSlotWidth} DIP");
            }

            double GripLeft() => StageBoundsIn(grip, container).Left;

            // At 698 DIP there is zero movable room (320 + 18 + 360 = 698): movement keys must neither move nor save.
            await SetSlotWidthAsync(698);
            double lockedLeft = GripLeft();
            Assert.Equal(ThreadPreviewRules.SplitPostsMinimum, lockedLeft, 1d);
            Assert.True(grip.Focus(NavigationMethod.Tab));
            foreach (Key key in new[] { Key.Right, Key.Left, Key.Home, Key.End })
                grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            downloads.Layout();
            await window.SessionHost.SaveViewPreferencesAsync(_ => { });
            Assert.Equal(lockedLeft, GripLeft(), 0.5);
            Assert.Equal(58, window.SessionHost.Config.InspectorStageRightPercent);
            Assert.Equal(42, window.SessionHost.Config.InspectorSplitPostsPercent);
            Config savedAt698 = Config.LoadConfig(profile);
            Assert.Equal(58, savedAt698.InspectorStageRightPercent);
            Assert.Equal(42, savedAt698.InspectorSplitPostsPercent);

            // At 720 DIP (span = 702), 42% posts (294.84) is clamped to 320 with 22 DIP of room to the right.
            await SetSlotWidthAsync(720);
            double clampedLeft = GripLeft();
            Assert.Equal(ThreadPreviewRules.SplitPostsMinimum, clampedLeft, 1d);
            Assert.True(grip.Focus(NavigationMethod.Tab));

            // Pushing further left into the 320 DIP minimum wall must neither move nor save.
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            downloads.Layout();
            await window.SessionHost.SaveViewPreferencesAsync(_ => { });
            Assert.Equal(clampedLeft, GripLeft(), 0.5);
            Assert.Equal(58, window.SessionHost.Config.InspectorStageRightPercent);
            Assert.Equal(42, window.SessionHost.Config.InspectorSplitPostsPercent);
            Assert.Equal(58, Config.LoadConfig(profile).InspectorStageRightPercent);

            // One Right press must immediately move the visible grip from 320 DIP and persist the matching share.
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            downloads.Layout();
            await window.SessionHost.SaveViewPreferencesAsync(_ => { });
            double afterFirstRight = GripLeft();
            Assert.True(afterFirstRight > clampedLeft + 4,
                $"Expected first Right press at 720 DIP to move the visible grip past {clampedLeft}, got {afterFirstRight}.");
            int firstRightStagePercent = window.SessionHost.Config.InspectorStageRightPercent;
            Assert.Equal(53, firstRightStagePercent);
            Assert.Equal(47, window.SessionHost.Config.InspectorSplitPostsPercent);
            Assert.Equal(firstRightStagePercent, Config.LoadConfig(profile).InspectorStageRightPercent);

            // Reaching the right limit (342 DIP) must stop saving on further Right presses.
            for (int step = 0; step < 5; step++)
                grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            downloads.Layout();
            await window.SessionHost.SaveViewPreferencesAsync(_ => { });
            double atRightWall = GripLeft();
            int rightWallStagePercent = window.SessionHost.Config.InspectorStageRightPercent;
            int rightWallPostsPercent = window.SessionHost.Config.InspectorSplitPostsPercent;
            Assert.Equal(720 - DetailsDockRules.Grip - ThreadPreviewRules.SplitMediaMinimum, atRightWall, 1d);

            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            downloads.Layout();
            await window.SessionHost.SaveViewPreferencesAsync(_ => { });
            Assert.Equal(atRightWall, GripLeft(), 0.5);
            Assert.Equal(rightWallStagePercent, window.SessionHost.Config.InspectorStageRightPercent);
            Assert.Equal(rightWallPostsPercent, window.SessionHost.Config.InspectorSplitPostsPercent);
            Assert.Equal(rightWallStagePercent, Config.LoadConfig(profile).InspectorStageRightPercent);
        }, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            config.DownloadsInspectorDockWidth = 720;
            config.InspectorSplitMode = InspectorSplitMode.On;
            config.InspectorSplitPostsPercent = 42;
            config.InspectorStageRightPercent = 58;
        });

    [Theory]
    [InlineData(ThreadPreviewPlacement.Right)]
    [InlineData(ThreadPreviewPlacement.Bottom)]
    public Task SplitPostSelectionKeepsThumbnailsAndRowGeometry(ThreadPreviewPlacement placement) =>
        RunAsync(async (window, downloads, recent) =>
        {
            window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6
                && new[] { "43", "105", "104", "103" }.All(id => recent.ContainerFromIndex(Index(recent, id)) is ListBoxItem),
                "the post rows beside the Downloads stage");
            Assert.Equal(placement == ThreadPreviewPlacement.Bottom ? 2 : 0,
                Grid.GetRow(downloads.Find<Border>("WorkspaceInspector")));

            Assert.True(recent.TryRevealPost("105"));
            await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Post?.PostId == "105"
                && window.InspectorSplitMedia is { IsEffectivelyVisible: true, Shown: not null }, "the initial Posts stage");
            ListBoxItem[] rows = [Row(recent, "43"), Row(recent, "105"), Row(recent, "104"), Row(recent, "103")];
            Border[] thumbnails = rows.Skip(1).Take(2).Select(Thumbnail).ToArray();
            await UntilAsync(downloads, () => thumbnails.All(thumbnail => ThumbnailSource(thumbnail) is Bitmap),
                "both visible thumbnails to finish loading");
            var sources = thumbnails.Select(ThumbnailSource).ToArray();
            Rect[] originalRows = rows.Select(row => BoundsIn(row, recent)).ToArray();
            Rect[] originalHeaders = rows.Select(row => BoundsIn(Header(row), recent)).ToArray();
            double[] originalTextLeft = rows.Select(row => BoundsIn(Part<Grid>(row, "RecentPostSummary").Children[1], recent).Left).ToArray();
            using (ScrollWorkProbe work = new())
            {
                foreach (int index in new[] { 2, 1, 2 })
                {
                    ClickPost(rows[index]);
                    Assert.Empty(rows[index].GetVisualDescendants().OfType<PostMediaView>());
                    Assert.DoesNotContain(rows[index].GetVisualDescendants().OfType<ActionLabelRow>(),
                        actions => actions.Name == "RecentPostActions" && actions.IsEffectivelyVisible);
                    Assert.Equal(originalRows[index].Height, rows[index].Bounds.Height, 0);
                    Assert.Equal(originalTextLeft[index], BoundsIn(Part<ReaderBodyTextBlock>(rows[index], "RecentPostText"), recent).Left, 0);
                    for (int earlier = 0; earlier <= index; earlier++)
                    {
                        Assert.Equal(originalRows[earlier].Top, BoundsIn(rows[earlier], recent).Top, 0);
                        Assert.Equal(originalHeaders[earlier].TopLeft, BoundsIn(Header(rows[earlier]), recent).TopLeft);
                    }
                    Assert.All(thumbnails, thumbnail => Assert.True(thumbnail.IsEffectivelyVisible));
                    Assert.Equal(default(Thickness), thumbnails[index - 1].FindAncestorOfType<Border>()!.BorderThickness);
                    for (int image = 0; image < thumbnails.Length; image++)
                        Assert.Same(sources[image], ThumbnailSource(thumbnails[image]));
                }
                Assert.Equal(0, work[ScrollWorkProbe.Phase.ThumbnailRequest].Calls);
            }

            ListBoxItem textOnly = rows[3];
            ClickPost(textOnly);
            Assert.False(Thumbnail(textOnly).IsEffectivelyVisible);
            Assert.False(window.InspectorSplitMedia.IsEffectivelyVisible);
            ActionLabelRow actions = Part<ActionLabelRow>(textOnly, "RecentPostActions");
            Assert.True(actions.IsEffectivelyVisible);
            ReaderBodyTextBlock body = Part<ReaderBodyTextBlock>(textOnly, "RecentPostText");
            Assert.True(body.IsEffectivelyVisible);
            Assert.Equal(WorkspaceMetrics.InputHeight, actions.Bounds.Height, 0);
            Assert.Equal(WorkspaceMetrics.Space8, BoundsIn(actions, textOnly).Top - BoundsIn(body, textOnly).Bottom, 0);
            Assert.Equal(textOnly.Padding.Bottom + textOnly.BorderThickness.Bottom,
                textOnly.Bounds.Height - BoundsIn(actions, textOnly).Bottom, 0);

            void ClickPost(ListBoxItem row)
            {
                TextBlock header = Header(row);
                Point point = header.TranslatePoint(new Point(8, header.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                downloads.Layout();
                Assert.True(row.IsSelected);
            }

            static Rect BoundsIn(Control control, Control target) => new(control.TranslatePoint(default, target)!.Value, control.Bounds.Size);
            static TextBlock Header(ListBoxItem row) => row.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Classes.Contains("inspector-recent-meta"));
            static Bitmap? ThumbnailSource(Border thumbnail) => (thumbnail.Background as Avalonia.Media.ImageBrush)?.Source as Bitmap;
        }, configure: config =>
        {
            config.ThreadPreviewPlacement = placement;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.DownloadsInspectorDockWidth = 1000;
            config.InspectorSplitMode = InspectorSplitMode.On;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DownloadsVideoStageUsesThePictureAndPlayButtonForDifferentActions(bool mediaTab) =>
        RunAsync(async (window, downloads, recent) =>
        {
            window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            if (mediaTab)
            {
                downloads.SelectInspectorTab("InspectorMediaTab");
                InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
                await UntilAsync(downloads, () => media.ItemCount == 6, "the Downloads media grid", milliseconds: BooruTestSupport.SlowCiWaitMs);
                media.SelectedItem = Assert.Single(media.Items.OfType<GalleryEntry>(), entry => entry.Kind == SavedMediaKind.Video);
                await UntilAsync(downloads, () => window.InspectorMediaStage?.Shown != null, "the Media stage poster", milliseconds: BooruTestSupport.SlowCiWaitMs);
            }
            else
            {
                await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the split post list", milliseconds: BooruTestSupport.SlowCiWaitMs);
                Assert.True(recent.TryRevealPost("105"));
                await UntilAsync(downloads, () => window.InspectorSplitMedia.Shown != null, "the Posts stage poster", milliseconds: BooruTestSupport.SlowCiWaitMs);
            }
            ReaderMediaSidebar stage = mediaTab ? window.InspectorMediaStage! : window.InspectorSplitMedia;
            ReaderInlineVideoSlot slot = mediaTab ? window.InspectorMediaStageVideo! : window.InspectorSplitVideo;
            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
            Assert.Equal(Texts.T("detail.stageVideoHint"), AutomationProperties.GetHelpText(slot.Activator));
            Assert.Equal(Texts.T("detail.stageVideoHint"), AutomationProperties.GetHelpText(stage));

            await ClickStageControlAsync(window, downloads, slot.Activator);
            await UntilAsync(downloads, () => slot.Player is { IsPlaybackRequested: true, CanSeekNow: true },
                "direct playback from the center button", milliseconds: BooruTestSupport.SlowCiWaitMs);
            Assert.False(gallery.IsVisible);
            Assert.True(stage.Focus());
            Press(window, Key.Space);
            await UntilAsync(downloads, () => slot.Player?.IsPlaybackRequested == false, "Space to pause the video", milliseconds: BooruTestSupport.SlowCiWaitMs);
            // The player can acknowledge pause while the selected post is still
            // being reconciled. The gallery command needs the current post.
            await UntilAsync(downloads, () => !window.SessionRowsApplying && !stage.IsShowingStalePicture
                && ReferenceEquals(stage, window.FocusManager?.GetFocusedElement()),
                "the focused paused video and the current Downloads selection", milliseconds: BooruTestSupport.SlowCiWaitMs);
            Press(window, Key.Enter);
            await AssertGalleryAndReturn();

            await UntilAsync(downloads, () => stage.Shown != null && !stage.IsShowingStalePicture, "the restored stage picture", milliseconds: BooruTestSupport.SlowCiWaitMs);
            await ClickStagePictureAsync(window, downloads, stage, slot, () => slot.Player ?? (Control)stage.Picture, 0.25);
            await AssertGalleryAndReturn();

            async Task AssertGalleryAndReturn()
            {
                await EscapeVideoGalleryAsync(window, downloads, gallery);
                await UntilAsync(downloads, () => !gallery.IsVisible && gallery.Content == null && stage.IsEffectivelyVisible,
                    "return to the stage after retiring the video", milliseconds: BooruTestSupport.SlowCiWaitMs);
            }
        }, videoOnNewestPost: true, configure: config =>
        {
            config.Animations = MotionPolicy.Off;
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.InspectorSplitMode = InspectorSplitMode.On;
        });

    [Fact]
    public Task SplitRatingAndTagsUseTheFlyoutAndReturnFocusToThePost() => RunAsync(async (window, downloads, recent) =>
    {
        using DockLayoutCycleProbe cycles = new();
        window.PlatformImpl!.Resize(new Size(900, 920), WindowResizeReason.User);
        downloads.CallWindow("OpenWorkspaceDetails");
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the bottom Posts split");
        Assert.True(recent.TryRevealPost("105"));
        ReaderMediaSidebar sidebar = window.InspectorSplitMedia;
        ReaderInlineVideoSlot video = window.InspectorSplitVideo;
        await UntilAsync(downloads, () => video.IsOffered, "the split video");
        await video.PlayAsync();
        await UntilAsync(downloads, () => video.Player is { IsPlaybackRequested: true, CanSeekNow: true }, "the playing video");
        GalleryVideoPlayer player = video.Player!;
        Assert.False(sidebar.UsesHorizontalContentLayout);
        Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Control>(), control =>
            control.IsEffectivelyVisible && (control is QuickTagSurface or MediaColorLabelEditor or GalleryDecisionRow));

        ListBoxItem post = Row(recent, "105");
        Assert.True(post.Focus());
        var selectedPost = Assert.IsType<InspectorRecentPost>(recent.SelectedItem);
        GalleryEntryKey selected = window.InspectorSplitCurrent!.EntryKey;
        Assert.True(sidebar.HeaderRow.IsEffectivelyVisible);
        MediaStageBar splitBar = Assert.Single(downloads.Find<Grid>("InspectorSplitPane").GetVisualDescendants().OfType<MediaStageBar>());
        Button action = Assert.IsType<Button>(splitBar.RateAndTag);
        Assert.Equal("InspectorSplitRateAndTag", action.Name);
        Press(window, Key.M);
        Press(window, Key.D3);
        await UntilAsync(downloads, () => AutomationProperties.GetName(action) is { } name
            && name.Contains(Texts.T("gallery.decision.favorite"), StringComparison.Ordinal)
            && name.Contains(Texts.T("media.rating.value", 3), StringComparison.Ordinal), "the favorite and rating in the toolbar action");
        Assert.True(post.Focus());
        RateAndTagWindowFixture.PressR(window);
        await UntilAsync(downloads, () => QuickTagPopover.Current is { IsOpen: true } current && current.Frame.IsAttachedToVisualTree(),
            "the rating and tag flyout");
        QuickTagPopover popover = QuickTagPopover.Current!;
        Assert.Same(post, popover.Origin);
        Assert.Same(action, popover.Anchor);
        Assert.True(popover.Frame.MaxHeight > splitBar.Bounds.Height);
        Assert.True(player.IsPlaybackRequested);
        MediaColorLabelEditor label = Assert.Single(popover.Frame.GetVisualDescendants().OfType<MediaColorLabelEditor>());
        if (popover.Surface is { } surface)
            Assert.InRange(Math.Abs(surface.Input.Bounds.Width - label.Bounds.Width), 0, 1);

        Press(window, Key.Escape);
        await UntilAsync(downloads, () => QuickTagPopover.Current == null && action.IsFocused, "focus back on the tag action");
        Assert.Equal(selected, window.InspectorSplitCurrent!.EntryKey);
        Assert.True(sidebar.IsEffectivelyVisible);

        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
        await UntilAsync(downloads, () => Grid.GetRow(downloads.Find<Border>("WorkspaceInspector")) == 0 && recent.SplitMode,
            "the same split in the right dock");
        Assert.Same(selectedPost, recent.SelectedItem);
        Assert.Equal(selected, window.InspectorSplitCurrent!.EntryKey);
        Assert.True(action.IsFocused);
        Assert.False(sidebar.UsesHorizontalContentLayout);
        Assert.Same(player, video.Player);
        Assert.True(player.IsPlaybackRequested);
        Press(window, Key.T, OperatingSystem.IsMacOS() ? KeyModifiers.Meta | KeyModifiers.Shift : KeyModifiers.Control | KeyModifiers.Shift);
        await UntilAsync(downloads, () => QuickTagPopover.Current is { IsOpen: true }, "the tag shortcut in the right dock");
        Assert.Same(action, QuickTagPopover.Current!.Anchor);
        Press(window, Key.Escape);
        await UntilAsync(downloads, () => QuickTagPopover.Current == null && post.IsFocused, "focus back in the right dock");
        cycles.AssertNoCycles("Downloads Posts rating flyout");
    }, videoOnNewestPost: true, configure: config =>
    {
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
        config.DownloadsInspectorDockWidth = 880;
        config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        config.InspectorSplitMode = InspectorSplitMode.On;
    });

    [Fact]
    public Task PostsStageIgnoresViewerBackdropInBothModes() => RunAsync(async (window, downloads, recent) =>
    {
        var savedProbe = EffectsEnvironment.ProbeForTests;
        EffectsEnvironment.ProbeForTests = () => EffectsEnvironmentSnapshot.Normal;
        try
        {
            window.RequestedThemeVariant = ThemeVariant.Dark;
            window.PlatformImpl!.Resize(new Size(1380, 900), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the Posts split");
            Assert.True(recent.TryRevealPost("105"));
            ReaderMediaSidebar sidebar = window.InspectorSplitMedia;
            await UntilAsync(downloads, () => sidebar.Shown != null, "the Posts picture");
            Assert.Empty(sidebar.Card.GetVisualDescendants().OfType<ViewerBackdropLayer>());

            await window.SessionHost.SaveViewPreferencesAsync(config => config.ViewerBackdropMode = Config.ViewerBackdropModeBlurredMedia);
            downloads.CallWindow("ConfigureMediaPanel");
            downloads.Layout();
            Assert.Empty(sidebar.Card.GetVisualDescendants().OfType<ViewerBackdropLayer>());
            Assert.NotNull(sidebar.Shown);

            await window.SessionHost.SaveViewPreferencesAsync(config => config.ViewerBackdropMode = Config.ViewerBackdropModeSolid);
            downloads.CallWindow("ConfigureMediaPanel");
            Assert.Empty(sidebar.Card.GetVisualDescendants().OfType<ViewerBackdropLayer>());
            Assert.DoesNotContain(sidebar.Card.GetVisualDescendants().OfType<ViewerBackdropLayer>(), layer => layer.IsVisible);
            Assert.NotNull(sidebar.Shown);
        }
        finally { EffectsEnvironment.ProbeForTests = savedProbe; }
    }, configure: config =>
    {
        config.InspectorSplitMode = InspectorSplitMode.On;
        config.ViewerBackdropMode = Config.ViewerBackdropModeSolid;
    });

    [Fact]
    public Task BottomSplitFillsTheAvailableFrameAndReleasesItOnCollapse() => RunAsync(async (window, downloads, recent) =>
    {
        window.PlatformImpl!.Resize(new Size(1000, 730), WindowResizeReason.User);
        downloads.CallWindow("OpenWorkspaceDetails");
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the wide Posts split");
        Assert.True(recent.TryRevealPost("105"));
        await UntilAsync(downloads, () => window.InspectorSplitMedia.Shown != null, "the split image");
        var pane = downloads.Find<Grid>("InspectorSplitPane");
        ReaderMediaSidebar sidebar = window.InspectorSplitMedia;
        Assert.True(Assert.Single(pane.Children.OfType<MediaStageLayout>()).Horizontal);
        Control frameSlot = Assert.IsAssignableFrom<Control>(sidebar.Frame.GetVisualParent());
        Grid card = Assert.IsType<Grid>(sidebar.Card);
        Assert.True(sidebar.HeaderRow.IsEffectivelyVisible);
        Assert.False(sidebar.VideoRow.IsEffectivelyVisible);
        Assert.False(sidebar.StripVisible);
        double chrome = sidebar.Padding.Top + sidebar.Padding.Bottom
            + sidebar.BorderThickness.Top + sidebar.BorderThickness.Bottom
            + card.Margin.Top + card.Margin.Bottom + card.RowSpacing * (card.RowDefinitions.Count - 1)
            + frameSlot.Margin.Top + frameSlot.Margin.Bottom;
        Assert.Equal(sidebar.Bounds.Height, frameSlot.Bounds.Height + chrome, tolerance: 1);
        Assert.Equal(frameSlot.Bounds.Height, sidebar.Frame.Bounds.Height, tolerance: 1);
        // The shared layout owns the bar, including its compact overlay.
        Assert.Empty(pane.Children.OfType<ActionLabelRow>());
        MediaStageBar actions = AssertSplitBar(pane, sidebar);
        Assert.Equal(DockStageMetrics.CompactBandHeight, actions.Bounds.Height, 0);
        Assert.True(recent.Bounds.Right <= pane.Bounds.Left);
        var collapse = downloads.Find<Button>("DownloadsDetailsCollapse");
        collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        downloads.Layout();
        Assert.False(downloads.Find<Control>("InspectorPreviewSlot").IsEffectivelyVisible);
        Assert.Null(window.InspectorSplitMedia.Shown);
        Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.DownloadsSplit).Leases);
        collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(downloads, () => recent.SplitMode && window.InspectorSplitMedia.Shown != null, "the restored split media");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BottomDetailsReturnsSplitLeasesWhenHiddenOrMinimized(bool minimize) =>
        RunAsync(async (window, downloads, recent) =>
        {
            recent.VideoPosters = new(recent.PreviewGate, (_, _, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new InspectorVideoPoster(new WriteableBitmap(new PixelSize(48, 32), new Vector(96, 96)),
                    TimeSpan.FromSeconds(4)));
            });
            downloads.CallWindow("OpenWorkspaceDetails");
            await UntilAsync(downloads, () => downloads.Find<Grid>("WorkspaceBody").IsVisualAncestorOf(recent)
                && recent.IsEffectivelyVisible && recent.SplitMode && recent.ItemCount == 6,
                "the split in the bottom Downloads details panel");
            Assert.True(recent.TryRevealPost("104"));
            ReaderMediaSidebar sidebar = window.InspectorSplitMedia;
            // r87: the shared Posts stage shows no filmstrip, so only the current picture holds a lease.
            await UntilAsync(downloads, () => sidebar.Shown != null && window.InspectorSplitMediaCount == 3
                && !sidebar.StripVisible && sidebar.StripIndexes.Count == 0, "the split photo without a filmstrip");

            var before = PreviewPixelBudget.Shared.Snapshot(PreviewOwner.DownloadsSplit);
            Assert.True(before.PrimaryBytes > 0);
            Assert.Equal(1, before.Leases);
            if (minimize) window.WindowState = WindowState.Minimized;
            else window.Hide();

            Assert.Null(sidebar.Shown);
            Assert.Empty(sidebar.StripIndexes);
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.DownloadsSplit).Leases);
            await UntilAsync(downloads, () => window.InspectorSplitPreviewGate.Free == ThumbnailDecodeGate.InspectorPostMediaSlots,
                "the split image decode slots to drain");
            _output.WriteLine($"minimized={minimize} primary={before.PrimaryBytes} strip={before.PreviewBytes} hiddenLeases=0");

            if (minimize) window.WindowState = WindowState.Normal;
            else window.Show();
            await UntilAsync(downloads, () => recent.IsEffectivelyVisible && recent.OpenPostId == "104"
                && sidebar.Shown != null && !sidebar.StripVisible && sidebar.StripIndexes.Count == 0
                && PreviewPixelBudget.Shared.Snapshot(PreviewOwner.DownloadsSplit).Leases == 1,
                "the same post and its re-leased picture after restore");
            GalleryEntryKey restored = Assert.IsType<GalleryEntry>(window.InspectorSplitCurrent).EntryKey;
            downloads.SelectInspectorTab("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => sidebar.Shown == null && media.PreviewSelection?.EntryKey == restored
                && window.InspectorMediaStage is { IsEffectivelyVisible: true, Shown: not null, IsShowingStalePicture: false },
                "the Posts picture to release and the same attachment to appear on Media");
            Assert.Null(sidebar.Picture.Source);
            ReaderMediaSidebar mediaStage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
            var usage = PreviewPixelBudget.Shared.Snapshot(PreviewOwner.DownloadsSplit);
            Assert.Equal(1, usage.Leases);
            Assert.Equal(MediaTileThumbnails.BitmapBytes(mediaStage.Shown!), usage.PrimaryBytes);

            downloads.Find<Button>("InspectorCloseButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(downloads, () => !downloads.Find<Border>("WorkspaceInspector").IsEffectivelyVisible
                && sidebar.Shown == null && mediaStage.Shown == null, "both stage pictures to release after closing Details");
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.DownloadsSplit).Leases);
        }, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
            config.InspectorSplitMode = InspectorSplitMode.On;
        }, mixedPost: true);

    [Fact]
    public void TheSplitOffersInlineVideoOnlyWhileTheSavedVideoIsCurrent() => RunAsync(async (window, downloads, recent) =>
    {
        BooruReviewTestPlatform.Resize(window, 1920);
        downloads.CallWindow("OpenWorkspaceDetails");
        downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2].Width = new GridLength(880);
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "posts beside media");
        Assert.True(recent.FocusPosts());
        downloads.Layout();
        Press(window, Key.Down);
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Kind == SavedMediaKind.Video
            && window.InspectorSplitVideo.IsOffered && window.InspectorSplitVideo.Activator.IsEffectivelyVisible, "the inline play control");
        Assert.Null(window.InspectorSplitVideo.Player);
        Assert.True(recent.IsKeyboardFocusWithin);

        Press(window, Key.Down);
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Kind == SavedMediaKind.Image, "the next post’s image");
        Assert.False(window.InspectorSplitVideo.IsOffered);
    }, videoOnNewestPost: true);

    [Theory]
    [InlineData(false, 320)]
    [InlineData(false, 380)]
    [InlineData(true, 320)]
    [InlineData(true, 380)]
    public Task StageGoToPostInNarrowDocksRightAndBottomRevealsPostWithRepliesAndReturnsOnEscape(bool bottom, int dockWidth) =>
        RunAsync(async (window, downloads, recent) =>
        {
            using DockLayoutCycleProbe cycles = new();
            window.PlatformImpl!.Resize(bottom
                ? new Size(dockWidth == 320 ? 590 : 900, 920)
                : new Size(1380, 850), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            if (!bottom)
                downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2].Width = new GridLength(dockWidth);
            downloads.CallWindow("UpdateWorkspaceLayout");

            Border inspector = downloads.Find<Border>("WorkspaceInspector");
            TabControl previewTabs = downloads.Find<TabControl>("InspectorPreviewTabs");
            TabItem postTab = downloads.Find<TabItem>("InspectorPostTab");
            TabItem mediaTab = downloads.Find<TabItem>("InspectorMediaTab");
            InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
            ContentControl reader = downloads.Find<ContentControl>("ReaderHost");
            ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");

            await UntilAsync(downloads, () => Grid.GetRow(inspector) == (bottom ? 2 : 0)
                && (bottom || Math.Abs(inspector.Bounds.Width - dockWidth) <= 1)
                && media.ItemCount == 6,
                "the narrow Downloads media grid");

            int expectedIndex = media.Items.OfType<GalleryEntry>().ToList()
                .FindIndex(entry => entry.Post?.PostId == "102" && entry.Attachment?.Position == 2);
            Assert.True(expectedIndex >= 0);
            GalleryEntry expected = Assert.IsType<GalleryEntry>(media.Items[expectedIndex]);
            media.SelectAndReveal(expectedIndex);
            await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible
                && window.InspectorMediaStage is { IsEffectivelyVisible: true, Shown: not null },
                "the narrow stage showing the second attachment of post 102");

            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
            MediaStageBar bar = StageBarOf(stageHost);
            // r87: "show in thread" is reachable only through "…" (and the picture's menu); the bar has no Reader button.
            Button more = Assert.IsType<Button>(bar.More);
            Assert.True(OnBar(bar, more));
            await ClickStageControlAsync(window, downloads, more);
            MenuItem show = StageMenuItem(Assert.IsType<ContextMenu>(more.ContextMenu), "gallery.show-in-thread");
            Assert.Equal(CommandCatalog.Label("gallery.show-in-thread"), show.Header);
            Assert.True(show.Command!.CanExecute(null));
            show.Command.Execute(null);

            await AssertPostRevealedAndFocusedAsync();
            ListBoxItem postRow = Row(recent, "102");
            StackPanel replies = Part<StackPanel>(postRow, "RecentPostReplies");
            await UntilAsync(downloads, () => replies.IsVisible && replies.Children.OfType<Button>().Any(),
                "the expanded incoming replies on post 102");
            Button replyButton = Assert.Single(replies.Children.OfType<Button>());
            Assert.Equal("103", replyButton.Tag);

            Grid summary = Assert.IsType<Grid>(Part<InlineLinkText>(postRow, "RecentPostNumber").Parent);
            Grid reply = Assert.IsType<Grid>(Assert.IsAssignableFrom<StackPanel>(replyButton.Content).Children[0]);
            foreach (Grid header in new[] { summary, reply })
            {
                TextBlock number = Assert.IsAssignableFrom<TextBlock>(header.Children[0]);
                TextBlock author = Assert.IsType<TextBlock>(header.Children[1]);
                TextBlock date = Assert.IsType<TextBlock>(header.Children[2]);
                Assert.True(number.Bounds.Right <= author.Bounds.Left && author.Bounds.Right <= date.Bounds.Left);
                Assert.True(date.Bounds.Right <= header.Bounds.Width + 1);
                Assert.Single(date.TextLayout.TextLines);
                Assert.False(date.TextLayout.TextLines[0].HasCollapsed);
                Assert.False(string.IsNullOrEmpty(ToolTip.GetTip(date) as string));
                Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, author.TextTrimming);
            }

            // Opening an inline answer folds on the first Escape before the next Escape returns to the stage.
            Assert.IsType<MenuItem>(Assert.Single(replyButton.ContextMenu!.Items)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Border nested = Part<Border>(postRow, "RecentPostNested");
            await UntilAsync(downloads, () => nested.IsVisible, "the inline quoted answer >>103");
            Press(window, Key.Escape);
            Assert.False(nested.IsVisible);
            Assert.Same(postTab, previewTabs.SelectedItem);
            Assert.True(recent.IsPostExpanded("102"));
            Assert.True(postRow.IsFocused);

            downloads.CallWindow("RefreshWorkspaceInspector");
            downloads.Layout();
            Press(window, Key.Escape);
            await AssertReturnedToStageAsync();

            // Shortcut T from the focused stage follows the exact same dock route and Escape return.
            Assert.True(stage.Focus(NavigationMethod.Tab));
            KeyGesture showGesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture("gallery.show-in-thread"));
            Press(window, showGesture.Key, showGesture.KeyModifiers);
            await AssertPostRevealedAndFocusedAsync();
            Press(window, Key.Escape);
            await AssertReturnedToStageAsync();

            cycles.AssertNoCycles($"Downloads narrow Go to post (bottom={bottom}, width={dockWidth})");

            async Task AssertPostRevealedAndFocusedAsync()
            {
                // Narrow bottom docks can stack too. The 380 DIP bottom fixture disables the Posts stage.
                bool split = !bottom || dockWidth == 320;
                Grid posts = downloads.Find<Grid>("InspectorRecentPosts");
                try
                {
                    await UntilAsync(downloads, () => ReferenceEquals(previewTabs.SelectedItem, postTab)
                        && recent.SplitMode == split
                        && (!split || window.InspectorSplitStacked == ThreadPreviewRules.StackPostsStage(bottom,
                            posts.Bounds.Width, posts.Bounds.Height))
                        && recent.ItemCount == 6
                        && recent.ContainerFromIndex(Index(recent, "102")) is ListBoxItem { IsEffectivelyVisible: true, IsFocused: true } row
                        && recent.SelectedItem is InspectorRecentPost { Id: "102" }
                        && recent.IsPostExpanded("102")
                        && (split ? window.InspectorSplitCurrent?.EntryKey == expected.EntryKey
                            : !window.InspectorSplitMedia.IsEffectivelyVisible
                                && !row.GetVisualDescendants().OfType<PostMediaView>().Any())
                        && IsVisibleInPostViewport(recent, row),
                        "the revealed and focused post 102 in the narrow Posts tab");
                }
                catch (TimeoutException error)
                {
                    ListBoxItem? row = recent.ContainerFromIndex(Index(recent, "102")) as ListBoxItem;
                    throw new TimeoutException($"{error.Message} Active tab: {previewTabs.SelectedItem}. Split: {recent.SplitMode} "
                        + $"(expected {split}). Stacked: {window.InspectorSplitStacked}. Post count: {recent.ItemCount}. "
                        + $"Expanded: {recent.IsPostExpanded("102")}. Focus: {window.FocusManager?.GetFocusedElement()}. "
                        + $"Row visible and focused: {row?.IsEffectivelyVisible}/{row?.IsFocused}. In viewport: {row != null && IsVisibleInPostViewport(recent, row)}. "
                        + $"Posts stage attachment: {window.InspectorSplitCurrent?.EntryKey}. "
                        + $"Expected: {expected.EntryKey}.", error);
                }
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                Assert.False(reader.IsVisible);
                Assert.False(gallery.IsVisible);
            }

            async Task AssertReturnedToStageAsync()
            {
                await UntilAsync(downloads, () => ReferenceEquals(previewTabs.SelectedItem, mediaTab)
                    && stageHost.IsEffectivelyVisible
                    && media.SelectedIndex == expectedIndex
                    && media.PreviewIndex == expectedIndex
                    && media.PreviewSelection is { Attachment.Position: 2 } entry && entry.EntryKey == expected.EntryKey
                    && window.InspectorMediaStage is { IsEffectivelyVisible: true, IsFocused: true, Shown: not null },
                    "Escape returning from Posts to the stage on the same tile");
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                Assert.True(inspector.IsEffectivelyVisible);
                Assert.False(reader.IsVisible);
                Assert.False(gallery.IsVisible);
            }
        }, openingHasMedia: true, configure: config =>
        {
            config.ThreadPreviewPlacement = bottom ? ThreadPreviewPlacement.Bottom : ThreadPreviewPlacement.Right;
            config.DownloadsInspectorDockWidth = dockWidth;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.InspectorStartupTab = InspectorDetailTab.Media;
            if (bottom && dockWidth == 380)
            {
                config.InspectorSplitMode = InspectorSplitMode.Off;
                config.InspectorStageBottomPercent = 45;
            }
        });

    [Theory]
    [InlineData(ThreadPreviewPlacement.Right)]
    [InlineData(ThreadPreviewPlacement.Bottom)]
    [InlineData(ThreadPreviewPlacement.Left)]
    public Task F6CyclesDownloadsListDockAndPlayingStageInBothDirections(ThreadPreviewPlacement placement) =>
        RunAsync(async (window, downloads, _) =>
        {
            using DockLayoutCycleProbe cycles = new();
            window.PlatformImpl!.Resize(new Size(placement == ThreadPreviewPlacement.Bottom ? 900 : 1920, 920), WindowResizeReason.User);
            downloads.CallWindow("OpenWorkspaceDetails");
            Border dock = downloads.Find<Border>("WorkspaceInspector");
            TabItem dockTab = downloads.Find<TabItem>("InspectorMediaTab");
            InspectorMediaGrid grid = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
            await UntilAsync(downloads, () => grid.ItemCount == 6 && dockTab.IsEffectivelyVisible, "the Downloads media dock");
            Assert.Equal(placement == ThreadPreviewPlacement.Bottom ? 2 : 0, Grid.GetRow(dock));
            int videoIndex = grid.Items.OfType<GalleryEntry>().ToList().FindIndex(entry => entry.Kind == SavedMediaKind.Video);
            Assert.True(videoIndex >= 0);
            grid.SelectAndReveal(videoIndex);
            await UntilAsync(downloads, () => window.InspectorMediaStage?.IsEffectivelyVisible == true
                && window.InspectorMediaStageVideo?.Player is { IsPlaybackRequested: true, CanSeekNow: true }, "the playing Downloads stage");
            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
            // The real clip is twelve seconds long. Keep both focus traversals
            // within a single playback even on a slow rendering host.
            GalleryVideoPlayer player = Assert.IsType<GalleryVideoPlayer>(window.InspectorMediaStageVideo!.Player);
            player.ChooseRate(VideoRates.Minimum);
            Assert.Equal(VideoRates.Minimum, player.Rate);
            // A temporary section can lead the focus cycle until the file
            // metadata is published. Capture one stable target for both directions.
            await UntilAsync(downloads, () => stage is { CanExposeStageSections: true, IsReadingMetadata: false,
                MetadataTask.IsCompletedSuccessfully: true, SectionFocusTarget: not null }, "the playing stage sections");
            ContextGestures.CommitRender(window);
            var anchor = grid.CaptureScrollAnchor();
            object? thread = downloads.Threads.SelectedItem;
            Rect dockBounds = dock.Bounds;
            Assert.StartsWith(Texts.T("detail.stage"), AutomationProperties.GetName(stage));
            if (placement == ThreadPreviewPlacement.Left)
            {
                Assert.Equal(0, Grid.GetColumn(dock));
                Assert.Equal(0, Grid.GetColumn(downloads.Find<Grid>("InspectorMediaStageHost")));
                Assert.Equal(2, Grid.GetColumn(grid));
            }

            Assert.True(downloads.Threads.Focus());
            Control sections = Assert.IsAssignableFrom<Control>(stage.SectionFocusTarget);
            Assert.True(player.IsPlaybackRequested);
            Expect(KeyModifiers.None, dockTab, stage, sections, downloads.Threads);
            Expect(KeyModifiers.Shift, sections, stage, dockTab, downloads.Threads);
            Assert.Same(player, window.InspectorMediaStageVideo.Player);
            Assert.True(player.IsPlaybackRequested);
            Assert.Equal(VideoRates.Minimum, player.Rate);
            Assert.Same(thread, downloads.Threads.SelectedItem);
            Assert.Equal(videoIndex, grid.SelectedIndex);
            Assert.Equal(videoIndex, grid.PreviewIndex);
            Assert.Equal(anchor, grid.CaptureScrollAnchor());
            Assert.Equal(dockBounds, dock.Bounds);
            Assert.Same(dockTab, downloads.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
            Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
            cycles.AssertNoCycles($"Downloads F6 at {placement}");

            window.CloseInspectorMediaStage();
            downloads.Layout();
            Assert.False(stage.IsEffectivelyVisible);
            Expect(KeyModifiers.None, dockTab, downloads.Threads);
            Expect(KeyModifiers.Shift, dockTab, downloads.Threads);

            downloads.CallWindow("ToggleWorkspaceDetails");
            downloads.Layout();
            Assert.False(dockTab.IsEffectivelyVisible);
            Expect(KeyModifiers.None, downloads.Threads);
            Expect(KeyModifiers.Shift, downloads.Threads);

            void Expect(KeyModifiers modifiers, params Control[] targets)
            {
                foreach (Control target in targets)
                {
                    Press(window, Key.F6, modifiers);
                    Assert.Same(target, window.FocusManager!.GetFocusedElement());
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(target)));
                }
            }
        }, videoOnNewestPost: true, configure: config =>
        {
            config.ThreadPreviewPlacement = placement;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.InspectorStartupTab = InspectorDetailTab.Media;
            config.Animations = MotionPolicy.On;
        });

    [Fact]
    // All language changes and three live resizes share one window. With 90 s
    // for the test, cleanup expires at 105 s and the thread join at 115 s.
    public Task StageGoToPostAcross1920And1380And900PausesStageVideoWithoutLeakAndPreservesSelectionOnEscape() =>
        RunAsync(async (window, downloads, recent) =>
        {
            using DockLayoutCycleProbe cycles = new();
            string originalLanguage = Texts.Language;
            try
            {
                downloads.CallWindow("OpenWorkspaceDetails");
                Border inspector = downloads.Find<Border>("WorkspaceInspector");
                TabControl previewTabs = downloads.Find<TabControl>("InspectorPreviewTabs");
                TabItem postTab = downloads.Find<TabItem>("InspectorPostTab");
                TabItem mediaTab = downloads.Find<TabItem>("InspectorMediaTab");
                InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
                Grid stageHost = downloads.Find<Grid>("InspectorMediaStageHost");
                ContentControl reader = downloads.Find<ContentControl>("ReaderHost");
                ContentControl gallery = downloads.Find<ContentControl>("GalleryHost");
                ColumnDefinition rightDockColumn = downloads.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2];

                await UntilAsync(downloads, () => media.ItemCount == 6, "the Downloads media grid with a video", milliseconds: BooruTestSupport.SlowCiWaitMs);
                int videoIndex = media.Items.OfType<GalleryEntry>().ToList()
                    .FindIndex(entry => entry.Kind == SavedMediaKind.Video);
                Assert.True(videoIndex >= 0);
                GalleryEntry videoEntry = Assert.IsType<GalleryEntry>(media.Items[videoIndex]);
                string postId = Assert.IsType<CapturedPost>(videoEntry.Post).PostId;
                ReaderInlineVideoController controller = Assert.IsType<ReaderInlineVideoController>(recent.VideoController);

                foreach ((int width, int height, int dockWidth, bool expectBottom, bool expectSplit) in new[]
                {
                    (1920, 1080, 860, false, true),
                    (1380, 850, 380, false, true),
                    (900, 920, 380, true, true)
                })
                {
                    window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
                    if (!expectBottom) rightDockColumn.Width = new GridLength(dockWidth);
                    downloads.CallWindow("UpdateWorkspaceLayout");
                    await UntilAsync(downloads, () => Grid.GetRow(inspector) == (expectBottom ? 2 : 0)
                        && ReferenceEquals(previewTabs.SelectedItem, mediaTab),
                        $"the {width}x{height} Downloads Media dock", milliseconds: BooruTestSupport.SlowCiWaitMs);

                    media.SelectAndReveal(videoIndex);
                    await UntilAsync(downloads, () => stageHost.IsEffectivelyVisible
                        && window.InspectorMediaStageVideo?.Player is { IsPlaybackRequested: true, CanSeekNow: true },
                        $"the playing stage video at {width}x{height}", milliseconds: BooruTestSupport.SlowCiWaitMs);

                    MediaStageBar bar = StageBarOf(stageHost);
                    Button more = Assert.IsType<Button>(bar.More);
                    if (width == 1920)
                    {
                        // r87: "show in thread" lives in "…"; its entry is labelled in every language.
                        foreach (string code in Texts.Languages.Select(language => language.Code))
                        {
                            Texts.SetLanguage(code);
                            Dispatcher.UIThread.RunJobs();
                            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            ContextMenu localized = Assert.IsType<ContextMenu>(more.ContextMenu);
                            object? header = StageMenuItem(localized, "gallery.show-in-thread").Header;
                            Assert.Equal(CommandCatalog.Label("gallery.show-in-thread"), header);
                            Assert.False(string.IsNullOrWhiteSpace(header as string));
                            localized.Close();
                            ContextGestures.Settle(window);
                            Assert.False(localized.IsOpen);
                        }
                        Texts.SetLanguage(originalLanguage);
                        Dispatcher.UIThread.RunJobs();
                        downloads.Layout();
                    }

                    long createdBefore = controller.Created;
                    Assert.True(createdBefore > controller.Released);

                    ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(window.InspectorMediaStage);
                    Assert.Same(bar, StageBarOf(stageHost));
                    ContextMenu opened = await OpenPlayingStageMenuAsync(window, downloads, stage, bar, width, height);
                    MenuItem show = StageMenuItem(opened, "gallery.show-in-thread");
                    Assert.True(show.Command!.CanExecute(null));
                    show.Command.Execute(null);

                    await UntilAsync(downloads, () => ReferenceEquals(previewTabs.SelectedItem, postTab)
                        && recent.SplitMode == expectSplit
                        && recent.IsPostExpanded(postId)
                        && recent.ContainerFromIndex(Index(recent, postId)) is ListBoxItem { IsEffectivelyVisible: true, IsFocused: true } row
                        && IsVisibleInPostViewport(recent, row)
                        && window.InspectorMediaStageVideo?.Player == null
                        && window.InspectorMediaStageVideo?.Below.IsEffectivelyVisible == false,
                        $"switching to Posts and retiring stage video at {width}x{height}", milliseconds: BooruTestSupport.SlowCiWaitMs);
                    await controller.WhenReleasedAsync();
                    Assert.Equal(0, controller.LiveCount);
                    Assert.True(controller.Created >= createdBefore);
                    Assert.Equal(controller.Created, controller.Released);
                    Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                    Assert.False(reader.IsVisible);
                    Assert.False(gallery.IsVisible);
                    if (expectSplit)
                        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.EntryKey == videoEntry.EntryKey
                            && window.InspectorSplitVideo.IsOffered,
                            $"the split video offered without auto-leaking playback at {width}x{height}", milliseconds: BooruTestSupport.SlowCiWaitMs);

                    downloads.CallWindow("RefreshWorkspaceInspector");
                    downloads.Layout();
                    Press(window, Key.Escape);
                    await UntilAsync(downloads, () => ReferenceEquals(previewTabs.SelectedItem, mediaTab)
                        && stageHost.IsEffectivelyVisible
                        && media.SelectedIndex == videoIndex
                        && media.PreviewIndex == videoIndex
                        && ReferenceEquals(media.PreviewSelection, videoEntry)
                        && window.InspectorMediaStage is { IsEffectivelyVisible: true, IsFocused: true }
                        && window.InspectorMediaStageVideo?.Player is { IsPlaybackRequested: true },
                        $"Escape returning to the stage video and selection at {width}x{height}", milliseconds: BooruTestSupport.SlowCiWaitMs);
                    Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                    Assert.True(inspector.IsEffectivelyVisible);
                    Assert.False(reader.IsVisible);
                    Assert.False(gallery.IsVisible);
                    cycles.AssertNoCycles($"Downloads stage Go to post and Escape return at {width}x{height}");
                }
            }
            finally { Texts.SetLanguage(originalLanguage); }
        }, videoOnNewestPost: true, configure: config =>
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
            config.InspectorStartupTab = InspectorDetailTab.Media;
            config.Animations = MotionPolicy.On;
        }, timeout: TimeSpan.FromSeconds(90));

    private static bool IsVisibleInPostViewport(InspectorRecentPostList recent, ListBoxItem row) =>
        recent.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(viewer => viewer.Name == "PART_ScrollViewer") is { } scroll
        && row.TranslatePoint(default, scroll) is { } top
        && top.Y < scroll.Viewport.Height - 1
        && top.Y + row.Bounds.Height > 1;

    private static int Index(ListBox recent, string id) => recent.Items.OfType<InspectorRecentPost>().ToList().FindIndex(post => post.Id == id);

    private static ListBoxItem Row(ListBox recent, string id)
    {
        int index = Index(recent, id);
        Assert.True(index >= 0, id);
        ListBoxItem? row = recent.ContainerFromIndex(index) as ListBoxItem;
        Assert.NotNull(row);
        return row!;
    }

    private static StackPanel Details(ListBoxItem row) => Part<StackPanel>(row, "RecentPostDetails");
    private static PostMediaView Media(ListBoxItem row) => Part<PostMediaView>(row, "RecentPostMedia");

    private static Border Thumbnail(ListBoxItem row) => Part<Border>(row, "RecentPostThumbnail");

    private static async Task<GalleryEntry> FindPostAttachmentAsync(DownloadWindowFixture downloads, string postId, int position)
    {
        downloads.SelectInspectorTab("InspectorMediaTab");
        InspectorMediaGrid media = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        bool IsTarget(GalleryEntry entry) => entry.Post?.PostId == postId && entry.Attachment?.Position == position;
        await UntilAsync(downloads, () => media.Items.OfType<GalleryEntry>().Any(IsTarget), $"attachment {position} of post {postId}");
        GalleryEntry result = Assert.Single(media.Items.OfType<GalleryEntry>(), IsTarget);
        downloads.SelectInspectorTab("InspectorPostTab");
        return result;
    }

    private static T Part<T>(ListBoxItem row, string name) where T : Control =>
        row.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);

    // The real shell over a captured thread: the opening post (43), three text replies and three replies with one, two and three images.
    // The newest reply is first in the list: 105, 104, 103, 102, 101.

    [Fact]
    public void HorizontalDockUsesTheCaptureAspectAndPreservesCustomShares()
    {
        DownloadsPostsLayoutSettings posts = new();
        int Share(int percent, double? aspect) => MainWindow.FitHorizontalStagePercent(percent,
            900 + DetailsDockRules.Grip, 300, aspect, posts);
        Assert.Equal(40, Share(60, 0.5));
        Assert.Equal(50, Share(60, 1.5));
        Assert.Equal(60, Share(60, 2));
        Assert.Equal(60, Share(60, null));
        Assert.Equal(53, Share(53, 0.5));
        Assert.Equal(60, MainWindow.FitHorizontalStagePercent(60, 900 + DetailsDockRules.Grip, 300, 0.5, posts, manual: true));
    }

    /// <summary>
    /// r87 · one stage in Downloads: Posts and Media show the same stage at the same place with the same picture, the same size and one
    /// remembered divider; both bars follow the shared stage bar contract. With MEOW_R87_CAPTURE set, the two states are written as PNG.
    /// </summary>
    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1380, 850)]
    [InlineData(900, 920)]
    [InlineData(960, 700)]
    public void PostsAndMediaShowOneStageAtTheSamePlaceWithTheSamePicture(int windowWidth, int windowHeight) => RunAsync(async (window, downloads, recent) =>
    {
        window.PlatformImpl!.Resize(new Size(windowWidth, windowHeight), WindowResizeReason.User);
        Border panel = downloads.Find<Border>("WorkspaceInspector");
        if (!panel.IsVisible) downloads.CallWindow("OpenWorkspaceDetails");
        downloads.Layout();
        await UntilAsync(downloads, () => recent.SplitMode && recent.ItemCount == 6, "the reading layout");
        Assert.True(recent.TryRevealPost("104"));
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.Post?.PostId == "104"
            && window.InspectorSplitMedia.Shown != null && !window.InspectorSplitMedia.IsShowingStalePicture, "the Posts stage picture");
        downloads.Layout();
        bool narrowStacked = window.InspectorSplitStacked;
        Assert.Equal(windowWidth == 1380, narrowStacked);
        Grid split = downloads.Find<Grid>("InspectorSplitPane");
        MediaStageBar postsBar = AssertSplitBar(split, window.InspectorSplitMedia);
        MediaStageContractTests.AssertBarContract(postsBar, "Downloads › Posts");
        Assert.Null(postsBar[MediaStageSlot.Post]); // The post stands beside the stage.
        GalleryEntryKey shown = window.InspectorSplitCurrent!.EntryKey;
        Rect postsStage = StageBoundsIn(split, window);
        if (windowWidth is 900 or 960)
        {
            Rect dock = StageBoundsIn(downloads.Find<Grid>("InspectorLayout"), window);
            Rect header = StageBoundsIn(downloads.Find<Grid>("InspectorHeader"), window);
            Rect tabs = StageBoundsIn(downloads.Find<Border>("InspectorPreviewHeader"), window);
            Rect list = StageBoundsIn(downloads.Find<Grid>("InspectorPostListHost"), window);
            Assert.Equal(dock.Top, postsStage.Top, 0);
            Assert.Equal(dock.Bottom, postsStage.Bottom, 0);
            Assert.True(header.Right <= list.Right && tabs.Right <= list.Right);
            Assert.True(list.Top >= tabs.Bottom - 1 && list.Right < postsStage.Left);
            Assert.True(recent.Bounds.Height > 0);
        }
        Rect postsPicture = StageBoundsIn(window.InspectorSplitMedia.Picture, window);
        Rect postsCard = StageBoundsIn(window.InspectorSplitMedia.Card, window);
        string[] postsActions = postsBar.VisibleControls().Skip(3).Select(Slot).ToArray();
        Assert.True(postsCard.Inflate(0.5).Contains(postsPicture), $"Posts picture {postsPicture} cut by {postsCard}");
        Assert.True(postsCard.Inflate(0.5).Contains(StageBoundsIn(postsBar, window)), "the Posts controls overlay the stage");
        MediaPictureHoverTests.AssertPictureSurvivesHover(window, window.InspectorSplitMedia.Picture);
        Capture(window, $"downloads-posts-{windowWidth}");

        downloads.SelectInspectorTab("InspectorMediaTab");
        Grid host = downloads.Find<Grid>("InspectorMediaStageHost");
        InspectorMediaGrid mediaGrid = downloads.Find<InspectorMediaGrid>("InspectorMediaGrid");
        try
        {
            await UntilAsync(downloads, () => host.IsEffectivelyVisible && window.InspectorMediaStage is { } stage
                && stage.Shown != null && !stage.IsShowingStalePicture && mediaGrid.PreviewSelection?.EntryKey == shown,
                "the same picture on the Media stage", milliseconds: 12000);
        }
        catch (TimeoutException error)
        {
            Capture(window, $"downloads-media-timeout-{windowWidth}");
            throw new InvalidOperationException($"Expected {shown}. Media has {mediaGrid.ItemCount} tiles, "
                + $"preview {mediaGrid.PreviewSelection?.EntryKey}, and stage {host.Bounds} (visible: {host.IsEffectivelyVisible}, "
                + $"decoded: {window.InspectorMediaStage?.Shown != null}, stale: {window.InspectorMediaStage?.IsShowingStalePicture}).", error);
        }
        downloads.Layout();
        MediaStageBar mediaBar = Assert.Single(host.GetVisualDescendants().OfType<MediaStageBar>());
        MediaStageContractTests.AssertBarContract(mediaBar, "Downloads › Media");
        Rect mediaStage = StageBoundsIn(host, window);
        Rect mediaPicture = StageBoundsIn(window.InspectorMediaStage!.Picture, window);
        if (narrowStacked)
        {
            // Narrow side docks intentionally reserve 40% for stacked Posts and 70% for stacked Media.
            Assert.True(Math.Abs(postsStage.Left - mediaStage.Left) <= 1
                && Math.Abs(postsStage.Top - mediaStage.Top) <= 1
                && Math.Abs(postsStage.Right - mediaStage.Right) <= 1,
                $"the narrow stacked stage shifted: Posts {postsStage}, Media {mediaStage}");
            Assert.True(postsStage.Height < mediaStage.Height,
                $"expected Posts stacked height (40%) below Media stacked height (70%): Posts {postsStage}, Media {mediaStage}");
            Assert.Equal(postsPicture.Width, mediaPicture.Width, 1d);
            Assert.Equal(postsPicture.Height, mediaPicture.Height, 1d);
            Assert.Equal(postsPicture.Left, mediaPicture.Left, 1d);
        }
        else
        {
            Assert.True(SameBounds(postsStage, mediaStage), $"the stage moved: Posts {postsStage}, Media {mediaStage}");
            Assert.True(SameBounds(postsPicture, mediaPicture), $"the picture moved or changed size: Posts {postsPicture}, Media {mediaPicture}");
        }
        Assert.Equal(postsActions, mediaBar.VisibleControls().Skip(3).Select(Slot));
        MediaPictureHoverTests.AssertPictureSurvivesHover(window, window.InspectorMediaStage.Picture);
        Capture(window, $"downloads-media-{windowWidth}");

        downloads.SelectInspectorTab("InspectorPostTab");
        await UntilAsync(downloads, () => window.InspectorSplitCurrent?.EntryKey == shown && window.InspectorSplitMedia.Shown != null,
            "the same picture back on the Posts stage");

        string Slot(Control control) => control.Name!.Replace("InspectorSplit", string.Empty).Replace("InspectorStage", string.Empty)
            .Replace("Bar", string.Empty);

        static bool SameBounds(Rect first, Rect second) => Math.Abs(first.Left - second.Left) <= 1
            && Math.Abs(first.Top - second.Top) <= 1 && Math.Abs(first.Right - second.Right) <= 1
            && Math.Abs(first.Bottom - second.Bottom) <= 1;
    });

    private static MediaStageBar AssertSplitBar(Grid pane, Control picture)
    {
        MediaStageLayout layout = Assert.Single(pane.Children.OfType<MediaStageLayout>());
        MediaStageBar bar = Assert.Single(layout.GetVisualDescendants().OfType<MediaStageBar>());
        Assert.Equal("InspectorSplitBar", bar.Name);
        Assert.True(bar.IsEffectivelyVisible);
        Assert.True(layout.IsCompactDock && layout.IsOverlay);
        Assert.Equal(DockStageMetrics.CompactBandHeight, bar.Bounds.Height, 0);
        Rect image = StageBoundsIn(picture, pane);
        Rect tools = StageBoundsIn(bar, pane);
        Assert.True(image.Width > 0 && image.Height > 0 && tools.Width > 0);
        Assert.Equal(layout.Bounds.Height, image.Height, 1d);
        Assert.Equal(image.Bottom, tools.Bottom, 1d);
        Assert.Equal(image.Width, tools.Width, 1d);
        Assert.Equal(image.Center.X, tools.Center.X, 1d);
        return bar;
    }

    private static Rect StageBoundsIn(Visual visual, Visual root) =>
        visual.TranslatePoint(default, root) is { } origin ? new Rect(origin, visual.Bounds.Size) : default;

    private static void Capture(Window window, string name) => MediaStageContractTests.Capture(window, name);

    private static Task RunAsync(Func<MainWindow, DownloadWindowFixture, InspectorRecentPostList, Task> exercise,
        bool videoOnNewestPost = false, Action<Config>? configure = null, bool mixedPost = false,
        bool openingHasMedia = false, bool twoThreads = false, bool extraQuoteCases = false, bool extraMedia = false,
        bool gifOnNewestPost = false, bool unreadableFavorites = false, int additionalImages = 0, bool bindTags = false,
        bool mediaReplyToPost102 = false, TimeSpan? timeout = null)
    {
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
            using TempDirectory profile = new();
            Config config = new()
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
                DownloadsPaused = true, WorkspaceMode = "Advanced", Language = "en", SaveUrlsOnExit = false,
                WindowWidth = 1440, WindowHeight = 920, InspectorStartupTab = InspectorDetailTab.Posts
            };
            configure?.Invoke(config);
            config.SaveConfig(profile.Path);
            if (unreadableFavorites)
                File.WriteAllText(Path.Combine(profile.Path, "media-favorites.json"), "{ this is not a favorites index");

            const string url = "https://boards.4chan.org/g/thread/43";
            const string secondUrl = "https://boards.4chan.org/g/thread/44";
            ResourceId thread = new("4chan", "g", "43");
            string media = Path.Combine(Path.GetTempPath(), "meowchan-mini-reader-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(media);
            try
            {
                // Every attachment matches its asset by id and URL (a legacy capture).
                CapturedAttachment[] attachments = await MediaAsync(media, videoOnNewestPost, mixedPost, extraMedia,
                    gifOnNewestPost, additionalImages);
                CapturedAttachment[] finalAttachments = attachments[5..];
                DateTimeOffset posted = new(2026, 12, 6, 7, 0, 0, TimeSpan.Zero);
                CapturedPost[] posts =
                [
                    new("43", 43, PostFieldPresence.All, posted, Html: "Opening post", Attachments: openingHasMedia ? finalAttachments : null),
                    .. (extraQuoteCases ? new[] { new CapturedPost("100", 100, PostFieldPresence.All, posted, Html: "Earlier reply") } : []),
                    new("101", 101, PostFieldPresence.All, posted.AddMinutes(1), Html: "Second reply"),
                    new("102", 102, PostFieldPresence.All, posted.AddMinutes(2), Author: "Quote author",
                        Html: extraQuoteCases ? "Two images<br>second line<br>third line<br>fourth line" : "Two images", Attachments: attachments[..2]),
                    // MR-05: the third reply quotes the second image post (102), so 102 has one answer.
                    new("103", 103, PostFieldPresence.All, posted.AddMinutes(3),
                        Html: "Third reply <a href=\"#p102\" class=\"quotelink\">&gt;&gt;102</a>"
                            + (extraQuoteCases ? " and <a href=\"#p999\" class=\"quotelink\">&gt;&gt;999</a> and "
                                + "<a href=\"#p100\" class=\"quotelink\">&gt;&gt;100</a>" : "")),
                    new("104", 104, PostFieldPresence.All, posted.AddMinutes(4),
                        Html: mediaReplyToPost102 ? "Three images <a href=\"#p102\" class=\"quotelink\">&gt;&gt;102</a>" : "Three images",
                        Attachments: attachments[2..5]),
                    new("105", 105, PostFieldPresence.All, posted.AddMinutes(5), Html: extraMedia ? "Two images" : "One image",
                        Attachments: openingHasMedia ? null : finalAttachments)
                ];
                if (bindTags) await BindAttachmentsAsync(media, thread, posts, posted);
                using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
                {
                    await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile.Path, lease);
                    await archive.CapturePreservingRevisionsAsync(new(thread, url, "Mini reader", ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, media, posts));
                    await archive.RegisterThreadAsync(new(thread, url, "Mini reader", media, true, ThreadSourceState.Archived));
                    if (twoThreads)
                    {
                        ResourceId second = new("4chan", "g", "44");
                        string secondMedia = Path.Combine(media, "second");
                        Directory.CreateDirectory(secondMedia);
                        await archive.CapturePreservingRevisionsAsync(new(second, secondUrl, "Second thread", ThreadSourceState.Archived,
                            DateTimeOffset.UnixEpoch, secondMedia, [
                                new("44", 44, PostFieldPresence.All, posted, Html: "Another opening post"),
                                new("201", 201, PostFieldPresence.All, posted.AddMinutes(1), Html: "Another reply")
                            ]));
                        await archive.RegisterThreadAsync(new(second, secondUrl, "Second thread", secondMedia, true, ThreadSourceState.Archived));
                    }
                }

                using OfflineTransport transport = new();
                using HttpClient client = new(transport, disposeHandler: false);
                await using DesktopSessionHost host = new(profile.Path, [new FourChanImageBoard(client)],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await using MainWindow window = new(host) { Classes = { MotionPolicy.OffClass } };
                DownloadWindowFixture downloads = new(window, host);
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;
                long watch = Assert.IsType<long>((await host.AddAsync(url)).WatchId);
                await BooruTestSupport.WaitAsync(() => window.VisibleThreads.Any(row => row.WatchId == watch), "the watched thread");
                if (twoThreads)
                {
                    long secondWatch = Assert.IsType<long>((await host.AddAsync(secondUrl)).WatchId);
                    await BooruTestSupport.WaitAsync(() => window.VisibleThreads.Any(row => row.WatchId == secondWatch), "the second watched thread");
                }
                downloads.Select(watch);
                InspectorRecentPostList recent = downloads.Find<InspectorRecentPostList>("InspectorRecentList");
                await exercise(window, downloads, recent);
            }
            finally
            {
                if (Directory.Exists(media)) Directory.Delete(media, true);
            }
        }, timeout: timeout);
        return Task.CompletedTask;
    }

    private static async Task<CapturedAttachment[]> MediaAsync(string directory, bool videoOnNewestPost, bool mixedPost, bool extraMedia,
        bool gifOnNewestPost, int additionalImages = 0)
    {
        Dictionary<string, object> entries = new();
        List<CapturedAttachment> attachments = new();
        List<string> names = ["a.png", "b.png", "c.png", "d.png", "e.png", "f.png"];
        if (extraMedia) names.Add("g.png");
        for (int extra = 1; extra <= additionalImages; extra++) names.Add($"extra-{extra:D2}.png");
        // The images are grouped by post, with optional extra images in the last group.
        int[] positions = [1, 2, 1, 2, 3, 1, 2];
        for (int i = 0; i < names.Count; i++)
        {
            bool video = videoOnNewestPost && i == 5 || mixedPost && i == 4;
            bool gif = gifOnNewestPost && i == 5;
            string name = names[i];
            byte[] bytes;
            if (video)
            {
                name = Path.ChangeExtension(name, ".webm");
                bytes = await File.ReadAllBytesAsync(MediaFixturePath("gallery-playback-vp8.webm"));
            }
            else if (gif)
            {
                name = Path.ChangeExtension(name, ".gif");
                bytes = await File.ReadAllBytesAsync(MediaFixturePath("gif-playback/animated-loop.gif"));
            }
            else bytes = BooruUiFixtures.Png(i + 1);
            await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes);
            string url = "https://fixture.invalid/" + name;
            string identifier = (601 + i).ToString();
            entries[name] = new
            {
                MediaIdentifier = identifier, Variant = "original", SourceUrl = url, FileName = name, Length = bytes.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), Md5 = Convert.ToBase64String(MD5.HashData(bytes)),
                OriginalFileName = name
            };
            int position = i < positions.Length ? positions[i] : i - 4;
            attachments.Add(new CapturedAttachment(position, identifier, "original", url, name));
        }
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        return attachments.ToArray();
    }

    private static string MediaFixturePath(string fixture, [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!, "../Fixtures", fixture));

    private static async Task BindAttachmentsAsync(string directory, ResourceId thread, CapturedPost[] posts, DateTimeOffset savedAt)
    {
        string manifest = Path.Combine(directory, ".meowchan-manifest.json");
        using JsonDocument legacy = JsonDocument.Parse(await File.ReadAllTextAsync(manifest));
        var entries = legacy.RootElement.GetProperty("Entries");
        Dictionary<string, object> assets = new();
        Dictionary<string, MediaAttachmentBinding> bindings = new();
        for (int index = 0; index < posts.Length; index++)
        {
            CapturedPost post = posts[index];
            if (post.Attachments is not { } attachments) continue;
            List<CapturedAttachment> bound = new(attachments.Count);
            foreach (CapturedAttachment attachment in attachments)
            {
                string name = attachment.OriginalFileName!;
                JsonElement entry = entries.GetProperty(name);
                string sha = entry.GetProperty("Sha256").GetString()!;
                string md5 = entry.GetProperty("Md5").GetString()!;
                long length = entry.GetProperty("Length").GetInt64();
                MediaProviderMetadata provider = new(attachment.MediaId, "original", attachment.Url!, name, length, md5, sha);
                string revision = MediaRevisionKeys.CreateAttachmentKey(thread, post.PostId, attachment.Position, provider);
                string asset = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                    new[] { name, attachment.MediaId, name, sha }))).ToLowerInvariant();
                assets[asset] = new { RequestedFileName = name, Entry = entry };
                bindings[revision] = new(new(thread, post.PostId, attachment.Position, revision),
                    MediaRevisionKeys.CreateAcquisitionKey(thread, provider), asset, provider, new(length, md5, sha),
                    new(MediaAcceptanceKind.Strict, false, false, savedAt));
                bound.Add(attachment with { AttachmentRevisionKey = revision, ExpectedSize = length, ExpectedMd5 = md5, ExpectedSha256 = sha });
            }
            posts[index] = post with { Attachments = bound };
        }
        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new { Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings }));
    }

    private sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The paused mini-reader fixture requested network access.");
    }
}
