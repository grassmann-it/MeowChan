using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// P2-3 (goal delta 16 Nov 2026): a real Enter on a focused media tile is raised on the tile's own ListBoxItem, the route the keyboard takes. Avalonia 12 lets the
// ListBoxItem consume Enter/Space for its own selection, so the page's bubble handler must not be the only way to open the gallery. The page is built for real
// (MediaPage, its own grid, its own tile template); only the list's template and the item container's template are the minimum the headless test needs, and
// the key is raised on the container exactly like the focused item would receive it.
[Collection("Booru exact navigation")]
public sealed class MediaTileEnterTests
{
    private const BindingFlags InstanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void EnterOnTheFocusedTileContainerOpensTheGalleryOnceAtThatTile() => Run(fixture =>
    {
        fixture.Grid.SelectedIndex = 1;
        fixture.Opened.Clear();

        fixture.Press(fixture.Container(1), Key.Enter);

        Assert.True(fixture.LastHandled, "The Enter on the tile container is consumed by the page.");
        (IReadOnlyList<MediaLibraryEntry> window, int start) = Assert.Single(fixture.Opened);
        Assert.Same(fixture.Entries[1], window[start]);
        Assert.Equal(1, fixture.Grid.Selection.Count);
    });

    [Fact]
    public void EnterOnATileOfAMultiSelectionOpensTheSelectionGalleryNotTheSingleTile() => Run(fixture =>
    {
        fixture.Grid.Selection.SelectRange(0, 1);
        fixture.Opened.Clear();

        fixture.Press(fixture.Container(1), Key.Enter);

        (IReadOnlyList<MediaLibraryEntry> window, int start) = Assert.Single(fixture.Opened);
        Assert.Equal(1, start);
        Assert.Same(fixture.Entries[1], window[start]);
        Assert.Equal(new[] { fixture.Entries[0], fixture.Entries[1] }, window);
        Assert.Equal(2, fixture.Grid.Selection.Count);
    });

    [Fact]
    public void EnterOnAFocusedButUnselectedTileMakesItTheSelectionAndOpensIt() => Run(fixture =>
    {
        fixture.Grid.SelectedIndex = 0; // Ctrl+arrow moves the focus and leaves the selection where it was
        fixture.Opened.Clear();

        fixture.Press(fixture.Container(2), Key.Enter);

        (IReadOnlyList<MediaLibraryEntry> window, int start) = Assert.Single(fixture.Opened);
        Assert.Same(fixture.Entries[2], window[start]);
        Assert.Equal(new[] { 2 }, fixture.Grid.Selection.SelectedIndexes.ToArray());
    });

    [Fact]
    public void EnterRaisedOnTheListRootWithTheTileAsSourceStillOpensItBecauseTheBubbleBranchStays() => Run(fixture =>
    {
        // The route the smoke used to take around the item (the list's own Enter branch): it must keep working for a list-sourced key.
        fixture.Grid.SelectedIndex = 1;
        fixture.Opened.Clear();

        fixture.Grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = fixture.Container(1) });
        for (int attempt = 0; attempt < 50; attempt++) Dispatcher.UIThread.RunJobs();

        (IReadOnlyList<MediaLibraryEntry> window, int start) = Assert.Single(fixture.Opened);
        Assert.Same(fixture.Entries[1], window[start]);
    });

    [Fact]
    public void ATunnelHandlerRegisteredLaterThatHandlesEnterKeepsTheTileFromOpening() => Run(fixture =>
    {
        // Tunnel handlers of one element run in reverse registration order: the context-menu, tile-size and panel handlers are registered after the Enter one
        // and run before it, so a key they handled is not opened as a tile.
        fixture.Grid.AddHandler(InputElement.KeyDownEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);
        fixture.Grid.SelectedIndex = 1;
        fixture.Opened.Clear();

        fixture.Press(fixture.Container(1), Key.Enter);

        Assert.Empty(fixture.Opened);
    });

    [Fact]
    public void EnterOnTheStarOrATagChipOpensNothing() => Run(fixture =>
    {
        fixture.Grid.SelectedIndex = 1;
        fixture.Opened.Clear();
        Control tile = fixture.Container(1);
        MediaLibraryTileView view = Assert.Single(tile.GetVisualDescendants().OfType<MediaLibraryTileView>());
        Assert.True(PrivateTagName.TryCreate("fixture-tag", out PrivateTagName? tagName, out _));
        PrivateTagDefinition tag = new(new TagId(Guid.NewGuid()), tagName!);
        view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.Default | MediaTileCaption.Details);
        view.DataContext = fixture.Rows[1] with
        {
            StateOf = _ => new MediaLibraryEntryState(MediaLibraryFlag.No, true, null, true, [tag.Name.Display], [], null)
            {
                CarriedTags = [tag]
            }
        };
        ToggleButton star = Assert.Single(view.GetVisualDescendants().OfType<ToggleButton>(),
            button => button.Name == "MediaTileFavoriteToggle");
        Button chip = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "MediaTileTag" && ReferenceEquals(button.Tag, tag));
        Assert.True(chip.IsEffectivelyVisible);
        Assert.Contains(fixture.Grid, chip.GetVisualAncestors());

        fixture.Press(star, Key.Enter);
        fixture.Press(chip, Key.Enter);

        Assert.Empty(fixture.Opened);
    });

    [Fact]
    public void EnterWithAModifierAndOtherKeysOpenNothing() => Run(fixture =>
    {
        fixture.Grid.SelectedIndex = 1;
        fixture.Opened.Clear();

        fixture.Press(fixture.Container(1), Key.Enter, KeyModifiers.Control);
        fixture.Press(fixture.Container(1), Key.Enter, KeyModifiers.Alt);
        fixture.Press(fixture.Container(1), Key.Space);

        Assert.Empty(fixture.Opened);
    });

    // Audit 16.11.2026: "Open in gallery" (gallery.open) lists Shift+Enter for the Media page, and the tile only knew a plain Enter: the key did nothing.
    [Fact]
    public void ShiftEnterOnTheFocusedTileOpensTheGalleryLikeEnterBecauseGalleryOpenIsBoundThere() => Run(fixture =>
    {
        fixture.Grid.SelectedIndex = 1;
        fixture.Opened.Clear();

        fixture.Press(fixture.Container(1), Key.Enter, KeyModifiers.Shift);

        Assert.True(fixture.LastHandled);
        (IReadOnlyList<MediaLibraryEntry> window, int start) = Assert.Single(fixture.Opened);
        Assert.Same(fixture.Entries[1], window[start]);
    });

    [Fact]
    public void TheOpenKeysComeFromTheBindingsNotFromAFixedEnter() => Run(fixture =>
    {
        // A person who gave "Open selected media" another key and freed Enter: the new key opens, Enter does not (a fixed plain-Enter test ignored the binding).
        EffectiveShortcutBindings original = ShortcutService.Current;
        FieldInfo current = typeof(ShortcutService).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!;
        try
        {
            current.SetValue(null, EffectiveShortcutBindings.Build(new ShortcutBindingsSection().Set("media.open", [ShortcutGesture.Parse("Alt+O")]), ShortcutPlatform.Linux));
            fixture.Grid.SelectedIndex = 1;
            fixture.Opened.Clear();
            fixture.Press(fixture.Container(1), Key.Enter);
            Assert.Empty(fixture.Opened);
            fixture.Press(fixture.Container(1), Key.O, KeyModifiers.Alt);
            Assert.Single(fixture.Opened);
        }
        finally { current.SetValue(null, original); }
    });

    [Fact]
    public void TheMediaPanelWithoutSelectionShowsTheQuietSharedStateUntilATileIsSelected() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Fixture fixture = new();
        MediaPage page = new(_ => throw new InvalidOperationException("The tile Enter fixture must not open archive data."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
        };
        page.RestoreLayout(page.PageLayout with { Panel = true });
        Window window = new() { Content = page, Width = 1600, Height = 800 };
        try
        {
            window.Show();
            page.ShowSnapshotForTests(new MediaLibrarySnapshot(fixture.Entries, [], [], complete: true));
            page.Grid.SelectedIndex = -1;
            ContextGestures.Settle(window);
            Assert.Equal(-1, page.Grid.SelectedIndex);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            WorkspaceEmptyState empty = Assert.Single(panel.GetVisualDescendants().OfType<WorkspaceEmptyState>());
            Assert.True(empty.IsEffectivelyVisible);
            Border icon = Assert.Single(empty.Children.OfType<Border>(), element => element.Classes.Contains("workspace-empty-icon"));
            Assert.True(icon.IsEffectivelyVisible || empty.Mascot is { IsEffectivelyVisible: true, Source: not null });
            if (icon.IsEffectivelyVisible) Assert.Equal(new Size(40, 40), icon.Bounds.Size);
            Assert.Equal(Texts.T("emptyState.media.noPicture"), empty.Title);
            Assert.Equal(Texts.T("emptyState.media.description"), empty.Sentence!.Text);
            Button first = Assert.IsType<Button>(empty.Action);
            Assert.True(first.IsEffectivelyVisible && first.IsEffectivelyEnabled);
            Assert.Equal(Texts.T("emptyState.media.selectFirst"), first.Content);
            ContextGestures.Click(first);
            ContextGestures.Settle(window);
            Assert.Equal(0, page.Grid.SelectedIndex);
            Assert.False(empty.IsEffectivelyVisible);
        }
        finally { page.EndLifetime(); window.Close(); }
    });

    [Fact]
    public void TheFocusedPanelFrameOnlyOpensItsMediumThroughTheGalleryBinding() => Run(fixture =>
    {
        fixture.ShowPanelOn(Fixture.LocalIndex);
        Control frame = fixture.PanelView!.Frame;
        var original = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(new ShortcutBindingsSection().Set("gallery.open", [ShortcutGesture.Parse("Alt+O")]));
            fixture.Press(frame, Key.Enter);
            fixture.Press(frame, Key.Enter, KeyModifiers.Control);
            Assert.Empty(fixture.Opened);
            fixture.Press(frame, Key.O, KeyModifiers.Alt);
            (IReadOnlyList<MediaLibraryEntry> entries, int start) = Assert.Single(fixture.Opened);
            Assert.Same(fixture.Entries[Fixture.LocalIndex], entries[start]);
        }
        finally { ShortcutService.Publish(original); }
    });

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(1, 3)]
    public void TheStageArrowsStepFromItsDisplayedTileAfterClearingSelection(int delta, int expected) => Run(fixture =>
    {
        fixture.Grid.SelectedIndex = Fixture.LocalIndex;
        fixture.ShowPanelOn(Fixture.LocalIndex);
        fixture.Page.ClearSelection();
        Assert.Equal(-1, fixture.Grid.SelectedIndex);
        Assert.Same(fixture.Rows[Fixture.LocalIndex], fixture.Page.PanelRow);

        var bar = fixture.Page.PostDock!.StageBar;
        Button arrow = delta < 0 ? bar.Previous : bar.Next;
        Assert.True(arrow.IsEffectivelyEnabled);
        arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(fixture.Rows[expected], fixture.Grid.SelectedItem);
    });

    [Fact]
    public void EnterOnATileWhoseFileIsNotSavedSaysSoInsteadOfDoingNothing() => Run(fixture =>
    {
        fixture.Grid.SelectedIndex = Fixture.MissingIndex;
        fixture.Opened.Clear();

        fixture.Press(fixture.Container(Fixture.MissingIndex), Key.Enter);

        Assert.Empty(fixture.Opened);
        Assert.Equal(MeowChan.Desktop.MediaActions.MediaMenuReasons.NotSaved, fixture.SelectionNote);
    });

    [Fact]
    public void ADoubleClickOnATileWhoseFileIsNotSavedSaysSoToo() => Run(fixture =>
    {
        fixture.Opened.Clear();
        MediaLibraryTileRow row = (MediaLibraryTileRow)fixture.Grid.ItemsSource!.Cast<object>().ElementAt(Fixture.MissingIndex);

        fixture.Page.OpenTileAsync(row).GetAwaiter().GetResult();

        Assert.Empty(fixture.Opened);
        Assert.Equal(MeowChan.Desktop.MediaActions.MediaMenuReasons.NotSaved, fixture.SelectionNote);
    });

    [Fact]
    public void ReleaseHiddenStateKeepsPublishedRowsSelectionAndPresentationCaches() => Run(fixture =>
    {
        Type presentBaseType = typeof(MediaPage).GetNestedType("PresentBase", BindingFlags.NonPublic)!;
        object fakePresentBase = RuntimeHelpers.GetUninitializedObject(presentBaseType);
        typeof(MediaPage).GetField("_lastPresent", InstanceNonPublic)!.SetValue(fixture.Page, fakePresentBase);
        MediaTagCountIndex tagIndex = MediaTagCountIndex.Create(fixture.Entries, null, null, _ => null, null, null, null);
        typeof(MediaPage).GetField("_tagCountIndex", InstanceNonPublic)!.SetValue(fixture.Page, tagIndex);
        typeof(MediaPage).GetProperty(nameof(MediaPage.TagCounts), InstanceNonPublic | BindingFlags.Public)!
            .SetValue(fixture.Page, MediaTagCountResult.Empty);
        MediaSourceTagIndexCache sourceCache = (MediaSourceTagIndexCache)typeof(MediaPage)
            .GetField("_sourceTagCache", InstanceNonPublic)!.GetValue(fixture.Page)!;
        _ = sourceCache.For(BooruCatalogSnapshot.Empty);
        var snapshot = new MediaLibrarySnapshot(fixture.Entries, [], [], complete: true);
        typeof(MediaPage).GetField("_snapshot", InstanceNonPublic)!.SetValue(fixture.Page, snapshot);
        fixture.Grid.SelectedIndex = Fixture.LocalIndex;
        object? rows = fixture.Grid.ItemsSource;

        fixture.Page.ReleaseHiddenState(deferAudioProbe: false);

        Assert.Same(snapshot, fixture.Page.Snapshot);
        Assert.Same(rows, fixture.Grid.ItemsSource);
        Assert.Equal(Fixture.LocalIndex, fixture.Grid.SelectedIndex);
        Assert.Same(fakePresentBase, typeof(MediaPage).GetField("_lastPresent", InstanceNonPublic)!.GetValue(fixture.Page));
        Assert.Same(tagIndex, typeof(MediaPage).GetField("_tagCountIndex", InstanceNonPublic)!.GetValue(fixture.Page));
        Assert.Same(MediaTagCountResult.Empty, fixture.Page.TagCounts);
        Assert.True(sourceCache.HasCachedIndex);
    });

    internal static void Run(Action<Fixture> test, bool showWindow = false) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable? platform = showWindow ? BooruReviewTestPlatform.Enter() : null;
        // The media panel the selection opens creates inline video slots, which ask the platform for a cursor.
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<Avalonia.Platform.ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        using Fixture fixture = new();
        Window? window = showWindow ? new() { Content = fixture.RootControl, Width = 1920, Height = 900 } : null;
        try
        {
            window?.Show();
            test(fixture);
        }
        finally { window?.Close(); }
    });

    internal sealed class Fixture : IDisposable
    {
        private static readonly FuncControlTemplate<ContentControl> BareContentTemplate = new((_, scope) =>
        {
            ContentPresenter presenter = new() { Name = "PART_ContentPresenter" };
            presenter[!ContentPresenter.ContentProperty] = new TemplateBinding(ContentControl.ContentProperty);
            presenter[!ContentPresenter.ContentTemplateProperty] = new TemplateBinding(ContentControl.ContentTemplateProperty);
            presenter.RegisterInNameScope(scope);
            return presenter;
        });

        private readonly MediaPage _page;
        private readonly Root _root = new();
        private WriteableBitmap? _panelPicture;

        internal bool LastHandled { get; private set; }
        internal MediaLibraryEntry[] Entries { get; }
        internal MediaPage Page => _page;
        internal Control RootControl => _root;
        internal MediaLibraryTileRow[] Rows { get; }
        internal ReaderMediaSidebar? PanelView { get; private set; }
        internal string? SelectionNote => ((TextBlock)typeof(MediaPage).GetField("_selectionNote", InstanceNonPublic)!.GetValue(_page)!) is { IsVisible: true } note ? note.Text : null;
        /// <summary>The position of the tile whose file is not saved (shown with "missing files").</summary>
        internal const int MissingIndex = 3;
        /// <summary>A medium saved from a thread (no booru post), the one the tagging queue accepts.</summary>
        internal const int LocalIndex = 2;
        internal List<(IReadOnlyList<MediaLibraryEntry> Window, int Start)> Opened { get; } = new();
        internal ListBox Grid => _page.Grid;

        internal Fixture(bool archiveVideo = false)
        {
            _page = new MediaPage(_ => throw new InvalidOperationException("The tile Enter fixture must not open archive data."));
            // Tile 1 belongs to a post of a thread (show in thread), tile 3 is a missing file (nothing to open).
            Entries = Enumerable.Range(0, 4).Select(index => index == 1 ? Entry("1") with { PostId = "101" } : index == LocalIndex ? Entry("2") with { BooruPostId = null } : Entry(index.ToString(), index == MissingIndex ? MediaLibraryPresence.Missing : MediaLibraryPresence.Present)).ToArray();
            if (archiveVideo)
                Entries[1] = Entries[1] with
                {
                    Thread = new("offline", "media", "100"), BooruPostId = null, Unassigned = false,
                    MediaId = "video-101", Kind = SavedMediaKind.Video, Name = "video.webm", Position = 0, PostOrdinal = 1
                };
            MediaLibraryTile[] tiles = Entries.Select(entry => new MediaLibraryTile(entry, [entry])).ToArray();
            MediaLibraryTileRow[] rows = Rows = tiles.Select((tile, index) => new MediaLibraryTileRow(tile, index)).ToArray();
            _page.OpenGallery = (window, start) => { Opened.Add((window, start)); return Task.CompletedTask; };
            Set("_tiles", tiles);
            Set("_shown", Entries);
            typeof(MediaPage).GetProperty(nameof(MediaPage.PresentPositions), InstanceNonPublic | BindingFlags.Public)!
                .SetValue(_page, MediaLibraryView.PresentIndex(Entries));

            // The list and its containers need a template to exist without a theme; both are the bare presenters of the product's theme.
            ListBox grid = Grid;
            // No layout pass: text measuring needs a platform this test does not start. A plain stack panel makes its containers when the presenter is
            // attached, the route of the key is the visual parent chain, and none of it depends on the tile panel's geometry.
            var panel = new FuncTemplate<Panel?>(() => new StackPanel());
            grid.Template = new FuncControlTemplate<ListBox>((_, scope) =>
            {
                ItemsPresenter presenter = new() { Name = "PART_ItemsPresenter", ItemsPanel = panel };
                presenter.RegisterInNameScope(scope);
                return presenter;
            });
            _root.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(TemplatedControl.TemplateProperty, BareContentTemplate)
                }
            });
            _root.Styles.Add(new Style(selector => selector.OfType<UserControl>())
            {
                Setters =
                {
                    new Setter(TemplatedControl.TemplateProperty, BareContentTemplate)
                }
            });
            _root.Child = _page;
            grid.ItemsSource = rows;
            grid.ApplyTemplate();
            foreach (ItemsPresenter presenter in grid.GetVisualDescendants().OfType<ItemsPresenter>()) presenter.ApplyTemplate();
            ListBoxItem[] items = grid.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
            Assert.Equal(rows.Length, items.Length);
            // Without a layout pass every level of the tile (container, tile view) is templated by hand, outermost first.
            foreach (ListBoxItem item in items)
                for (int depth = 0; depth < 4; depth++)
                {
                    foreach (TemplatedControl control in item.GetSelfAndVisualDescendants().OfType<TemplatedControl>().ToArray()) control.ApplyTemplate();
                    foreach (ContentPresenter content in item.GetVisualDescendants().OfType<ContentPresenter>().ToArray()) content.UpdateChild();
                }
        }

        /// <summary>Presents the given panel row independently of grid selection and returns its visible "Open in gallery" button.</summary>
        internal Control ShowPanelOn(int index, bool withPicture = false)
        {
            MediaLibraryTileRow row = Rows[index];
            // Seed the shown row so the layout can attach the panel without starting an image load.
            Set("_panelShown", true);
            Set("_panelRow", row);
            Set("_panelWanted", row);
            _page.ApplySavedPanelWidth(_page.PageLayout.PanelWidth);
            ReaderMediaSidebar panel = PanelView = Assert.IsType<ReaderMediaSidebar>(_page.Panel);
            typeof(MediaPage).GetMethod("DescribePanel", InstanceNonPublic)!.Invoke(_page, [panel, row, false]);
            if (withPicture)
            {
                // The panel borrows the fixture's picture until the page releases it.
                _panelPicture ??= new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                panel.ShowPicture(_panelPicture, static _ => { }, playable: false, double.PositiveInfinity, double.PositiveInfinity);
            }
            // Stand in for a verified decode. Editing the dock's tags also requires that its picture is exposed.
            panel.SetImageVerification(true);

            // Attach the stage to the page so key events bubble through the panel and page.
            _page.ApplyTemplate();
            _page.Presenter!.UpdateChild();
            _page.RestorePanelPost(expanded: false);
            MediaStageBar bar = Assert.IsType<MediaStageBar>(panel.StageBar);
            Button enlarge = Assert.IsType<Button>(bar[MediaStageSlot.Enlarge]);
            Assert.Contains(enlarge, bar.VisibleControls());
            Assert.Contains(panel, enlarge.GetVisualAncestors());
            Assert.Contains(_page, enlarge.GetVisualAncestors());
            Assert.True(enlarge.IsEffectivelyVisible && enlarge.IsEffectivelyEnabled);
            Assert.True(enlarge.Focusable);
            Assert.True(panel.Frame.Focusable);
            return enlarge;
        }

        internal Control Container(int index) => Grid.ContainerFromIndex(index)
            ?? throw new InvalidOperationException("The tile " + index + " has no container.");

        // The key goes to the control that has the focus, exactly as Avalonia's input manager raises it.
        internal void Press(Control source, Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            KeyEventArgs args = new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = source };
            source.RaiseEvent(args);
            LastHandled = args.Handled;
            for (int attempt = 0; attempt < 50; attempt++) Dispatcher.UIThread.RunJobs();
        }

        private void Set(string field, object? value) => typeof(MediaPage).GetField(field, InstanceNonPublic)!.SetValue(_page, value);

        public void Dispose()
        {
            try
            {
                _root.Child = null;
                _page.EndLifetime();
            }
            finally
            {
                _panelPicture?.Dispose();
                _panelPicture = null;
            }
        }

        private static MediaLibraryEntry Entry(string post, MediaLibraryPresence presence = MediaLibraryPresence.Present) => new(BooruMediaIdentity.Thread(post), "Post " + post, 0,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, null, "/synthetic/not-opened",
            "asset-" + post, new string('b', 64), 7, BooruMediaIdentity.MediaIdentifier(post), "original", post + ".jpg",
            SavedMediaKind.Image, presence, true, false) { BooruPostId = post };

        private sealed class Root : Decorator, ILogicalRoot;
    }
}
