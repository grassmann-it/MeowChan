using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryMetadataLoadingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwitchingMediaKeepsThePreviousValuesVisibleInTheSameSlots(bool tagsPanel)
    {
        WithViewer(async (window, viewer, owner, read) =>
        {
            GalleryEntry first = owner.Entries[0], stale = owner.Entries[1], slow = owner.Entries[2];
            TaskCompletionSource staleStarted = NewSignal();
            TaskCompletionSource staleCancelled = NewSignal();
            TaskCompletionSource slowStarted = NewSignal();
            TaskCompletionSource finishSlow = NewSignal();
            CancellationToken test = BooruComponentDispatcher.Cancellation;
            read.Handler = async (entry, token) =>
            {
                Assert.False(Dispatcher.UIThread.CheckAccess());
                if (entry == stale)
                {
                    staleStarted.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        staleCancelled.TrySetResult();
                        throw;
                    }
                }
                if (entry == slow)
                {
                    slowStarted.TrySetResult();
                    await Task.Delay(300, token);
                    await finishSlow.Task.WaitAsync(token);
                }
                return new(entry == first ? 2 : 4, null, true, [entry.Asset.AssetId], null, null, true);
            };

            await viewer.ShowAsync(first, test);
            await viewer.MediaDetailsTask;
            if (tagsPanel) viewer.ShowTagPanel(owner, focusField: false);
            window.UpdateLayout();

            QuickTagSurface? surface = viewer.SidePanel.GetVisualDescendants().OfType<QuickTagSurface>().SingleOrDefault();
            IQuickTagTarget? originalTarget = surface?.Session.Target;
            if (surface != null) surface.Input.Text = "draft";
            Control slot = tagsPanel
                ? Assert.IsType<QuickTagSurface>(surface)
                : Find<ScrollViewer>(viewer.SidePanel, "GalleryPanelPostScroll");
            Control? postTags = tagsPanel ? null : Find<ScrollViewer>(slot, "GalleryPostTagsSlot");
            GalleryDecisionRow row = tagsPanel
                ? Assert.Single(slot.GetVisualDescendants().OfType<GalleryDecisionRow>())
                : Assert.IsType<GalleryDecisionRow>(viewer.PostDecisionRow);
            Rect priorBounds = slot.Bounds, priorRating = row.Bounds;
            Rect? priorTags = postTags?.Bounds;
            Assert.True(priorBounds.Height > 0);
            Assert.Equal(2, row.View.Rating);
            Assert.Equal(GalleryDecisionCoverage.All, row.View.Favorite);
            Assert.True(IsPainted(row.RatingGroup));
            if (postTags != null) Assert.Contains(first.Asset.AssetId, VisibleText(postTags));

            await viewer.ShowAsync(stale, test);
            await staleStarted.Task.WaitAsync(test);
            CheckPrevious();
            await viewer.ShowAsync(slow, test);
            await slowStarted.Task.WaitAsync(test);
            await staleCancelled.Task.WaitAsync(test);

            Task pending = viewer.MediaDetailsTask;
            await Task.Delay(300, test);
            CheckPrevious();
            Assert.False(pending.IsCompleted);
            Assert.False(row.RequestRating(5));
            finishSlow.SetResult();
            await pending;
            window.UpdateLayout();

            AssertNoLoading(slot);
            AssertNoUnavailable(slot);
            Assert.True(IsPainted(row.RatingGroup));
            Assert.Equal(4, row.View.Rating);
            Assert.Equal(GalleryDecisionCoverage.None, row.View.Favorite);
            Assert.Equal(priorBounds, slot.Bounds);
            Assert.Equal(priorRating, row.Bounds);
            Assert.Equal(priorTags, postTags?.Bounds);
            if (postTags != null) Assert.Contains(slow.Asset.AssetId, VisibleText(postTags));
            if (surface != null)
            {
                Assert.NotSame(originalTarget, surface.Session.Target);
                Assert.Equal("draft", surface.Input.Text);
            }

            void CheckPrevious()
            {
                window.UpdateLayout();
                AssertNoLoading(slot);
                AssertNoUnavailable(slot);
                Assert.True(IsPainted(row.RatingGroup));
                Assert.Equal(2, row.View.Rating);
                Assert.Equal(GalleryDecisionCoverage.All, row.View.Favorite);
                Assert.Equal(priorBounds, slot.Bounds);
                Assert.Equal(priorRating, row.Bounds);
                if (postTags != null)
                {
                    Assert.False(postTags.IsAttachedToVisualTree());
                    Assert.DoesNotContain(first.Asset.AssetId, VisibleText(postTags));
                }
                if (surface != null) Assert.Same(originalTarget, surface.Session.Target);
            }
        });
    }

    [Theory, InlineData(false), InlineData(true)]
    public void FilteringDuringARefreshRevokesTheMarkedTargetBeforeTheSameMetadataReturns(bool editing)
    {
        WithViewer(async (window, viewer, owner, read) =>
        {
            GalleryEntry current = owner.Entries[0], removed = owner.Entries[1];
            CancellationToken test = BooruComponentDispatcher.Cancellation;
            GalleryMediaDetails unchanged = new(3, null, true, [], null, null, true);
            read.Handler = (_, _) => Task.FromResult(unchanged);
            await viewer.ShowAsync(current, [current, removed], 1, test);
            await viewer.MediaDetailsTask;
            viewer.ShowTagPanel(owner, focusField: editing);
            GalleryTagPanelController controller = Assert.IsType<GalleryTagPanelController>(viewer.TagPanelController);
            QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            Assert.True(controller.Mark(removed).Changed);
            viewer.RetargetTagPanel(current, refreshTarget: true);
            Assert.True(surface.Session.IsSelection);
            Assert.Equal(1, surface.MarkedCount);
            surface.Input.Text = "draft";
            if (editing)
            {
                ContextGestures.Settle(window);
                surface.FocusField();
                Assert.True(surface.Input.IsKeyboardFocusWithin);
            }
            CancellationToken previous = surface.WriteToken;
            TaskCompletionSource started = NewSignal(), release = NewSignal();
            read.Handler = async (_, token) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
                return unchanged;
            };
            Assert.True(viewer.RefreshMediaDetails());
            try
            {
                await started.Task.WaitAsync(test);
                viewer.RefreshEntries(current, [current], 2);
                Assert.False(viewer.MediaDetailsTask.IsCompleted);
                Assert.True(previous.IsCancellationRequested);
                Assert.Equal(0, surface.MarkedCount);
                Assert.False(surface.Session.IsSelection);
                Assert.False(surface.Session.Ready);
                Assert.Equal(current.EntryKey, Assert.Single(controller.DecisionTargets()).EntryKey);
                Assert.Equal("draft", surface.Input.Text);
                ContextGestures.Settle(window);
                if (editing) Assert.True(surface.Input.IsKeyboardFocusWithin);
            }
            finally { release.TrySetResult(); }
            await viewer.MediaDetailsTask.WaitAsync(test);
            Assert.True(surface.Session.Ready);
            Assert.False(surface.Session.IsSelection);
            Assert.Equal("draft", surface.Input.Text);
            if (editing) Assert.True(surface.Input.IsKeyboardFocusWithin);
            await surface.Session.AddAsync("after_filter");
            Assert.Single(surface.Session.UndoSteps);
            Assert.Empty(owner.OpenTarget(removed, out _)!.Coverage().Carriers);
            Assert.Single(owner.OpenTarget(current, out _)!.Coverage().Carriers);
        });
    }

    [Fact]
    public void FailedReadKeepsThePriorRatingAndTagsUntilTheNoticeDelayHasElapsed()
    {
        WithViewer(async (window, viewer, owner, read) =>
        {
            GalleryEntry first = owner.Entries[0], failing = owner.Entries[2];
            CancellationToken test = BooruComponentDispatcher.Cancellation;
            TaskCompletionSource fail = NewSignal();
            TaskCompletionSource<long> failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            read.Handler = async (entry, token) =>
            {
                if (entry == first) return new(2, null, true, ["old tag"], null, null, true);
                await fail.Task.WaitAsync(token);
                failed.TrySetResult(Stopwatch.GetTimestamp());
                throw new IOException("test metadata read failure");
            };

            await viewer.ShowAsync(first, test);
            await viewer.MediaDetailsTask;
            window.UpdateLayout();
            ScrollViewer panel = Find<ScrollViewer>(viewer.SidePanel, "GalleryPanelPostScroll");
            ScrollViewer tags = Find<ScrollViewer>(panel, "GalleryPostTagsSlot");
            GalleryDecisionRow row = Assert.IsType<GalleryDecisionRow>(viewer.PostDecisionRow);
            Rect panelBounds = panel.Bounds, tagBounds = tags.Bounds, ratingBounds = row.Bounds;

            await viewer.ShowAsync(failing, test);
            fail.SetResult();
            long failedAt = await failed.Task.WaitAsync(test);
            AssertNoLoading(panel);
            AssertNoUnavailable(panel);
            Assert.True(IsPainted(row.RatingGroup));
            Assert.Equal(2, row.View.Rating);
            Assert.DoesNotContain("old tag", VisibleText(tags));

            await viewer.MediaDetailsTask;
            window.UpdateLayout();
            Assert.True(Stopwatch.GetElapsedTime(failedAt).TotalMilliseconds >= viewer.MediaUnavailableDelayMs);
            Assert.Contains(Texts.T("gallery.decision.status.unavailable"), VisibleText(panel));
            Assert.Contains(Texts.T("tags.unavailable"), VisibleText(panel));
            AssertNoLoading(panel);
            Assert.Equal(panelBounds, panel.Bounds);
            Assert.Equal(tagBounds, tags.Bounds);
            Assert.Equal(ratingBounds, row.Bounds);
        });
    }

    [Theory]
    [InlineData("reader")]
    [InlineData("media")]
    public void SidebarKeepsItsDetailsAndPictureBoundsWhileMetadataChanges(string context) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new(keepInlineEditor: true) { Width = 480, DecisionKeyContext = context };
            sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarInfo = "Always", MediaSidebarAutoHide = false });
            Window window = new() { Width = 520, Height = 800, Content = sidebar, Classes = { "motion-off" } };
            CancellationToken test = BooruComponentDispatcher.Cancellation;
            try
            {
                window.Show();
                sidebar.Describe("First post", "first.png", "64×64", true, mediumKey: "first");
                sidebar.ConfigureRating(() => true, () => 2, _ => Task.CompletedTask);
                sidebar.SetTags(["old tag"], null);
                window.UpdateLayout();
                ToggleButton tagCount = Find<ToggleButton>(sidebar, "ReaderMediaSidebarTagsToggle");
                if (tagCount.IsEffectivelyVisible && tagCount.IsChecked != true) ContextGestures.Click(tagCount);
                ContextGestures.Settle(window);
                Rect priorDetails = sidebar.Details.Bounds, priorFrame = sidebar.Frame.Bounds, priorHeader = sidebar.HeaderRow.Bounds;
                Assert.True(priorDetails.Height > 0);
                Assert.Contains("old tag", VisibleText(sidebar.Details));

                TaskCompletionSource<SidebarResult> finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
                sidebar.BeginMetadataLoad();
                sidebar.Describe("Second post", "a-much-longer-file-name-than-the-previous-one.png", "128×128", true, mediumKey: "second");
                sidebar.LoadMetadata(token => finish.Task.WaitAsync(token), state => state.Tags != null, () => true, Present, test);
                window.UpdateLayout();

                AssertNoLoading(sidebar.Details);
                AssertNoUnavailable(sidebar.Details);
                Assert.Equal(2, sidebar.DecisionRow.View.Rating);
                Assert.True(IsPainted(sidebar.DecisionRow.RatingGroup));
                Assert.Contains("old tag", VisibleText(sidebar.Details));
                Assert.Equal(priorDetails, sidebar.Details.Bounds);
                Assert.Equal(priorFrame, sidebar.Frame.Bounds);
                Assert.Equal(priorHeader, sidebar.HeaderRow.Bounds);
                Assert.False(sidebar.DecisionRow.RequestRating(5));

                finish.SetResult(new(4, ["new tag"]));
                await sidebar.MetadataTask;
                ContextGestures.Settle(window);
                Assert.Equal(4, sidebar.DecisionRow.View.Rating);
                Assert.Contains("new tag", VisibleText(sidebar.Details));
                Assert.Equal(priorDetails, sidebar.Details.Bounds);
                Assert.Equal(priorFrame, sidebar.Frame.Bounds);
                Assert.Equal(priorHeader, sidebar.HeaderRow.Bounds);

                sidebar.LoadMetadata<SidebarResult>(_ => throw new IOException("sidebar metadata read failure"),
                    state => state.Tags != null, () => true, Present, test);
                Assert.Equal(4, sidebar.DecisionRow.View.Rating);
                AssertNoUnavailable(sidebar.Details);
                await sidebar.MetadataTask;
                window.UpdateLayout();
                Assert.Contains(Texts.T("tags.unavailable"), VisibleText(sidebar.Details));
                AssertNoLoading(sidebar.Details);
                ScrollViewer slot = Find<ScrollViewer>(sidebar, "ReaderMediaSidebarMetadataSlot");
                Assert.InRange(slot.Extent.Height - slot.Viewport.Height, -1, 1);
                Assert.Equal(priorDetails.Bottom, sidebar.Details.Bounds.Bottom, 1);
                Assert.Equal(priorDetails.Height + priorFrame.Height,
                    sidebar.Details.Bounds.Height + sidebar.Frame.Bounds.Height, 1);
                Assert.Equal(priorHeader, sidebar.HeaderRow.Bounds);
            }
            finally
            {
                sidebar.CancelMetadataLoad();
                window.Close();
            }

            void Present(SidebarResult? result)
            {
                sidebar.ConfigureRating(() => result != null, () => result?.Rating, _ => Task.CompletedTask, readFailed: result == null);
                sidebar.SetTags(result?.Tags, result == null ? Texts.T("tags.unavailable") : null);
            }
        });

    [Fact]
    public void QuickTagPublishesRatingAndTagsTogetherWithoutResizing()
    {
        WithViewer(async (window, _, owner, _) =>
        {
            Button anchor = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            window.Content = anchor;
            CancellationToken test = BooruComponentDispatcher.Cancellation;
            TaskCompletionSource decisionRead = NewSignal();
            TaskCompletionSource<IQuickTagTarget> finishTags = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using QuickTagSession session = new(new GalleryTagUnavailableTarget(null));
            QuickTagPopover popover = QuickTagPopover.Open(anchor, session, "photo", new QuickTagPopoverOptions
            {
                RestoreFocus = false,
                MetadataLifetime = test,
                ReadTargetAsync = token => finishTags.Task.WaitAsync(token),
                Decision = new QuickTagPopoverDecision
                {
                    View = () => throw new InvalidOperationException("The read is asynchronous."),
                    SetRating = _ => Task.CompletedTask,
                    ReadViewAsync = _ =>
                    {
                        decisionRead.SetResult();
                        return Task.FromResult(new GalleryDecisionView(1, GalleryDecisionCoverage.None, 4, false, true));
                    }
                }
            });
            try
            {
                await decisionRead.Task.WaitAsync(test);
                popover.Frame.UpdateLayout();
                Rect priorFrame = popover.Frame.Bounds;
                GalleryDecisionRow row = Assert.IsType<GalleryDecisionRow>(popover.DecisionRow);
                QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
                string beforeLayout = DescribeLayout();
                Rect priorRating = row.Bounds;
                Assert.True(priorFrame.Height > 0);
                Assert.True(IsPainted(row.RatingGroup));
                Assert.Null(row.View.Rating);
                Assert.Null(session.Snapshot);
                AssertNoLoading(popover.Frame);
                AssertNoUnavailable(popover.Frame);

                IQuickTagTarget target = Assert.IsAssignableFrom<IQuickTagTarget>(owner.OpenTarget(owner.Entries[0], out _));
                finishTags.SetResult(target);
                await popover.MetadataTask;
                popover.Frame.UpdateLayout();

                Assert.Same(target, session.Target);
                Assert.Equal(4, row.View.Rating);
                AssertNoLoading(popover.Frame);
                AssertNoUnavailable(popover.Frame);
                Assert.True(priorFrame == popover.Frame.Bounds,
                    $"Frame changed from {priorFrame} to {popover.Frame.Bounds}. Before publication: {beforeLayout}. After: {DescribeLayout()}.");
                Assert.Equal(priorRating, row.Bounds);

                string DescribeLayout() => string.Join(", ", new Control[] { surface, surface.Header, row, surface.StatusRow, surface.Footer }
                    .Select(control => $"{control.Name ?? control.GetType().Name} {control.Bounds}, desired {control.DesiredSize}, visible {control.IsEffectivelyVisible}"));
            }
            finally { popover.Close(); }
        });
    }

    private sealed record SidebarResult(int Rating, string[]? Tags);

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static T Find<T>(Control parent, string name) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static bool IsPainted(Visual visual) => visual.IsEffectivelyVisible && visual.Opacity > 0
        && visual.GetVisualAncestors().All(parent => parent.Opacity > 0);

    private static IEnumerable<string?> VisibleText(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(IsPainted).Select(text => text.Text);

    private static void AssertNoLoading(Control root)
    {
        Assert.DoesNotContain(VisibleText(root), text =>
            text == Texts.T("reader.sidebar.loading") || text == Texts.T("gallery.loading"));
        Assert.DoesNotContain(root.GetVisualDescendants().OfType<TileLoadingSkeleton>(), IsPainted);
    }

    private static void AssertNoUnavailable(Control root) =>
        Assert.DoesNotContain(VisibleText(root), text =>
            text == Texts.T("gallery.decision.status.unavailable") || text == Texts.T("tags.unavailable"));

    private sealed class MetadataReader
    {
        internal Func<GalleryEntry, CancellationToken, Task<GalleryMediaDetails>> Handler { get; set; } =
            (_, _) => throw new InvalidOperationException("The test must supply a metadata reader.");
    }

    private static void WithViewer(Func<Window, GalleryViewer, IGalleryTagPanelOwner, MetadataReader, Task> test) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            var owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
            MetadataReader reader = new();
            GalleryViewer viewer = new()
            {
                DecodeImageAsync = (_, _, _) => Task.FromResult<(Bitmap, GalleryImageInfo)>(
                    (new RenderTargetBitmap(new PixelSize(64, 64)), new(64, 64, "PNG", false))),
                ReadMediaDetails = (entry, token) => reader.Handler(entry, token),
                FavoriteState = entry => (entry == owner.Entries[0], false)
            };
            Window window = new() { Width = 1200, Height = 900, Content = viewer, Classes = { "motion-off" } };
            try
            {
                window.Show();
                viewer.SetInteractionAvailable(true);
                viewer.Configure(true, false, false, true, 0);
                await test(window, viewer, owner, reader);
            }
            finally
            {
                await viewer.StopAsync();
                window.Close();
            }
        });
}
