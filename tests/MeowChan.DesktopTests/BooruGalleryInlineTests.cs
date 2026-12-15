using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.PluginHost.Http;
using SkiaSharp;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

/// <summary>
/// F13a and F13 stage 1: the inline Danbooru gallery (third result view), the cursor of the list and the grid, and the progressive loading of
/// the open post's sample. The window tests use the scoped headless platform and fake provider ports.
/// </summary>
[Collection("Localization")]
public sealed class BooruGalleryInlineTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int MiB = 1024 * 1024;

    [Fact]
    public void DashedSourceChipsRenderOnSuccessiveDispatchers()
    {
        Render();
        Render();

        static void Render() => BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ChipOutline chip = new() { IsDashed = true, Stroke = Brushes.Black, Width = 60, Height = 24 };
            using WindowScope window = new(chip);
            Assert.Equal(new Size(60, 24), chip.Bounds.Size);
        });
    }

    [Fact]
    public void TheTwoGallerySettingsHaveDefaultMinimumAndMaximumAndAreValidated()
    {
        Assert.Equal((8, 1, 32), (new Config().BooruGallerySampleMiB, Config.BooruGallerySampleMiBMinimum, Config.BooruGallerySampleMiBMaximum));
        Assert.Equal((32, 8, 256), (new Config().BooruGalleryCacheMiB, Config.BooruGalleryCacheMiBMinimum, Config.BooruGalleryCacheMiBMaximum));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruGallerySampleMiB = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruGallerySampleMiB = 33 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruGalleryCacheMiB = 7 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruGalleryCacheMiB = 257 }.Validate());
        Config copy = new() { BooruGallerySampleMiB = 3, BooruGalleryCacheMiB = 64 };
        Config clone = copy.Clone();
        Assert.Equal((3, 64), (clone.BooruGallerySampleMiB, clone.BooruGalleryCacheMiB));
    }

    [Fact]
    public void TheSavedViewKnowsTheGalleryAndTheThreeWaySwitchFollowsItsIndex()
    {
        Assert.Equal(BooruResultView.Gallery, BooruResultViews.Parse("gallery"));
        Assert.Equal(BooruResultView.List, BooruResultViews.Parse("Mosaic"));
        Assert.Equal(new Config { BooruPageView = "Gallery" }.BooruPageView, "Gallery");

        ThreeWayToggle toggle = new();
        List<int> seen = new();
        toggle.SelectionChanged += (_, _) => seen.Add(toggle.SelectedIndex);
        toggle.SelectedIndex = 2;
        toggle.SelectedIndex = 2;
        toggle.SelectedIndex = 9;
        toggle.SelectedIndex = -4;
        Assert.Equal(new[] { 2, 0 }, seen);
        Assert.True(toggle.First.IsChecked);
    }

    [Fact]
    public void TheStatusLineNamesRatingPictureSampleAndOriginal() => OnDispatcher(() =>
    {
        BooruResultRowView row = new(BooruUiFixtures.Post("55", sample: true, rating: BooruRating.Questionable), Preview: BooruPreviewState.Ready);
        string loading = BooruGalleryStatus.Line(row, BooruGalleryPicture.Preview, BooruGallerySampleState.Loading, 8);
        Assert.Equal("Post #55 · Danbooru rating: Questionable · Shown: preview · Larger version loading… · Original available · Local state unknown", loading);
        Assert.Contains("Shown: reduced-size version (sample)", BooruGalleryStatus.Line(row, BooruGalleryPicture.Sample, BooruGallerySampleState.Shown, 8));
        Assert.Contains("larger than 8 MiB", BooruGalleryStatus.Line(row, BooruGalleryPicture.Preview, BooruGallerySampleState.Failed, 8));
        Assert.Contains("offers no reduced-size version", BooruGalleryStatus.Line(row, BooruGalleryPicture.Preview, BooruGallerySampleState.NotOffered, 8));
        Assert.Contains("Loading preview", BooruGalleryStatus.Line(row with { Preview = BooruPreviewState.Loading }, BooruGalleryPicture.None, BooruGallerySampleState.Loading, 8));

        Texts.Initialize();
        string previous = Texts.Language;
        try
        {
            foreach (string language in new[] { "en", "de", "ru", "ja", "zh-Hans" })
            {
                Texts.SetLanguage(language);
                foreach (BooruGallerySampleState sample in Enum.GetValues<BooruGallerySampleState>())
                {
                    string line = BooruGalleryStatus.Line(row, BooruGalleryPicture.Preview, sample, 8);
                    Assert.DoesNotContain(". · ", line, StringComparison.Ordinal);
                    Assert.DoesNotContain("。 · ", line, StringComparison.Ordinal);
                }
            }
        }
        finally { Texts.SetLanguage(previous); }
        return Task.CompletedTask;
    });

    [Fact]
    public void InlineStageUsesCanvasElevationAndTabularFigures() => OnDispatcher(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Assert.Equal("Workspace.Elevation.E0", BooruGalleryPanel.StageBackground);
        using BooruGalleryPanel panel = new();
        Assert.True(panel.Stage.ClipToBounds);
        TextBlock status = Assert.Single(panel.GetLogicalDescendants().OfType<TextBlock>(), block => block.Name == "BooruGalleryStatus");
        Assert.Contains("tnum", status.Classes);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("en", "Shown: preview", "The larger version exceeds the limit")]
    [InlineData("de", "Angezeigt: Vorschau", "Die größere Fassung überschreitet die Grenze")]
    public void AFailedSampleDescribesThePreviewOnlyWhenThereIsOne(string language, string previewLabel, string reason) => OnDispatcher(() =>
    {
        string previous = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            BooruResultRowView row = new(BooruUiFixtures.Post("55", sample: true), Preview: BooruPreviewState.Ready);
            string withPreview = BooruGalleryStatus.Line(row, BooruGalleryPicture.Preview, BooruGallerySampleState.PixelLimit, 8);
            string placeholder = BooruGalleryStatus.Line(row with { Preview = BooruPreviewState.None },
                BooruGalleryPicture.None, BooruGallerySampleState.PixelLimit, 8);
            Assert.Contains(reason, withPreview);
            Assert.Contains(reason, placeholder);
            Assert.Contains(previewLabel, withPreview);
            Assert.DoesNotContain(previewLabel, placeholder);
            Assert.Contains(Texts.T("booru.ui.post.noPreview"), placeholder);
            Assert.DoesNotContain(language == "en" ? "preview stays" : "Vorschau bleibt", placeholder);
        }
        finally { Texts.SetLanguage(previous); }
        return Task.CompletedTask;
    });

    [Fact]
    public void ThePostViewReadsTheSampleUrlOnlyWhenTheProviderOffersOne()
    {
        Assert.Equal(new Uri("https://cdn.donmai.us/sample/9.jpg"), BooruUiFixtures.Post("9", sample: true).SampleUrl);
        Assert.Null(BooruUiFixtures.Post("9").SampleUrl);
    }

    [Fact]
    public void TheGalleryShowsThePreviewAtOnceThenTheSampleAndLeavingAPostCancelsItsSample() => OnDispatcher(async () =>
    {
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
            using WindowScope window = new(view);
            using (model) using (view)
            {
                bool secondCanceled = false;
                harness.Previews.OnSample = async (post, token) =>
                {
                    if (post.PostId == "101") return BooruUiFixtures.Png(7);
                    try { await Task.Delay(Timeout.Infinite, token); }
                    catch (OperationCanceledException) { secondCanceled = true; throw; }
                    return null;
                };
                List<BooruResultView> saved = new();
                view.SaveResultView = saved.Add;
                List<Border> cards = await SearchAsync(harness, model, view);

                // Nothing is fetched for a page ahead: the list and the grid never ask for a sample.
                view.SetResultView(BooruResultView.Grid, save: false);
                view.SetResultView(BooruResultView.List, save: false);
                Assert.Empty(harness.Previews.SampleRequests);

                // Enter on a hit that is not saved opens the gallery on it (not saved as the person's choice); the preview is on the stage at once.
                cards = Cards(view);
                KeyEventArgs enter = Press(Key.Enter, cards[0]);
                cards[0].RaiseEvent(enter);
                Assert.True(enter.Handled);
                Assert.Equal(BooruResultView.Gallery, view.ResultView);
                Assert.Empty(saved);
                BooruGalleryPanel gallery = view.Gallery;
                Assert.Equal("101", gallery.CurrentPostId);
                Assert.Equal("101", view.CursorPostId);
                Assert.Same(gallery, Results(view).Children.Single());
                Assert.Equal(BooruGalleryPicture.Preview, gallery.Picture);
                TextBox position = GalleryPosition(view);
                Assert.Equal("1/3", PostCounter(view).Text);
                Assert.Contains(Texts.T("booru.toolbar.page", 1), AutomationProperties.GetName(position));
                Assert.False(ItemArrow(view, "BooruPreviousItem").IsEnabled);
                Assert.True(ItemArrow(view, "BooruNextItem").IsEnabled);

                await BooruTestSupport.WaitAsync(() => gallery.Picture == BooruGalleryPicture.Sample, "the sample of 101");
                Assert.Equal(BooruGallerySampleState.Shown, gallery.SampleState);
                Assert.Contains("reduced-size version", gallery.StatusText);
                Assert.Equal(new[] { "101" }, harness.Previews.SampleRequests);
                // The limits are the settings' defaults, in bytes.
                Assert.Equal((8 * MiB, 32L * MiB), harness.Previews.SampleLimits[0]);

                // Next: the preview of 102 first, its sample is asked for; moving on cancels it and 103 (no sample offered) asks for nothing.
                KeyEventArgs right = Press(Key.Right, gallery.Stage);
                gallery.Stage.RaiseEvent(right);
                Assert.True(right.Handled);
                Assert.Equal("102", gallery.CurrentPostId);
                Assert.Equal("2/3", PostCounter(view).Text);
                Assert.Equal(BooruGalleryPicture.Preview, gallery.Picture);
                await BooruTestSupport.WaitAsync(() => harness.Previews.SampleRequests.Count == 2, "the request of 102");
                Assert.Equal(BooruGallerySampleState.Loading, gallery.SampleState);
                gallery.Stage.RaiseEvent(Press(Key.Right, gallery.Stage));
                Assert.Equal("103", gallery.CurrentPostId);
                Assert.Equal("3/3", PostCounter(view).Text);
                await BooruTestSupport.WaitAsync(() => secondCanceled, "the cancellation of the sample of 102");
                Assert.Equal(BooruGallerySampleState.NotOffered, gallery.SampleState);
                Assert.Contains("offers no reduced-size version", gallery.StatusText);
                Assert.Equal(new[] { "101", "102" }, harness.Previews.SampleRequests);
                Assert.False(ItemArrow(view, "BooruNextItem").IsEnabled);
                Assert.True(ItemArrow(view, "BooruPreviousItem").IsEnabled);

                // Escape goes back to the view the person came from; the cursor stays on the post.
                gallery.Stage.RaiseEvent(Press(Key.Escape, gallery.Stage));
                Assert.Equal(BooruResultView.List, view.ResultView);
                Assert.Null(gallery.CurrentPostId);
                Assert.Equal("103", view.CursorPostId);
                Assert.Contains(Cards(view), card => card.Name == "BooruResult:103" && card.Classes.Contains("booru-cursor"));
                Assert.Single(Cards(view), card => card.Classes.Contains("booru-cursor"));
                Assert.Empty(saved);

                // The switch is the person's choice and is saved.
                view.ViewToggle.SelectedIndex = 2;
                Assert.Equal(new[] { BooruResultView.Gallery }, saved);
                Assert.Equal("103", gallery.CurrentPostId);
            }
        }
    });

    // booru-design-final 3.3 and Perf 2/4/5: the Details panel stays beside the gallery, but only the stage decodes and asks for a sample.
    [Fact]
    public void TheDetailsPanelStaysBesideTheGalleryWithoutAPictureOrASampleOfItsOwn() => OnDispatcher(async () =>
    {
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
            harness.Previews.OnSample = (_, _) => Task.FromResult<byte[]?>(BooruUiFixtures.Png(7));
            view.RestoreMediaSidebar(open: true);
            using WindowScope window = new(view);
            using (model) using (view)
            {
                await SearchAsync(harness, model, view);
                BooruMediaSidebar sidebar = view.MediaSidebarForTests;
                Assert.True(view.OpenGallery("101"));
                Dispatcher.UIThread.RunJobs();
                Assert.True(sidebar.IsEffectivelyVisible);
                Assert.False(sidebar.ShowPreview);
                Assert.False(sidebar.HasDecodedPictureForTests);
                await BooruTestSupport.WaitAsync(() => view.Gallery.Picture == BooruGalleryPicture.Sample, "the sample of 101 on the stage");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new[] { "101" }, harness.Previews.SampleRequests);
                Assert.False(sidebar.HasDecodedPictureForTests);
                Assert.Equal(Texts.T("booru.ui.post.title", "101"), sidebar.GetLogicalDescendants().OfType<TextBlock>()
                    .Single(block => block.Name == "BooruMediaTitle").Text);
                BooruMediaSidebarTests.ExpandInfo(sidebar, Assert.IsType<Window>(TopLevel.GetTopLevel(view)));
                Assert.Contains(Texts.T("booru.mediaRole.Sample"),
                    BooruMediaSidebarTests.Fact<SelectableTextBlock>(sidebar, "BooruMediaShown").Text);
                Assert.False(sidebar.GetLogicalDescendants().OfType<Button>().Single(button => button.Name == "BooruMediaOpenGallery").IsVisible);
            }
        }
    });

    [Fact]
    public void ASampleThatCannotBeLoadedLeavesThePreviewAndSaysWhy() => OnDispatcher(async () =>
    {
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
            using WindowScope window = new(view);
            using (model) using (view)
            {
                harness.Previews.OnSample = (_, _) => Task.FromResult<byte[]?>(null); // refused by the limit or not delivered
                view.GallerySampleMiB = () => 2;
                view.GalleryCacheMiB = () => 16;
                await SearchAsync(harness, model, view);
                Assert.True(view.OpenGallery("101"));
                await BooruTestSupport.WaitAsync(() => view.Gallery.SampleState == BooruGallerySampleState.Failed, "the failed sample");
                Assert.Equal(BooruGalleryPicture.Preview, view.Gallery.Picture);
                Assert.Contains("larger than 2 MiB", view.Gallery.StatusText);
                Assert.Equal((2 * MiB, 16L * MiB), harness.Previews.SampleLimits[0]);
            }
        }
    });

    [Fact]
    public void TheProjectionDiscardsOnlyDisplayUrisEqualToTheOriginal()
    {
        Uri original = new("https://cdn.donmai.us/original/a.jpg");
        Uri alias = new("https://CDN.DONMAI.US:443/original/a.jpg");
        Uri distinct = new("https://cdn.donmai.us/original/A.jpg");
        var post = BooruUiFixtures.Post("9").Post;
        BooruPostView projected = BooruPostView.From(post with
        {
            Media = [new(BooruMediaRole.Original, original), new(BooruMediaRole.Preview, alias), new(BooruMediaRole.Sample, alias)]
        });
        Assert.Null(projected.PreviewUrl);
        Assert.Null(projected.SampleUrl);
        Assert.Equal(original, projected.Original!.Url);
        Assert.Equal(distinct, BooruPostView.From(post with
        {
            Media = [new(BooruMediaRole.Original, original), new(BooruMediaRole.Sample, distinct)]
        }).SampleUrl);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ViewerClosesSafelyWhenItsSearchHasNoRows(bool openBlankTab) => OnDispatcher(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        using (WindowScope window = new(view))
        {
            await SearchAsync(harness, model, view);
            Assert.True(view.OpenGallery("102"));
            Assert.True(view.OpenResultViewer("102"));
            var popup = Assert.IsType<BooruResultViewerWindow>(typeof(BooruWorkbenchView).GetField("_resultViewer", Private)!.GetValue(view));
            if (openBlankTab) view.SearchTabs.Add(copyCurrent: false);
            else
            {
                harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true)));
                await BooruTestSupport.SearchAsync(model.Search, "dog");
            }
            await BooruTestSupport.WaitAsync(() => !popup.IsVisible && view.Gallery.CurrentPostId is null, "the empty gallery and closed popup");
            Assert.Empty(model.Search.View.Rows);
        }
    });

    [Fact]
    public void PopoutReplacesThePreviewWithOneBoundedSampleAndCancelsWhenBrowsingAway() => OnDispatcher(async wait =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        using (WindowScope window = new(view))
        {
            TaskCompletionSource<byte[]?> firstSample = new(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", tags: [], sample: true),
                    BooruUiFixtures.Post("102", tags: [], sample: true), BooruUiFixtures.Post("103", tags: []))));
            int canceledSamples = 0;
            harness.Previews.OnSample = async (post, token) =>
            {
                if (post.PostId == "101") return await firstSample.Task.WaitAsync(token);
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { Interlocked.Increment(ref canceledSamples); throw; }
                return null;
            };
            view.GallerySampleMiB = () => 2;
            view.GalleryCacheMiB = () => 16;
            view.GalleryMaximumWidth = () => 300;
            await wait.TaskAsync(SearchAsync(harness, model, view), "the search cards and previews");
            Assert.Empty(harness.Previews.SampleRequests);
            Assert.True(view.OpenResultViewer("101"));
            Window host = Assert.IsType<Window>(TopLevel.GetTopLevel(view));
            BooruResultViewerWindow popup = Assert.Single(host.OwnedWindows.OfType<BooruResultViewerWindow>());
            Image image = popup.GetVisualDescendants().OfType<Image>().Single(picture => picture.Name == "GalleryImage");
            TextBlock caption = popup.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "BooruViewerCaption");
            Assert.Contains("tnum", caption.Classes);
            await wait.UntilAsync(() => image.Source is Bitmap && harness.Previews.SampleRequests.Count == 1, "the preview and one sample request");
            Bitmap preview = Assert.IsType<Bitmap>(image.Source);
            Assert.Contains(Texts.T("booru.gallery.shown.preview"), caption.Text);

            using SKBitmap source = new(640, 320);
            using SKImage pixels = SKImage.FromBitmap(source);
            using SKData bytes = pixels.Encode(SKEncodedImageFormat.Png, 100);
            byte[] sampleBytes = bytes.ToArray();
            // The popout now expects another preview identity while the viewer still has the old one.
            typeof(BooruResultViewerWindow).GetField("_shownEntry", Private)!
                .SetValue(popup, BooruResultViewerWindow.CreatePreviewEntry(model.Search.View.Rows[0]));
            firstSample.SetResult(sampleBytes);
            await wait.UntilAsync(() => !caption.Text!.Contains(Texts.T("booru.gallery.sample.loading")), "the rejected sample to finish");
            Assert.Same(preview, image.Source);
            Assert.DoesNotContain(Texts.T("booru.gallery.shown.sample"), caption.Text);

            image.RaiseEvent(Press(Key.Space, image)); // Refresh the same post.
            await wait.UntilAsync(() => caption.Text!.Contains(Texts.T("booru.gallery.shown.sample")), "the sample caption");
            Assert.NotSame(preview, image.Source);
            Assert.Equal(300, Assert.IsType<Bitmap>(image.Source).PixelSize.Width);
            Assert.Equal(new[] { "101", "101" }, harness.Previews.SampleRequests);
            Assert.Equal((2 * MiB, 16L * MiB), harness.Previews.SampleLimits[0]);

            image.RaiseEvent(Press(Key.Right, image));
            await wait.UntilAsync(() => harness.Previews.SampleRequests.Count == 3, "the next post's sample request");
            image.RaiseEvent(Press(Key.Right, image));
            await wait.UntilAsync(() => Volatile.Read(ref canceledSamples) == 1, "cancellation after leaving the next post");
            Assert.Equal("103", popup.CurrentPostId);
            Assert.Contains(Texts.T("booru.gallery.sample.none").TrimEnd('.', '。'), caption.Text);
            Assert.Equal(new[] { "101", "101", "102" }, harness.Previews.SampleRequests);
            Assert.Empty(harness.Queue.Loads);
            image.RaiseEvent(Press(Key.Left, image));
            await wait.UntilAsync(() => harness.Previews.SampleRequests.Count == 4, "the revisited post's sample request");
            popup.Close();
            await wait.TaskAsync(popup.Cleanup, "the popout gallery to release its resources");
            await wait.UntilAsync(() => Volatile.Read(ref canceledSamples) == 2, "cancellation after closing the popout");
        }
    });

    [Fact]
    public void GalleryTagsScrollWithTheKeyboardWithoutMovingThePost() => OnDispatcher(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        using (WindowScope window = new(view))
        {
            string[] tags = Enumerable.Range(1, 250).Select(index => $"long_gallery_tag_{index}").ToArray();
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", tags: tags),
                    BooruUiFixtures.Post("102"), BooruUiFixtures.Post("103"))));
            await SearchAsync(harness, model, view);
            Assert.True(view.OpenGallery("101"));
            Window host = Assert.IsType<Window>(TopLevel.GetTopLevel(view));
            host.PlatformImpl!.Activated?.Invoke();
            view.RestoreMediaSidebar(true);
            ContextGestures.Settle(host);
            BooruMediaSidebar sidebar = view.MediaSidebarForTests;
            Assert.True(sidebar.TagsOpen);
            ScrollViewer sidebarContent = sidebar.ContentScroll;
            ContextGestures.Settle(TopLevel.GetTopLevel(sidebarContent)!);
            Button expand = Assert.Single(sidebarContent.GetVisualDescendants().OfType<Button>(),
                button => button.Name?.StartsWith("BooruPanelTagLimit:", StringComparison.Ordinal) == true);
            ContextGestures.KeyStroke(expand, Key.Enter, PhysicalKey.Enter);
            Button[] chips = sidebarContent.GetVisualDescendants().OfType<Button>()
                .Where(chip => chip.Name?.StartsWith("BooruPanelTag:", StringComparison.Ordinal) == true).ToArray();
            Assert.Equal(tags.Length, chips.Length);
            Assert.True(sidebarContent.Extent.Height > sidebarContent.Viewport.Height);
            Assert.True(chips[0].Focus(NavigationMethod.Tab));
            double before = sidebarContent.Offset.Y;
            double dockTop = BooruMediaSidebarTests.In(sidebar.HeaderRow, view).Top;
            for (int step = 0; step < chips.Length - 1 && sidebarContent.Offset.Y <= before; step++)
            {
                ContextGestures.KeyStroke(chips[step], Key.Tab, PhysicalKey.Tab);
                Assert.Same(chips[step + 1], TopLevel.GetTopLevel(sidebarContent)!.FocusManager!.GetFocusedElement());
                Assert.Equal("101", view.Gallery.CurrentPostId);
            }
            Assert.True(sidebarContent.Offset.Y > before, "Tab navigation must scroll the tags into view.");
            Assert.Equal(dockTop, BooruMediaSidebarTests.In(sidebar.HeaderRow, view).Top);
            view.RestoreMediaSidebar(false);

            TextBox input = new() { Text = "Editable text" };
            view.Gallery.SetDock(BooruGalleryDock.Left, input);
            host.UpdateLayout();
            Assert.True(input.Focus());
            input.RaiseEvent(Press(Key.End, input));
            Assert.True(input.IsFocused);
            Assert.Equal(input.Text!.Length, input.CaretIndex);
            Assert.Equal("101", view.Gallery.CurrentPostId);

            Assert.True(view.OpenResultViewer("101"));
            BooruResultViewerWindow popup = Assert.Single(host.OwnedWindows.OfType<BooruResultViewerWindow>());
            try { await CheckTagsAsync(popup, popup, () => popup.CurrentPostId); }
            finally
            {
                popup.Close();
                await popup.Cleanup;
            }
        }

        static async Task CheckTagsAsync(Window host, Control gallery, Func<string?> currentPost)
        {
            host.UpdateLayout();
            BooruGalleryTags tags = Assert.Single(gallery.GetVisualDescendants().OfType<BooruGalleryTags>());
            Assert.True(tags.Extent.Height > tags.Viewport.Height);
            Assert.True(tags.Focus());
            double before = tags.Offset.Y;
            tags.RaiseEvent(Press(Key.Down, tags));
            await BooruTestSupport.WaitAsync(() => tags.Offset.Y > before, "the tag panel to scroll down");
            Assert.True(tags.IsFocused);
            Assert.Equal("101", currentPost());

            SelectableTextBlock text = tags.GetVisualDescendants().OfType<SelectableTextBlock>().First();
            Assert.True(text.Focus());
            text.RaiseEvent(Press(Key.Right, text));
            Assert.True(text.IsFocused);
            Assert.Equal("101", currentPost());
        }
    });

    [Fact]
    public void WatchersCancelDelayedSamplesAndAHiddenShellPageCancelsAnActiveSample() => OnDispatcher(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        Border shellHost = new() { Child = view };
        using (model)
        using (view)
        using (WindowScope window = new(shellHost))
        {
            TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Previews.OnSample = async (_, token) =>
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { canceled.TrySetResult(); }
                return null;
            };
            await SearchAsync(harness, model, view);
            TabControl tabs = Assert.Single(view.GetVisualDescendants().OfType<TabControl>(),
                control => AutomationProperties.GetAutomationId(control) == BooruWorkbenchView.TabsName);
            TabItem searchTab = Assert.IsType<TabItem>(tabs.SelectedItem);
            view.Gallery.SampleDelay = TimeSpan.FromMilliseconds(150);
            Assert.True(view.OpenGallery("101"));
            await BooruTestSupport.WaitAsync(() => view.Gallery.SampleState == BooruGallerySampleState.Loading, "the pending sample delay");
            view.ShowWatchers();
            TabItem watchersTab = Assert.IsType<TabItem>(tabs.SelectedItem);
            Assert.Equal(BooruWorkbenchView.WatchersTabName, AutomationProperties.GetAutomationId(watchersTab));
            await BooruTestSupport.WaitAsync(() => view.Gallery.SampleState == BooruGallerySampleState.Deferred, "the canceled sample delay");
            await Task.Delay(200);
            Assert.Empty(harness.Previews.SampleRequests);

            view.Gallery.SampleDelay = TimeSpan.Zero;
            tabs.SelectedItem = searchTab;
            await BooruTestSupport.WaitAsync(() => harness.Previews.SampleRequests.Count == 1, "a sample after returning to Search");
            shellHost.IsVisible = false;
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            shellHost.IsVisible = true;
            await BooruTestSupport.WaitAsync(() => harness.Previews.SampleRequests.Count == 2, "a sample after returning to the shell page");
            Assert.Equal(new[] { "101", "101" }, harness.Previews.SampleRequests);
        }
    });

    [Fact]
    public void HidingTheCurrentPreviewCancelsItsSampleAndKeepsTheHardGate() => OnDispatcher(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        using (WindowScope window = new(view))
        {
            TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Previews.OnSample = async (_, token) =>
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { canceled.TrySetResult(); }
                return null;
            };
            await SearchAsync(harness, model, view);
            BooruPreviewTreatment treatment = BooruPreviewTreatment.Hide;
            view.Gallery.Treatment = _ => treatment;
            Assert.True(view.OpenGallery("101"));
            Assert.Equal(BooruGallerySampleState.Deferred, view.Gallery.SampleState);
            Assert.Empty(harness.Previews.SampleRequests);
            treatment = BooruPreviewTreatment.Blur;
            view.Gallery.RefreshPreviewTreatment();
            await BooruTestSupport.WaitAsync(() => harness.Previews.SampleRequests.Count == 1, "the admitted sample");
            treatment = BooruPreviewTreatment.Hide;
            view.Gallery.RefreshPreviewTreatment();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));

            view.Gallery.AllowsMedia = _ => false;
            treatment = BooruPreviewTreatment.Blur;
            view.Gallery.RefreshPreviewTreatment();
            Assert.Equal(BooruGallerySampleState.Deferred, view.Gallery.SampleState);
            Assert.Single(harness.Previews.SampleRequests);
        }
    });

    [Fact]
    public void RestoringTabsInGalleryUsesTheSnapshotAndDoesNotRequestASample() => OnDispatcher(async wait =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        using (WindowScope window = new(view))
        {
            await wait.TaskAsync(SearchAsync(harness, model, view), "the search cards and previews");
            Assert.True(view.OpenGallery("101"));
            await wait.UntilAsync(() => harness.Previews.SampleRequests.Count == 1, "the initial gallery sample");
            int previews = harness.Previews.Requests;
            int searches = harness.Search.Requests;
            int tab = view.SearchTabs.Add(copyCurrent: true);
            await wait.UntilAsync(() => view.Gallery.CurrentPostId == "101", "the copied gallery");
            view.SearchTabs.Select(view.SearchTabs.Ids[0]);
            view.SearchTabs.Select(tab);
            await wait.UntilAsync(() => view.Gallery.CurrentPostId == "101", "the restored gallery");
            Assert.Equal(BooruGalleryPicture.Preview, view.Gallery.Picture);
            Assert.Single(harness.Previews.SampleRequests);
            Assert.Equal(previews, harness.Previews.Requests);
            Assert.Equal(searches, harness.Search.Requests);
        }
    });

    [Fact]
    public void DownloadAllCanBeStoppedOnlyInTheTabThatStartedItEvenForTheSameQuery() => OnDispatcher(async () =>
    {
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        {
            await SearchAsync(harness, model, view);
            harness.Search.OnSearch = async (_, _, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException();
            };
            Task bulk = model.Search.DownloadAllAsync();
            await BooruTestSupport.WaitAsync(() => Status().IsVisible && DownloadAll().IsEnabled, "the original tab's cancel button");
            view.SearchTabs.Add(copyCurrent: true);
            await BooruTestSupport.WaitAsync(() => !Status().IsVisible && !DownloadAll().IsVisible && !DownloadAll().IsEnabled,
                "the copied tab with no stop action");
            Assert.False(model.Search.CanDownloadAll);
            model.Search.CancelBulk();
            Assert.False(bulk.IsCompleted);

            view.SearchTabs.Select(view.SearchTabs.Ids[0]);
            await BooruTestSupport.WaitAsync(() => Status().IsVisible && DownloadAll().IsEnabled, "the restored cancel button");
            Assert.Equal(Texts.T("booru.bulk.stop"), DownloadAll().Content);
            model.Search.CancelBulk();
            await bulk.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(BooruBulkEnd.Canceled, model.Search.Bulk.End);

            Border Status() => Assert.Single(view.SearchContent.GetLogicalDescendants().OfType<Border>(),
                control => AutomationProperties.GetAutomationId(control) == BooruWorkbenchView.BulkStatusName);

            Button DownloadAll() => Assert.Single(view.SearchContent.GetLogicalDescendants().OfType<Button>(),
                control => AutomationProperties.GetAutomationId(control) == BooruWorkbenchView.DownloadAllName);
        }
    });

    [Fact]
    public void TheGalleryKeepsItsPreviewAndReportsThePixelLimitAndResponseDeadline() => OnDispatcher(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        using (WindowScope window = new(view))
        {
            using SKBitmap bitmap = new(1024, 1024);
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
            byte[] bytes = png.ToArray();
            view.Gallery.Decoder = null;
            view.GalleryMaximumPixels = () => 1_000_000;
            view.GalleryMaximumWidth = () => 300;
            view.GalleryTimeoutSeconds = () => 3;
            harness.Previews.SampleResult = timeout =>
            {
                Assert.Equal(TimeSpan.FromSeconds(3), timeout);
                return new(bytes);
            };

            await SearchAsync(harness, model, view);
            view.OpenGallery("101");
            await BooruTestSupport.WaitAsync(() => view.Gallery.SampleState == BooruGallerySampleState.PixelLimit
                && view.Gallery.Picture == BooruGalleryPicture.Preview, "the pixel limit and the decoded preview");
            Assert.Equal(BooruGalleryPicture.Preview, view.Gallery.Picture);
            Assert.Contains(Texts.T("booru.gallery.sample.pixelLimit", 1_000_000).TrimEnd('.', '。'), view.Gallery.StatusText);

            view.GalleryMaximumPixels = () => 2_000_000;
            view.OpenGallery("102");
            await BooruTestSupport.WaitAsync(() => view.Gallery.SampleState == BooruGallerySampleState.Shown, "the accepted sample");
            Image sample = Assert.Single(view.Gallery.GetLogicalDescendants().OfType<Image>(),
                control => AutomationProperties.GetAutomationId(control) == BooruGalleryPanel.ImageName);
            Assert.Equal(300, Assert.IsAssignableFrom<Avalonia.Media.IImage>(sample.Source).Size.Width);

            harness.Previews.SampleResult = _ => new BooruSampleResult(null, TimedOut: true);
            view.OpenGallery("101");
            await BooruTestSupport.WaitAsync(() => view.Gallery.SampleState == BooruGallerySampleState.TimedOut
                && view.Gallery.Picture == BooruGalleryPicture.Preview, "the response timeout and the decoded preview");
            Assert.Equal(BooruGalleryPicture.Preview, view.Gallery.Picture);
            Assert.Contains(Texts.T("booru.gallery.sample.timeout", 3).TrimEnd('.', '。'), view.Gallery.StatusText);
        }
    });

    // booru-design-final 3/commit 5: the active post's load result is a confirmation toast, once; its state stays in the Details panel's
    // "Original" fact and the stage download's tooltip. No notice line opens under the stage.
    [Fact]
    public void TheDownloadConfirmationOfTheInlineGalleryIsAToastAndItsStateStaysWithThePost() => OnDispatcher(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        List<string> toasts = new();
        view.ShowInfoNotice = toasts.Add;
        using (model)
        using (view)
        using (WindowScope window = new(view))
        {
            await SearchAsync(harness, model, view);
            Assert.True(view.OpenGallery("101"));
            TextBlock notice = Assert.Single(view.GetLogicalDescendants().OfType<TextBlock>(),
                block => block.Name == BooruWorkbenchView.NoticeName);
            harness.Queue.States["101"] = BooruLocalState.Loaded;
            await model.Search.RefreshLocalStatesAsync();
            await BooruTestSupport.WaitAsync(() => toasts.Count == 1, "the toast for the newly saved post");
            Assert.StartsWith(Texts.T("booru.ui.post.title", "101"), toasts[0]);
            Assert.False(notice.IsEffectivelyVisible);
            Control band = view.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == BooruWorkbenchView.NoticeBandName);
            Assert.False(band.IsVisible);
            Assert.Contains(Texts.T("booru.ui.load.AlreadyLoaded"), AutomationProperties.GetHelpText(view.Gallery.DownloadButton));

            // A render of the same state says nothing again; another post has no confirmation of its own.
            await model.Search.RefreshLocalStatesAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(toasts);
            BooruResultActionsTests.Click(Assert.Single(view.GetLogicalDescendants().OfType<Button>(),
                button => button.Name == "BooruNextItem"));
            Assert.Equal("102", view.Gallery.CurrentPostId);
            Assert.Single(toasts);
            Assert.False(notice.IsEffectivelyVisible);
        }
    });

    [Fact]
    public void GalleryToolbarUpdatesThePositionAndSelectionHintWhenTheLanguageChanges() => OnDispatcher(async () =>
    {
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        {
            await SearchAsync(harness, model, view);
            Texts.SetLanguage("de");
            Assert.True(view.OpenGallery("101"));
            CheckBox selection = view.Gallery.SelectBox;
            TextBlock label = Assert.IsType<TextBlock>(selection.Content);
            TextBox position = GalleryPosition(view);
            Assert.Equal("1/3", PostCounter(view).Text);
            Assert.Contains(Texts.T("booru.toolbar.page", 1), AutomationProperties.GetName(position));
            Assert.Equal("Ausgewählt", label.Text);
            Assert.Equal("Leertaste", AutomationProperties.GetAcceleratorKey(selection));

            Texts.SetLanguage("ja");
            await BooruTestSupport.WaitAsync(() => AutomationProperties.GetAcceleratorKey(selection) == Texts.Own("key.space"),
                "the localized gallery shortcut");
            Assert.Equal("1/3", PostCounter(view).Text);
            Assert.Equal(Texts.Own("media.tile.selected"), label.Text);
        }
    });

    private static TextBox GalleryPosition(BooruWorkbenchView view) => view.GetLogicalDescendants().OfType<TextBox>()
        .Single(field => field.Name == "BooruPageNumber");

    private static Button ItemArrow(BooruWorkbenchView view, string name) => view.GetLogicalDescendants().OfType<Button>()
        .Single(button => button.Name == name);

    private static TextBlock PostCounter(BooruWorkbenchView view) => view.GetLogicalDescendants().OfType<TextBlock>()
        .Single(block => block.Name == "BooruItemStepperValue");

    private sealed class WindowScope : IDisposable
    {
        private readonly Window _window;

        internal WindowScope(Control content)
        {
            _window = new Window { Content = content, Width = 1100, Height = 800 };
            _window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose() => _window.Close();
    }

    [Fact]
    public void TheGridKeepsSelectionAndGalleryNavigationWhileTheOverlaySavesOnlyItsOwnHit() => OnDispatcher(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model)
        using (view)
        using (WindowScope scope = new(view))
        {
            Window window = Assert.IsType<Window>(TopLevel.GetTopLevel(view));
            window.PlatformImpl!.Activated?.Invoke();
            harness.Queue.States["102"] = BooruLocalState.Loaded;
            List<string> media = [];
            view.ShowInMedia = (identity, _) => { media.Add(identity.PostId); return Task.FromResult(true); };
            await SearchAsync(harness, model, view);
            await BooruTestSupport.WaitAsync(() => model.Search.View.Rows.Any(row => row.Post.PostId == "102" && row.Load == BooruRowLoad.AlreadyLoaded),
                "the saved result");
            view.SetResultView(BooruResultView.Grid, save: false);
            window.UpdateLayout();

            Assert.True(Tile("101").Focus(NavigationMethod.Tab));
            BooruResultActionsTests.Click(Find<CheckBox>(Tile("101"), "BooruSelect:101"));
            window.UpdateLayout();
            Assert.True(Find<CheckBox>(Tile("101"), "BooruSelect:101").IsChecked);
            Assert.Same(Tile("101"), window.FocusManager!.GetFocusedElement());
            KeyPress(PhysicalKey.ArrowRight);
            Assert.Same(Tile("102"), window.FocusManager!.GetFocusedElement());
            KeyPress(PhysicalKey.Enter);
            Assert.Equal(BooruResultView.Gallery, view.ResultView);
            Assert.Equal("102", view.Gallery.CurrentPostId);
            Assert.Empty(media);
            KeyPress(PhysicalKey.Escape);
            Assert.Equal(BooruResultView.Grid, view.ResultView);
            Assert.Same(Tile("102"), window.FocusManager!.GetFocusedElement());

            ContextMenu mediaMenu = BooruResultActionsTests.OpenContext(window, Tile("102"));
            BooruResultActionsTests.Click(BooruResultActionsTests.Item(mediaMenu, BooruWorkbenchView.MenuShowInMedia));
            await BooruTestSupport.WaitAsync(() => media.Count == 1, "the Media action for post 102");
            Assert.Equal("102", Assert.Single(media));
            Assert.Equal(BooruResultView.Grid, view.ResultView);
            mediaMenu.Close();
            ContextGestures.Settle(window);

            ContextMenu menu = BooruResultActionsTests.OpenContext(window, Tile("102"));
            BooruResultActionsTests.Click(Assert.Single(menu.Items.OfType<MenuItem>(),
                item => AutomationProperties.GetAutomationId(item) == "gallery.open"));
            Assert.Equal("102", view.Gallery.CurrentPostId);
            KeyPress(PhysicalKey.ArrowRight);
            Assert.Equal("103", view.Gallery.CurrentPostId);
            KeyPress(PhysicalKey.Escape);
            Assert.Same(Tile("103"), window.FocusManager!.GetFocusedElement());
            Button save = Find<Button>(Tile("103"), BooruWorkbenchView.LoadPrefix + "103");
            Assert.True(save.IsEnabled);
            Assert.Equal(Texts.T("booru.ui.loadFor", "103"), AutomationProperties.GetName(save));
            BooruResultActionsTests.Click(save);
            await BooruTestSupport.WaitAsync(() => harness.Queue.Loads.Count == 1, "the tile download");
            Assert.Equal("103", Assert.Single(harness.Queue.Loads).PostId);
            Assert.Equal(BooruResultView.Grid, view.ResultView);
            Assert.True(Find<CheckBox>(Tile("101"), "BooruSelect:101").IsChecked);
            Assert.True(Tile("103").Focus(NavigationMethod.Tab));
            KeyPress(PhysicalKey.Enter);
            Assert.Equal("103", view.Gallery.CurrentPostId);

            Border Tile(string id) => Find<Border>(view, "BooruResult:" + id);
            static T Find<T>(Control root, string id) where T : Control => Assert.Single(
                root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);
            void KeyPress(PhysicalKey key)
            {
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
    });

    [Fact]
    public void SpaceMarksTheFocusedHitAndTheCursorFollowsFocusAndIsDrawnOnEveryView() => OnDispatcher(async () =>
    {
        BooruUiHarness harness = Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view);
        using (model) using (view)
        {
            await SearchAsync(harness, model, view);
            Assert.Null(view.CursorPostId);
            Assert.Empty(Cards(view).Where(card => card.Classes.Contains("booru-cursor")));

            Border second = Cards(view)[1];
            second.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent) { Source = second });
            Assert.Equal("102", view.CursorPostId);
            Assert.Equal("BooruResult:102", Assert.Single(Cards(view), card => card.Classes.Contains("booru-cursor")).Name);

            // Space on the card itself marks the hit; the cards are rebuilt and the cursor is still on it.
            KeyEventArgs space = Press(Key.Space, second);
            second.RaiseEvent(space);
            Assert.True(space.Handled);
            Border again = Cards(view)[1];
            Assert.True(again.GetLogicalDescendants().OfType<CheckBox>().Single(box => box.Name == "BooruSelect:102").IsChecked);
            Assert.Contains("booru-cursor", again.Classes);
            // Space on a part inside the card is not the card's key.
            TextBlock part = again.GetLogicalDescendants().OfType<TextBlock>().First();
            KeyEventArgs inner = Press(Key.Space, part);
            part.RaiseEvent(inner);
            Assert.False(inner.Handled);
            Border third = Cards(view)[2];
            KeyEventArgs space3 = Press(Key.Space, third);
            third.RaiseEvent(space3);
            Border afterSecond = Cards(view)[1];
            KeyEventArgs unmark = Press(Key.Space, afterSecond);
            afterSecond.RaiseEvent(unmark);
            Assert.False(Cards(view)[1].GetLogicalDescendants().OfType<CheckBox>().Single(box => box.Name == "BooruSelect:102").IsChecked);

            // The grid draws the same cursor on its tiles.
            view.SetResultView(BooruResultView.Grid, save: false);
            Border tile = view.TilePanel!.Children.OfType<Border>().Single(candidate => candidate.Name == "BooruResult:102");
            Assert.Contains("booru-cursor", tile.Classes);
            Assert.Single(view.TilePanel.Children.OfType<Border>(), candidate => candidate.Classes.Contains("booru-cursor"));

            // The gallery marks through the same selection: Space on its stage.
            Assert.True(view.OpenGallery("102"));
            Assert.False(view.Gallery.SelectBox.IsChecked);
            view.Gallery.Stage.RaiseEvent(Press(Key.Space, view.Gallery.Stage));
            Assert.True(view.Gallery.SelectBox.IsChecked);
        }
    });

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static KeyEventArgs Press(Key key, object source) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = source };

    private static StackPanel Results(BooruWorkbenchView view) => (StackPanel)typeof(BooruWorkbenchView).GetField("_results", Private)!.GetValue(view)!;

    private static List<Border> Cards(BooruWorkbenchView view) => Results(view).Children.OfType<Border>().ToList();

    /// <summary>A picture without a rendering platform: only its size and whether it was released are of interest.</summary>
    private sealed class FakeImage : Avalonia.Media.IImage, IDisposable
    {
        internal bool Released { get; private set; }
        public Size Size => new(8, 8);
        public void Draw(Avalonia.Media.DrawingContext context, Rect sourceRect, Rect destRect) { }
        public void Dispose() => Released = true;
    }

    private static BooruUiHarness Harness(out BooruWorkbenchModel model, out BooruWorkbenchView view)
    {
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true,
            BooruUiFixtures.Post("101", sample: true), BooruUiFixtures.Post("102", sample: true), BooruUiFixtures.Post("103"))));
        model = new BooruWorkbenchModel(harness.Services);
        view = new BooruWorkbenchView(model, ownsModel: false);
        view.Gallery.SampleDelay = TimeSpan.Zero;
        view.Gallery.Decoder = (bytes, _) => bytes.Length > 0 ? new FakeImage() : null;
        return harness;
    }

    private static async Task<List<Border>> SearchAsync(BooruUiHarness harness, BooruWorkbenchModel model, BooruWorkbenchView view)
    {
        _ = harness;
        await BooruTestSupport.SearchAsync(model.Search, "cat");
        await BooruTestSupport.WaitAsync(() => Cards(view).Count == 3 && model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready), "the cards with their previews");
        return Cards(view);
    }

    [Fact]
    public async Task ATimeoutNamesThePendingGalleryState()
    {
        GalleryWait wait = new("gallery fixture");
        TaskCompletionSource pending = new();
        TimeoutException error = await Assert.ThrowsAsync<TimeoutException>(
            () => wait.TaskAsync(pending.Task, "the popup image to appear", milliseconds: 0));
        Assert.Contains("the popup image to appear", error.Message, StringComparison.Ordinal);
        Assert.Equal("the popup image to appear", wait.Description);
    }

    private static void OnDispatcher(Func<Task> test, [CallerMemberName] string scenario = "") =>
        OnDispatcher(_ => test(), scenario);

    private static void OnDispatcher(Func<GalleryWait, Task> test, [CallerMemberName] string scenario = "")
    {
        GalleryWait wait = new(scenario);
        BooruComponentDispatcher.Run(() =>
        {
            SynchronizationContext? previousContext = SynchronizationContext.Current;
            Dispatcher owner = Dispatcher.UIThread;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new ActionContext(owner));
                Task pending = test(wait);
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (!pending.IsCompleted)
                {
                    owner.RunJobs();
                    if (!pending.IsCompleted && DateTime.UtcNow >= deadline)
                        throw new TimeoutException("The Booru gallery test dispatcher timed out waiting for " + wait.Description);
                    if (!pending.IsCompleted) Thread.Sleep(1);
                }
                pending.GetAwaiter().GetResult();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
        }, () => wait.Description);
    }

    private sealed class GalleryWait(string scenario)
    {
        private volatile string _description = scenario;
        internal string Description => _description;

        internal Task UntilAsync(Func<bool> condition, string what)
        {
            _description = what;
            return BooruTestSupport.WaitAsync(condition, what);
        }

        internal async Task TaskAsync(Task task, string what, int milliseconds = 5000)
        {
            _description = what;
            try { await task.WaitAsync(TimeSpan.FromMilliseconds(milliseconds)); }
            catch (TimeoutException error) { throw new TimeoutException("Timed out waiting for " + what, error); }
        }
    }

    private sealed class ActionContext(Dispatcher owner) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => owner.Post(() =>
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try { callback(state); }
            finally { SetSynchronizationContext(previous); }
        });
    }
}
