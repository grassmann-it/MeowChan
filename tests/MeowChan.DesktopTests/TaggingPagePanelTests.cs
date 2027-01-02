using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TaggingPagePanelTests
{
    private const string PanelId = "TaggingPanel";
    private const string PictureId = "ReaderMediaSidebarPicture";
    private const string CloseId = "ReaderMediaSidebarClose";
    private const string ToggleId = "TaggingPanelToggle";
    private const string HandleId = "TaggingPanelHandle";
    private const string FavoriteId = "ReaderMediaSidebarFavorite";
    private const string ThirdStarId = "TaggingStageBarRating3";
    private static readonly ResourceId ThreadId = new("4chan", "g", "123");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WidePanelKeepsTheNarrowChoiceAndSelection(bool grid) => WithPage(grid, async fixture =>
    {
        await fixture.ShowsAsync(1);
        fixture.ClickEntry(1);
        TaggingPage page = fixture.Page;
        page.TogglePanel();
        await fixture.WaitAsync(() => !fixture.Session.Config.TaggingPagePanel, "saved narrow choice");
        page.Width = 1400;
        fixture.Window.PlatformImpl!.Resize(new Size(1920, 900), WindowResizeReason.Application);
        Check(1599, false);
        Check(1600, true);
        Check(1568, true);
        Check(1567, false);
        Check(1600, true);
        page.TogglePanel();
        await fixture.WaitAsync(() => fixture.Session.Config.TaggingPagePanelClosedWide, "saved wide choice");
        Assert.False(fixture.Session.Config.TaggingPagePanel);
        page.ConfigurePanelInfo(ReaderMediaPreferences.From(fixture.Session.Config));
        Check(1400, false);
        Check(1600, false);
        page.TogglePanel();
        await fixture.WaitAsync(() => !fixture.Session.Config.TaggingPagePanelClosedWide, "manual reopening");
        Assert.False(fixture.Session.Config.TaggingPagePanel);
        Check(1600, true);
        page.ApplyPanelPlacement(MediaSidebarPlacement.Bottom, save: false);
        Check(1600, false);

        void Check(int width, bool visible)
        {
            page.Width = width;
            ContextGestures.Settle(fixture.Window);
            Assert.Equal(width, page.Bounds.Width);
            Assert.Equal(visible, page.IsPanelShown);
            Assert.Equal(visible, page.PanelToggle.IsChecked);
            Assert.Equal(1, fixture.FocusedNumber());
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DownArrowShowsTheNextMediumInThePanel(bool grid) => WithPage(grid, async fixture =>
    {
        await fixture.ShowsAsync(1);
        fixture.ClickEntry(1);
        fixture.Key(PhysicalKey.ArrowDown);
        int next = fixture.FocusedNumber();
        Assert.True(next > 1);
        await fixture.ShowsAsync(next);
        fixture.Page.SetViewMode(grid ? TaggingViewMode.List : TaggingViewMode.Grid, save: false);
        await fixture.ShowsAsync(next);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActivePrivacyProtectsTheSameBooruPreviewAcrossTheTaggingViews(bool grid) => WithPage(grid, async fixture =>
    {
        await fixture.ShowsAsync(1);
        await WaitForPreviewAsync(1, BooruPreviewTreatment.Show, "initial preview");
        string previewKey = Assert.IsType<string>(fixture.Panel.Load.ShownKey);
        // The first preview may have replaced the queue containers since
        // the last rendered frame. Publish their positions before the click.
        ContextGestures.Settle(fixture.Window);
        ContextGestures.CommitRender(fixture.Window);
        fixture.ClickEntry(1);
        TagQueueKey selected = fixture.Items[0].Key;
        Assert.Equal(selected, Assert.IsType<TaggingQueueRow>(Assert.Single(fixture.List.Selection.SelectedItems)).Key);
        Assert.Equal(previewKey, fixture.Panel.Load.ShownKey);
        fixture.Session.LocalMediaContent.SetPreviewPrivacy(true);
        await WaitForPreviewAsync(1, BooruPreviewTreatment.Blur, "live privacy change", previewKey);
        AssertProtectedThumbnail();
        fixture.Page.SetViewMode(grid ? TaggingViewMode.List : TaggingViewMode.Grid, save: false);
        await WaitForPreviewAsync(1, BooruPreviewTreatment.Blur, "view change with privacy active", previewKey);
        AssertProtectedThumbnail();
        Assert.Equal("42", fixture.Session.GetTagQueue()!.Items[0].BooruPost);

        var protectedSource = fixture.Picture.Source;
        BooruPreviewPresentation presentation = Assert.IsType<BooruPreviewPresentation>(Presentation());
        bool exposedWhileBound = false;
        presentation.PictureExposureChanged += () => exposedWhileBound |= presentation.IsPictureExposed
            && ReferenceEquals(protectedSource, fixture.Picture.Source);
        fixture.ClickEntry(2);
        await WaitForPreviewAsync(2, BooruPreviewTreatment.Show, "sidebar recycled for the unrelated image");
        Assert.NotSame(protectedSource, fixture.Picture.Source);
        Assert.False(exposedWhileBound);

        BooruPreviewPresentation? Presentation() => fixture.Picture.FindAncestorOfType<BooruPreviewPresentation>();

        async Task WaitForPreviewAsync(int number, BooruPreviewTreatment expected, string phase, string? protectedKey = null)
        {
            if (expected == BooruPreviewTreatment.Show) await fixture.ShowsAsync(number);
            try
            {
                await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap && fixture.Picture.IsEffectivelyVisible
                    && (Presentation()?.Treatment ?? BooruPreviewTreatment.Show) == expected
                    && (Presentation()?.IsPictureExposed ?? true) == (expected == BooruPreviewTreatment.Show), phase);
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException($"{phase} for {fixture.Items[number - 1].Key}. Expected {expected}, "
                    + $"treatment {Presentation()?.Treatment}, shown {fixture.Panel.Load.ShownKey}, "
                    + $"bitmap {fixture.Picture.Source is Bitmap}, visible {fixture.Picture.IsEffectivelyVisible}.", error);
            }
            if (expected == BooruPreviewTreatment.Blur)
            {
                Assert.Equal(protectedKey, fixture.Panel.Load.ShownKey);
                Assert.Null(fixture.Panel.Title.Text);
            }
        }

        void AssertProtectedThumbnail()
        {
            TaggingThumbnail thumbnail = Assert.Single(fixture.Entry(1).GetVisualDescendants().OfType<TaggingThumbnail>());
            BooruPreviewPresentation mask = Assert.Single(thumbnail.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            Assert.Equal(BooruPreviewTreatment.Blur, mask.Treatment);
            Assert.False(mask.IsPictureExposed);
            Assert.Equal(selected, Assert.IsType<TaggingQueueRow>(Assert.Single(fixture.List.Selection.SelectedItems)).Key);
        }
    }, booruFirst: true);

    [Fact]
    public void ADecodeStartedUnderAnOlderBoundaryCannotRestoreADeniedBooruPreview()
    {
        TaskCompletionSource decoding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WithPage(false, async fixture =>
        {
            try
            {
                await decoding.Task.WaitAsync(Deadline);
                PublishContentCeiling(fixture.Session, BooruPostClaimRating.General);
                await cancelled.Task.WaitAsync(Deadline);
                await fixture.WaitAsync(() => fixture.Page.Rows.Count == 0, "the revoked Booru row leaves the queue projection");
                bool published = false;
                fixture.Picture.PropertyChanged += (_, e) => published |= e.Property == Image.SourceProperty && e.NewValue is Bitmap;
                release.TrySetResult();
                await returned.Task.WaitAsync(Deadline);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                fixture.Pump();
                Assert.False(published);
                Assert.Null(fixture.Picture.Source);
                Assert.Null(fixture.Panel.Load.ShownKey);
                Assert.False(fixture.Page.PanelVideo?.IsOffered == true);
                Assert.Equal("42", fixture.Session.GetTagQueue()!.Items[0].BooruPost);
            }
            finally { release.TrySetResult(); }
        }, booruFirst: true, entryCount: 1, decode: async (entry, request, token) =>
        {
            Assert.Equal(BooruMediaIdentity.Thread("42"), entry.Key.Thread);
            var image = await GalleryImageCache.DecodeAsync(entry, request, token);
            using CancellationTokenRegistration cancellation = token.Register(() => cancelled.TrySetResult());
            decoding.TrySetResult();
            await release.Task;
            returned.TrySetResult();
            return image;
        });
    }

    [Fact]
    public void SwitchingToPrivacyCancelsAnInFlightBooruAutoplayAndProtectsItsPoster()
    {
        ManualClock clock = new();
        int playingRequests = 0;
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WithPage(false, async fixture =>
        {
            try
            {
                await fixture.ShowsAsync(1);
                ReaderInlineVideoSlot video = Assert.IsType<ReaderInlineVideoSlot>(fixture.Page.PanelVideo);
                await fixture.WaitAsync(() => video.IsOffered && fixture.Picture.Source is Bitmap,
                    "the video and its unprotected poster");
                clock.Advance(ReaderInlineVideoRules.AutoplayDelayMs);
                await fixture.WaitAsync(() => Volatile.Read(ref playingRequests) == 1, "the initial video requested playback");

                fixture.Session.LocalMediaContent.SetPreviewPrivacy(true);
                await cancelled.Task.WaitAsync(Deadline);
                await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap
                    && fixture.Picture.FindAncestorOfType<BooruPreviewPresentation>()?.Treatment == BooruPreviewTreatment.Blur,
                    "the video poster remains masked");
                release.TrySetResult();
                await returned.Task.WaitAsync(Deadline);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.False(video.IsOffered);
                Assert.Empty(fixture.Panel.GetVisualDescendants().OfType<GalleryVideoPlayer>().Where(player => player.IsEffectivelyVisible));
                clock.Advance(10 * ReaderInlineVideoRules.AutoplayDelayMs);
                fixture.Pump();
                Assert.Equal(1, Volatile.Read(ref playingRequests));
            }
            finally { release.TrySetResult(); }
        }, booruFirst: true, clock: clock, video: 1, openVideoManifest: OpenLateAsync,
            configure: config => config.ReaderSidebarVideoAutoplay = true);

        async Task<MediaAssetSnapshot> OpenLateAsync(string directory, CancellationToken token)
        {
            using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
            Interlocked.Increment(ref playingRequests);
            // Return the original even after cancellation to exercise the playback publication guard.
            await release.Task.WaitAsync(Deadline, CancellationToken.None);
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory, CancellationToken.None);
            returned.TrySetResult();
            return manifest;
        }
    }

    [Fact]
    public void TheSidebarStartsAtTheNextOpenEntryWithoutASelection() => WithPage(false, async fixture =>
    {
        Assert.Empty(fixture.List.SelectedItems!);
        await fixture.ShowsAsync(2);
    }, skipFirst: true);

    [Fact]
    public void AnEntryWithoutAPostShowsItsFilenameAndPosition() => WithPage(false, async fixture =>
    {
        fixture.ClickEntry(1);
        fixture.Key(PhysicalKey.End);
        Assert.Equal(12, fixture.FocusedNumber());
        await fixture.ShowsAsync(12);
        Assert.DoesNotContain("No.", fixture.PanelText("ReaderMediaSidebarHeading"));
    });

    [Fact]
    public void AThreadAttachmentShowsItsFilenameAsTheHeadingEvenWhenItHasAPostId() => WithPage(false, async fixture =>
    {
        TagQueueItem attachment = fixture.Items[0];
        Assert.NotNull(attachment.PostId);
        await fixture.ShowsAsync(1);
        Assert.Equal(attachment.Name, fixture.PanelText("ReaderMediaSidebarHeading"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RapidNavigationKeepsTheLatestPictureAfterAnOldDecodeCompletes(bool grid)
    {
        ManualClock clock = new();
        List<(string File, long Time)> decodes = [];
        TaskCompletionSource firstDecoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Bitmap> firstBitmap = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WithPage(grid, async fixture =>
        {
            try
            {
                await fixture.ShowsAsync(1);
                await fixture.WaitAsync(() => fixture.Picture.Source != null, "initial image");
                fixture.ClickEntry(1);
                fixture.Key(grid ? PhysicalKey.ArrowRight : PhysicalKey.ArrowDown);
                await firstDecoded.Task.WaitAsync(Deadline);
                for (int index = 1; index < 9; index++)
                    fixture.Key(!grid ? PhysicalKey.ArrowDown : index % 2 == 0 ? PhysicalKey.ArrowRight : PhysicalKey.ArrowLeft);
                fixture.Key(PhysicalKey.ArrowDown);
                int final = fixture.FocusedNumber();
                if (grid) Assert.True(final > 2);
                else Assert.Equal(11, final);
                clock.Advance(119);
                fixture.Pump();
                Assert.Equal(2, decodes.Count);
                clock.Advance(1);
                await fixture.ShowsAsync(final);
                await fixture.WaitAsync(() => fixture.Picture.Source != null, "latest image");
                Assert.Equal(new[] { ("file-1.png", 0L), ("file-2.png", 0L), ($"file-{final}.png", 120L) }, decodes);
                object? shown = fixture.Picture.Source;
                releaseFirst.TrySetResult();
                Bitmap late = await firstBitmap.Task.WaitAsync(Deadline);
                fixture.Pump();
                Assert.NotSame(late, shown);
                Assert.Same(shown, fixture.Picture.Source);

                await fixture.Session.SetTagQueueStatesAsync([KeyValuePair.Create(fixture.Items[final - 1].Key, TagQueueState.Skipped)]);
                fixture.Find<ComboBox>(fixture.Window, "tagging.filter").SelectedIndex = (int)TaggingQueueFilter.Open;
                await fixture.Page.ActivateAsync();
                await fixture.WaitAsync(() => !fixture.Panel.HeaderLine.Contains($"file-{final}.png", StringComparison.Ordinal)
                    && !ReferenceEquals(fixture.Picture.Source, shown), "filtered medium released");
                await fixture.Session.ClearTagQueueAsync();
                await fixture.Page.ActivateAsync();
                await fixture.WaitAsync(() => fixture.Picture.Source == null && !fixture.Picture.IsEffectivelyVisible
                    && !fixture.Find<Button>(fixture.Panel, "ReaderMediaSidebarOpen").IsEffectivelyEnabled, "empty sidebar");
            }
            finally { releaseFirst.TrySetResult(); }
        }, clock: clock, decode: async (entry, request, token) =>
        {
            bool gated = entry.Asset.RequestedFileName == "file-2.png";
            decodes.Add((entry.Asset.RequestedFileName, clock.Now));
            var image = await GalleryImageCache.DecodeAsync(entry, request, gated ? CancellationToken.None : token);
            if (gated)
            {
                firstDecoded.TrySetResult();
                await releaseFirst.Task;
                firstBitmap.TrySetResult(image.Bitmap);
            }
            return image;
        });
    }

    [Fact]
    public void ATagEditorCloseResumesThePendingCursorAfterItsTick() => WithPage(false, async fixture =>
    {
        fixture.ClickEntry(1);
        fixture.Key(PhysicalKey.ArrowDown);
        await fixture.ShowsAsync(2);
        await fixture.WaitForTagTargetAsync();
        fixture.Key(PhysicalKey.ArrowDown);
        Assert.Equal(3, fixture.FocusedNumber());
        // The previous medium remains the popover target while a cursor update is pending.
        Task edit = fixture.Panel.EditTagsFromShortcutAsync();
        Control popup = await fixture.WaitForPopoverAsync();
        fixture.Clock!.Advance(120);
        fixture.Pump();
        Assert.Contains("file-2.png", fixture.Panel.HeaderLine);
        fixture.Key(PhysicalKey.Escape, root: TopLevel.GetTopLevel(popup));
        await edit;
        await fixture.ShowsAsync(3);
        Assert.Empty(fixture.Session.GetPublishedPrivateTagSnapshot().Snapshot!.Tags);
    }, clock: new ManualClock());

    [Fact]
    public void DockingKeepsTheOpenTagEditorAndItsDraft() => WithPage(false, async fixture =>
    {
        await fixture.ShowsAsync(1);
        fixture.Window.PlatformImpl!.Activated?.Invoke();
        fixture.Page.ApplyPanelPlacement(MediaSidebarPlacement.Bottom, save: false);
        fixture.Pump();
        Assert.True(fixture.Page.IsPanelAtBottom);
        ReaderMediaSidebar sidebar = fixture.Panel;
        Control grip = Assert.IsAssignableFrom<Control>(sidebar.DockDragHeader);
        Grid host = Assert.IsType<Grid>(sidebar.GetVisualParent());
        QuickTagSurface kept = await fixture.OpenInlineEditorAsync();
        kept.Input.Text = "draft in inline editor";

        Point titleHit = Assert.IsType<Point>(sidebar.Title.TranslatePoint(new Rect(sidebar.Title.Bounds.Size).Center, grip));
        AdaptiveMediaPanelDockTests.DragDock(fixture.Window, host, grip, PanelDragEdge.Left, localStart: titleHit);
        Assert.False(fixture.Page.IsPanelAtBottom);
        Assert.Same(kept, fixture.InlineEditor);
        Assert.Equal("draft in inline editor", kept.Input.Text);
        Assert.True(kept.Input.IsKeyboardFocusWithin);
        AdaptiveMediaPanelDockTests.DragDock(fixture.Window, host, grip, PanelDragEdge.Bottom);
        Assert.True(fixture.Page.IsPanelAtBottom);
        Assert.Same(kept, fixture.InlineEditor);
        Assert.Equal("draft in inline editor", kept.Input.Text);
        Assert.True(kept.Input.IsKeyboardFocusWithin);
        Assert.Empty(fixture.StoredTags(1));
    }, configure: ConfigureInlineTagDock);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectSelectionStampUndoKeepsTheNewSelectionAndFocus(bool grid) => WithPage(grid, async fixture =>
    {
        const string name = "cursor tag";
        TagId tag = (await fixture.Session.DefinePrivateTagAsync(name)).Tag;
        MediaTagSubject.Local first = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(fixture.Items[0].ToLibraryEntry()));
        await fixture.Session.SetMediaSubjectTagAsync(tag, first, true);
        AssertSelection();
        fixture.ClickEntry(1);
        AssertSelection(1);
        fixture.ClickEntry(2, RawInputModifiers.Control);
        AssertSelection(1, 2);

        Button undo = fixture.Find<Button>(fixture.Window, "TaggingStampUndo");
        Assert.False(undo.IsEffectivelyVisible);
        ApplyStamp();
        await fixture.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEffectivelyEnabled, "undo for the direct selection stamp");
        Assert.Equal(new[] { name }, fixture.StoredTags(1));
        Assert.Equal(new[] { name }, fixture.StoredTags(2));
        Assert.Empty(fixture.StoredTags(3));

        Panel feedback = fixture.Page.GetVisualDescendants().OfType<Panel>().Single(control => control.Name == "TaggingFeedback");
        TextBlock status = fixture.Page.StatusText;
        Assert.True(status.IsEffectivelyVisible);
        Rect wideStatus = BoundsIn(status, feedback), wideUndo = BoundsIn(undo, feedback);
        Assert.True(wideStatus.Width > 0 && wideUndo.Width > 0 && wideStatus.Right <= wideUndo.Left
            && wideStatus.Bottom > wideUndo.Top && wideUndo.Bottom > wideStatus.Top,
            $"Expected status then undo on one line: {wideStatus}, {wideUndo}.");
        // Let either control fit on its own, but not both on the same line.
        double originalMaxWidth = feedback.MaxWidth;
        feedback.MaxWidth = Math.Ceiling(Math.Max(wideStatus.Width, wideUndo.Width));
        fixture.Pump();
        Rect narrowStatus = BoundsIn(status, feedback), narrowUndo = BoundsIn(undo, feedback);
        Rect area = new Rect(feedback.Bounds.Size).Inflate(.5);
        Assert.True(status.IsEffectivelyVisible && undo.IsEffectivelyVisible && undo.IsEffectivelyEnabled);
        Assert.True(narrowStatus.Height > 0 && narrowUndo.Height > 0 && narrowStatus.Bottom <= narrowUndo.Top
            && area.Contains(narrowStatus) && area.Contains(narrowUndo),
            $"Expected status above undo inside the narrow feedback area {area}: {narrowStatus}, {narrowUndo}.");
        feedback.MaxWidth = originalMaxWidth;
        fixture.Pump();

        long stampedRevision = fixture.Session.GetPublishedPrivateTagSnapshot().Snapshot!.Revision;
        ApplyStamp();
        await fixture.WaitAsync(() => fixture.Page.StatusText.Text?.Contains(
            Texts.T("tags.quick.stamp.complete"), StringComparison.Ordinal) == true, "the repeated stamp to report no change");
        Assert.Equal(stampedRevision, fixture.Session.GetPublishedPrivateTagSnapshot().Snapshot!.Revision);

        fixture.ClickEntry(3);
        AssertThirdEntrySelectedAndFocused();
        fixture.Click(undo);
        await fixture.WaitAsync(() => !undo.IsEffectivelyVisible, "the original stamp to be undone");
        Assert.Equal(new[] { name }, fixture.StoredTags(1));
        Assert.Empty(fixture.StoredTags(2));
        Assert.Empty(fixture.StoredTags(3));
        AssertThirdEntrySelectedAndFocused();

        void ApplyStamp()
        {
            fixture.Click(fixture.Page.SelectionMoreButton);
            ContextMenu menu = Assert.IsType<ContextMenu>(fixture.Page.OpenSelectionMenu);
            MenuItem apply = fixture.Find<MenuItem>(menu, TaggingCommands.ApplyStamp);
            Assert.True(apply.IsEffectivelyEnabled);
            fixture.Click(apply);
        }

        void AssertSelection(params int[] numbers)
        {
            TagQueueKey[] expected = numbers.Select(number => fixture.Items[number - 1].Key).ToArray();
            TagQueueKey[] actual = fixture.List.SelectedItems!.Cast<TaggingQueueRow>().Select(row => row.Key).ToArray();
            Assert.Equal(expected, actual);
            Assert.Equal(expected.Length, fixture.List.Selection.SelectedIndexes.Count);
            Assert.Equal(expected.Length, fixture.Page.SelectedCount);
        }

        void AssertThirdEntrySelectedAndFocused()
        {
            TaggingQueueRow selected = Assert.Single(fixture.List.SelectedItems!.Cast<TaggingQueueRow>());
            Assert.Equal(fixture.Items[2].Key, selected.Key);
            Assert.Equal(3, fixture.FocusedNumber());
        }
    }, macOS: false);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RatingAndTaggingWriteOnlyTheCursorWhileTheSelectionStaysInTheQueue(bool grid, bool macOS) => WithPage(grid, async fixture =>
    {
        // The stamp gives existing tags only.
        await fixture.Session.DefinePrivateTagAsync("cursor tag");
        fixture.ClickEntry(1);
        await fixture.WaitForTagTargetAsync();
        RawInputModifiers primary = macOS ? RawInputModifiers.Meta : RawInputModifiers.Control;
        fixture.ClickEntry(2, primary);
        fixture.ClickEntry(3, primary);
        Assert.Equal(3, fixture.List.SelectedItems!.Count);
        fixture.Key(grid ? PhysicalKey.ArrowRight : PhysicalKey.ArrowDown, primary);
        Assert.Equal(4, fixture.FocusedNumber());
        await fixture.ShowsAsync(4);
        await fixture.WaitForTagTargetAsync();
        fixture.Key(PhysicalKey.M);
        fixture.Key(PhysicalKey.Digit3);
        Assert.Empty(fixture.Session.GetMediaRatings());
        Assert.Empty(fixture.Session.GetFavorites());
        Assert.True(fixture.Find<TextBlock>(fixture.Window, "TaggingStatus").IsEffectivelyVisible);
        Assert.Contains("R", fixture.Find<TextBlock>(fixture.Window, "TaggingStatus").Text);

        ToggleButton star = fixture.Star();
        Assert.True(star.Focusable && star.IsTabStop && star.IsEffectivelyVisible && star.IsEffectivelyEnabled);
        fixture.Click(star);
        FavoriteAssetKey key = AssetKey(fixture.Items[3]);
        await fixture.WaitAsync(() => fixture.Session.GetMediaRating(key) == 3, "the cursor rating");
        Assert.Equal(key, Assert.Single(fixture.Session.GetMediaRatings()).Key);
        await fixture.WaitAsync(() => fixture.Star().IsChecked == true, "the selected third star");
        Assert.True(fixture.Star().IsTabStop);
        Assert.Equal(4, fixture.FocusedNumber());
        if (fixture.FindOrDefault<Control>(fixture.Panel, "ReaderMediaSidebarInfoBar") != null)
        {
            fixture.Click(fixture.Star());
            await fixture.WaitAsync(() => fixture.Session.GetMediaRating(key) == null && fixture.Star().IsChecked == false,
                "clear the active star");
            if (!grid) await WaitForRatingRowAsync(null, "cleared star");
            fixture.Click(fixture.Star());
            // The session publishes before the stage has finished applying the rating.
            await fixture.WaitAsync(() => fixture.Session.GetMediaRating(key) == 3 && fixture.Star().IsChecked == true,
                "restore the third star");
            Assert.Equal(4, fixture.FocusedNumber());
        }
        if (!grid) await WaitForRatingRowAsync("3", "third star before opening the editor");
        // This fixture starts with an expanded tag dock. Wait for its bound editor,
        // not just the space that could host it, before testing the focus shortcut.
        await fixture.WaitAsync(() => fixture.InlineEditor is { Session.Ready: true, Input.IsEffectivelyEnabled: true },
            "the expanded tag dock bound to the rated file");

        QuickTagSurface editor = await fixture.OpenInlineEditorAsync();
        await fixture.ShowsAsync(4);
        Button stamp = editor.StampButton;
        Assert.True(stamp.IsEffectivelyEnabled);
        fixture.Click(stamp);
        await fixture.WaitAsync(() => fixture.StoredTags(4).Contains("cursor tag"), "stamped cursor tag");
        editor.FocusField();
        fixture.Key(PhysicalKey.Escape);
        await fixture.WaitAsync(() => fixture.InlineEditor == null, "closed inline tag editor");

        for (int number = 1; number <= 4; number++)
            Assert.Equal(number == 4 ? new[] { "cursor tag" } : Array.Empty<string>(), fixture.StoredTags(number));
        TagQueueSnapshot queue = fixture.Session.GetTagQueue()!;
        Assert.Equal(fixture.Items.Select(item => item.Key), queue.Items.Select(item => item.Key));
        Assert.All(queue.Items, item => Assert.Equal(TagQueueState.Open, item.State));
        fixture.Page.SetViewMode(TaggingViewMode.List, save: false);
        await fixture.WaitAsync(() => fixture.FindOrDefault<TextBlock>(fixture.Entry(4), "TaggingQueueRowTags")?.Text == "1", "updated cursor tag count");
        Assert.Equal("3", fixture.Find<TextBlock>(fixture.Entry(4), "TaggingQueueRowRating").Text);

        fixture.ClickEntry(4);
        fixture.Key(PhysicalKey.M);
        await fixture.WaitAsync(() => fixture.Session.GetFavorites().Any(entry => entry.Key == key), "favorite from M");
        await fixture.WaitAsync(() => fixture.Find<ToggleButton>(fixture.Panel, FavoriteId).IsChecked == true, "sidebar favorite");
        await fixture.WaitAsync(() => fixture.FindOrDefault<ListBoxItem>(fixture.List, "TaggingListEntry4") is { IsKeyboardFocusWithin: true } entry
            && fixture.FindOrDefault<Control>(entry, "TaggingQueueRowFavorite") is { IsEffectivelyVisible: true }, "favorite on the focused row");
        fixture.Key(PhysicalKey.Digit0, RawInputModifiers.Shift);
        await fixture.WaitAsync(() => fixture.Session.GetMediaRating(key) == null, "clear rating by Shift+0");
        await WaitForRatingRowAsync(null, "cleared list rating after Shift+0");
        fixture.Key(PhysicalKey.Digit3);
        await fixture.WaitAsync(() => fixture.Session.GetMediaRating(key) == 3, "rating by 3");
        await WaitForRatingRowAsync("3", "updated list rating after 3");
        fixture.Key(PhysicalKey.Digit0);
        await fixture.WaitAsync(() => fixture.Session.GetMediaRating(key) == null, "clear rating by 0");
        await WaitForRatingRowAsync(null, "cleared list rating after 0");

        // Switch views after the store publishes the rating but before the page rebinds the rows.
        var execute = fixture.Page.ExecutePanelDecisionAsync!;
        TaskCompletionSource refresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Page.ExecutePanelDecisionAsync = async (id, media, current) =>
        {
            await execute(id, media, current);
            await refresh.Task;
        };
        try
        {
            fixture.Key(PhysicalKey.Digit3, RawInputModifiers.Shift);
            await fixture.WaitAsync(() => fixture.Session.GetMediaRating(key) == 3, "rating by Shift+3");
            fixture.Page.SetViewMode(TaggingViewMode.Grid, save: false);
            await fixture.ShowsAsync(4);
            await fixture.WaitAsync(() => CursorBadges() is { IsEffectivelyVisible: true, State.Rating: null }, "grid tile before the rating refresh");
        }
        finally { refresh.TrySetResult(); }

        await fixture.WaitAsync(() => CursorBadges() is { IsEffectivelyVisible: true } badges
            && badges.Plan.Badges.Any(b => b.Badge.Id == MediaBadgeId.Favorite)
            && badges.Plan.Badges.Any(b => b.Badge.Id == MediaBadgeId.Rating && b.Badge.Label == "3"), "visible grid badges");
        fixture.Key(PhysicalKey.ArrowLeft);
        await fixture.ShowsAsync(fixture.FocusedNumber());
        Assert.NotEqual(4, fixture.FocusedNumber());

        MediaBadgeView? CursorBadges() => fixture.FindOrDefault<ListBoxItem>(fixture.List, "TaggingGridEntry4") is { } entry
            ? fixture.FindOrDefault<MediaBadgeView>(entry, "TaggingTileBadges") : null;

        // Ratings can be read from storage before the page finishes rebinding the focused row.
        Task WaitForRatingRowAsync(string? rating, string expected) => fixture.WaitAsync(() =>
            fixture.FindOrDefault<ListBoxItem>(fixture.List, "TaggingListEntry4") is { IsKeyboardFocusWithin: true } entry
            && fixture.FindOrDefault<TextBlock>(entry, "TaggingQueueRowRating") is { } label && label.Text == rating,
            expected + " on the focused row");
    }, macOS: macOS, configure: ConfigureInlineTagDock);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RatingAloneFromTheTaggingRateAndTagPopoverRefreshesTheQueueRow(bool closeDuringWrite) => WithPage(false, async fixture =>
    {
        fixture.Page.TogglePanel();
        fixture.Pump();
        Assert.False(fixture.Page.IsPanelShown);
        Control entry = fixture.Entry(1);
        fixture.Click(entry);
        FavoriteAssetKey key = AssetKey(fixture.Items[0]);
        bool changed = false;
        TaskCompletionSource writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Page.DecisionForEntries = (entries, initialFocus, _) =>
        {
            Assert.Equal(QuickTagInitialFocus.TagInput, initialFocus);
            Assert.Equal(key, MediaLibraryFilterEngine.AssetKey(Assert.Single(entries)));
            return new QuickTagPopoverDecision
            {
                InitialFocus = initialFocus,
                View = () => new GalleryDecisionView(1, GalleryDecisionCoverage.None, fixture.Session.GetMediaRating(key), false, true),
                SetRating = async rating =>
                {
                    writing.TrySetResult();
                    if (closeDuringWrite) await finish.Task;
                    await fixture.Session.SetMediaRatingAsync(key, rating);
                    changed = true;
                },
                HasChanged = () => changed
            };
        };

        Task open = fixture.Page.RateAndTagByKeyAsync(entry);
        Control popup = await fixture.WaitForPopoverAsync();
        fixture.Click(fixture.Find<ToggleButton>(popup, "TaggingTagPopoverDecisionRating3"));
        try
        {
            await fixture.WaitAsync(() => writing.Task.IsCompleted, "the star write started");
            if (!closeDuringWrite) await fixture.WaitAsync(() => changed, "the star-only write");
            fixture.Key(PhysicalKey.Escape, root: TopLevel.GetTopLevel(popup));
            if (closeDuringWrite)
            {
                await fixture.WaitAsync(() => QuickTagPopover.Current == null, "the popover closed before the write");
                fixture.Click(fixture.Entry(2));
                Assert.Equal(2, fixture.FocusedNumber());
                Assert.Null(fixture.Session.GetMediaRating(key));
            }
        }
        finally { finish.TrySetResult(); }
        await open;

        await fixture.WaitAsync(() => fixture.Find<TextBlock>(fixture.Entry(1), "TaggingQueueRowRating").Text == "3",
            "the refreshed rating on the same queue row");
        Assert.Empty(fixture.StoredTags(1));
        if (closeDuringWrite)
        {
            Assert.Null(fixture.Session.GetMediaRating(AssetKey(fixture.Items[1])));
            Assert.Equal(2, fixture.FocusedNumber());
        }
    });

    [Fact]
    public void TheEditorIsDisabledUntilTheSavedFileIsConfirmed()
    {
        TaskCompletionSource available = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WithPage(false, async fixture =>
        {
            try
            {
                await fixture.ShowsAsync(1);
                Assert.False(fixture.Panel.CanExposeStageSections);
                Assert.Null(fixture.InlineEditor);
                Assert.False(fixture.Find<ToggleButton>(fixture.Panel, FavoriteId).IsEffectivelyEnabled);
                Assert.False(fixture.Find<ToggleButton>(fixture.Panel, ThirdStarId).IsEffectivelyEnabled);
                fixture.ClickEntry(1);
                fixture.Key(PhysicalKey.M);
                fixture.Key(PhysicalKey.Digit3);
                Assert.Empty(fixture.Session.GetFavorites());
                Assert.Null(fixture.Session.GetMediaRating(AssetKey(fixture.Items[0])));
                available.TrySetResult();
                await fixture.OpenInlineEditorAsync();
            }
            finally { available.TrySetResult(); }
        }, configure: ConfigureInlineTagDock, openManifest: async (directory, token) =>
        {
            await available.Task.WaitAsync(token);
            return await MediaAssetReader.OpenAsync(directory, token);
        });
    }

    [Fact]
    public void AFileReplacedAtTheSamePathCannotBeRatedFavoritedOrTagged() => WithPage(false, async fixture =>
    {
        await fixture.ShowsAsync(1);
        ReaderMediaSidebar panel = fixture.Find<ReaderMediaSidebar>(fixture.Window, PanelId);
        await fixture.WaitAsync(() => !panel.Load.Awaiting, "failed verification for the first image");
        Assert.Null(fixture.Picture.Source);
        Assert.False(panel.CanExposeStageSections);
        await panel.EditTagsFromShortcutAsync();
        Assert.Null(fixture.InlineEditor);
        Assert.Null(QuickTagPopover.Current);
        Assert.False(fixture.Find<ToggleButton>(panel, FavoriteId).IsEffectivelyEnabled);
        Assert.False(fixture.Find<ToggleButton>(panel, ThirdStarId).IsEffectivelyEnabled);
        fixture.ClickEntry(1);
        fixture.Key(PhysicalKey.M);
        fixture.Key(PhysicalKey.Digit3);
        Assert.Empty(fixture.Session.GetFavorites());
        Assert.Null(fixture.Session.GetMediaRating(AssetKey(fixture.Items[0])));
    }, replaced: 1);

    [Fact]
    public void AnUnavailableFileLosesTheEditorAndTheNextValidFileCanBeEdited() => WithPage(false, async fixture =>
    {
        await fixture.OpenInlineEditorAsync();
        fixture.Key(PhysicalKey.Escape);
        fixture.ClickEntry(2);
        await fixture.ShowsAsync(2);
        await fixture.WaitAsync(() => !fixture.Panel.Load.Awaiting, "missing file verification");
        Assert.False(fixture.Panel.CanExposeStageSections);
        await fixture.Panel.EditTagsFromShortcutAsync();
        Assert.Null(fixture.InlineEditor);
        Assert.Null(QuickTagPopover.Current);
        fixture.ClickEntry(3);
        await fixture.ShowsAsync(3);
        QuickTagSurface editor = await fixture.OpenInlineEditorAsync();
        const string tag = "available file tag";
        string quoted = $"\"{tag}\"";
        fixture.Window.KeyTextInput(quoted);
        Assert.Equal(quoted, editor.Input.DraftText);
        Assert.True(await editor.CommitTypedAsync());
        await fixture.WaitAsync(() => fixture.StoredTags(3).Contains(tag), "the tag on the next available asset");
        for (int number = 1; number <= fixture.Items.Length; number++)
            Assert.Equal(number == 3 ? new[] { tag } : Array.Empty<string>(), fixture.StoredTags(number));
        fixture.Key(PhysicalKey.Escape);
    }, missing: 2, configure: ConfigureInlineTagDock);

    [Theory]
    [InlineData(1000, 360, false, false, false)]
    [InlineData(1400, 600, true, false, false)]
    [InlineData(1000, 360, false, true, false)]
    [InlineData(1400, 600, true, true, false)]
    [InlineData(1000, 360, false, false, true)]
    [InlineData(1400, 600, true, false, true)]
    public void FullTableFitsBesideEitherDockAndDraggingKeepsTheCursor(int width, int panelWidth, bool left, bool windowsFileSharing, bool macOS) => WithPage(false, async fixture =>
    {
        MediaPageLayout layout = fixture.Layout with { PanelWidth = panelWidth, PanelSide = left ? MediaPanelSide.Left : MediaPanelSide.Right };
        fixture.Layout = layout;
        await fixture.Session.CreateTagQueueGroupAsync("A group with a very long label", [fixture.Items[0].Key]);
        await fixture.Page.ActivateAsync();
        fixture.Page.ApplyPanelLayout();
        BooruReviewTestPlatform.Resize(fixture.Window, width);
        Control listArea = fixture.Find<Control>(fixture.Window, "TaggingListArea");
        Rect list = BoundsIn(listArea, fixture.Window), panel = BoundsIn(fixture.Panel, fixture.Window);
        const double pageInset = 12;
        double expectedWidth = Math.Min(panelWidth, fixture.Page.Bounds.Width - 640 - MediaPage.HandleWidth) - pageInset;
        Assert.InRange(panel.Width, expectedWidth - .5, expectedWidth + .5);
        Assert.InRange(panel.Top, pageInset - .5, pageInset + .5);
        Assert.True(panel.Top < list.Top);
        Control handleTop = fixture.Find<Control>(fixture.Window, HandleId);
        Assert.InRange(panel.Top - BoundsIn(handleTop, fixture.Window).Top, pageInset - .5, pageInset + .5);
        // r93: the shared stage header starts at the pane's top (no inset), as on the Media page.
        Rect sidebarHeading = BoundsIn(fixture.Panel.HeaderRow, fixture.Window);
        Assert.InRange(sidebarHeading.Top - panel.Top, -.5, .5);
        Assert.Equal(DockStageMetrics.HeaderHeight, sidebarHeading.Height, 0);
        Assert.InRange(fixture.Page.Bounds.Height - panel.Bottom, pageInset - .5, pageInset + .5);
        Assert.True(left ? panel.Right < list.Left : panel.Left > list.Right);
        Control state = fixture.Find<Control>(fixture.Entry(1), "TaggingQueueRowState");
        Control columns = fixture.Find<Control>(fixture.Window, "TaggingColumns");
        Assert.True(BoundsIn(state, fixture.Window).Right <= list.Right + .5);
        Assert.True(columns.GetVisualChildren().OfType<Control>().Where(child => child.IsEffectivelyVisible)
            .All(child => BoundsIn(child, fixture.Window).Right <= list.Right + .5));
        Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(fixture.List));

        fixture.ClickEntry(1);
        RawInputModifiers primary = macOS ? RawInputModifiers.Meta : RawInputModifiers.Control;
        fixture.ClickEntry(2, primary);
        if (windowsFileSharing)
        {
            await fixture.ShowsAsync(2);
            await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap poster && poster.PixelSize == new PixelSize(160, 90),
                "the verified video poster before moving the cursor");
        }
        fixture.Key(PhysicalKey.ArrowDown, primary);
        await fixture.ShowsAsync(3);
        if (width == 1000) BooruReviewTestPlatform.Resize(fixture.Window, 1400);
        await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap, "the starting decode before dragging");
        // The first decode goes back to the cache once the larger one is shown; keep its size, not the bitmap.
        int before = ((Bitmap)fixture.Picture.Source!).PixelSize.Width;
        PanelResizeGrip handle = fixture.Find<PanelResizeGrip>(fixture.Window, HandleId);
        Assert.True(handle.Focus());
        Point center = default;
        await fixture.WaitAsync(() =>
        {
            ContextGestures.CommitRender(fixture.Window);
            center = BoundsIn(handle, fixture.Window).Center;
            return fixture.Window.InputHitTest(center) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(handle);
        }, "the resize grip to receive pointer input after resizing");
        const int drag = 96;
        Point end = new(center.X + (left ? drag : -drag), center.Y);
        fixture.Window.MouseDown(center, MouseButton.Left);
        fixture.Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Window.MouseUp(end, MouseButton.Left);
        await fixture.WaitAsync(() => fixture.Layout.PanelWidth == panelWidth + drag, "saved width after dragging");
        await fixture.ShowsAsync(3);
        await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap bigger
            && bigger.PixelSize.Width > before, "larger decode of the same cursor");
    }, video: 2, wideImage: 3, windowsFileSharing: windowsFileSharing, macOS: macOS);

    [Fact]
    public void WideningDuringTheFirstDecodeUpgradesThePreview()
    {
        TaskCompletionSource decoding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int firstWidth = 0, decodes = 0;
        WithPage(false, async fixture =>
        {
            try
            {
                await decoding.Task.WaitAsync(Deadline);
                Assert.Null(fixture.Picture.Source);
                GridSplitter handle = fixture.Find<GridSplitter>(fixture.Window, HandleId);
                Point center = BoundsIn(handle, fixture.Window).Center;
                int width = fixture.Layout.PanelWidth;
                const int drag = 120;
                fixture.Window.MouseDown(center, MouseButton.Left);
                fixture.Window.MouseMove(new Point(center.X - drag, center.Y), RawInputModifiers.LeftMouseButton);
                fixture.Window.MouseUp(new Point(center.X - drag, center.Y), MouseButton.Left);
                await fixture.WaitAsync(() => fixture.Layout.PanelWidth == width + drag, "saved width while the first decode is pending");

                release.TrySetResult();
                await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap shown && shown.PixelSize.Width > firstWidth,
                    "larger preview after the first decode finishes");
                Assert.Equal(2, decodes);
            }
            finally { release.TrySetResult(); }
        }, wideImage: 1, decode: async (entry, request, token) =>
        {
            if (++decodes != 1) return await GalleryImageCache.DecodeAsync(entry, request, token);
            decoding.TrySetResult();
            await release.Task.WaitAsync(token);
            var image = await GalleryImageCache.DecodeAsync(entry, request, token);
            firstWidth = image.Bitmap.PixelSize.Width;
            return image;
        });
    }

    [Fact]
    public void ToggleAndCloseSupportKeyboardInputAndNarrowingKeepsTheChoice() => WithPage(false, async fixture =>
    {
        Control header = fixture.Find<Control>(fixture.Window, "TaggingHeader");
        ToggleButton toggle = fixture.Find<ToggleButton>(fixture.Window, ToggleId);
        // Narrowing at full height docks the sidebar at the bottom with a horizontal grip instead of hiding it.
        BooruReviewTestPlatform.Resize(fixture.Window, 900);
        Assert.True(fixture.Panel.IsEffectivelyVisible);
        Assert.True(fixture.Page.IsPanelAtBottom);
        Assert.True(fixture.Find<Control>(fixture.Window, HandleId).IsEffectivelyVisible);
        Assert.True(toggle.IsEffectivelyEnabled);
        Assert.True(toggle.IsChecked);

        // Shortening a narrow window collapses the bottom dock and keeps the toggle enabled with a height hint.
        fixture.Window.PlatformImpl!.Resize(new Size(900, 420), WindowResizeReason.User);
        fixture.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        fixture.Window.UpdateLayout();
        Assert.False(fixture.Panel.IsEffectivelyVisible);
        Assert.False(fixture.Find<Control>(fixture.Window, HandleId).IsEffectivelyVisible);
        Assert.True(fixture.Page.IsPanelCollapsedByHeight);
        Assert.True(toggle.IsEffectivelyEnabled);
        Assert.True(toggle.IsChecked);
        Assert.Contains(Texts.T("media.layout.panel.collapsedHeight",
                Math.Ceiling(AdaptiveMediaDockRules.BottomHeightThreshold(currentlyAtBottom: false))),
            Assert.IsType<string>(ToolTip.GetTip(toggle)));

        // Explicit Right placement at narrow width reports the configured side-width threshold.
        fixture.Window.PlatformImpl!.Resize(new Size(900, 900), WindowResizeReason.User);
        fixture.Page.ApplyPanelPlacement(MediaSidebarPlacement.Right, save: false);
        fixture.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        fixture.Window.UpdateLayout();
        Assert.False(fixture.Panel.IsEffectivelyVisible);
        Assert.False(fixture.Find<Control>(fixture.Window, HandleId).IsEffectivelyVisible);
        Assert.Contains(Texts.T("media.layout.panel.collapsed", fixture.Session.Config.MediaPanelMinimumPageWidth),
            Assert.IsType<string>(ToolTip.GetTip(toggle)));
        fixture.Page.ApplyPanelPlacement(MediaSidebarPlacement.Auto, save: false);

        BooruReviewTestPlatform.Resize(fixture.Window, 1400);
        await fixture.WaitAsync(() => fixture.Panel.IsEffectivelyVisible && !fixture.Page.IsPanelAtBottom, "sidebar after widening");
        double openWidth = header.Bounds.Width;
        Assert.True(toggle.IsTabStop && toggle.Focus(NavigationMethod.Tab));
        fixture.Key(PhysicalKey.Space);
        Assert.False(fixture.Panel.IsEffectivelyVisible);
        fixture.Window.UpdateLayout();
        Assert.True(header.Bounds.Width > openWidth + MediaPage.HandleWidth);
        Assert.True(toggle.IsFocused);
        fixture.Click(toggle);
        await fixture.ShowsAsync(1);
        Button close = fixture.Find<Button>(fixture.Panel, CloseId);
        Assert.True(close.IsTabStop);
        Assert.True(close.Focus(NavigationMethod.Tab));
        fixture.Key(PhysicalKey.Space);
        Assert.False(fixture.Panel.IsEffectivelyVisible);
        Assert.True(fixture.List.IsKeyboardFocusWithin);
        await fixture.WaitAsync(() => !fixture.Session.Config.TaggingPagePanel, "saved off preference");
    });

    [Theory]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Meta)]
    public void SharedSidebarAndDecisionBindingsUseTheTaggingContext(ShortcutPlatform platform, KeyModifiers primary)
    {
        const string toggle = "media.panel.toggle";
        const string rate = "media.rating.set-3";
        const string favorite = "favorites.toggle";
        string done = TaggingCommands.MarkDone;
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(platform: platform);
        foreach (string context in new[] { "tagging", "media" })
        {
            Assert.True(defaults.Matches(new KeyEventArgs { Key = Key.M, KeyModifiers = primary | KeyModifiers.Shift }, toggle, context));
            Assert.True(defaults.Matches(new KeyEventArgs { Key = Key.D3, KeyModifiers = KeyModifiers.Shift }, rate, context));
        }
        var rebind = new ShortcutBindingsSection().Set(done, [ShortcutGesture.Parse("Shift+3")])
            .Set(favorite, [ShortcutGesture.Parse("Alt+F")]).Set(TaggingCommands.MarkSkipped, [ShortcutGesture.Parse("Alt+F")]);
        var effective = EffectiveShortcutBindings.Build(rebind, platform);
        Assert.True(effective.Matches(new KeyEventArgs { Key = Key.D3, KeyModifiers = KeyModifiers.Shift }, rate, "media"));
        Assert.False(effective.Matches(new KeyEventArgs { Key = Key.D3, KeyModifiers = KeyModifiers.Shift }, rate, "tagging"));
        Assert.Contains(effective.Issues, issue => issue.BlocksSave && (issue.CommandId == favorite || issue.OtherCommandId == favorite));
    }

    [Fact]
    public async Task SidebarChoiceSurvivesCopyTransferAStaleSettingsSaveAndProfileRestart()
    {
        using TempDirectory temp = new();
        WriteProfile(temp.Path);
        await using (DesktopSessionHost session = NewSession(temp.Path))
        {
            await session.StartAsync();
            Config draft = session.Config.Clone();
            await session.SaveViewPreferencesAsync(config => config.TaggingPagePanel = false);
            Assert.False(session.Config.Clone().TaggingPagePanel);
            Config copied = new();
            copied.CopyFrom(session.Config);
            Assert.False(copied.TaggingPagePanel);
            copied.CopySettingsFieldsFrom(draft);
            Assert.False(copied.TaggingPagePanel);
            JsonObject exported = SettingsTransfer.Export(session.Config);
            Assert.False(exported[nameof(Config.TaggingPagePanel)]!.GetValue<bool>());
            string transferred = Path.Combine(temp.Path, "transferred");
            Directory.CreateDirectory(transferred);
            File.WriteAllText(Path.Combine(transferred, "settings.json"), exported.ToJsonString());
            Assert.False(Config.LoadConfig(transferred).TaggingPagePanel);
            await session.ApplySettingsAsync(draft);
            Assert.False(session.Config.TaggingPagePanel);
        }
        await using DesktopSessionHost reopened = NewSession(temp.Path);
        await reopened.StartAsync();
        Assert.False(reopened.Config.TaggingPagePanel);
    }

    [Fact]
    public void SettingsResetPreservesTheDirectSidebarChoice() => WithPage(false, async fixture =>
    {
        fixture.Click(fixture.Find<ToggleButton>(fixture.Window, ToggleId));
        await fixture.WaitAsync(() => !fixture.Session.Config.TaggingPagePanel, "confirmed panel preference");

        TaskCompletionSource saved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SettingsEditor editor = new(fixture.Session.Config, async draft =>
        {
            await fixture.Session.ApplySettingsAsync(draft);
            saved.TrySetResult();
        });
        Window settings = new() { Width = 1400, Height = 900, Content = editor };
        settings.Show();
        try
        {
            // "Reset all" also resets the download destination, which this bare profile cannot validate; the interface reset saves.
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            settings.UpdateLayout();
            Button save = fixture.Find<Button>(settings, "SaveSettingsButton");
            fixture.Click(save);
            await fixture.WaitAsync(() => saved.Task.IsCompleted || !editor.IsBusy, "the settings save to finish");
            Assert.True(saved.Task.IsCompleted, $"The save did not run: error '{editor.ErrorMessage}', available {editor.IsAvailable}, "
                + $"button enabled {save.IsEffectivelyEnabled}");
            Assert.False(fixture.Session.Config.TaggingPagePanel);
            Assert.False(fixture.Find<ToggleButton>(fixture.Window, ToggleId).IsChecked);
        }
        finally
        {
            editor.EndLifetime();
            settings.Close();
        }
    });

    [Fact]
    public void RemappedShiftDigitRatesTheFocusedEntryThroughTheList() => WithPage(false, async fixture =>
    {
        const string rating = "media.rating.set-3";
        ShortcutService.Publish(ShortcutService.CurrentSection.Set(rating, [ShortcutGesture.Parse("Shift+7")]));
        fixture.ClickEntry(1);
        await fixture.ShowsAsync(1);
        fixture.Key(PhysicalKey.Digit3, RawInputModifiers.Shift);
        Assert.Empty(fixture.Session.GetMediaRatings());
        fixture.Key(PhysicalKey.Digit7, RawInputModifiers.Shift);
        await fixture.WaitAsync(() => fixture.Session.GetMediaRating(AssetKey(fixture.Items[0])) == 3, "remapped rating gesture");
        await fixture.WaitAsync(() => fixture.Star().IsChecked == true, "the third star after the remapped gesture");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OldAndDamagedProfilesKeepTheDefaultAndAnIndependentPreference(bool invalid)
    {
        using TempDirectory temp = new();
        WriteProfile(temp.Path);
        string path = Path.Combine(temp.Path, "settings.json");
        JsonObject json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if (invalid) json[nameof(Config.TaggingPagePanel)] = "invalid";
        else json.Remove(nameof(Config.TaggingPagePanel));
        File.WriteAllText(path, json.ToJsonString());
        Config config = Config.LoadConfig(temp.Path);
        Assert.True(config.TaggingPagePanel);
        Assert.False(config.SaveUrlsOnExit);
    }

    // ---- the sidebar's video: the shared options of the media sidebars (Settings, Reader: autoplay, loop, start muted; the gallery's volume) ----

    [Fact]
    public void TheSidebarStartsASavedVideoByItselfWhenAutoplayIsOn()
    {
        ManualClock clock = new();
        VideoOpens opens = new();
        WithPage(false, async fixture =>
        {
            await ShowVideoAsync(fixture);
            ReaderInlineVideoSlot video = Assert.IsType<ReaderInlineVideoSlot>(fixture.Page.PanelVideo);
            Assert.True(video.IsOffered);

            clock.Advance(ReaderInlineVideoRules.AutoplayDelayMs - 1);
            fixture.Pump();
            Assert.Equal(0, opens.ForPlaying);
            clock.Advance(ReaderInlineVideoRules.AutoplayDelayMs);
            await fixture.WaitAsync(() => opens.ForPlaying == 1, "the video opened for playing by itself");
            Assert.False(video.ActivationTask.IsCompleted);

            // The same medium does not start again by itself; hiding the sidebar gives the starting player back.
            clock.Advance(10 * ReaderInlineVideoRules.AutoplayDelayMs);
            fixture.Pump();
            Assert.Equal(1, opens.ForPlaying);
            fixture.Click(fixture.Find<Control>(fixture.Window, ToggleId));
            await opens.PlayCancelled.Task.WaitAsync(Deadline);
            Assert.False(video.IsOffered);
        }, clock: clock, video: 2, openVideoManifest: opens.OpenAsync, configure: config => config.ReaderSidebarVideoAutoplay = true);
    }

    [Fact]
    public void MinimizingWhileAutoplayWaitsForTheManifestPreventsVideoPlayback()
    {
        ManualClock clock = new();
        TaskCompletionSource manifestRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseManifest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WithPage(false, async fixture =>
        {
            await ShowVideoAsync(fixture);
            ReaderInlineVideoSlot video = Assert.IsType<ReaderInlineVideoSlot>(fixture.Page.PanelVideo);
            try
            {
                clock.Advance(ReaderInlineVideoRules.AutoplayDelayMs);
                await manifestRequested.Task.WaitAsync(Deadline);
                Task activation = video.ActivationTask;

                fixture.Window.WindowState = WindowState.Minimized;
                releaseManifest.SetResult();
                await activation.WaitAsync(Deadline);

                Assert.Equal(0, fixture.Page.PanelVideoController.Created);
                Assert.True(video.IsOffered);
            }
            finally
            {
                releaseManifest.TrySetResult();
                await fixture.Page.ReleasePanelVideosForShutdown();
            }
        }, clock: clock, video: 2, openVideoManifest: OpenDelayedManifestAsync, configure: config =>
        {
            config.ReaderSidebarVideoAutoplay = true;
            config.ReaderSidebarVideoStartMuted = false;
        });

        async Task<MediaAssetSnapshot> OpenDelayedManifestAsync(string directory, CancellationToken _)
        {
            manifestRequested.TrySetResult();
            await releaseManifest.Task.WaitAsync(Deadline, CancellationToken.None);
            return await MediaAssetReader.OpenAsync(directory, CancellationToken.None);
        }
    }

    [Fact]
    public void TheSidebarLeavesASavedVideoStillWhenAutoplayIsOff()
    {
        ManualClock clock = new();
        VideoOpens opens = new();
        WithPage(false, async fixture =>
        {
            await ShowVideoAsync(fixture);
            ReaderInlineVideoSlot video = Assert.IsType<ReaderInlineVideoSlot>(fixture.Page.PanelVideo);
            Assert.True(video.IsOffered); // it still plays on a click or a key

            clock.Advance(10 * ReaderInlineVideoRules.AutoplayDelayMs);
            fixture.Pump();
            await Task.Delay(50);
            fixture.Pump();
            Assert.Equal(0, opens.ForPlaying);
            Assert.False(video.IsLive);
            Assert.True(video.ActivationTask.IsCompleted);

            // Turning the shared setting on (the shell passes it after a save) applies to the video shown now, as on the Media page.
            fixture.Page.ConfigurePanelVideo(ReaderInlineVideoOptions.From(fixture.Session.Config) with { SidebarAutoplay = true });
            clock.Advance(ReaderInlineVideoRules.AutoplayDelayMs);
            await fixture.WaitAsync(() => opens.ForPlaying == 1, "the video opened for playing after autoplay was turned on");
        }, clock: clock, video: 2, openVideoManifest: opens.OpenAsync);
    }

    [Fact]
    public void LoweringSidebarPreviewMaximumPixelsReplacesAnOverLimitTaggingPanelPicture()
    {
        WithPage(false, async fixture =>
        {
            await fixture.ShowsAsync(1);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(fixture.Page.PanelForTests);
            await fixture.WaitAsync(() => panel.Shown != null, "initial large image decoded");
            Assert.Equal(new PixelSize(2000, 1500), panel.Load.ShownSource);

            // The host publishes the new config before the shell notifies the page for the first time.
            fixture.Session.Config.SidebarPreviewMaximumPixels = 2_000_000;
            fixture.Page.ConfigurePanelFit(ReaderSettingsPreferences.Gallery(fixture.Session.Config));
            await fixture.WaitAsync(() => panel.Shown == null && panel.StatusText == Texts.T("archive.tooLarge"),
                "over-limit picture replaced by too-large placeholder");

            fixture.Session.Config.SidebarPreviewMaximumPixels = 4_000_000;
            fixture.Page.ConfigurePanelFit(ReaderSettingsPreferences.Gallery(fixture.Session.Config));
            await fixture.WaitAsync(() => panel.Shown != null, "picture restored after raising pixel limit");
        }, decode: async (entry, request, token) =>
        {
            var image = await GalleryImageCache.DecodeAsync(entry, request, token);
            return (image.Bitmap, image.Info with { Width = 2000, Height = 1500 });
        });
    }

    [Fact]
    public void GalleryScrubPreviewHostWiresTaggingPageAndLiveFitUpdates()
    {
        string scrub = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/MainWindow.GalleryScrub.cs")).Replace("\r\n", "\n");
        Assert.Contains("_taggingPage == null", scrub);
        Assert.Contains("_taggingPage?.ConfigureScrubPreviewCache(host.Cache);", scrub);

        string media = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/MainWindow.Media.cs")).Replace("\r\n", "\n");
        Assert.Contains("_taggingPage?.ConfigurePanelFit(fit);", media);

        string tagging = File.ReadAllText(ThemePaletteTests.Root("Desktop/Shell/MainWindow.TaggingPage.cs")).Replace("\r\n", "\n");
        Assert.Contains("ConfigureGalleryScrubPreview();", tagging);
    }

    [Fact]
    public void ClickingTheReadyPosterStartsTheTaggingVideoWithAutoplayOff()
    {
        VideoOpens opens = new();
        WithPage(false, async fixture =>
        {
            await ShowVideoAsync(fixture);
            await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap poster && poster.PixelSize == new PixelSize(160, 90),
                "the saved video's poster");
            ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(fixture.Page.PanelVideo);
            Assert.False(fixture.Page.PanelVideoController.Options.SidebarAutoplay);
            Assert.Equal(0, opens.ForPlaying);
            fixture.Click(slot.Activator);
            Assert.Equal(1, opens.ForPlaying);
        }, video: 2, openVideoManifest: opens.OpenAsync);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    // r93: the Tagging sidebar is the shared stage: a click is one step larger (the gallery), as on every stage; Enter on the
    // focused stage does the same, Space plays a video on the stage.
    public void SingleClickOnTaggingPanelImageOpensTheGalleryLikeEveryStage(bool grid) => WithPage(grid, async fixture =>
    {
        List<TagQueueKey> opened = [];
        fixture.Page.OpenGallery = (items, index) => { opened.Add(items[index].Key); return Task.CompletedTask; };
        await fixture.ShowsAsync(1);
        await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap && fixture.Panel.Open.IsEffectivelyEnabled,
            "the first tagging image in the panel");

        Assert.True(fixture.Panel.SingleClickActs);
        Assert.True(fixture.Panel.UseGalleryCursor);
        Assert.True(fixture.Panel.FrameClickable);
        Assert.Same(PointerCursors.Hand, fixture.Panel.Frame.Cursor);

        fixture.ClickEntry(1);
        Assert.Equal(1, fixture.FocusedNumber());

        ContextGestures.Click(fixture.Picture);
        await fixture.WaitAsync(() => opened.Count > 0, "a click on the tagging stage to open the gallery");
        Assert.Equal(fixture.Items[0].Key, Assert.Single(opened));
        opened.Clear();

        fixture.Panel.Frame.Focusable = true;
        fixture.Panel.Frame.Focus();
        fixture.Key(PhysicalKey.Enter);
        Assert.Equal(fixture.Items[0].Key, Assert.Single(opened));
    }, wideImage: 1);

    [Fact]
    public void TheTaggingStagePlaysItsVideoFromThePlayButtonAndOpensTheGalleryOnAClick()
    {
        VideoOpens opens = new();
        WithPage(false, async fixture =>
        {
            List<TagQueueKey> opened = [];
            fixture.Page.OpenGallery = (items, index) => { opened.Add(items[index].Key); return Task.CompletedTask; };
            await fixture.ShowsAsync(1);
            Assert.True(fixture.Panel.SingleClickActs);

            await ShowVideoAsync(fixture);
            await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap poster && poster.PixelSize == new PixelSize(160, 90)
                && fixture.Panel.Open.IsEffectivelyEnabled, "the saved video's poster");
            ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(fixture.Page.PanelVideo);
            Assert.True(slot.IsOffered);
            Assert.Same(PointerCursors.Hand, fixture.Panel.Frame.Cursor);

            ContextGestures.Click(slot.Activator);
            await fixture.WaitAsync(() => opens.ForPlaying == 1, "the play button plays the video on the tagging stage");
            Assert.Empty(opened);
        }, video: 2, openVideoManifest: opens.OpenAsync);
    }

    [Fact]
    public void MiddleClickOnTaggingPanelPictureOpensExternallyWithoutOpeningGallery() => WithPage(false, async fixture =>
    {
        List<TagQueueKey> opened = [];
        List<TagQueueKey> external = [];
        fixture.Page.OpenGallery = (items, index) => { opened.Add(items[index].Key); return Task.CompletedTask; };
        fixture.Page.OpenExternal = item => { external.Add(item.Key); return Task.CompletedTask; };
        await fixture.ShowsAsync(1);
        await fixture.WaitAsync(() => fixture.Picture.Source is Bitmap && fixture.Panel.Open.IsEffectivelyEnabled,
            "the first tagging image in the panel");

        ContextGestures.MiddleClick(fixture.Picture);
        await fixture.WaitAsync(() => external.Count > 0, "middle-click on the tagging panel picture to open externally");
        Assert.Equal(fixture.Items[0].Key, Assert.Single(external));
        Assert.Empty(opened);
        external.Clear();

        ContextGestures.Press(fixture.Picture, MouseButton.Middle);
        ContextGestures.Release(fixture.Panel.HeaderRow, MouseButton.Middle);
        fixture.Pump();
        Assert.Empty(external);
        Assert.Empty(opened);
    }, wideImage: 1);

    [Fact]
    public void TheSidebarVideoFollowsTheSharedLoopMuteAndVolumeSettings() => WithPage(false, async fixture =>
    {
        await fixture.ShowsAsync(1);
        ReaderInlineVideoOptions options = fixture.Page.PanelVideoController.Options;
        Assert.True(options.Enabled);
        Assert.False(options.SidebarLoop);
        Assert.True(options.SidebarStartMuted);
        Assert.Equal(20, options.Volume);
        Assert.False(options.SidebarAutoplay);

        fixture.Page.ConfigurePanelVideo(options with { SidebarLoop = true, SidebarStartMuted = false, Volume = 70, Enabled = false });
        options = fixture.Page.PanelVideoController.Options;
        Assert.True(options.Enabled); // the sidebar always plays inline, whatever the reader's click choice is
        Assert.True(options.SidebarLoop);
        Assert.False(options.SidebarStartMuted);
        Assert.Equal(70, options.Volume);
    }, configure: config =>
    {
        config.ReaderSidebarVideoLoop = false;
        config.ReaderSidebarVideoStartMuted = true;
        config.VideoVolume = 20;
        config.ReaderMediaClick = nameof(ReaderMediaClickMode.Gallery);
    });

    // Entry 2 is the saved video; the first move of the cursor follows at once (nothing was asked for within the follow interval).
    private static async Task ShowVideoAsync(Fixture fixture)
    {
        await fixture.ShowsAsync(1);
        fixture.ClickEntry(1);
        fixture.Key(PhysicalKey.ArrowDown);
        await fixture.ShowsAsync(2);
    }

    // The player's manifest: counted, and held until the start is cancelled, so no native player starts under the headless platform.
    private sealed class VideoOpens
    {
        internal int ForPlaying;
        internal TaskCompletionSource PlayCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal async Task<MediaAssetSnapshot> OpenAsync(string directory, CancellationToken token)
        {
            Interlocked.Increment(ref ForPlaying);
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { PlayCancelled.TrySetResult(); throw; }
            throw new InvalidOperationException("unreachable");
        }
    }

    private static Rect BoundsIn(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static FavoriteAssetKey AssetKey(TagQueueItem item) => MediaLibraryFilterEngine.AssetKey(item.ToLibraryEntry())!;

    private static void ConfigureInlineTagDock(Config config) =>
        config.TaggingSections = config.TaggingSections with { InfoVisible = true, TagDockExpanded = true };

    private static void WriteProfile(string profile, Action<Config>? configure = null)
    {
        Config config = new()
        {
            DownloadPath = Path.Combine(profile, "downloads"),
            FirstRunSetupVersion = 1,
            DownloadsPaused = true,
            SaveUrlsOnExit = false,
            // The sidebar's own video tests turn it on; elsewhere no real player starts under the headless platform.
            ReaderSidebarVideoAutoplay = false
        };
        configure?.Invoke(config);
        config.SaveConfig(profile);
    }

    private static DesktopSessionHost NewSession(string profile) => new(profile, [],
        updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));

    private static void PublishContentCeiling(DesktopSessionHost session, BooruPostClaimRating ceiling)
    {
        BooruContentProfileStore store = new(session.ProfileLeaseForTests);
        BooruContentProfileSnapshot saved;
        using (ProfileAdmissionToken admission = session.ProfileLeaseForTests.Admission.EnterOrdinaryWriter())
            saved = store.SaveAdmitted(new(ceiling, string.Empty, []), store.Load().Revision, admission);
        session.LocalMediaContent.Publish(saved);
    }

    private static void WithPage(bool grid, Func<Fixture, Task> test, ManualClock? clock = null, int missing = 0, int video = 0, int wideImage = 0, bool skipFirst = false,
        Func<GalleryEntry, GalleryDecodeRequest, CancellationToken, Task<(Bitmap, GalleryImageInfo)>>? decode = null,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>>? openManifest = null, int replaced = 0, bool windowsFileSharing = false,
        Action<Config>? configure = null,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>>? openVideoManifest = null, bool? macOS = null,
        bool booruFirst = false, int entryCount = 12) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: macOS);
            using TempDirectory profile = new();
            string? videoPath = null;
            BooruComponentDispatcher.Wait(RunAsync());
            if (windowsFileSharing)
            {
                // POSIX permits unlinking an open file. Exercise the Windows teardown contract on either runner.
                using FileStream exclusive = new(videoPath!, FileMode.Open, FileAccess.Read, FileShare.None);
            }

            async Task RunAsync()
            {
                WriteProfile(profile.Path, configure);
                string downloads = Path.Combine(profile.Path, "downloads");
                string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, ThreadId);
                BooruPostKey postKey = BooruPostKey.FromLegacy("danbooru", "42");
                string[] names = Enumerable.Range(1, entryCount).Select(n => $"file-{n}.{(n == video ? "webm" : "png")}").ToArray();
                var assets = names.Select((name, index) =>
                    new ArchiveCleanupFixtures.Asset(booruFirst && index == 0 ? BooruMediaKey.Original(postKey).StorageId : "media-" + (index + 1),
                        "original", name, name,
                        index + 1 == wideImage ? WideImageBytes() : ImageBytes(index + 1))).ToArray();
                if (video > 0)
                {
                    string clip = ThemePaletteTests.Root("tests/Fixtures/gallery-playback-vp8.webm");
                    assets[video - 1] = assets[video - 1] with { Bytes = await File.ReadAllBytesAsync(clip) };
                }
                await ArchiveCleanupFixtures.AssetsAsync(directory, assets);
                await ArchiveCleanupFixtures.RegisterAsync(profile.Path, downloads, ThreadId);
                MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
                IReadOnlyList<MediaAssetReference> savedAssets = manifest.GetPage();
                if (video > 0)
                {
                    MediaAssetReference asset = savedAssets.Single(candidate => candidate.RequestedFileName == names[video - 1]);
                    videoPath = asset.Path;
                    await PrepareVideoPosterAsync(profile.Path, manifest, asset, windowsFileSharing);
                }
                TagQueueItem[] items = names.Select((name, index) =>
                {
                    int number = index + 1;
                    MediaAssetReference asset = savedAssets.Single(candidate => candidate.RequestedFileName == name);
                    bool providerEntry = booruFirst && number == 1;
                    return new TagQueueItem(providerEntry ? BooruMediaIdentity.Thread("42") : ThreadId, directory, asset.AssetId, asset.Sha256!, asset.Length,
                        asset.MediaIdentifier, asset.Variant, providerEntry || number == 12 ? null : number.ToString(), null, null, providerEntry ? postKey.PostId : null,
                        false, name, name, number == video ? SavedMediaKind.Video : SavedMediaKind.Image,
                        TagQueueState.Open, DateTimeOffset.UnixEpoch.AddSeconds(number));
                }).ToArray();
                if (missing > 0) File.Delete(Path.Combine(directory, names[missing - 1]));
                if (replaced > 0) await File.WriteAllBytesAsync(Path.Combine(directory, names[replaced - 1]), ImageBytes(replaced + 1));
                await using DesktopSessionHost session = NewSession(profile.Path);
                await session.StartAsync();
                if (booruFirst)
                {
                    PublishContentCeiling(session, BooruPostClaimRating.Explicit);
                    BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
                    catalog.UpsertPost(new(postKey.SourceId, postKey.PostId, BooruPostClaimPresence.Rating,
                        Rating: BooruPostClaimRating.Explicit, RawRating: "e"), DateTimeOffset.UnixEpoch);
                    MediaAssetReference original = savedAssets.Single(asset => asset.RequestedFileName == names[0]);
                    BooruPostRecord linked = catalog.LinkLocalAsset(postKey.SourceId, postKey.PostId, original.AssetId, original.Path);
                    Assert.Equal(BooruOriginalIntent.Linked, linked.OriginalIntent);
                    Assert.True(session.ReadLocalMediaBoundary().Allows(items[0].ToLibraryEntry()));
                }
                await session.EnqueueTagQueueAsync(items);
                if (skipFirst)
                    await session.SetTagQueueStatesAsync([KeyValuePair.Create(items[0].Key, TagQueueState.Skipped)]);
                using TaggingPage page = new(session)
                {
                    PanelClock = clock ?? TimeProvider.System,
                    DecodePanelImageForTests = decode,
                    OpenPanelManifestAsync = openManifest ?? MediaAssetReader.OpenAsync,
                    OpenPanelVideoManifestAsync = openVideoManifest,
                    ReadUserData = () => new(session.GetPublishedPrivateTagSnapshot().Snapshot, session.GetFavorites(), session.GetMediaRatings()),
                    TagServices = new(session.GetPublishedPrivateTagSnapshot, session.DefineAndSetMediaSubjectTagsAsync, session.SetMediaSubjectTagsAsync),
                    Stamp = new QuickTagStamp(["cursor tag"]),
                    OpenGallery = (_, _) => Task.CompletedTask,
                    ExecutePanelDecisionAsync = async (id, media, current) =>
                    {
                        Assert.True(current());
                        FavoriteAssetKey key = MediaLibraryFilterEngine.AssetKey(media)!;
                        if (id is "favorites.add" or "favorites.remove" or "favorites.toggle")
                            await session.SetFavoriteAsync(new FavoriteEntry(key, media.Length!.Value, media.Name),
                                id == "favorites.add" || id == "favorites.toggle" && !session.GetFavorites().Any(entry => entry.Key == key));
                        else
                            await session.SetMediaRatingAsync(key, id == "media.rating.clear" ? null : id[^1] - '0');
                    }
                };
                if (grid) page.RestoreViewMode(TaggingViewMode.Grid);
                Window window = new() { Width = 1400, Height = 900, Content = page, Classes = { MotionPolicy.OffClass } };
                Fixture fixture = new(window, page, session, items, clock);
                page.ReadPanelLayout = () => fixture.Layout;
                page.SavePanelWidth = value => fixture.Layout = fixture.Layout with { PanelWidth = value };
                page.SavePanelEnabled = (narrow, closedWide) => _ = session.SaveViewPreferencesAsync(config =>
                {
                    if (narrow.HasValue) config.TaggingPagePanel = narrow.Value;
                    config.TaggingPagePanelClosedWide = closedWide;
                });
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                try
                {
                    await page.ActivateAsync();
                    fixture.Pump();
                    await test(fixture);
                }
                finally { window.Close(); }
            }
        });

    private static async Task PrepareVideoPosterAsync(string profile, MediaAssetSnapshot manifest, MediaAssetReference asset, bool windowsFileSharing)
    {
        byte[] poster = VideoPosterCacheMaintenanceTests.Png(160, 90, SKColors.Teal);
        Exception? sharingError = null;
        VideoPosterCacheTestSeam decoder = new()
        {
            Decoder = (original, _) =>
            {
                using (original)
                {
                    // The native decoder owns this verified stream until its callbacks have finished.
                    if (windowsFileSharing)
                    {
                        sharingError = Record.Exception(() =>
                        {
                            using FileStream exclusive = new(asset.Path, FileMode.Open, FileAccess.Read, FileShare.None);
                        });
                    }
                    return Task.FromResult(poster);
                }
            }
        };
        string cache = Path.Combine(profile, "cache", "video-posters-v1");
        Assert.Equal(poster, await VideoPosterCache.GetPngAsync(manifest, asset, cache, CancellationToken.None, testSeam: decoder));
        if (windowsFileSharing) Assert.IsType<IOException>(sharingError);
    }

    private static byte[] WideImageBytes()
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(1600, 800));
        surface.Canvas.Clear(SKColors.Teal);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static byte[] ImageBytes(int number)
    {
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAE0lEQVR4nGNgmMlAMhrVM6oHiADlWm/EglqV/gAAAABJRU5ErkJggg==");
        return [.. png, (byte)number];
    }

    private sealed class Fixture(Window window, TaggingPage page, DesktopSessionHost session, TagQueueItem[] items, ManualClock? clock)
    {
        internal Window Window { get; } = window;
        internal TaggingPage Page { get; } = page;
        internal DesktopSessionHost Session { get; } = session;
        internal TagQueueItem[] Items { get; } = items;
        internal ManualClock? Clock { get; } = clock;
        internal MediaPageLayout Layout { get; set; } = MediaPageLayout.Parse(session.Config.MediaLayout, session.Config.MediaBooruMode);
        internal ReaderMediaSidebar Panel => Find<ReaderMediaSidebar>(Window, PanelId);
        internal Image Picture => Find<Image>(Panel, PictureId);
        private string EntryIdPrefix => Page.ViewMode == TaggingViewMode.List ? "TaggingListEntry" : "TaggingGridEntry";
        internal ListBox List => Find<ListBox>(Window, Page.ViewMode == TaggingViewMode.List ? "tagging.list" : "TaggingGrid");
        internal ListBoxItem Entry(int number) => Find<ListBoxItem>(List, EntryIdPrefix + number);

        internal string PanelText(string id) => FindOrDefault<TextBlock>(Panel, id) is { IsEffectivelyVisible: true } text
            ? text.Text ?? string.Empty : string.Empty;
        internal ToggleButton Star() => FindOrDefault<ToggleButton>(Panel, ThirdStarId) is { IsEffectivelyVisible: true } star
            ? star : Find<ToggleButton>(Panel, "ReaderMediaSidebarOverlayRatingRating3");
        internal void ClickEntry(int number, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            TagQueueKey key = Items[number - 1].Key;
            Pump();
            Click(() =>
            {
                ListBox list = List;
                TaggingQueueRow row = Assert.Single(list.Items.OfType<TaggingQueueRow>(), candidate => candidate.Key == key);
                ListBoxItem item = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromItem(row));
                Assert.Equal(key, Assert.IsType<TaggingQueueRow>(item.DataContext).Key);
                return item;
            }, modifiers);
        }

        internal void Click(Control target, RawInputModifiers modifiers = RawInputModifiers.None) => Click(() => target, modifiers);

        private void Click(Func<Control> targetAtCurrentLayout, RawInputModifiers modifiers)
        {
            Control target = targetAtCurrentLayout();
            TopLevel root = TopLevel.GetTopLevel(target)!;
            Point center = BoundsIn(target, root).Center;
            root.MouseMove(center);
            Pump();
            // A queued refresh can recycle the container during the move. Resolve the row again before pressing.
            target = targetAtCurrentLayout();
            center = BoundsIn(target, root).Center;
            Assert.Contains(target, Assert.IsAssignableFrom<Visual>(root.InputHitTest(center)).GetSelfAndVisualAncestors());
            root.MouseDown(center, MouseButton.Left, modifiers);
            root.MouseUp(center, MouseButton.Left, modifiers);
            Pump();
        }

        internal void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None, TopLevel? root = null)
        {
            (root ?? Window).KeyPressQwerty(key, modifiers);
            (root ?? Window).KeyReleaseQwerty(key, modifiers);
            Pump();
        }

        internal int FocusedNumber()
        {
            var target = Assert.IsAssignableFrom<Control>(Window.FocusManager!.GetFocusedElement());
            string id = Id(target);
            Assert.StartsWith(EntryIdPrefix, id);
            return int.Parse(id.AsSpan(EntryIdPrefix.Length), System.Globalization.CultureInfo.InvariantCulture);
        }

        internal void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        internal async Task WaitAsync(Func<bool> predicate, string expected)
        {
            await BooruTestSupport.WaitAsync(() =>
            {
                Window.UpdateLayout();
                return predicate();
            }, expected, (int)Deadline.TotalMilliseconds);
        }

        internal Task ShowsAsync(int number) => WaitAsync(() =>
        {
            string meta = Panel.HeaderLine, position = $"{number} / {Items.Length}";
            Control? pill = FindOrDefault<Control>(Panel, "ReaderMediaSidebarThreadPosition");
            // r93: the position stands in the shared stage bar under the picture.
            bool positionShown = PanelText("TaggingStageBarPosition") == position
                || PanelText("ReaderMediaSidebarPosition") == position
                || meta.Contains(position, StringComparison.Ordinal)
                || pill is { IsEffectivelyVisible: true, Bounds.Width: > 0 }
                && (AutomationProperties.GetName(pill)?.Contains(position, StringComparison.Ordinal) == true
                    || AutomationProperties.GetName(pill) == Texts.T("tagging.position", number, Items.Length));
            string heading = PanelText("ReaderMediaSidebarHeading");
            TagQueueItem item = Items[number - 1];
            return positionShown && heading == item.Name;
        }, $"visible header for {Items[number - 1].Name}");

        internal QuickTagSurface? InlineEditor => Panel.GetVisualDescendants().OfType<QuickTagSurface>()
            .SingleOrDefault(surface => surface.IsEffectivelyVisible);

        internal Task WaitForTagTargetAsync() => WaitAsync(() => Panel.CanExposeStageSections && Panel.OpenTagsAsync != null,
            "the verified tag target on the Tagging stage");

        internal async Task<QuickTagSurface> OpenInlineEditorAsync()
        {
            await WaitForTagTargetAsync();
            await WaitAsync(() => InlineEditor != null || Panel.GetVisualDescendants().OfType<MediaStageLayout>()
                .Any(layout => layout.CanOpenTagDock), "the available inline editor or room to open the tag dock");
            Task request = Panel.EditTagsFromShortcutAsync();
            await WaitAsync(() => InlineEditor is { Session.Ready: true, Input.IsKeyboardFocusWithin: true },
                "the focused inline tag editor for the verified file");
            await request;
            QuickTagSurface editor = Assert.IsType<QuickTagSurface>(InlineEditor);
            Assert.Equal(1, editor.Session.Target.Coverage().Total);
            return editor;
        }

        internal async Task<Control> WaitForPopoverAsync()
        {
            await WaitAsync(() => FindOrDefault<Control>(Window, "TaggingTagPopoverFrame") is { IsEffectivelyVisible: true }, "tag popover");
            return Find<Control>(Window, "TaggingTagPopoverFrame");
        }

        internal string[] StoredTags(int number) => Session.GetPublishedPrivateTagSnapshot().Snapshot!
            .TagsOf(MediaTagSubjects.Of(Items[number - 1].ToLibraryEntry())!).Select(tag => tag.Name.Display).ToArray();

        internal T Find<T>(Control root, string id) where T : Control => Assert.IsAssignableFrom<T>(FindOrDefault<T>(root, id));
        internal T? FindOrDefault<T>(Control root, string id) where T : Control
        {
            IEnumerable<Control> controls = root.GetSelfAndVisualDescendants().OfType<Control>();
            if (root is TopLevel top)
                controls = controls.Concat(top.OpenedPopups.SelectMany(popup =>
                    popup.Child?.GetSelfAndVisualDescendants().OfType<Control>() ?? []));
            return controls.OfType<T>().FirstOrDefault(control => Id(control) == id);
        }

        private static string Id(Control control) => AutomationProperties.GetAutomationId(control) is { Length: > 0 } id
            ? id : ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId() ?? string.Empty;
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        internal long Now { get; private set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, callback, state, dueTime);
            _timers.Add(timer);
            return timer;
        }

        internal void Advance(long milliseconds)
        {
            Now += milliseconds;
            foreach (Timer timer in _timers.Where(timer => timer.Due <= Now).ToArray())
                timer.Fire();
        }

        private sealed class Timer(ManualClock clock, TimerCallback callback, object? state, TimeSpan due) : ITimer
        {
            internal long Due { get; private set; } = clock.Now + (long)due.TotalMilliseconds;
            internal void Fire() { Dispose(); callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = clock.Now + (long)dueTime.TotalMilliseconds;
                return true;
            }

            public void Dispose() => clock._timers.Remove(this);
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
