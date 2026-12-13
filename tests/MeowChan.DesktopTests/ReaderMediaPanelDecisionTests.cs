using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderMediaPanelDecisionTests
{
    [Fact]
    public void SectionLabelsClearOnCoverageAndRejectAnOlderOccurrenceAfterVerification() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new();
            sidebar.ConfigureStageSections(new() { AutoExpand = false });
            MediaStageBar bar = sidebar.AttachStageBar("SectionPrivacyStage", sections: true);
            ContentControl labelHost = new();
            Window window = new() { Width = 420, Height = 800, Content = new Grid { Children = { sidebar, labelHost } } };
            using RenderTargetBitmap picture = new(new PixelSize(640, 480));
            try
            {
                window.Show();
                void Show(string post, string revision)
                {
                    sidebar.Describe(post, "same.png", "640 × 480", true, mediumKey: revision);
                    sidebar.SetImageVerification(true);
                    sidebar.SetTags([post], null);
                    sidebar.ShowPicture(picture, _ => { }, false, 640, 480, revision);
                    ContextGestures.Settle(window);
                }
                Show("post 41", "position 0 revision 1");
                await BooruTestSupport.WaitAsync(() => sidebar.CanExposeStageSections && bar.OverflowItems(() => true).Count >= 1, "the current picture's sections");
                Assert.Null(sidebar.SectionFocusTarget);
                Assert.DoesNotContain(sidebar.GetVisualDescendants(), child => child is QuickTagSurface);
                MenuItem tags = Assert.Single(bar.OverflowItems(() => true).OfType<MenuItem>(), item => Equals(item.Tag, MediaInfoSections.InfoKey));
                Assert.False(tags.IsChecked);
                tags.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await BooruTestSupport.WaitAsync(() => sidebar.SectionFocusTarget != null, "collapsed info headers");
                var tagsHeader = Assert.IsType<DisclosureButton>(sidebar.SectionFocusTarget);
                Assert.False(tagsHeader.IsChecked);
                tagsHeader.IsChecked = true;
                ContextGestures.Settle(window);
                Assert.Contains(sidebar.GetVisualDescendants().OfType<Control>(), child => child.Name == "MediaSectionTagBadge" && child.IsEffectivelyVisible);
                var file = sidebar.GetVisualDescendants().OfType<MediaInfoSection>().Single(s => s.Kind == MediaInfoSectionKind.File);
                file.Header.IsChecked = true;
                Assert.False(tagsHeader.IsChecked);
                Assert.True(file.Expanded);
                tagsHeader.IsChecked = true;
                Assert.False(file.Expanded);
                Assert.DoesNotContain(sidebar.GetVisualDescendants(), child => child is QuickTagSurface);
                DisclosureButton header = Assert.IsType<DisclosureButton>(sidebar.SectionFocusTarget);
                var verify = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                string target = "position 0 revision 1";
                int writes = 0;
                var label = new MediaColorLabelEditor();
                label.UseDotOnly();
                bool verificationStarted = false;
                label.Configure(() => target == "position 0 revision 1", known: true, color: null,
                    write: _ => { writes++; return Task.CompletedTask; },
                    verify: () => { verificationStarted = true; return verify.Task; });
                sidebar.SetSectionTagTarget(() => target == "position 0 revision 1", "blue");
                var count = bar.GetVisualDescendants().OfType<TextBlock>().Single(child => child.Name == "SectionPrivacyStageTagCount");
                var dot = bar.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(child => child.Name == "SectionPrivacyStageColorLabel");
                await BooruTestSupport.WaitAsync(() => count.Text == "1" && dot.StrokeThickness == 0, "the first occurrence's indicators");
                // The gallery's color menu shares the guarded write with the dot in the Post tab.
                labelHost.Content = label;
                ContextGestures.Settle(window);
                Assert.True(label.IsAttachedToVisualTree());
                var menu = Assert.IsType<MenuFlyout>(label.Flyout);
                menu.ShowAt(label);
                Assert.True(menu.IsOpen);
                var choice = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaPanelColorLabelBlue");
                choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.True(verificationStarted);
                target = "position 1 revision 2";
                Show("post 42", target);
                verify.SetResult(true);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal(0, writes);
                Assert.Equal(1, dot.StrokeThickness);
                labelHost.Content = null;
                ContextGestures.Settle(window);
                Assert.False(label.IsAttachedToVisualTree());
                sidebar.SetSectionsObscured(true);
                Assert.Null(count.Text);
                Assert.Empty(bar.OverflowItems(() => true).OfType<MenuItem>().Where(item => item.Tag?.ToString()?.StartsWith("media.stage.section.") == true));
                Assert.Null(header.Content);
                Assert.Null(ToolTip.GetTip(header));
                Assert.Null(Avalonia.Automation.AutomationProperties.GetName(header));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AStageRatingPressDoesNotFollowTheSameBytesToAnotherPost() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaStageBar bar = new("ReaderStage");
        bar.EnableRating();
        List<(string Post, int? Rating)> writes = [];
        Task Write(string post, int? rating)
        {
            writes.Add((post, rating));
            return Task.CompletedTask;
        }
        byte[] bytes = [1, 2, 3];
        bar.PresentRating(2, rating => Write("42", rating), (bytes, "42", 1));
        Window window = new() { Width = 420, Height = 120, Content = bar };
        try
        {
            window.Show();
            window.UpdateLayout();
            ToggleButton star = bar.VisibleControls().OfType<ToggleButton>().ElementAt(2);
            Point hit = star.TranslatePoint(new Rect(star.Bounds.Size).Center, window)!.Value;
            window.MouseDown(hit, MouseButton.Left);
            bar.PresentRating(5, rating => Write("43", rating), (bytes, "43", 1));
            window.MouseUp(hit, MouseButton.Left);
            Assert.Empty(writes);
            Assert.True(bar.VisibleControls().OfType<ToggleButton>().Last().IsChecked);
            Click(star);
            Assert.Equal(("43", (int?)3), Assert.Single(writes));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("tagging", 240)]
    [InlineData("tagging", 280)]
    [InlineData("tagging", 360)]
    [InlineData("tagging", 480)]
    public void ThePanelShowsAndWritesTheCurrentRatingAndFavorite(string context, int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        int? rating = 3;
        bool favorite = false;
        Control? editorAnchor = null;
        ReaderMediaSidebar sidebar = new(keepInlineEditor: true) { Width = width, DecisionKeyContext = context,
            OpenTagsAsync = (anchor, _) => { editorAnchor = anchor; return Task.CompletedTask; } };
        sidebar.Describe("No. 42", "picture.png", "640×480", true, savedBytes: 4096);
        sidebar.ConfigureRating(() => true, () => rating, value => { rating = value; return Task.CompletedTask; });
        sidebar.ConfigureFavorite(() => true, () => favorite, () => { favorite = !favorite; return Task.CompletedTask; });
        sidebar.SetTags(["sample"], null);
        Window window = new() { Width = 520, Height = 900, Content = sidebar };
        try
        {
            window.Show();
            window.UpdateLayout();
            // Tom 19:55: “ⓘ / Shift+I schaltet nur die Fakten ... Sterne und Tags bleiben.”
            Assert.Single(sidebar.GetVisualDescendants().OfType<GalleryDecisionRow>(), row => row.IsEffectivelyVisible);
            Assert.False(sidebar.FactsFlyout.IsOpen);
            Click(sidebar.InfoToggle);
            Assert.True(sidebar.FactsFlyout.IsOpen);
            Click(sidebar.InfoToggle);
            window.UpdateLayout();
            GalleryDecisionRow decision = Assert.Single(sidebar.GetVisualDescendants().OfType<GalleryDecisionRow>(), row => row.IsEffectivelyVisible);
            Assert.Equal(3, decision.View.Rating);
            Assert.Equal(0, decision.StarButtons[0].TranslatePoint(default, decision)!.Value.X, 0.5);
            Assert.True(decision.StarButtons[2].IsChecked);
            Click(decision.StarButtons[4]);
            Assert.Equal(5, rating);
            Assert.Equal(5, decision.View.Rating);
            // W112-72 §3: “Kein Entfernen-Knopf, kein ⋯: Klick auf den aktiven Stern löscht”.
            Button edit = SidePanelDesignTests.ById<Button>(sidebar, "ReaderMediaSidebarEditTags");
            Assert.False(decision.ClearButton.IsEffectivelyVisible);
            Assert.Null(edit.Flyout);
            Click(decision.StarButtons[4]);
            Assert.Null(rating);
            Assert.False(decision.FavoriteButton.IsEffectivelyVisible);
            Click(sidebar.FavoriteButton);
            Assert.True(favorite);
            Assert.True(sidebar.FavoriteButton.IsChecked);
            Control tags = SidePanelDesignTests.ById<StackPanel>(sidebar, "ReaderMediaSidebarTags");
            ToggleButton tagCount = SidePanelDesignTests.ById<ToggleButton>(sidebar, "ReaderMediaSidebarTagsToggle");
            if (tagCount.IsEffectivelyVisible && tagCount.IsChecked != true) ContextGestures.Click(tagCount);
            ContextGestures.Settle(window);
            Assert.Contains(tags.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text == "sample");
            Assert.False(sidebar.FactsFlyout.IsOpen);
            Assert.True(edit.IsEffectivelyVisible);
            Assert.Equal(decision.TranslatePoint(default, sidebar)!.Value.Y, edit.TranslatePoint(default, sidebar)!.Value.Y, 0.5);
            Click(edit);
            Assert.Same(edit, editorAnchor);
            Assert.IsType<PanelCloseButton>(sidebar.Close);
            Assert.Equal(1, sidebar.Close.Opacity);
            Assert.Equal(28, sidebar.Close.Bounds.Width, 0.5);
            Assert.True(sidebar.Close.IsHitTestVisible);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TagEditorRetiresWhenTheDisplayedOccurrenceChanges(bool differentPost) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var media = BooruComponentDispatcher.Wait(ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false));
        MediaAttachmentBinding binding = Assert.IsType<MediaAttachmentBinding>(media.Binding);
        MediaLibraryEntry first = MediaTagCountsTests.Entry(1) with
        {
            Thread = binding.Reference.Resource, PostId = binding.Reference.PostId, Position = binding.Reference.Position,
            AttachmentRevisionKey = binding.Reference.RevisionKey, Directory = media.Directory, AssetId = media.Asset.AssetId,
            Sha256 = media.Asset.Sha256, Length = media.Asset.Length, MediaId = media.Asset.MediaIdentifier,
            Name = media.Asset.OriginalFileName
        };
        MediaLibraryEntry second = differentPost ? first with { PostId = "44" } : first with
        {
            AttachmentRevisionKey = MediaRevisionKeys.CreateAttachmentKey(first.Thread, binding.Reference.PostId, binding.Reference.Position,
                binding.Provider with { ExpectedSize = null })
        };
        Assert.Equal(MediaPage.PanelVideoKey(first), MediaPage.PanelVideoKey(second));

        MediaPage page = new(_ => throw new InvalidOperationException());
        page.ConfigurePanelInfo(ReaderMediaPreferences.Default with { MediaSidebarInfo = "Always" });
        // The page derives panel visibility from the presented tiles. Use the same rows for its grid and layout.
        MediaLibraryTile[] tiles = [new(first, [first]), new(second, [second])];
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(MediaPage).GetField("_tiles", fields)!.SetValue(page, tiles);
        typeof(MediaPage).GetField("_shown", fields)!.SetValue(page, new[] { first, second });
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelWidth = 280 }, save: false);
        Window window = new() { Width = 1440, Height = 800, Content = page };
        TaskCompletionSource close = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.Show();
            window.UpdateLayout();
            MediaLibraryEntryState StateOf(MediaLibraryEntry entry) => new(MediaLibraryFlag.No, true, null, true, [], [],
                Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(entry)));
            MediaLibraryTileRow[] rows = [new(tiles[0], 0, StateOf), new(tiles[1], 1, StateOf)];
            page.Grid.ItemsSource = rows;
            page.Grid.SelectedIndex = 0;
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            BooruComponentDispatcher.WaitUntil(() => ReferenceEquals(page.PanelRow?.Entry, first), "first occurrence");
            BooruComponentDispatcher.Wait(page.PanelTask);
            Bitmap picture = Assert.IsAssignableFrom<Bitmap>(sidebar.Shown);
            Assert.True(sidebar.CanUseMediaActions);

            // Keep the first editor open while the selected occurrence changes, even though its picture can be reused.
            List<(MediaLibraryEntry Entry, Control Anchor, Func<bool> IsCurrent, RateAndTagRequest Request)> edited = [];
            page.TagPopoverAsync = (entry, anchor, _, isCurrent, request) =>
            {
                Assert.True(isCurrent());
                edited.Add((entry, anchor, isCurrent, request));
                return edited.Count == 1 ? close.Task : Task.CompletedTask;
            };
            window.UpdateLayout();
            var edit = SidePanelDesignTests.ById<Button>(sidebar, "ReaderMediaSidebarRateAndTag");
            Assert.True(edit.IsEffectivelyVisible);
            Assert.True(edit.IsEffectivelyEnabled);
            Assert.Null(edit.Flyout);
            Click(edit);
            BooruComponentDispatcher.WaitUntil(() => edited.Count > 0, "the first occurrence's tag editor");
            var opened = Assert.Single(edited);
            Assert.Same(first, opened.Entry);
            void CheckAnchor(Control anchor)
            {
                // In a narrow panel the command is invoked from More. Its button is
                // still mounted but arranged outside the visible action row.
                var expected = sidebar.StageBar is { } bar && bar.IsOverflowed(MediaStageSlot.Rate) ? bar.More : edit;
                Assert.Same(expected, anchor);
                Assert.True(anchor.IsEffectivelyVisible && anchor.Bounds.Width > 0);
            }
            CheckAnchor(opened.Anchor);
            Assert.Null(opened.Request.TagsBlocked);
            Assert.True(opened.IsCurrent());

            page.Grid.SelectedIndex = 1;
            Assert.False(opened.IsCurrent());
            BooruComponentDispatcher.WaitUntil(() => opened.Request.SidebarToken.IsCancellationRequested, "the deferred panel selection to retire the editor");
            Assert.True(opened.Request.SidebarToken.IsCancellationRequested);
            close.SetResult();
            BooruComponentDispatcher.WaitUntil(() => ReferenceEquals(page.PanelRow?.Entry, second), "second occurrence");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Same(picture, sidebar.Shown);
            Assert.True(edit.IsEffectivelyVisible);
            Assert.True(edit.IsEffectivelyEnabled);
            Click(edit);
            BooruComponentDispatcher.WaitUntil(() => edited.Count > 1, "the second occurrence's tag editor");
            Assert.Collection(edited, call => Assert.Same(first, call.Entry), call =>
            {
                Assert.Same(second, call.Entry);
                CheckAnchor(call.Anchor);
                Assert.Null(call.Request.TagsBlocked);
            });
        }
        finally
        {
            close.TrySetResult();
            window.Close();
            page.EndLifetime();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingDecisionsBelongToTheirMediaEvenAfterReturningToTheFirst(bool favorite) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new(keepInlineEditor: true);
        Window window = new() { Content = sidebar, Width = 500, Height = 800 };
        TaskCompletionSource first = new(), second = new();
        List<(string Target, int? Rating)> writes = [];
        List<string> editors = [];
        void Show(string target, Task saving)
        {
            sidebar.Describe("post", "same.png", "", true, mediumKey: target);
            Task Write(int? value)
            {
                writes.Add((target, value));
                return saving;
            }
            sidebar.ConfigureRating(() => true, () => null, Write);
            sidebar.ConfigureFavorite(() => true, () => false, () => Write(null));
            sidebar.OpenTagsAsync = (_, _) => { editors.Add(target); return Task.CompletedTask; };
            sidebar.SetTags(["tag"], null);
            window.UpdateLayout();
        }
        int? Expected(int value) => favorite ? null : value;
        void Rate(int value) => Click(SidePanelDesignTests.ById<Button>(sidebar,
            favorite ? "ReaderMediaSidebarFavorite" : "ReaderMediaSidebarDecisionRating" + value));
        try
        {
            window.Show();
            Show("A", first.Task);
            Rate(1);
            Assert.Equal([("A", Expected(1))], writes);
            Show("B", second.Task);
            Click(SidePanelDesignTests.ById<Button>(sidebar, "ReaderMediaSidebarEditTags"));
            Rate(4);
            Assert.Equal(["B"], editors);
            Assert.Equal([("A", Expected(1)), ("B", Expected(4))], writes);
            Show("A", first.Task);
            Rate(2);
            second.SetResult();
            Dispatcher.UIThread.RunJobs();
            Rate(3);
            Assert.Equal([("A", Expected(1)), ("B", Expected(4))], writes);
            first.SetResult();
            Dispatcher.UIThread.RunJobs();
            Rate(5);
            Assert.Equal([("A", Expected(1)), ("B", Expected(4)), ("A", Expected(5))], writes);
        }
        finally
        {
            first.TrySetResult();
            second.TrySetResult();
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }
    });

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
