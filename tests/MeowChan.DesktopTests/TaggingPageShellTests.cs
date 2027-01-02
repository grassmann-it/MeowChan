using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TaggingPageShellTests
{
    [Fact]
    public void TheSelectedTaggingSurfaceFollowsLiveThemeResources() => WithTaggingPage(false, (window, _, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        Border bar = page.SelectionBar;
        Border header = Assert.Single(page.GetVisualDescendants().OfType<Border>(), border => border.Name == "TaggingColumnHeaderSurface");
        ThemeRuntimeHost theme = new(window.Resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        Assert.False(bar.IsVisible);
        page.ShownList.SelectedIndex = 0;
        Assert.True(bar.IsVisible);
        Apply(null, PersonalDesignOverrides.Empty, SystemDesignSignals.None);
        window.RequestedThemeVariant = ThemeVariant.Dark;
        Check(ThemeVariant.Dark);
        window.RequestedThemeVariant = ThemeVariant.Light;
        Check(ThemeVariant.Light);

        ThemeTokenParseResult parsed = ThemeTokenDocumentFile.Parse("""
            {"format":"meowchan-theme","version":2,"tokens":1,"base":"Light",
             "meta":{"id":"example.tagging","name":"Tagging","version":"1.0.0"},"density":{"preset":"comfortable"}}
            """u8.ToArray());
        Assert.True(parsed.Success, string.Join(", ", parsed.Diagnostics));
        PersonalDesignOverrides larger = new(TypePersonalScale: 1.25, ShapeScale: 1.5);
        var before = theme.CurrentTokens(ThemeTokenTheme.Light)!;
        Apply(parsed.Document, larger, SystemDesignSignals.None);
        Check(ThemeVariant.Light);
        Assert.Equal(default, bar.CornerRadius);
        var after = theme.CurrentTokens(ThemeTokenTheme.Light)!;
        Assert.True(after.Typography.Small.LineHeightDip > before.Typography.Small.LineHeightDip);
        Assert.Equal(after.Layout.TableHeaderHeight(after.Typography), header.MinHeight);

        Apply(parsed.Document, larger, new(HighContrast: true));
        Check(ThemeVariant.Light);
        page.ClearSelection();
        Assert.False(bar.IsVisible);
        return Task.CompletedTask;

        void Apply(ThemeTokenDocument? document, PersonalDesignOverrides personal, SystemDesignSignals system) =>
            Assert.True(theme.TryApplyConfiguration(document, ThemeColorOverrides.Empty, personal, system, out _));

        void Check(ThemeVariant variant)
        {
            ContextGestures.Settle(window);
            ThemePalette palette = Assert.IsType<ThemePalette>(theme.Current(variant));
            Assert.Equal(palette.Colors["Workspace.Panel"], Assert.IsAssignableFrom<ISolidColorBrush>(bar.Background).Color);
            Assert.Equal(palette.Colors["Workspace.Accent"], Assert.IsAssignableFrom<ISolidColorBrush>(bar.BorderBrush).Color);
            Assert.True(bar.TryFindResource("Workspace.Accent.SelectionBar.LeftThickness", out object? thickness));
            Assert.Equal(Assert.IsType<Thickness>(thickness), bar.BorderThickness);
            Assert.True(bar.TryFindResource("Workspace.Shape.Radius.Control", out object? radius));
            Assert.Equal(Assert.IsType<CornerRadius>(radius), bar.CornerRadius);
            Assert.Equal(new Thickness(12, 0), bar.Padding);
            Assert.Equal(palette.Colors["Workspace.Raised"], Assert.IsAssignableFrom<ISolidColorBrush>(header.Background).Color);
            Assert.Equal(palette.Colors["Workspace.Border"], Assert.IsAssignableFrom<ISolidColorBrush>(header.BorderBrush).Color);
            Assert.True(header.TryFindResource("Workspace.Size.TableHeader", out object? height));
            Assert.Equal(Assert.IsType<double>(height), header.MinHeight);
            Assert.Equal(new Thickness(0, 0, 0, 1), header.BorderThickness);
        }
    });

    [Fact]
    public void LeavingTaggingClosesTheStampAndReleasesLegacyKeysUntilNeededAgain() => WithTaggingPage(false, async (window, session, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        TagQueueItem item = Assert.Single(page.Queue.Items);
        TagQueueItem legacy = item with { AttachmentRevisionKey = null, PostId = "1", Position = 1 };
        MediaLibraryEntry bound = legacy.ToLibraryEntry() with { AttachmentRevisionKey = "fixture-revision" };
        TagQueueItem missing = legacy with { Position = legacy.Position + 1 };
        IReadOnlyList<MediaLibraryEntry> index = [bound];
        page.ReadIndexEntries = () => index;
        Assert.Equal(bound.AttachmentRevisionKey, page.Effective(legacy).AttachmentRevisionKey);

        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo resolver = typeof(TaggingPage).GetField("_keyResolver", members)!;
        FieldInfo source = typeof(TaggingPage).GetField("_resolverSource", members)!;
        Assert.NotNull(resolver.GetValue(page));
        Assert.Same(index, source.GetValue(page));

        Assert.IsType<Flyout>(page.StampButton.Flyout).ShowAt(page.StampButton);
        Assert.True(page.StampOpen);
        Find<Button>(window, "DownloadsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(page.StampOpen);
        Assert.Null(resolver.GetValue(page));
        Assert.Null(source.GetValue(page));
        await session.SetTagQueueStatesAsync([new(item.Key, TagQueueState.Done)]);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Null(resolver.GetValue(page));

        Assert.True(window.ShowTaggingPage());
        await WaitAsync(window, () => !page.IsBusy && page.Queue.Items[0].State == TagQueueState.Done, "the refreshed tagging queue");
        Assert.Same(missing, page.Effective(missing));
        Assert.Equal(bound.AttachmentRevisionKey, page.Effective(legacy).AttachmentRevisionKey);
        index = [bound, bound with { AttachmentRevisionKey = "another-revision" }];
        Assert.Same(legacy, page.Effective(legacy));

        page.ReleaseHiddenState();
        Assert.Null(resolver.GetValue(page));
        Assert.Null(source.GetValue(page));
    });

    [Fact]
    public void LoweringTheCeilingRevokesQueuedFileHandoffsAndPreservesTheRow() => WithTaggingPage(false, async (window, session, _) =>
    {
        const string id = "741";
        const string name = "saved-original.png";
        var lease = session.ProfileLeaseForTests;
        BooruContentProfileStore profiles = new(lease);
        void SetCeiling(BooruPostClaimRating rating)
        {
            using var writer = lease.Admission.EnterOrdinaryWriter();
            session.LocalMediaContent.Publish(profiles.SaveAdmitted(new(rating, "", []), profiles.Load().Revision, writer));
        }
        SetCeiling(BooruPostClaimRating.Explicit);
        string directory = Path.Combine(session.ProfileDirectory, "danbooru", id);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        byte[] bytes = [1, 2, 3];
        await File.WriteAllBytesAsync(path, bytes);
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 1, Entries = new Dictionary<string, object> { [name] = new
            {
                MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original", SourceUrl = "https://offline.invalid/" + name,
                FileName = name, OriginalFileName = name, Length = bytes.Length, Md5 = Convert.ToBase64String(MD5.HashData(bytes)),
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
            }}
        }));
        BooruCatalogStore catalog = new(session.ProfileDirectory, lease);
        catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"), DateTimeOffset.UtcNow);
        var asset = Assert.Single((await session.OpenMediaManifestAsync(directory, default)).GetPage());
        catalog.LinkLocalAsset("danbooru", id, asset.AssetId, path);
        var indexed = await BooruMediaProjection.EntriesAsync(catalog.Read(), session.OpenMediaManifestAsync);
        TagQueueItem queued = Assert.IsType<TagQueueItem>(TagQueueItem.From(Assert.Single(indexed.Entries), DateTimeOffset.UtcNow));
        await session.EnqueueTagQueueAsync([queued]);
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        await page.ActivateAsync();
        Assert.True(page.Queue.Contains(queued.Key));
        List<string> handoffs = [];
        window.OpenFileForTests = window.CopyTextForTests = value => { handoffs.Add(value); return Task.CompletedTask; };
        await page.OpenExternal!(queued);
        await page.CopyPath!(queued);
        Assert.Equal(new[] { path, path }, handoffs);

        SetCeiling(BooruPostClaimRating.General);
        await page.OpenExternal!(queued);
        await page.CopyPath!(queued);
        await page.ShowInFolder!(queued);
        await WaitAsync(window, () => !page.Queue.Contains(queued.Key), "the tightened tagging projection");
        Assert.Equal(2, handoffs.Count);
        Assert.True((await session.LoadTagQueueAsync()).Contains(queued.Key));
        SetCeiling(BooruPostClaimRating.Explicit);
        await WaitAsync(window, () => page.Queue.Contains(queued.Key), "the original tagging row");
        var general = new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g");
        catalog.UpsertPost(general, DateTimeOffset.UtcNow);
        SetCeiling(BooruPostClaimRating.General);
        ContextGestures.Click(window.FindControl<Button>("MediaNavigationButton")!);
        MediaPage media = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await media.ActivateAsync();
        MediaLibraryEntry occurrence = Assert.Single(indexed.Entries);
        media.ShowOccurrences(new(occurrence, [occurrence]));
        Window occurrences = Assert.IsAssignableFrom<Window>(media.OccurrencesWindow);
        Assert.True(occurrences.IsVisible);
        Task showingDetails = media.ExecuteMediaMenuActionAsync!("media.details", occurrence, () => true);
        await WaitAsync(window, () => window.BooruDetailsWindow?.IsVisible == true, "the current post details");
        // A second catalog writer, as used by a background watcher, changes only the rating.
        catalog.UpsertPost(general with { Rating = BooruPostClaimRating.Explicit, RawRating = "e" }, DateTimeOffset.UtcNow);
        await showingDetails.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(window.BooruDetailsWindow);
        await WaitAsync(window, () => media.OccurrencesWindow == null, "the provider occurrences revoked in the same boundary refresh");
        Assert.False(occurrences.IsVisible);
        Assert.Null(occurrences.Content);
        media.ShowOccurrences(new(occurrence, [occurrence]));
        Assert.Null(media.OccurrencesWindow);
        Assert.True(window.ShowTaggingPage());
        await WaitAsync(window, () => !page.IsBusy && !page.Queue.Contains(queued.Key), "the reclassified medium removed from the current queue view");
        await page.OpenExternal!(queued);
        await page.CopyPath!(queued);
        Assert.Equal(new[] { path, path }, handoffs);
        Assert.True((await session.LoadTagQueueAsync()).Contains(queued.Key));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    });

    [Fact]
    public void LockingTheBottomTaggingDockCancelsTheStageResizeUntilUnlock() => WithTaggingPage(true, async (window, session, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        page.ApplyPanelPlacement(MediaSidebarPlacement.Bottom, save: false);
        page.ShownList.SelectedIndex = 0;
        await WaitAsync(window, () => page.PanelForTests?.BottomStageGrip is { IsEffectivelyVisible: true, Bounds.Width: > 0 },
            "the resize grip between the stage and tag editor");
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
        Control grip = sidebar.BottomStageGrip!;
        int saved = session.Config.TaggingPanelStageWidth;
        double width = sidebar.BottomStageWidth;
        Point start = grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
        Point end = start + new Vector(48, 0);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        await WaitAsync(window, () => sidebar.BottomStageWidth > width, "an in-progress stage resize");

        page.SetPanelLayoutLock(true, save: false);
        window.MouseUp(end, MouseButton.Left);
        Assert.False(grip.IsEffectivelyVisible);
        Assert.False(grip.IsEffectivelyEnabled);
        Assert.False(grip.Focus());
        Assert.Equal(width, sidebar.BottomStageWidth, 1);
        Assert.Equal(saved, session.Config.TaggingPanelStageWidth);

        page.SetPanelLayoutLock(false, save: false);
        await WaitAsync(window, () => grip.IsEffectivelyVisible && grip.IsEffectivelyEnabled, "the restored resize grip");
        ContextGestures.KeyStroke(grip, Key.Right, PhysicalKey.ArrowRight);
        await WaitAsync(window, () => session.Config.TaggingPanelStageWidth > width, "the stage width saved by the unlocked grip");
    });

    [Fact]
    public void F6CyclesThroughTheTaggingStageAndEnterOpensItsMedia() => WithTaggingPage(true, async (window, _, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        page.ShownList.SelectedIndex = 0;
        await WaitAsync(window, () => page.PanelForTests is { IsEffectivelyVisible: true, CanUseMediaActions: true },
            "the Tagging stage with its queued medium");
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
        Assert.False(sidebar.IsTabStop);
        page.FocusContent();
        Assert.True(page.ListPaneFocusTarget.IsKeyboardFocusWithin);
        Press(window, PhysicalKey.F6);
        Assert.True(sidebar.IsFocused);
        Press(window, PhysicalKey.F6, RawInputModifiers.Shift);
        Assert.True(page.ListPaneFocusTarget.IsKeyboardFocusWithin);
        Press(window, PhysicalKey.F6, RawInputModifiers.Shift);
        Assert.True(sidebar.IsFocused);

        Press(window, PhysicalKey.Enter);
        ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
        await WaitAsync(window, () => gallery is { IsVisible: true, Content: GalleryViewer { CurrentEntry: not null } },
            "the Tagging gallery opened with Enter on the stage");
    });

    [Fact]
    public void BottomStageMenuFocusesTheExistingTagEditor() => WithTaggingPage(true, async (window, _, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        page.ApplyPanelPlacement(MediaSidebarPlacement.Bottom, save: false);
        page.ShownList.SelectedIndex = 0;
        await WaitAsync(window, () => page.PanelForTests is { CanUseMediaActions: true } panel
            && panel.GetVisualDescendants().OfType<QuickTagSurface>().Any(editor => editor.IsEffectivelyVisible && editor.Session.Ready),
            "the inline tag editor in the bottom dock");
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
        QuickTagSurface editor = Assert.Single(sidebar.GetVisualDescendants().OfType<QuickTagSurface>(), control => control.IsEffectivelyVisible);
        Button more = Assert.Single(sidebar.GetVisualDescendants().OfType<Button>(), button => button.Name == "TaggingStageBarMore");
        ContextGestures.Click(more);

        MenuItem? rate = null;
        await WaitAsync(window, () => sidebar.Frame.ContextMenu is { IsOpen: true } menu
            && (rate = menu.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Tag, "media.rating.edit")))?.Command?.CanExecute(null) == true,
            "the rating and tagging command of the stage menu");
        ContextGestures.ClickMenuItem(rate!, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(rate)));
        await WaitAsync(window, () => editor.Input.IsKeyboardFocusWithin, "focus in the existing tag editor");
        Assert.Null(QuickTagPopover.Current);
    });

    [Fact]
    public void AQueuedArchiveOccurrenceCanBeRatedAndFavoritedAfterRecapture() => WithTaggingPage(true, async (window, session, key) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        TagQueueItem queued = Assert.Single(page.Queue.Items);
        // Finishing the metadata read can replace the decision target and
        // temporarily disable the stars even after the image is visible.
        await WaitAsync(window, () => page.PanelForTests is { IsEffectivelyVisible: true, CanUseMediaActions: true,
                IsReadingMetadata: false, MetadataTask.IsCompletedSuccessfully: true, IsShowingStalePicture: false } panel
            && panel.HeaderLine.Contains(queued.Name, StringComparison.Ordinal)
            && panel.FavoriteButton.IsEffectivelyEnabled
            && panel.StageBar?.VisibleControls().OfType<ToggleButton>()
                .Any(star => star.Name == "TaggingStageBarRating3" && star.IsEffectivelyEnabled && star.IsEffectivelyVisible) == true,
            "the sidebar decisions for the verified queued picture after recapture", milliseconds: BooruTestSupport.SlowCiWaitMs);
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
        ToggleButton favorite = sidebar.FavoriteButton;
        ToggleButton ThirdStar() => Assert.Single(sidebar.StageBar!.VisibleControls().OfType<ToggleButton>(),
            star => star.Name == "TaggingStageBarRating3");
        AssertFavoriteHelp(favorite, "viewer.favorite.add");

        await ContextGestures.ClickStageButtonAsync(window, ThirdStar());
        await WaitAsync(window, () => session.GetMediaRating(key) == 3 && ThirdStar().IsChecked == true,
            "rating from the sidebar star", milliseconds: BooruTestSupport.SlowCiWaitMs);

        Assert.True(Find<ListBoxItem>(window, "TaggingListEntry1").Focus());
        Press(window, PhysicalKey.Digit4);
        await WaitAsync(window, () => session.GetMediaRating(key) == 4
            && sidebar.DecisionRow.StarButtons[3].IsChecked == true, "rating from digit 4", milliseconds: BooruTestSupport.SlowCiWaitMs);

        Assert.True(Find<ListBoxItem>(window, "TaggingListEntry1").Focus());
        Press(window, PhysicalKey.M);
        await WaitAsync(window, () => session.GetFavorites().Any(entry => entry.Key == key) && favorite.IsChecked == true,
            "favorite from M", milliseconds: BooruTestSupport.SlowCiWaitMs);
        AssertFavoriteHelp(favorite, "viewer.favorite.remove");
        WindowState before = window.WindowState;
        Assert.NotEqual(WindowState.FullScreen, before);
        foreach (WindowState expected in new[] { WindowState.FullScreen, before })
        {
            Press(window, PhysicalKey.F);
            Assert.Equal(expected, window.WindowState);
            Assert.Contains(session.GetFavorites(), entry => entry.Key == key);
        }
        Assert.True(Find<ListBoxItem>(window, "TaggingListEntry1").Focus());
        Press(window, PhysicalKey.U);
        await WaitAsync(window, () => session.GetFavorites().All(entry => entry.Key != key) && favorite.IsChecked == false,
            "favorite removed by U", milliseconds: BooruTestSupport.SlowCiWaitMs);
        AssertFavoriteHelp(favorite, "viewer.favorite.add");

        static void AssertFavoriteHelp(ToggleButton favorite, string labelKey)
        {
            string tip = Texts.T(labelKey) + (labelKey == "viewer.favorite.add" ? " · M" : " · U");
            Assert.Equal(tip, ToolTip.GetTip(favorite));
            Assert.Equal(tip, AutomationProperties.GetHelpText(favorite));
        }
    });

    [Fact]
    public void TypingOnThePictureAndFinishingKeepsTheWholeTag() =>
        WithTaggingPage(false, async (window, session, key) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            Assert.True(page.StartButton.Focus());
            Press(window, PhysicalKey.Space);
            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            try
            {
                await WaitAsync(window, () => host.Content is GalleryViewer { IsTaggingMode: true, IsFocused: true,
                    TagSurface.Session.Ready: true }, "the picture with its tag editor available");
            }
            catch (TimeoutException error)
            {
                var current = host.Content as GalleryViewer;
                throw new TimeoutException($"{error.Message}, viewer={current != null}, tagging={current?.IsTaggingMode}, " +
                    $"focused={current?.IsFocused}, focus={window.FocusManager?.GetFocusedElement()?.GetType().Name}, " +
                    $"surface={current?.TagSurface != null}, ready={current?.TagSurface?.Session.Ready}", error);
            }
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            QuickTagSurface panel = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            var entry = Assert.IsType<GalleryEntry>(viewer.CurrentEntry);
            var subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
            var queueKey = viewer.Tagging!.Items[0].Key;

            Assert.True(TagKeyAtFocus(window, Key.D4, symbol: "4").Handled);
            await WaitAsync(window, () => session.GetMediaRating(key) == 4, "rating from the picture layer");
            Assert.True(TagKeyAtFocus(window, Key.O, symbol: "o").Handled);
            Assert.True(panel.Input.IsKeyboardFocusWithin);
            foreach (char letter in "range_circle")
                TypeTag(window, letter == '_' ? Key.OemMinus : Key.A + (letter - 'a'), letter.ToString(),
                    letter == '_' ? KeyModifiers.Shift : KeyModifiers.None);
            Assert.Equal("orange_circle", panel.Input.DraftText);

            // Reproduce pressing Done while the rating refresh still owns the tag target.
            Assert.True(viewer.RefreshMediaDetails());
            Assert.False(panel.CanEditTarget!.Invoke());
            viewer.TaggingDoneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(window, () => session.GetTagQueue()!.Items.Single(item => item.Key == queueKey).State == TagQueueState.Done,
                "the queued picture marked done");
            Assert.Contains(session.GetPublishedPrivateTagSnapshot().Snapshot!.TagsOf(subject), tag => tag.Name.Display == "orange_circle");
        }, includeSecondImage: true, pictureFocus: true);

    [Fact]
    public void TheGalleryTaggingLayersKeepTextAndChipNavigationAwayFromTheReaderAndMetadata() =>
        WithTaggingPage(false, async (window, session, key) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            Assert.True(page.StartButton.Focus());
            Press(window, PhysicalKey.Space);
            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await WaitAsync(window, () => host.Content is GalleryViewer { IsTaggingMode: true, IsFocused: true, DecisionRow.View.Available: true },
                "the focused gallery and its tag decisions");
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            QuickTagSurface panel = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            GalleryEntry entry = Assert.IsType<GalleryEntry>(viewer.CurrentEntry);
            TagQueueKey first = viewer.Tagging!.Items[0].Key;
            GalleryEntryKey initial = entry.EntryKey;
            Assert.Same(viewer, window.FocusManager?.GetFocusedElement());
            panel.Suggestions = TestSuggestions();

            foreach (Key blocked in new[] { Key.T, Key.R, Key.I, Key.Q })
                Assert.True(TagKeyAtFocus(window, blocked).Handled);
            Assert.Contains(Texts.T("tags.quick.scope.blocked", "T"), panel.Status.Text);
            CheckUnchanged(null);

            Assert.True(TagKeyAtFocus(window, Key.Enter).Handled);
            await WaitAsync(window, () => panel.Input.IsKeyboardFocusWithin, "Enter focusing the field");
            panel.Input.Dismiss();
            AssertEmptyRatingField();
            Assert.True(TagKeyAtFocus(window, Key.D4, KeyModifiers.Shift, "$").Handled);
            await WaitAsync(window, () => session.GetMediaRating(key) == 4 && viewer.DecisionRow?.View.Rating == 4,
                "Shift+4 rating the item from the empty tag field");
            AssertEmptyRatingField();
            viewer.RefreshMediaDetails();
            Assert.True(TagKeyAtFocus(window, Key.D0, KeyModifiers.Shift, ")").Handled);
            await WaitAsync(window, () => session.GetMediaRating(key) == null && viewer.DecisionRow?.View.Rating == null,
                "Shift+0 clearing the item rating from the empty tag field");
            AssertEmptyRatingField();
            // Repeat the rating so the text and chip probes still protect a nonempty rating.
            Assert.True(TagKeyAtFocus(window, Key.D4, KeyModifiers.Shift, "$").Handled);
            await WaitAsync(window, () => session.GetMediaRating(key) == 4 && viewer.DecisionRow?.View.Rating == 4,
                "the restored rating before testing the text and chip layers");

            void AssertEmptyRatingField()
            {
                Assert.True(panel.Input.IsKeyboardFocusWithin);
                Assert.False(panel.Input.HasSuggestionList);
                Assert.False(panel.Input.IsComposing);
                Assert.True(string.IsNullOrEmpty(panel.Input.Text));
            }

            TypeTag(window, Key.D1, "1");
            TypeTag(window, Key.G, "g");
            TypeTag(window, Key.I, "i");
            TypeTag(window, Key.R, "r");
            TypeTag(window, Key.L, "l");
            TypeTag(window, Key.T, "t");
            TypeTag(window, Key.F, "f");
            TypeTag(window, Key.S, "s");
            TypeTag(window, Key.D6, "6");
            Assert.Equal("1girltfs6", Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement()).Text);
            TypeTag(window, Key.D4, "$", KeyModifiers.Shift);
            await WaitAsync(window, () => panel.Input.Text == "1girltfs6$", "typed text in the gallery's tag input");
            CheckUnchanged(4);

            TaggingWalk walk = viewer.Tagging!;
            string position = viewer.PositionText;
            var controller = viewer.TagPanelController;
            var editor = window.FocusManager?.GetFocusedElement();
            ContextGestures.Click(viewer.SidePanel.PostButton);
            Assert.Equal(GallerySidePanelSegment.Post, viewer.SidePanel.Segment);
            Assert.False(viewer.IsTagPanelOpen);
            Assert.False(panel.IsEffectivelyVisible || panel.IsKeyboardFocusWithin);
            Assert.False(panel.CanEditTarget!.Invoke());
            Assert.True(viewer.IsKeyboardFocusWithin);
            viewer.RefreshMediaDetails();
            ContextGestures.Click(viewer.SidePanel.TagsButton);
            await WaitAsync(window, () => viewer is { IsTagPanelOpen: true, TagSurface.Session.Ready: true }
                && panel.Input.IsKeyboardFocusWithin && panel.CanEditTarget!.Invoke(), "the current queue editor after switching back from Post");
            Assert.Equal(GallerySidePanelSegment.Tags, viewer.SidePanel.Segment);
            Assert.Same(walk, viewer.Tagging);
            Assert.Same(panel, viewer.TagSurface);
            Assert.Same(controller, viewer.TagPanelController);
            Assert.Same(editor, window.FocusManager?.GetFocusedElement());
            Assert.Equal("1girltfs6$", panel.Input.Text);
            Assert.Equal(position, viewer.PositionText);
            CheckUnchanged(4);

            panel.Input.Dismiss();
            Assert.True(TagKeyAtFocus(window, Key.Escape).Handled);
            Assert.True(string.IsNullOrEmpty(panel.Input.Text));
            Assert.True(panel.Input.IsKeyboardFocusWithin);
            KeyModifiers choose = QuickTagKeys.ChooseModifier(ShortcutService.Current.Platform);
            Assert.True(TagKeyAtFocus(window, Key.D4, choose).Handled);
            MediaTagSubject subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
            await WaitAsync(window, () => session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(subject)
                .Any(tag => tag.Name.Display == "music") == true && !panel.Session.Busy, "the fourth suggestion being applied");
            CheckUnchanged(4);

            Button firstChip = panel.SuggestionButtons[0];
            Assert.True(TagKeyAtFocus(window, Key.Tab).Handled);
            Assert.True(firstChip.IsFocused);
            foreach ((Key letter, string symbol) in new[] { (Key.T, "t"), (Key.F, "f"), (Key.S, "s"), (Key.R, "r"), (Key.D4, "4"), (Key.D6, "6") })
                Assert.True(TagKeyAtFocus(window, letter, symbol: symbol).Handled);
            Assert.True(TagKeyAtFocus(window, Key.Right).Handled);
            Assert.True(panel.SuggestionButtons[1].IsFocused);
            Assert.True(TagKeyAtFocus(window, Key.End).Handled);
            Assert.True(panel.SuggestionButtons[^1].IsFocused);
            Assert.True(TagKeyAtFocus(window, Key.Home).Handled);
            Assert.True(firstChip.IsFocused);
            CheckUnchanged(4);

            Assert.True(TagKeyAtFocus(window, Key.Escape).Handled);
            Assert.Same(viewer, window.FocusManager?.GetFocusedElement());
            Assert.True(viewer.IsTagPanelOpen);
            viewer.SidePanel.TagsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(panel.Input.IsKeyboardFocusWithin);
            Assert.True(TagKeyAtFocus(window, Key.Enter, KeyModifiers.Alt).Handled);
            await WaitAsync(window, () => viewer.CurrentEntry?.EntryKey != initial && viewer.Tagging is { Busy: false }
                && session.GetTagQueue()!.Items.Single(item => item.Key == first).State == TagQueueState.Skipped,
                "Alt+Enter skipping exactly one entry");
            await WaitAsync(window, () => panel.Session.Ready && panel.Input.IsKeyboardFocusWithin,
                "the writing layer rebinding to the next entry");
            if (panel.Input.HasSuggestionList)
            {
                Assert.True(TagKeyAtFocus(window, Key.Escape).Handled);
                Assert.False(panel.Input.HasSuggestionList);
                Assert.True(panel.Input.IsKeyboardFocusWithin);
            }
            Assert.True(TagKeyAtFocus(window, Key.Escape).Handled);
            Assert.Same(viewer, window.FocusManager?.GetFocusedElement());
            Assert.True(viewer.IsTagPanelOpen && viewer.IsTaggingMode);
            Assert.True(TagKeyAtFocus(window, Key.Escape).Handled);
            await WaitAsync(window, () => !host.IsVisible && window.GalleryTagging == null && page.StartButton.IsFocused,
                "the second Escape leaving the walk and restoring focus to Start");

            void CheckUnchanged(int? stars)
            {
                Assert.Equal(initial, viewer.CurrentEntry?.EntryKey);
                Assert.Equal(stars, session.GetMediaRating(key));
                Assert.Null(session.GetMediaLabel(key));
                Assert.DoesNotContain(session.GetFavorites(), favorite => favorite.Key == key);
                Assert.False(window.ArchivePage.IsLargeReader);
                Assert.Null(QuickTagPopover.Current);
                Assert.All(session.GetTagQueue()!.Items, item => Assert.Equal(TagQueueState.Open, item.State));
            }
        }, includeSecondImage: true, pictureFocus: true);

    [Fact]
    public void TheQueuePopoverKeepsItsDigitsAndLettersAndReturnsTheThreadShortcutToTheRow() =>
        WithTaggingPage(false, async (window, session, key) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            ListBoxItem row = Find<ListBoxItem>(window, "TaggingListEntry1");
            page.ShownList.SelectedIndex = 0;
            Assert.True(row.Focus());
            // A Space that began on the row must lose its pending selection toggle when R opens the editor.
            TagKeyAtFocus(window, Key.Space, release: false);
            Press(window, PhysicalKey.R);
            await WaitAsync(window, () => page.TagPopover is { IsOpen: true, DecisionRow.View.Available: true, Surface.Input.IsKeyboardFocusWithin: true },
                "Rate and tag over the queue row");
            QuickTagPopover popover = page.TagPopover!;
            QuickTagSurface panel = popover.Surface!;
            TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(panel));
            panel.Suggestions = TestSuggestions();

            Assert.True(TagKeyAtFocus(root, Key.D4, KeyModifiers.Shift, "$").Handled);
            await WaitAsync(window, () => session.GetMediaRating(key) == 4, "rating from the popover's empty field");
            TypeTag(root, Key.D3, "3");
            TypeTag(root, Key.T, "t");
            await WaitAsync(window, () => panel.Input.Text == "3t", "typed text in the queue popover");
            panel.Input.Dismiss();
            TagKeyAtFocus(root, Key.Escape);
            Assert.True(popover.IsOpen);
            Assert.True(string.IsNullOrEmpty(panel.Input.Text));
            Assert.True(panel.SuggestionButtons[0].Focus());
            Assert.True(TagKeyAtFocus(root, Key.D2, symbol: "2").Handled);
            Assert.True(TagKeyAtFocus(root, Key.T, symbol: "t").Handled);
            Assert.True(TagKeyAtFocus(root, Key.F, symbol: "f").Handled);
            Assert.True(panel.SuggestionButtons[0].IsFocused);
            Assert.Null(session.GetMediaLabel(key));
            Assert.Equal(4, session.GetMediaRating(key));
            Assert.DoesNotContain(session.GetFavorites(), favorite => favorite.Key == key);
            Assert.Equal(TagQueueState.Open, session.GetTagQueue()!.Items[0].State);
            Assert.False(window.ArchivePage.IsLargeReader);

            Assert.True(TagKeyAtFocus(root, Key.Escape, release: false).Handled);
            await WaitAsync(window, () => page.TagPopover == null && row.IsFocused, "Escape returning focus to the queue row");
            row.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Escape });
            row.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
            Assert.Equal(1, page.SelectedCount);
            Assert.True(TagKeyAtFocus(window, Key.T).Handled);
            await WaitAsync(window, () => window.ArchivePage.IsLargeReader, "T opening the post from the queue row");
        });

    private static DelegateQuickTagSuggestions TestSuggestions() => new(request =>
        new[] { "alpha", "beta", "gamma", "music" }.Select((label, index) =>
        {
            Assert.True(PrivateTagName.TryCreate(label, out PrivateTagName? name, out _));
            return new QuickTagSuggestion(name!, null, 10 - index, QuickTagReason.Frequent, 1);
        }).ToArray());

    private static KeyEventArgs TagKeyAtFocus(TopLevel root, Key key, KeyModifiers modifiers = KeyModifiers.None,
        string? symbol = null, bool release = true)
    {
        Control focused = Assert.IsAssignableFrom<Control>(root.FocusManager?.GetFocusedElement());
        var press = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, KeySymbol = symbol };
        focused.RaiseEvent(press);
        if (release)
            focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = modifiers });
        return press;
    }

    private static void TypeTag(TopLevel root, Key key, string symbol, KeyModifiers modifiers = KeyModifiers.None)
    {
        Assert.False(TagKeyAtFocus(root, key, modifiers, symbol).Handled);
        TextBox editor = Assert.IsType<TextBox>(root.FocusManager?.GetFocusedElement());
        editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = symbol });
    }

    [Theory]
    [InlineData(1440, false, false)]
    [InlineData(760, true, false)]
    [InlineData(1440, false, true)]
    [InlineData(760, true, true)]
    public void StartingTheFocusWalkFromTheQueueReturnsToTheStartButtonAndKeepsSelection(int width, bool escape, bool stillLoading) =>
        WithTaggingPage(false, async (window, session, _) =>
        {
            BooruReviewTestPlatform.Resize(window, width);
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            ListBox list = page.ShownList;
            list.SelectedIndex = 1;
            TaggingQueueRow selected = Assert.IsType<TaggingQueueRow>(list.SelectedItem);
            Button start = Find<Button>(window, "TaggingStart");
            Assert.True(start.Focus());
            Press(window, PhysicalKey.Space);

            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await WaitAsync(window, () => host.IsVisible && host.Content is GalleryViewer { IsTaggingMode: true, IsKeyboardFocusWithin: true }, "the focused queue walk");
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            Assert.True(viewer.ShownChromePlan.DecisionRow);
            Assert.False(viewer.ShownChromePlan.Info);
            if (!escape)
            {
                ToggleButton favorite = Assert.IsType<GalleryDecisionRow>(viewer.DecisionRow).FavoriteButton;
                await WaitAsync(window, () => favorite.IsEffectivelyVisible && favorite.IsEffectivelyEnabled && favorite.Focusable,
                    "the favorite control in the Tags panel");
                Assert.True(favorite.Focus());
            }

            if (stillLoading)
            {
                object queueOperations = typeof(DesktopSessionHost)
                    .GetField("_tagQueueOperations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
                CancellationToken deadline = BooruComponentDispatcher.Cancellation;
                TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                using ManualResetEventSlim release = new();
                Task hold = Task.Run(() =>
                {
                    lock (queueOperations)
                    {
                        entered.SetResult();
                        release.Wait(deadline);
                    }
                }, deadline);
                Task reload = Task.CompletedTask;
                try
                {
                    await entered.Task.WaitAsync(deadline);
                    reload = page.ActivateAsync();
                    Assert.True(page.IsBusy);
                    Assert.False(start.IsEffectivelyEnabled);
                    Assert.True(viewer.IsKeyboardFocusWithin);
                    CloseWalk();
                    await WaitAsync(window, () => !host.IsVisible, "the gallery closed while the queue is loading");
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    Assert.True(page.IsBusy);
                    Assert.False(page.IsKeyboardFocusWithin);
                }
                finally
                {
                    release.Set();
                    await hold;
                }
                await reload;
            }
            else CloseWalk();
            await WaitAsync(window, () => !host.IsVisible && start.IsFocused, "keyboard focus on the original start button");
            Assert.Equal(1, page.SelectedCount);
            Assert.Equal(selected.Key, Assert.IsType<TaggingQueueRow>(list.SelectedItem).Key);

            void CloseWalk()
            {
                if (escape) CloseQueueWithEscape(window, viewer);
                else
                {
                    Button close = Find<Button>(viewer, "GalleryClose");
                    Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
                    Assert.True(close.IsFocused, "Shift+Tab from Favorite must reach Back to Tagging, got "
                        + (window.FocusManager?.GetFocusedElement() as Control)?.Name);
                    Press(window, PhysicalKey.Enter);
                }
            }
        }, includeSecondImage: true);

    [Fact]
    public void UndoInTheFocusWalkRestoresASelectionThatTemporarilyLeftTheFilter() => WithTaggingPage(false, async (window, _, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        page.Filter = TaggingQueueFilter.Open;
        page.ShownList.SelectedIndex = 0;
        TagQueueKey selected = Assert.IsType<TaggingQueueRow>(page.ShownList.SelectedItem).Key;
        Assert.True(page.StartButton.Focus());
        Press(window, PhysicalKey.Space);

        ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
        await WaitAsync(window, () => host.IsVisible && host.Content is GalleryViewer { IsTaggingMode: true, IsKeyboardFocusWithin: true }, "the walk over the open entries");
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
        Press(window, PhysicalKey.S);
        await WaitAsync(window, () => window.GalleryTagging is { Busy: false, Steps: 1 }
            && page.Rows.All(row => row.Key != selected), "the skipped row leaving the open filter");
        Assert.Equal(0, page.SelectedCount);

        Press(window, PhysicalKey.Backspace);
        await WaitAsync(window, () => window.GalleryTagging is { Busy: false, Steps: 0 }
            && page.Rows.Any(row => row.Key == selected), "undo putting the row back in the open filter");
        CloseQueueWithEscape(window, viewer);

        await WaitAsync(window, () => !host.IsVisible && page.StartButton.IsFocused, "focus returning to Start after undo");
        Assert.Equal(TaggingQueueFilter.Open, page.Filter);
        Assert.Equal(selected, Assert.IsType<TaggingQueueRow>(Assert.Single(page.ShownList.Selection.SelectedItems)).Key);
    }, extraDecidedState: TagQueueState.Done);

    [Fact]
    public void ANewRowClickAfterClosingCancelsSelectionAndStartFocusRestoration() => WithTaggingPage(false, async (window, _, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        TagQueueKey original = page.Rows[0].Key;
        TagQueueKey replacement = page.Rows[1].Key;
        page.ShownList.SelectedIndex = 0;
        Assert.True(page.StartButton.Focus());
        Press(window, PhysicalKey.Space);
        ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
        await WaitAsync(window, () => host.Content is GalleryViewer { IsTaggingMode: true }, "the focus walk");
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
        CloseQueueWithEscape(window, viewer);

        window.UpdateLayout();
        ListBoxItem clicked = Assert.IsType<ListBoxItem>(page.ShownList.ContainerFromIndex(1));
        ContextGestures.Click(clicked);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

        Assert.Equal(replacement, Assert.IsType<TaggingQueueRow>(Assert.Single(page.ShownList.Selection.SelectedItems)).Key);
        Assert.NotEqual(original, replacement);
        Assert.True(clicked.IsKeyboardFocusWithin);
        Assert.False(page.StartButton.IsFocused);
    }, includeSecondImage: true);

    [Fact]
    public void ContinuingAtAQueueRowReturnsSelectionAndFocusToThatRow() => WithTaggingPage(false, async (window, _, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        ListBox list = page.ShownList;
        TagQueueKey continuedAt = page.Rows[1].Key;
        list.SelectedIndex = 1;
        window.UpdateLayout();
        Assert.True(list.ContainerFromIndex(1)!.Focus());
        RawInputModifiers primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Press(window, PhysicalKey.Enter, primary);

        ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
        await WaitAsync(window, () => host.IsVisible && host.Content is GalleryViewer { IsTaggingMode: true, IsKeyboardFocusWithin: true }, "the walk opened from the selected row");
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
        Assert.Equal(continuedAt, viewer.Tagging!.Items[0].Key);
        CloseQueueWithEscape(window, viewer);

        await WaitAsync(window, () => !host.IsVisible && list.ContainerFromIndex(1) is { IsFocused: true }, "focus returned to the selected row");
        Assert.Equal(continuedAt, Assert.IsType<TaggingQueueRow>(Assert.Single(list.Selection.SelectedItems)).Key);
    }, includeSecondImage: true);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void QueueCommandReturnSelectsOnlyVisibleEntries(bool palette, bool hidden)
        => WithTaggingPage(false, async (window, session, _) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            await session.SetTagQueueStatesAsync([new(page.Rows[1].Key, TagQueueState.Done)]);
            await WaitAsync(window, () => page.Queue.Items.Count(item => item.State == TagQueueState.Done) == 2,
                "two finished entries beside the still open one");
            TagQueueKey lastShown = page.Rows[0].Key;
            page.Filter = hidden ? TaggingQueueFilter.Done : TaggingQueueFilter.All;
            TaggingQueueRow previous = page.Rows[^1];
            page.ShownList.SelectedItem = previous;
            window.UpdateLayout();
            Assert.True(page.ShownList.ContainerFromItem(previous)!.Focus());

            if (palette)
            {
                RawInputModifiers primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                Press(window, PhysicalKey.K, primary);
                await WaitAsync(window, () => window.OwnedWindows.Any(child => child.IsVisible), "the command palette");
                Window dialog = Assert.Single(window.OwnedWindows, child => child.IsVisible);
                dialog.PlatformImpl!.Activated?.Invoke();
                TextBox search = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "CommandPaletteSearch");
                Assert.True(search.Focus());
                dialog.KeyTextInput(CommandCatalog.Label("media.queue.open"));
                ListBox results = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), control => control.Name == "CommandPaletteResults");
                await WaitAsync(dialog, () => results.SelectedItem is CommandPaletteDialog.Entry { Id: "media.queue.open" }, "the queue command selected in the palette");
                dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await WaitAsync(window, () => !dialog.IsVisible, "the palette closing on Enter");
                window.PlatformImpl!.Activated?.Invoke();
                window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            }
            else Press(window, PhysicalKey.Q, RawInputModifiers.Alt);

            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await WaitAsync(window, () => host.IsVisible && host.Content is GalleryViewer { IsTaggingMode: true, IsKeyboardFocusWithin: true }, "the queue command's gallery");
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            Assert.Equal(lastShown, viewer.Tagging!.Items[0].Key);
            CloseQueueWithEscape(window, viewer);

            TagQueueKey expected = hidden ? previous.Key : lastShown;
            await WaitAsync(window, () => !host.IsVisible && window.FocusManager!.GetFocusedElement() is ListBoxItem
                { DataContext: TaggingQueueRow row } && row.Key == expected, "the visible return row focused");
            Assert.Equal(expected, Assert.IsType<TaggingQueueRow>(Assert.Single(page.ShownList.Selection.SelectedItems)).Key);
            Assert.Equal(hidden ? TaggingQueueFilter.Done : TaggingQueueFilter.All, page.Filter);
            Press(window, PhysicalKey.A, RawInputModifiers.Control);
            IEnumerable<TagQueueKey> expectedSelection = hidden
                ? page.Queue.Items.Where(item => item.State == TagQueueState.Done).Select(item => item.Key)
                : page.Rows.Select(row => row.Key);
            Assert.Equal(expectedSelection, page.ShownList.Selection.SelectedItems.Cast<TaggingQueueRow>().Select(row => row.Key));
            if (hidden)
            {
                Assert.Equal(2, page.ShownList.Selection.SelectedItems.Count);
                Assert.DoesNotContain(page.ShownList.Selection.SelectedItems.Cast<TaggingQueueRow>(), row => row.Item.State == TagQueueState.Open);
            }
            else Assert.Equal(3, page.ShownList.Selection.SelectedItems.Count);
        }, includeSecondImage: true, extraDecidedState: TagQueueState.Done);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShowInMediaSelectsTheExactTileOrExplainsThatTheCurrentFilterHidesIt(bool hidden)
        => WithTaggingPage(false, async (window, _, _) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            TagQueueKey targetKey = page.Rows.Single(row => row.Item.Name == "second.png").Key;
            bool IsTarget(MediaLibraryEntry entry) => TagQueueItem.From(entry, DateTimeOffset.UnixEpoch)?.Key == targetKey;
            ContextGestures.Click(window.FindControl<Button>("MediaNavigationButton")!);
            Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);
            MediaPage media = Assert.IsType<MediaPage>(window.MediaPageForTests);
            await media.BuildTask;
            // The archive scan may have published a partial tile set. Its final grouped
            // presentation runs separately from the index build.
            await media.PresentTask;
            Assert.Equal(2, media.ShownEntries.Count);
            MediaLibraryTile group = Assert.Single(media.Tiles, tile => tile.IsGroup);
            Assert.Equal(2, group.Occurrences.Count);
            Assert.Single(group.Occurrences, IsTarget);
            Assert.False(IsTarget(group.Entry));
            MediaLibraryEntry control = Assert.Single(media.Tiles, tile => !tile.IsGroup).Entry;
            Assert.NotEqual(group.Entry.Sha256, control.Sha256);
            TextBox search = Assert.Single(media.GetVisualDescendants().OfType<TextBox>(), control => control.Name == "MediaNameFilter");
            string prior = Assert.IsType<string>(control.Name);
            if (hidden)
            {
                Assert.True(search.Focus());
                window.KeyTextInput(prior);
                await WaitAsync(window, () => media.ShownEntries.Count == 1, "the Media filter hiding the target");
                Assert.DoesNotContain(Assert.Single(media.Tiles).Occurrences, IsTarget);
            }
            else
            {
                media.Grid.SelectedIndex = media.ShownEntries.ToList().FindIndex(entry => entry.Name == prior);
                Assert.Equal(prior, Assert.IsType<MediaLibraryTileRow>(media.Grid.SelectedItem).Entry.Name);
            }

            Assert.True(window.ShowTaggingPage());
            await WaitAsync(window, () => !page.IsBusy && page.Rows.Any(row => row.Key == targetKey), "the reopened queue containing the target");
            TaggingQueueRow target = Assert.Single(page.Rows, row => row.Key == targetKey);
            page.ShownList.SelectedItem = target;
            window.UpdateLayout();
            Assert.True(page.ShownList.ContainerFromItem(target)!.Focus());
            Press(window, PhysicalKey.M, RawInputModifiers.Alt);

            TextBlock note = Assert.Single(media.GetVisualDescendants().OfType<TextBlock>(), control => control.Name == "MediaSelectionNote");
            if (hidden)
            {
                await WaitAsync(window, () => note.IsEffectivelyVisible && note.Text == Texts.T("tagging.page.showInMedia.missing"), "a visible explanation for the hidden target");
                Assert.Equal(prior, search.Text);
                Assert.Equal(prior, Assert.Single(media.ShownEntries).Name);
                media.RefreshUserData();
                await media.PresentTask;
                window.UpdateLayout();
                Assert.Empty(media.Grid.Selection.SelectedItems);
                Assert.True(note.IsEffectivelyVisible);
                Assert.Equal(Texts.T("tagging.page.showInMedia.missing"), note.Text);
            }
            else
            {
                await WaitAsync(window, () => media.Grid.SelectedItem is MediaLibraryTileRow row && row.Tile.Occurrences.Any(IsTarget),
                    "the target occurrence selected in its duplicate tile");
                Assert.Single(media.Grid.Selection.SelectedItems);
                Assert.Same(media.Grid.ContainerFromIndex(media.Grid.SelectedIndex), window.FocusManager!.GetFocusedElement());
                Assert.False(note.IsEffectivelyVisible);
            }
        }, includeControlImage: true, secondImage: Convert.FromBase64String(
            // Identical bytes: the queue key belongs to the second occurrence, not the main entry of the grouped tile.
            "iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII="));

    [Fact]
    public void ShowInMediaWaitsForABuildThatReplacesTheAwaitedOne() => WithTaggingPage(false, async (_, session, _) =>
    {
        TaskCompletionSource firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        int nextBuild = 0;
        async Task<ArchiveReader> OpenReader(CancellationToken token)
        {
            // The cold path opens readers for both the first tiles and the full index.
            // Arm the barriers only for the explicit rebuilds.
            int build = Interlocked.Exchange(ref nextBuild, 0);
            if (build == 1) { firstEntered.SetResult(); await releaseFirst.Task.WaitAsync(deadline); }
            if (build == 2) { secondEntered.SetResult(); await releaseSecond.Task.WaitAsync(deadline); }
            return await session.OpenArchiveReaderAsync(token);
        }

        MediaPage media = new(OpenReader) { BackgroundPresentEntries = 0 };
        Window mediaWindow = new() { Width = 1000, Height = 700, Content = media };
        try
        {
            mediaWindow.Show();
            await media.ActivateAsync();
            await media.PresentTask;
            MediaLibraryEntry target = Assert.Single(media.ShownEntries);
            BooruComponentDispatcher.RecordPhase("starting the first explicit Media rebuild");
            Interlocked.Exchange(ref nextBuild, 1);
            Task first = media.RebuildAsync();
            await firstEntered.Task.WaitAsync(deadline);
            Task jump = media.SelectExactEntryAsync(entry => ReferenceEquals(entry, target), "missing", () => true);
            Assert.False(jump.IsCompleted);
            BooruComponentDispatcher.RecordPhase("starting the replacement Media rebuild");
            Interlocked.Exchange(ref nextBuild, 2);
            Task second = media.RebuildAsync();
            await secondEntered.Task.WaitAsync(deadline);

            BooruComponentDispatcher.RecordPhase("retiring the first rebuild while its replacement is blocked");
            releaseFirst.SetResult();
            await first.WaitAsync(deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(jump.IsCompleted);

            BooruComponentDispatcher.RecordPhase("releasing the replacement rebuild and awaiting selection");
            releaseSecond.SetResult();
            await second.WaitAsync(deadline);
            await jump.WaitAsync(deadline);
            MediaLibraryTileRow selected = Assert.IsType<MediaLibraryTileRow>(Assert.Single(media.Grid.Selection.SelectedItems));
            Assert.Same(target, selected.Entry);
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
            media.EndLifetime();
            mediaWindow.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturningToWithoutTagsReflectsAnIndependentTagWrite(bool addTag) =>
        WithTaggingPage(false, async (window, session, _) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            page.Filter = TaggingQueueFilter.Untagged;
            Assert.Equal(2, page.Rows.Count);
            TagQueueKey tagged = page.Rows[0].Key;
            TagQueueKey selected = page.Rows[1].Key;
            page.ShownList.SelectedIndex = 1;
            TagQueueSnapshot before = session.GetTagQueue()!;
            Button start = Find<Button>(window, "TaggingStart");
            Assert.True(start.Focus());
            Press(window, PhysicalKey.Space);

            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await WaitAsync(window, () => host.Content is GalleryViewer { IsTaggingMode: true, IsTagPanelOpen: true }, "the untagged focus walk");
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            Assert.Equal(tagged, viewer.Tagging!.Items[0].Key);
            QuickTagSurface panel = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            if (addTag)
            {
                GalleryEntry entry = Assert.IsType<GalleryEntry>(viewer.CurrentEntry);
                MediaTagSubject subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
                await panel.Session.AddAsync("focus-walk-tag");
                Assert.Contains(session.GetPublishedPrivateTagSnapshot().Snapshot!.TagsOf(subject), tag => tag.Name.Display == "focus-walk-tag");
            }

            Button close = Find<Button>(viewer, "GalleryClose");
            Assert.True(close.Focus());
            Press(window, PhysicalKey.Enter);
            await WaitAsync(window, () => !host.IsVisible && start.IsFocused, "the restored start button");
            Assert.Equal(TaggingQueueFilter.Untagged, page.Filter);
            Assert.Equal(addTag ? new[] { selected } : new[] { tagged, selected }, page.Rows.Select(row => row.Key));
            Assert.Equal(selected, Assert.IsType<TaggingQueueRow>(page.ShownList.SelectedItem).Key);
            TagQueueSnapshot after = session.GetTagQueue()!;
            Assert.Equal(before.Cursor, after.Cursor);
            Assert.Equal(before.Revision, after.Revision);
            Assert.All(after.Items, item => Assert.Equal(TagQueueState.Open, item.State));
        }, includeSecondImage: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFocusWalkCopiesPreviousImageTagsAfterPagingAndUndoesThemTogether(bool refreshBeforeCopy) =>
        WithTaggingPage(false, async (window, session, _) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            page.Filter = TaggingQueueFilter.Open;
            TagQueueKey[] visible = page.Rows.Select(row => row.Key).ToArray();
            Assert.Equal(2, visible.Length);
            page.ShownList.SelectedIndex = 0;
            Button start = Find<Button>(window, "TaggingStart");
            Assert.True(start.Focus());
            Press(window, PhysicalKey.Space);

            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await WaitAsync(window, () => host.Content is GalleryViewer { IsTaggingMode: true, IsTagPanelOpen: true }, "the focus queue walk");
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            Assert.Equal(visible, viewer.Tagging!.Items.Select(item => item.Key));
            GalleryEntry source = Assert.IsType<GalleryEntry>(viewer.CurrentEntry);
            QuickTagSurface panel = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            Button copy = viewer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryFocusCopyPreviousTags");
            Assert.False(copy.IsEffectivelyVisible);
            await WaitAsync(window, () => panel.Session.Ready && panel.CanEditTarget!.Invoke(), "the editable source image");
            await panel.Session.AddAsync("carry-one carry-two");

            viewer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryNext")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(window, () => viewer.CurrentEntry?.EntryKey != source.EntryKey
                && copy.IsEffectivelyVisible && copy.IsEnabled, "the previous image's tag offer");
            GalleryEntry destination = Assert.IsType<GalleryEntry>(viewer.CurrentEntry);
            TextBlock offer = viewer.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "GalleryFocusPreviousTagsList");
            Assert.Contains("carry-one", offer.Text);
            Assert.Contains("carry-two", offer.Text);
            await panel.Session.AddAsync("manual");
            Assert.Equal(new[] { "manual" }, Names(destination));

            if (refreshBeforeCopy)
            {
                // A session notification can start this refresh just before the click.
                Assert.True(viewer.RefreshMediaDetails());
                Assert.False(panel.CanEditTarget!.Invoke());
            }
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(window, () => Names(destination).Length == 3 && !panel.Session.Busy && !copy.IsEnabled, "the copied tags");
            Assert.Equal(new[] { "carry-one", "carry-two", "manual" }, Names(destination));
            Assert.False(copy.IsEnabled);

            viewer.TaggingBackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(window, () => Names(destination).Length == 1 && copy.IsEnabled, "the reverted tag transfer");
            Assert.Equal(destination.EntryKey, viewer.CurrentEntry?.EntryKey);
            Assert.Equal(new[] { "manual" }, Names(destination));
            Assert.Equal(new[] { "carry-one", "carry-two" }, Names(source));

            string[] Names(GalleryEntry entry)
            {
                MediaTagSubject subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
                return session.GetPublishedPrivateTagSnapshot().Snapshot!.TagsOf(subject).Select(tag => tag.Name.Display).Order().ToArray();
            }
        }, includeSecondImage: true, extraDecidedState: TagQueueState.Done);

    // The first written tag refreshes the medium's details. That must not replace the stamp's target before the rest is written.
    [Fact]
    public void StampAndNextWritesEveryStampTagAndFinishesTheImage() =>
        WithTaggingPage(false, async (window, session, _) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            page.Filter = TaggingQueueFilter.Open;
            page.ShownList.SelectedIndex = 0;
            Button start = Find<Button>(window, "TaggingStart");
            Assert.True(start.Focus());
            Press(window, PhysicalKey.Space);

            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await WaitAsync(window, () => host.Content is GalleryViewer { IsTaggingMode: true, IsTagPanelOpen: true }, "the focus queue walk");
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            GalleryEntry source = Assert.IsType<GalleryEntry>(viewer.CurrentEntry);
            QuickTagSurface panel = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            await WaitAsync(window, () => panel.Session.Ready && panel.CanEditTarget!.Invoke(), "the editable source image");
            // The first tag can trigger a real metadata refresh while the next
            // two are still being saved. It must not replace the source mid-entry.
            int writes = 0;
            bool deferred = false;
            void OnSourceTag(TagDialogChange change)
            {
                if (++writes != 1) return;
                Task before = viewer.MediaDetailsTask;
                deferred = viewer.RefreshMediaDetails() && ReferenceEquals(before, viewer.MediaDetailsTask);
            }
            panel.Session.Applied += OnSourceTag;
            try { await panel.Session.AddAsync("stamp-one stamp-two stamp-three"); }
            finally { panel.Session.Applied -= OnSourceTag; }
            MediaTagSubject original = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(source));
            Assert.Equal(new[] { "stamp-one", "stamp-three", "stamp-two" }, session.GetPublishedPrivateTagSnapshot().Snapshot!
                .TagsOf(original).Select(tag => tag.Name.Display).Order());
            Assert.Equal(3, writes);
            Assert.True(deferred, "Refreshing the first tag replaced the source while the entry was still being written.");
            await WaitAsync(window, () => panel.Session.Ready && panel.CanEditTarget!.Invoke(), "the refreshed source image");

            viewer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryNext")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(window, () => viewer.CurrentEntry?.EntryKey != source.EntryKey
                && panel.Session.Ready && panel.CanEditTarget!.Invoke(), "the editable next image");
            GalleryEntry target = Assert.IsType<GalleryEntry>(viewer.CurrentEntry);
            TagQueueKey key = TagQueueItem.From(target, DateTimeOffset.UnixEpoch)!.Key;
            panel.Session.Stamp.Replace(new[] { "stamp-one", "stamp-two", "stamp-three" });

            QuickTagStampResult result = await panel.ApplyStampAsync(reportAlreadyComplete: true);

            Assert.Equal(3, result.Given);
            Assert.True(result.Complete);
            MediaTagSubject subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(target));
            Assert.Equal(new[] { "stamp-one", "stamp-three", "stamp-two" }, session.GetPublishedPrivateTagSnapshot().Snapshot!
                .TagsOf(subject).Select(tag => tag.Name.Display).Order());
            await WaitAsync(window, () => session.GetTagQueue()!.Items.Single(item => item.Key == key).State == TagQueueState.Done,
                "the stamped image to be finished");
        }, includeSecondImage: true, extraDecidedState: TagQueueState.Done);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FinishedAndSkippedFiltersRefuseBothHeaderAndRowStarts(bool skipped) =>
        WithTaggingPage(false, async (window, session, _) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            Button start = Find<Button>(window, "TaggingStart");
            Assert.True(start.IsEnabled);
            TagQueueKey hidden = page.Queue.Items.First(item => item.State == TagQueueState.Open).Key;
            long revision = page.Queue.Revision;
            page.Filter = skipped ? TaggingQueueFilter.Skipped : TaggingQueueFilter.Done;

            Assert.False(start.IsEnabled);
            Assert.Contains(Texts.T("tagging.page.start.noVisibleOpen"), AutomationProperties.GetHelpText(start));
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Texts.T("tagging.page.start.noVisibleOpen"), page.StatusText.Text);
            TaggingQueueRow decided = Assert.Single(page.Rows);
            page.ShownList.SelectedIndex = 0;
            window.UpdateLayout();
            ListBoxItem row = Assert.IsType<ListBoxItem>(page.ShownList.ContainerFromItem(decided));
            Assert.True(row.Focus());
            Assert.False(page.CanRowCommand(TaggingCommands.ContinueHere));
            KeyGesture continueHere = Assert.IsType<KeyGesture>(CommandBindings.Gesture(TaggingCommands.ContinueHere));
            Assert.True(TagKeyAtFocus(window, continueHere.Key, continueHere.KeyModifiers).Handled);
            Assert.Equal(Texts.T("tagging.page.continue.notOpen"), page.StatusText.Text);
            await page.StartAsync(hidden);

            Assert.Null(window.GalleryTagging);
            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            Assert.False(host.IsVisible);
            Assert.Equal(revision, session.GetTagQueue()!.Revision);

            Assert.True(row.Focus());
            Press(window, PhysicalKey.Enter);
            await WaitAsync(window, () => host.IsVisible && host.Content is GalleryViewer { CurrentEntry: { } entry }
                && TagQueueItem.From(entry, DateTimeOffset.UnixEpoch)?.Key == decided.Key, "ordinary Enter opening the exact decided medium");
            Assert.Null(window.GalleryTagging);
            Assert.False(Assert.IsType<GalleryViewer>(host.Content).IsTaggingMode);
            Press(window, PhysicalKey.Escape);
            await WaitAsync(window, () => !host.IsVisible, "the ordinary gallery returning to Tagging");
            Assert.Equal(revision, session.GetTagQueue()!.Revision);
        }, includeSecondImage: true, extraDecidedState: skipped ? TagQueueState.Skipped : TagQueueState.Done);

    [Fact]
    public void ScopeChangesRetireAnOldContinueCommandAndAnOpeningFocusWalk() =>
        WithTaggingPage(false, async (window, session, _) =>
        {
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            page.Filter = TaggingQueueFilter.Open;
            page.ShownList.SelectedIndex = 1;
            var oldContinue = Assert.Single(page.ListMenuModel()!.Entries, entry => entry.Id == TaggingCommands.ContinueHere);
            Assert.True(oldContinue.Available);
            page.Filter = TaggingQueueFilter.All;
            Assert.True(page.CanRowCommand(TaggingCommands.ContinueHere));

            SemaphoreSlim commandGate = SessionCommandGate(session);
            await commandGate.WaitAsync();
            Task opening;
            try
            {
                oldContinue.Invoke!();
                Assert.False(page.IsBusy);
                opening = page.StartAsync(null);
                Assert.False(opening.IsCompleted);
                page.Filter = TaggingQueueFilter.Done;
            }
            finally { commandGate.Release(); }

            await opening;
            Assert.Null(window.GalleryTagging);
            Assert.False(window.FindControl<ContentControl>("GalleryHost")!.IsVisible);
            Assert.False(page.StartButton.IsEnabled);
        }, includeSecondImage: true, extraDecidedState: TagQueueState.Done);

    [Theory]
    [InlineData(Config.MediaPanelMinimumPageWidthMinimum, 898)] // 640 DIP for the list, 18 for the splitter, 240 for the sidebar.
    [InlineData(Config.MediaPanelMinimumPageWidthDefault, Config.MediaPanelMinimumPageWidthDefault)]
    public void SidebarShortcutsWorkWhileTheTaggingSidebarIsClosed(int minimumPageWidth, int effectiveMinimumWidth) => WithTaggingPage(false, async (window, session, _) =>
    {
        TaggingPage tagging = Assert.IsType<TaggingPage>(window.TaggingPage);
        ToggleButton toggle = Find<ToggleButton>(window, "TaggingPanelToggle");
        Assert.False(toggle.IsChecked);

        // r93: the Tagging sidebar is the shared stage (fixed header and bar, no overlay bars), so Shift+A has nothing to hide there
        // any more, as on the Media page since r87; it neither opens the sidebar nor changes the saved choice.
        bool autoHide = session.Config.MediaSidebarAutoHide;
        Press(window, PhysicalKey.A, RawInputModifiers.Shift);
        Assert.Equal(autoHide, session.Config.MediaSidebarAutoHide);
        Assert.False(toggle.IsChecked);

        // Under Auto placement on a narrow, tall window, Shift+I opens the sidebar at the bottom with facts visible.
        BooruReviewTestPlatform.Resize(window, 850);
        Press(window, PhysicalKey.I, RawInputModifiers.Shift);
        await WaitAsync(window, () => session.Config.TaggingPagePanel && tagging.PanelForTests?.FactsFlyout.IsOpen == true, "sidebar and facts popup from Shift+I");
        Assert.True(tagging.IsPanelShown && tagging.IsPanelAtBottom);
        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(tagging.PanelForTests);
        Assert.True(sidebar.UsesHorizontalContentLayout);
        Assert.DoesNotContain(sidebar.FactsFlyout.Body, sidebar.GetVisualDescendants());
        sidebar.FactsFlyout.Hide();

        // Under explicit Right placement, narrowing still reports the effective side minimum width.
        tagging.ApplyPanelPlacement(MediaSidebarPlacement.Right, save: false);
        tagging.RestorePanelEnabled(false);
        await WaitAsync(window, () => !tagging.IsPanelShown, "closed tagging sidebar");
        Press(window, PhysicalKey.I, RawInputModifiers.Shift);
        await WaitAsync(window, () => Find<TextBlock>(window, "TaggingStatus").Text == Texts.T("media.layout.panel.collapsed", effectiveMinimumWidth),
            "narrow side-placement status hint");
        Assert.False(Find<Control>(window, "TaggingPanel").IsEffectivelyVisible);

        BooruReviewTestPlatform.Resize(window, 1440);
        // The side dock reads the archived post after showing the picture. Its
        // section changes the picture height and moves the button during a press.
        MediaInfoSections sections = Assert.IsType<MediaInfoSections>(sidebar.SectionFocusScope);
        MediaInfoSection post = Assert.Single(sections.Sections, section => section.Kind == MediaInfoSectionKind.Post);
        await WaitAsync(window, () => sidebar.InfoToggle.IsEffectivelyVisible && post.HasContent,
            "the side dock with its post and info button after widening");
        Assert.False(sidebar.FactsFlyout.IsOpen);
        int clicks = 0, opened = 0, closed = 0;
        sidebar.InfoToggle.Click += (_, _) => clicks++;
        sidebar.FactsFlyout.Opened += (_, _) => opened++;
        sidebar.FactsFlyout.Closed += (_, _) => closed++;
        string route = await ContextGestures.TraceCenterClickAsync(window, sidebar.InfoToggle, MouseButton.Left);
        Assert.True(clicks == 1 && sidebar.FactsFlyout.IsOpen,
            $"Tagging facts after widening, clicks={clicks}, opened={opened}, closed={closed}, "
            + $"protected={sidebar.IsStageSectionProtected}, covered={sidebar.IsStageSectionCovered}, "
            + $"center={sidebar.InfoToggle.TranslatePoint(new Rect(sidebar.InfoToggle.Bounds.Size).Center, window)}, {route}");
    }, minimumPageWidth: minimumPageWidth);

    [Fact]
    public void ShutdownKeepsTheProfileUntilTheTaggingPlayerReleasesIt() => WithTaggingPage(true, async (window, session, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        await WaitAsync(window, () => page.PanelVideo != null, "the Tagging sidebar video slot");
        ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.PanelVideo);
        HeldPlayer player = new();
        Assert.True(await page.PanelVideoController.PlayAsync(slot, () => player));

        Task shutdown = window.DisposeAsync().AsTask();
        try
        {
            await WaitAsync(window, () => player.Releasing.Task.IsCompleted || shutdown.IsCompleted, "tagging player release during shutdown");
            Assert.False(session.IsProfileReleased);
            Assert.True(player.Releasing.Task.IsCompleted);
            Assert.False(shutdown.IsCompleted);
        }
        finally
        {
            player.FinishRelease.TrySetResult();
            await shutdown;
        }
        Assert.True(session.IsProfileReleased);
    });

    [Fact]
    public void SavingSidebarPlaybackPrefsUpdatesBothExistingSidebarControllers()
    {
        string waitingFor = "the Tagging queue in the shell";
        WithTaggingPage(true, async (window, session, key) =>
        {
            TaggingPage tagging = Assert.IsType<TaggingPage>(window.TaggingPage);
            waitingFor = "the Media page to open";
            ShowPage("MediaNavigationButton");
            MediaPage media = Assert.IsType<MediaPage>(window.MediaPageForTests);
            foreach (ReaderInlineVideoController controller in new[] { tagging.PanelVideoController, media.PanelVideoController })
                Assert.Equal((true, true, false), SidebarOptions(controller));

            waitingFor = "the archive reader to load the thread";
            ShowPage("ArchiveNavigationButton");
            ArchivePage reader = window.ArchivePage;
            await reader.LoadThreadAsync(key.Thread);
            window.UpdateLayout();
            reader.ApplyReaderMediaPreferences(reader.ReaderMedia with { Sidebar = true, SidebarAlways = true });
            window.Width = 1920;
            window.UpdateLayout();
            waitingFor = "the sidebar playback options in Settings";
            ContentControl settings = window.FindControl<ContentControl>("SettingsPageHost")!;
            ShowPage("SettingsNavigationButton");
            await WaitAsync(window, () => settings.Content is SettingsEditor { IsEffectivelyVisible: true, CanCommit: true },
                "the editable Settings page");
            var editor = Assert.IsType<SettingsEditor>(settings.Content);

            foreach ((string field, bool value) in new (string, bool)[]
            {
                (SettingsFieldId.ReaderSidebarVideoAutoplay, false),
                (SettingsFieldId.ReaderSidebarVideoLoop, false),
                (SettingsFieldId.ReaderSidebarVideoStartMuted, true)
            })
            {
                Assert.True(editor.RevealSetting(field));
                ContextGestures.Settle(window);
                ToggleSwitch input = Assert.IsType<ToggleSwitch>(editor.FindControl<ToggleSwitch>(field + "Input"));
                Assert.True(input.IsEffectivelyVisible && input.IsEffectivelyEnabled);
                Assert.Equal(!value, input.IsChecked);
                ContextGestures.Click(input);
                Assert.Equal(value, input.IsChecked);
            }
            Assert.True(editor.HasUnsavedChanges);
            Assert.IsType<Button>(editor.FindControl<Button>("SaveSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(window, () => SidebarOptions(tagging.PanelVideoController) == (false, false, true)
                && SidebarOptions(media.PanelVideoController) == (false, false, true), "sidebar playback preferences");

            Assert.Equal((false, false, true), (session.Config.ReaderSidebarVideoAutoplay, session.Config.ReaderSidebarVideoLoop,
                session.Config.ReaderSidebarVideoStartMuted));
            Assert.Equal((false, false, true), SidebarOptions(tagging.PanelVideoController));
            Assert.Equal((false, false, true), SidebarOptions(media.PanelVideoController));

            waitingFor = "the shell to shut down after the quick settings save";

            void ShowPage(string id) => Find<Button>(window, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            static (bool Autoplay, bool Loop, bool Muted) SidebarOptions(ReaderInlineVideoController controller) =>
                (controller.Options.SidebarAutoplay, controller.Options.SidebarLoop, controller.Options.SidebarStartMuted);
        }, () => waitingFor);
    }

    private sealed class HeldPlayer : IReaderInlineVideoPlayer
    {
        internal TaskCompletionSource Releasing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource FinishRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsPlaying => true;
        public Task StartAsync() => Task.CompletedTask;
        public Task PlayAsync() => Task.CompletedTask;
        public Task PauseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            Releasing.TrySetResult();
            return new ValueTask(FinishRelease.Task);
        }
    }

    private static void WithTaggingPage(bool panelEnabled, Func<MainWindow, DesktopSessionHost, FavoriteAssetKey, Task> test,
        Func<string>? waitingFor = null, int minimumPageWidth = Config.MediaPanelMinimumPageWidthDefault,
        bool includeSecondImage = false, TagQueueState? extraDecidedState = null, byte[]? secondImage = null, bool includeControlImage = false,
        bool pictureFocus = false) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruComponentDispatcher.Wait(RunAsync());

            async Task RunAsync()
            {
                using TempDirectory profile = new();
                using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
                ArchivedThreadView capture = RateAndTagWindowFixture.View(media);
                new Config
                {
                    DownloadPath = Path.Combine(profile.Path, "downloads"), FirstRunSetupVersion = 1, DownloadsPaused = true,
                    WorkspaceMode = "Advanced", Language = "en", TaggingPageView = "List", TaggingPagePanel = panelEnabled,
                    // With a visible strip the current tile receives entry focus. These cases exercise picture keys.
                    GalleryLayout = pictureFocus
                        ? new GalleryLayoutPreferences(GalleryLayoutChoice.Default, new GalleryLayoutChoice(Filmstrip: false))
                        : GalleryLayoutPreferences.Default,
                    ShortcutBindings = new ShortcutBindingsSection().Set("media.queue.open", [ShortcutGesture.Parse("Alt+Q")]),
                    MediaSidebarFacts = false, MediaSidebarAutoHide = false, MediaPanelMinimumPageWidth = minimumPageWidth
                }.SaveConfig(profile.Path);
                await RateAndTagWindowFixture.SeedAsync(profile.Path, capture);
                TagQueueItem item = Assert.IsType<TagQueueItem>(
                    TagQueueItem.From(Assert.Single(GallerySelection.Build(capture, [media.Snapshot]).Entries), DateTimeOffset.UnixEpoch));
                await RateAndTagWindowFixture.SeedAsync(profile.Path, capture);
                List<TagQueueItem> queued = [item];
                using var second = includeSecondImage || secondImage != null
                    ? await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false, image: secondImage,
                        fileName: "second.png", resource: capture.Summary.Id with { Thread = secondImage != null ? "43" : "41" })
                    : null;
                using var decided = extraDecidedState != null
                    ? await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false,
                        fileName: "decided.png", resource: capture.Summary.Id with { Thread = "45" })
                    : null;
                foreach (ArchiveAttachmentMatchingTests.Fixture extra in new[] { second, decided }.OfType<ArchiveAttachmentMatchingTests.Fixture>())
                {
                    ArchivedThreadView extraCapture = RateAndTagWindowFixture.View(extra);
                    await RateAndTagWindowFixture.SeedAsync(profile.Path, extraCapture);
                    queued.Add(Assert.IsType<TagQueueItem>(
                        TagQueueItem.From(Assert.Single(GallerySelection.Build(extraCapture, [extra.Snapshot]).Entries), DateTimeOffset.UnixEpoch)));
                }
                using var control = includeControlImage
                    ? await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false, fileName: "control.png",
                        resource: capture.Summary.Id with { Thread = "44" },
                        image: Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAFElEQVR4nGMQWaBBKmIY1TOqB4gAhzWgtTFiYlIAAAAASUVORK5CYII="))
                    : null;
                if (control != null) await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(control));

                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await session.StartAsync();
                await using (ArchiveReader reader = await session.OpenArchiveReaderAsync())
                {
                    ArchivedThreadView archived = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(item.Thread));
                    Assert.True(archived.Summary.Revision > 0);
                }
                await session.EnqueueTagQueueAsync(queued);
                if (extraDecidedState is { } state) await session.SetTagQueueStatesAsync([new(queued[^1].Key, state)]);
                await using MainWindow window = new(session) { Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass } };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;
                Assert.True(window.ShowTaggingPage());
                await WaitAsync(window, () => window.TaggingPage is { IsBusy: false } page && page.Queue.Count == queued.Count, "Tagging queue in the shell");
                FavoriteAssetKey key = FavoriteAssetKey.From(item.Thread, media.Asset);
                await test(window, session, key);
            }
        }, waitingFor);

    private static T Find<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control =>
            (AutomationProperties.GetAutomationId(control) is { Length: > 0 } automationId
                ? automationId : ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId()) == id);

    private static Task WaitAsync(Window window, Func<bool> condition, string expected, int milliseconds = 5000) => BooruTestSupport.WaitAsync(() =>
    {
        window.UpdateLayout();
        return condition();
    }, expected, milliseconds);

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
    }

    private static void CloseQueueWithEscape(Window window, GalleryViewer viewer)
    {
        Assert.True(viewer.IsTagPanelOpen);
        viewer.FocusGallerySurface();
        Assert.True(viewer.IsFocused);
        Press(window, PhysicalKey.Escape);
    }

    private static SemaphoreSlim SessionCommandGate(DesktopSessionHost session) => (SemaphoreSlim)typeof(DesktopSessionHost)
        .GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
}
