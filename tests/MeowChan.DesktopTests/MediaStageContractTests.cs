using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop.Commands;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>Geometry, decision actions and overflow of the shared dock stage bar.</summary>
[Collection("Localization")]
public sealed class MediaStageContractTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "877");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DisabledMenuLabelsAndStageArrowsKeepTheirContrast(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaStageBar stage = new("ContrastStage");
        Button anchor = new() { Content = "Menu" };
        MenuItem active = new() { Header = "Active" };
        MenuItem disabled = new() { Header = "Disabled", IsEnabled = false };
        var menu = new ContextMenu { Items = { active, disabled } };
        Window window = new()
        {
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Width = 620, Height = 400, Content = new StackPanel { Children = { stage, anchor } }
        };
        try
        {
            window.Show();
            stage.Previous.IsEnabled = false;
            stage.Next.IsEnabled = true;
            menu.Open(anchor);
            ContextGestures.Settle(window);

            var disabledLabel = Presenter(disabled, "PART_HeaderPresenter");
            string menuBackground = Resource("MenuFlyoutBackground");
            Assert.True(ContrastRules.Contrast(Ink(disabledLabel), menuBackground) >= 4.5);
            Assert.Equal(1, disabledLabel.Opacity);
            Assert.NotEqual(Ink(Presenter(active, "PART_HeaderPresenter")), Ink(disabledLabel));

            string panel = Resource("Workspace.Panel");
            string previous = ContrastRules.Blend(ArrowInk(stage.Previous), panel, stage.Previous.Opacity);
            string next = ArrowInk(stage.Next);
            double disabledContrast = ContrastRules.Contrast(previous, panel);
            Assert.True(disabledContrast >= 3);
            Assert.True(disabledContrast < ContrastRules.Contrast(next, panel));
        }
        finally { menu.Close(); window.Close(); }

        static ContentPresenter Presenter(Control control, string name) =>
            Assert.Single(control.GetVisualDescendants().OfType<ContentPresenter>(), part => part.Name == name);
        static string Ink(ContentPresenter presenter) => ThemePalette.Hex(Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Foreground).Color);
        static string ArrowInk(Button button) => ThemePalette.Hex(Assert.IsAssignableFrom<ISolidColorBrush>(
            Assert.IsType<IconGlyph>(button.Content).Foreground).Color);
        string Resource(string key) => ThemePalette.Hex(Assert.IsAssignableFrom<ISolidColorBrush>(
            window.FindResource(window.ActualThemeVariant, key)).Color);
    });

    [Theory]
    [InlineData(320, false, true, false)]
    [InlineData(360, false, true, true)]
    [InlineData(400, false, true, true)]
    [InlineData(440, true, true, true)]
    public void DockOffersDirectTagsAndLabelWhenThereIsRoom(int width, bool color, bool tags, bool enlarge) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            MediaStageBar bar = new("Dock");
            bar.AttachDetails(new(new MediaInfoSection(MediaInfoSectionKind.File, "media.fact.file")));
            bar.SetPosition(2, 10, null);
            bar.Attach(MediaStageSlot.Favorite, new ToggleButton());
            bar.EnableRating();
            foreach (var slot in new[] { MediaStageSlot.Rate, MediaStageSlot.More, MediaStageSlot.Enlarge })
                bar.Attach(slot, new Button());
            bar.PresentTags(0, null);
            var count = bar.RateAndTag!.Content as StackPanel;
            Assert.Null(Assert.IsType<TextBlock>(count!.Children.Last()).Text);
            bar.PresentTags(7, "blue");
            Assert.Equal("7", Assert.IsType<TextBlock>(count.Children.Last()).Text);
            ReaderMediaSidebarLayoutTests.Layout(bar, new Size(width, 40));
            AssertBarContract(bar, "dock");
            Assert.Equal(color, !bar.IsOverflowed(MediaStageSlot.ColorLabel));
            Assert.Equal(tags, !bar.IsOverflowed(MediaStageSlot.Rate));
            Assert.Equal(enlarge, !bar.IsOverflowed(MediaStageSlot.Enlarge));
            Assert.Equal(120, bar[MediaStageSlot.Rating]!.Bounds.Width);
            Assert.Contains(bar.More, bar.VisibleControls());
            var tagIcon = Assert.IsType<Grid>(count.Children[0]);
            var compactLabel = Assert.IsType<Avalonia.Controls.Shapes.Ellipse>(tagIcon.Children[1]);
            Assert.Equal(!color, compactLabel.IsVisible);
            Assert.Equal(width >= 360, Assert.IsType<TextBlock>(count.Children.Last()).IsVisible);
            Assert.True(bar.RateAndTag!.IsTabStop);
            Assert.True(bar.RateAndTag.Bounds.Width >= 28);
            Assert.Contains(MediaLabelText.Name("blue"), Avalonia.Automation.AutomationProperties.GetItemStatus(bar.RateAndTag));
            bar.RateAndTag.IsVisible = false;
            Assert.False(bar[MediaStageSlot.ColorLabel]!.IsVisible);
        });

    [Theory]
    [InlineData(656, 3)]
    [InlineData(767, 4)]
    public void MediaGridFillsWidthWithWholeColumnsAndKeepsOverlayBadgesInTheSlot(int width, int expectedColumns)
    {
        const double gap = 8;
        var (columns, cellWidth) = MediaTilePanel.FitMediaGridColumns(width, 188, gap);
        Assert.Equal(expectedColumns, columns);
        Assert.Equal(width, columns * cellWidth, 6);
        Size image = new(cellWidth - gap, MediaTileMetrics.ImageHeight(cellWidth - gap));
        Assert.Equal(1.5, image.Width / image.Height, 6);
        Rect slot = new(image);
        MediaBadgePlan badges = MediaBadgeLayout.Plan(new(Favorite: true, Rating: 4, TagCount: 6, Label: "red"),
            new Size(image.Width / 2, image.Height), image, MediaBadgeOptions.MediaPage);
        Assert.Contains(badges.Badges, item => item.Badge.Id == MediaBadgeId.Favorite && item.Bounds.Left == 6);
        Assert.Contains(badges.Badges, item => item.Badge.Id == MediaBadgeId.TagCount && image.Width - item.Bounds.Right == 6);
        Assert.All(badges.Badges, item => Assert.True(slot.Contains(item.Bounds)));
    }

    [Fact]
    public void AnExplicitFitPreferenceSurvivesTheCropDefault()
    {
        Assert.True(new Config().MediaTileCrop);
        var fit = System.Text.Json.JsonSerializer.Deserialize<Config>("""{"MediaTileCrop":false}""")!;
        Assert.False(fit.Clone().MediaTileCrop);
    }

    [Fact]
    public void DockTabsRestoreTheSameSingleSectionAcrossPlacementAndInfoVisibility() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            ReaderMediaSidebar sidebar = new();
            MediaSectionPreferences saved = new() { AutoExpand = false };
            sidebar.ConfigureStageSections(saved, value => saved = value);
            var picture = new Border();
            var bar = new MediaStageBar("DockTabs");
            var stage = sidebar.PlaceStageSections(picture, bar, sidebar.CreatePostSection(), compactTabs: true);
            stage.Obscured = false;
            var sections = stage.Sections.Sections;
            foreach (var section in sections) section.Present(() => new Border { Height = 64 });
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(372, 1032));
            Assert.Equal(1032, picture.Bounds.Height);
            Assert.False(stage.Sections.IsVisible);
            sidebar.ToggleInfoPanel();
            Assert.DoesNotContain(sections, s => s.Expanded);
            foreach (var section in sections)
            {
                section.Header.IsChecked = true;
                Assert.Same(section, Assert.Single(sections, s => s.Expanded));
                Assert.Equal(section.Kind, saved.OpenSection);
            }
            stage.Horizontal = true;
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(1900, 382));
            Assert.Equal(MediaInfoSectionKind.Facts, Assert.Single(sections, s => s.Expanded).Kind);
            Assert.Equal(MediaInfoSectionKind.Facts, saved.OpenSection);
            Assert.Equal(382, picture.Bounds.Height);
            Assert.Equal(1900, picture.Bounds.Width);
            stage.Horizontal = false;
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(372, 1032));
            Assert.Equal(1032, picture.Bounds.Height);
            sidebar.ToggleInfoPanel();
            Assert.False(saved.InfoVisible);
            Assert.DoesNotContain(sections, s => s.Expanded);
            sidebar.ToggleInfoPanel();
            Assert.Equal(MediaInfoSectionKind.Facts, Assert.Single(sections, s => s.Expanded).Kind);
        });

    [Fact]
    public void SwitchingOpenTabsMeasuresThePictureOnlyAtTheTargetHeight() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaInfoSection tags = new(MediaInfoSectionKind.Tags, "media.sections.tags");
            MediaInfoSection post = new(MediaInfoSectionKind.Post, "media.sections.post");
            MediaInfoSection facts = new(MediaInfoSectionKind.Facts, "media.sections.facts");
            MediaInfoSection file = new(MediaInfoSectionKind.File, "media.fact.file");
            var sections = new MediaInfoSections(compactTabs: true, tags, post, file, facts);
            var picture = new RecordingPicture();
            var bar = new MediaStageBar("TabsSwitch");
            var stage = new MediaStageLayout(picture, bar, sections) { Obscured = false };
            sections.Restore(true, MediaInfoSectionKind.None);
            facts.Present(() => new UnstableMeasure { FirstHeight = 96, SettledHeight = 160 });
            file.Present(() => new UnstableMeasure { FirstHeight = 64, SettledHeight = 120 });
            sections.Select(facts, true);
            Window window = new() { Content = stage, Width = 372, Height = 800, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                Assert.Same(facts, Assert.Single(sections.Sections, s => s.Expanded));

                picture.MeasureHeights.Clear();
                sections.Select(file, true);
                ContextGestures.Settle(window);

                Assert.Same(file, Assert.Single(sections.Sections, s => s.Expanded));
                double footerTop = stage.Bounds.Height - bar.BandHeight - sections.TabStripHeight;
                Assert.True(picture.Bounds.Height < footerTop - 1,
                    $"picture must stay displaced while a drawer is open: {picture.Bounds.Height} vs full {footerTop}");
                Assert.All(picture.MeasureHeights, height =>
                    Assert.True(Math.Abs(height - picture.Bounds.Height) < 0.5,
                        $"picture was measured at transient height {height}, expected settled {picture.Bounds.Height}"));
            }
            finally { window.Close(); }
        });

    private sealed class RecordingPicture : Panel
    {
        internal List<double> MeasureHeights { get; } = [];
        protected override Size MeasureOverride(Size availableSize)
        {
            MeasureHeights.Add(availableSize.Height);
            return availableSize;
        }
    }

    private sealed class UnstableMeasure : Panel
    {
        internal double FirstHeight { get; init; }
        internal double SettledHeight { get; init; }
        private int _measureCalls;
        protected override Size MeasureOverride(Size availableSize)
        {
            _measureCalls++;
            return new Size(Math.Max(0, availableSize.Width), _measureCalls == 1 ? FirstHeight : SettledHeight);
        }
    }

    [Fact]
    public void ShallowDockRevealsControlsForTabButNotWhileCovered() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaStageBar bar = new("Overlay");
            bar.SetPosition(2, 3, null);
            var picture = new Border();
            var stage = new MediaStageLayout(picture, bar, new(new MediaInfoSection(MediaInfoSectionKind.File, "media.fact.file")));
            Window window = new() { Content = stage, Width = 480, Height = 180 };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                Assert.Equal(180, picture.Bounds.Height);
                Assert.Equal(140, bar.Bounds.Top);
                Assert.False(bar.IsEnabled);
                stage.Obscured = false;
                Assert.True(bar.Previous.IsTabStop && bar.Previous.Focus(NavigationMethod.Tab));
                Assert.Equal(1, bar.Opacity);
                stage.Obscured = true;
                Assert.Equal(0, bar.Opacity);
                Assert.False(bar.IsHitTestVisible);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(0)]
    [InlineData(160)]
    public void ShallowInfoSplitKeepsTheTagAnchorAndOpensTheEditorAboveTheDock(int storedWidth) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaStageBar bar = new("SplitOverlay");
            MediaInfoSections sections = new(new MediaInfoSection(MediaInfoSectionKind.File, "media.fact.file"));
            sections.Restore(true, MediaInfoSectionKind.None);
            bar.AttachDetails(sections);
            bar.SetPosition(2, 3, null);
            bar.Attach(MediaStageSlot.Favorite, new ToggleButton());
            bar.EnableRating();
            bar.Attach(MediaStageSlot.Rate, new Button());
            bar.Attach(MediaStageSlot.More, new Button());
            Border picture = new();
            MediaStageLayout stage = new(picture, bar, sections)
            {
                Horizontal = true, Height = 124, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom,
                PictureWidth = storedWidth, Obscured = false
            };
            Window window = new() { Width = 900, Height = 800, Content = stage };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                AssertBarContract(bar, "shallow info");
                Assert.Equal(320, bar.Bounds.Width);
                Assert.Equal(picture.Bounds.Bottom, bar.Bounds.Bottom);
                Assert.True(sections.Bounds.Left > bar.Bounds.Right);
                Assert.True(bar.RateAndTag!.Focus(NavigationMethod.Tab));
                var plan = Assert.IsType<DockFlyoutPlacement.Plan>(DockFlyoutPlacement.For(bar.RateAndTag, stage, null));
                Assert.True(plan.Above && plan.Height > 520);
                stage.Height = 200;
                ContextGestures.Settle(window);
                Assert.Equal(storedWidth, stage.PictureWidth);
                Assert.Equal(DockStageMetrics.StagePictureWidth(stage.Bounds.Width, 200, storedWidth), picture.Bounds.Width, 0);
                Assert.Equal(sections.Bounds.Left, bar.Bounds.Left);
            }
            finally { window.Close(); }
        });

    internal static void AssertBarContract(MediaStageBar bar, string where)
    {
        Assert.Equal(bar.BandHeight, bar.Bounds.Height, 0);
        IReadOnlyList<Control> shown = bar.VisibleControls();
        Assert.Same(bar.Previous, shown[0]);
        Assert.Same(bar.Position, shown[1]);
        Assert.Same(bar.Next, shown[2]);
        Rect[] rects = shown.Select(control => Bounds(control, bar)).ToArray();
        Assert.Equal(MediaStageBar.Inset, rects[0].X, 0);
        for (int i = 0; i < shown.Count; i++)
        {
            Control control = shown[i];
            Rect bounds = rects[i];
            if (control is Button)
            {
                Assert.Equal(MediaStageBar.Control, bounds.Height, 0);
                Assert.True(bounds.Width >= 24, control.Name);
            }
            Assert.InRange(bounds.Center.Y, bar.BandHeight / 2 - 1, bar.BandHeight / 2 + 1);
            Assert.True(new Rect(bar.Bounds.Size).Inflate(0.5).Contains(bounds), $"{where}: {control.Name} lies outside the bar");
            if (i > 0) Assert.True(bounds.X >= rects[i - 1].Right - 0.5, $"{where}: {control.Name} overlaps {shown[i - 1].Name}");
        }
        if (bar.Bounds.Width >= 320)
        {
            Assert.True(bar.Position.Bounds.Width >= DockStageMetrics.PositionWidth - 0.5,
                $"{where}: the position is narrower than {DockStageMetrics.PositionWidth} DIP");
            Assert.True(bar.Position.Bounds.Width + 0.5 >= bar.Position.DesiredSize.Width, $"{where}: the position text is cut");
        }
    }

    [Fact]
    public void TheBarKeepsDecisionsAndMovesOptionalActionsInPriorityOrder() => BooruComponentDispatcher.Run(async () =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaStageBar bar = new("ContractBar") { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        Button tags = MediaStageBar.Action("ContractTags", "tag", "media.rating.edit", () => { });
        ToggleButton favorite = new() { Name = "ContractFavorite" };
        Button occurrences = MediaStageBar.Action("ContractOccurrences", "copy", null, () => { });
        Button more = MediaStageBar.MoreButton("ContractMore", _ => null);
        Button enlarge = MediaStageBar.Action("ContractEnlarge", "maximize-2", "gallery.open", () => { });
        bar.Attach(MediaStageSlot.Enlarge, enlarge);
        bar.Attach(MediaStageSlot.Occurrences, occurrences);
        bar.Attach(MediaStageSlot.Rate, tags);
        bar.Attach(MediaStageSlot.More, more);
        bar.EnableRating();
        bar.Attach(MediaStageSlot.Favorite, favorite);
        bar.SetPosition(814, 55063, "814 / 55063");
        bar.PresentRating(2, _ => Task.CompletedTask);

        Window window = new() { Content = bar, Width = 950, Height = 120, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            foreach (int width in new[] { 320, 360, 420, 460, 560, 900 })
            {
                bar.Width = width;
                window.UpdateLayout();
                AssertBarContract(bar, $"{width} DIP");
                IReadOnlyList<Control> shown = bar.VisibleControls();
                Assert.Equal("814 / 55,063", bar.Position.Text);
                Assert.Same(favorite, shown[3]);
                ToggleButton[] stars = shown.Skip(4).Take(5).Cast<ToggleButton>().ToArray();
                Assert.Equal(5, stars.Length);
                Assert.All(stars, star => Assert.Equal(DockStageMetrics.StarHitWidth, star.Bounds.Width, 0));
                Assert.Contains(more, shown);
                string[] expectedOverflow = ["Occurrences", "gallery.open", "media.rating.edit"];
                string[] overflow = bar.OverflowItems(() => true).OfType<MenuItem>()
                    .Select(item => Assert.IsType<string>(item.Tag).Replace("media.stage.overflow.", "")).ToArray();
                Assert.Equal(expectedOverflow.Take(overflow.Length), overflow);
                if (width == 320) Assert.Equal(expectedOverflow, overflow);
                if (width == 420) Assert.Equal(new[] { "Occurrences" }, overflow);
                if (width >= 460) Assert.Empty(overflow);
                Assert.All(new[] { tags, occurrences, enlarge }, control => Assert.Equal(shown.Contains(control), control.IsTabStop));

                Assert.True(bar.Previous.Focus(NavigationMethod.Tab));
                foreach (Button next in shown.Skip(2).OfType<Button>())
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Assert.Same(next, window.FocusManager?.GetFocusedElement());
                }
            }
        }
        finally { window.Close(); }
        await Task.CompletedTask;
    });

    [Fact]
    public void MixedFormatsKeepTheSameActionAndSectionBoundsWithoutDetachingThePicture() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            MediaInfoSection post = new(MediaInfoSectionKind.Post, "media.sections.post");
            post.Present(() => new Border { Height = 410 });
            MediaStageBar bar = new("FormatStage");
            var picture = new Border();
            MediaStageLayout stage = new(picture, bar, new MediaInfoSections(post));
            Window window = new() { Content = stage, Width = 420, Height = 450 };
            int detached = 0;
            picture.DetachedFromVisualTree += (_, _) => detached++;
            using var wide = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(640, 360));
            using var tall = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(360, 640));
            try
            {
                window.Show();
                picture.Child = new Image { Source = wide };
                ContextGestures.Settle(window);
                Assert.Equal(410, picture.Bounds.Height);
                stage.Sections.Restore(true, MediaInfoSectionKind.Post);
                ContextGestures.Settle(window);
                Assert.Equal(238, picture.Bounds.Height);
                Rect barFirst = Bounds(bar, window), postFirst = Bounds(post.Header, window);
                picture.Child = new Image { Source = tall };
                ContextGestures.Settle(window);
                Assert.Equal(barFirst, Bounds(bar, window));
                Assert.Equal(postFirst, Bounds(post.Header, window));
                picture.Child = new Border { Child = new Slider(), MinHeight = 32 };
                ContextGestures.Settle(window);
                Assert.Equal(barFirst, Bounds(bar, window));
                Assert.Equal(postFirst, Bounds(post.Header, window));
                Assert.Equal(0, detached);
                ScrollViewer scroll = post.FindAncestorOfType<ScrollViewer>()!;
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                scroll.Offset = new Vector(0, 40);
                ContextGestures.Settle(window);
                Assert.Equal(40, scroll.Offset.Y);
                Assert.Equal(barFirst, Bounds(bar, window));
                post.Clear();
                ContextGestures.Settle(window);
                Assert.Equal(barFirst, Bounds(bar, window));
                stage.Sections.ToggleInfo();
                ContextGestures.Settle(window);
                Assert.Equal(410, picture.Bounds.Height);

                stage.Horizontal = true;
                window.PlatformImpl!.Resize(new Size(1900, 382), WindowResizeReason.User);
                ContextGestures.Settle(window);
                Assert.Equal(342, picture.Bounds.Height);
                Assert.Equal(1900, picture.Bounds.Width);
                Assert.Equal(picture.Bounds.Bottom, bar.Bounds.Top);
                Assert.Equal(0, detached);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TileSizeButtonsKeepShortCaptionsAndFullNames() =>
        RateAndTagWindowFixture.RunMediaPage((_, page) =>
        {
            page.MediaView.Show(page.Grid);
            foreach (var (id, size) in new[] { (MediaLayoutMenu.SizeSmallId, "small"),
                (MediaLayoutMenu.SizeMediumId, "medium"), (MediaLayoutMenu.SizeLargeId, "large") })
            {
                var button = Assert.IsType<ToggleButton>(page.MediaView.EditorOf(id));
                Assert.Equal(Texts.T("view.size." + size), button.Content);
                Assert.Equal(Texts.T("media.layout.size." + size), AutomationProperties.GetName(button));
            }
            page.MediaView.Hide();
            return Task.CompletedTask;
        });

    [Fact]
    public void TheCurrentRatingHasTheSameRestingBackgroundAndKeepsKeyboardFocus()
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaStageBar bar = new("RatingBackground");
        bar.EnableRating();
        Window window = new() { Content = bar, Width = 620, Height = 400 };
        try
        {
            window.Show();
            var stars = bar.VisibleControls().OfType<ToggleButton>().ToArray();
            Assert.Equal(5, stars.Length);
            foreach (ThemeVariant theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                window.RequestedThemeVariant = theme;
                foreach (int rating in new[] { 0, 1, 4, 5 })
                {
                    bar.PresentRating(rating == 0 ? null : rating, _ => Task.CompletedTask);
                    ContextGestures.Settle(window);
                    Assert.All(stars, star =>
                    {
                        var presenter = Assert.Single(star.GetVisualDescendants().OfType<ContentPresenter>(),
                            part => part.Name == "PART_ContentPresenter");
                        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color.A);
                    });
                }
                Assert.True(stars[^1].Focus(NavigationMethod.Tab));
                ContextGestures.Settle(window);
                Assert.Contains(":focus-visible", stars[^1].Classes);
                Assert.NotNull(stars[^1].FocusAdorner);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ClickingEachStarSetsItsRatingAndClickingItAgainClears() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            MediaStageBar bar = new("RatingBar");
            bar.EnableRating();
            ToggleButton[] stars = bar.VisibleControls().OfType<ToggleButton>().ToArray();
            Assert.Equal(5, stars.Length);
            int? saved = null;
            List<int?> writes = [];
            Task Write(int? value)
            {
                writes.Add(value);
                saved = value;
                bar.PresentRating(saved, Write);
                return Task.CompletedTask;
            }
            bar.PresentRating(saved, Write);
            for (int value = 1; value <= stars.Length; value++)
            {
                ToggleButton star = stars[value - 1];
                star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(value, saved);
                Assert.True(star.IsChecked);
                Assert.Equal(CommandCatalog.Label("media.rating.set-" + value), AutomationProperties.GetName(star));
                Assert.Equal(CommandCatalog.Label("media.rating.clear"), AutomationProperties.GetHelpText(star));
                Assert.All(stars.Take(value), button => Assert.Equal(true, RatingStar.FilledOf(button.Content)));
                star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(saved);
                Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(star)));
                Assert.All(stars, button => Assert.Equal(false, RatingStar.FilledOf(button.Content)));
            }
            Assert.Equal(new int?[] { 1, null, 2, null, 3, null, 4, null, 5, null }, writes);
        });

    [Fact]
    public void DockHeadKeepsLayoutAndTheMediaMenuCarriesVideoPreferences() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            ReaderMediaSidebar sidebar = new();
            sidebar.AttachStageBar("ReaderMediaStageBar", _ => true);
            MenuFlyout layout = Assert.IsType<MenuFlyout>(sidebar.SettingsButton.Flyout);
            Assert.DoesNotContain(layout.Items.OfType<MenuItem>(), item => item.Tag is "videoAutoplay" or "videoLoop" or "videoMuted");
            Config config = new();
            QuickSettingsHost settings = new()
            {
                CurrentConfig = () => config,
                SaveAsync = apply => { apply(config); return Task.CompletedTask; }
            };
            List<Control> leading = [];
            ReaderPlaybackMenu.AddStageVideoMenu(leading, null, settings, () => true);
            ContextMenu media = new() { ItemsSource = new[] { new MenuItem { Tag = "gallery.open" } } };
            MediaStageBar.PrependMenuItems(media, leading);
            MenuItem video = Assert.IsType<MenuItem>(media.Items[0]);
            Assert.Equal("media.stage.video", video.Tag);
            Assert.Equal(new[]
            {
                SettingsFieldId.ReaderSidebarVideoAutoplay, SettingsFieldId.ReaderSidebarVideoLoop, SettingsFieldId.ReaderSidebarVideoStartMuted
            }, video.Items.OfType<MenuItem>().Select(item => Assert.IsType<string>(item.Tag)));
            Assert.Equal("gallery.open", Assert.IsType<MenuItem>(media.Items[2]).Tag);
        });

    [Fact]
    public void ProviderStageKeepsItsTwoPrimaryActionsAndMovesLinksIntoMore() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            MediaStageBar bar = new("BooruMediaStageBar");
            bar.SetPosition(814, 55063, "814 / 55063");
            Button view = new() { Content = "View" };
            Button save = new() { Content = "Save" };
            bar.Attach(MediaStageSlot.View, view);
            bar.Attach(MediaStageSlot.Save, save);
            bar.Attach(MediaStageSlot.More, MediaStageBar.MoreButton("ProviderMore", _ => null));
            bar.Attach(MediaStageSlot.Enlarge, MediaStageBar.Action("ProviderEnlarge", "maximize-2", "gallery.open", () => { }));
            bar.Attach(MediaStageSlot.CopyLink, MediaStageBar.Action("ProviderCopyLink", "link", null, () => { }));
            bar.Attach(MediaStageSlot.OpenSource, MediaStageBar.Action("ProviderOpenSource", "globe", null, () => { }));
            bar.Attach(MediaStageSlot.Occurrences, MediaStageBar.Action("ProviderOccurrences", "copy", null, () => { }));
            ReaderMediaSidebarLayoutTests.Layout(bar, new Size(420, MediaStageBar.Height40));
            AssertBarContract(bar, "Booru with View and Save in the shared bar");
            Assert.Equal(view.Bounds.Width, save.Bounds.Width);
            Assert.True(view.Bounds.Width >= DockStageMetrics.StagePrimaryActionMinimumWidth);
            Assert.True(save.Classes.Contains("primary"));
            Assert.Same(save, bar.VisibleControls()[^1]);
            Assert.Equal(new[] { "CopyLink", "OpenSource", "Occurrences" }, bar.OverflowItems(() => true).OfType<MenuItem>()
                .Select(item => Assert.IsType<string>(item.Tag).Replace("media.stage.overflow.", "")));
        });

    [Theory]
    [InlineData(500, 300, 375, "klein")]
    [InlineData(320, 640, 360, "quer")]
    [InlineData(320, 360, 640, "hoch")]
    [InlineData(320, 640, 360, "video")]
    [InlineData(420, 640, 360, "quer")]
    [InlineData(500, 640, 360, "quer")]
    [InlineData(500, 360, 640, "hoch")]
    [InlineData(500, 640, 360, "video")]
    public void TheMediaPanelKeepsItsFullStageAndPostDrawerDuringRedocking(
        int panelSize, int pictureWidth, int pictureHeight, string media) => BooruComponentDispatcher.Run(async () =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, ThreadId);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new("media-1", "original", "neutral.png", "neutral.png", PngBytes(pictureWidth, pictureHeight)),
            new("media-2", "original", "second.png", "second.png", PngBytes(pictureHeight, pictureWidth)));
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using var archive = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease);
            await archive.CapturePreservingRevisionsAsync(new(ThreadId, "https://offline.invalid/877", "Synthetic thread",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory,
                [
                    new("877", 0, PostFieldPresence.All, Html: "Synthetic post with an attachment",
                        Attachments: [new(0, "media-1", Url: "https://offline.invalid/neutral.png", OriginalFileName: "neutral.png")]),
                    new("878", 1, PostFieldPresence.All, Html: "Synthetic reply",
                        Attachments: [new(0, "media-2", Url: "https://offline.invalid/second.png", OriginalFileName: "second.png")])
                ]));
        }
        PrivateTagStoreSnapshot tags;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path)) tags = new PrivateTagStore(profile.Path, lease).ReadSnapshot();

        MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
        {
            IsAvailable = true,
            ReadUserData = () => new MediaLibraryUserData(tags, [], []),
            OpenGallery = (_, _) => Task.CompletedTask
        };
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        // Exercise the drawer even at 1916 DIP. The default wide columns are checked after each horizontal pass.
        var drawerPreferences = ReaderMediaPreferences.Default with { MediaDockColumnsFrom = Config.MediaDockColumnsFromMaximum };
        page.ConfigurePanelInfo(drawerPreferences);
        page.RestorePanelSections(new() { InfoVisible = true, AutoExpand = false });
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = panelSize, TagList = false }, save: false);
        Window window = new() { Content = page, Width = 1916, Height = 1035, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            await page.ActivateAsync();
            ContextGestures.Settle(window);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            int selected = Enumerable.Range(0, page.Tiles.Count).Single(index => page.Tiles[index].Entry.Name == "neutral.png");
            page.Grid.SelectedIndex = selected;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelTask.IsCompleted && panel.Picture.Source != null && panel.Picture.Bounds.Width > 0
                    && page.PostDock is { HasPost: true };
            }, "the Media panel picture");
            await page.PanelTask;
            MediaPictureHoverTests.AssertPictureSurvivesHover(window, panel.Picture);

            MediaStagePostSection dock = Assert.IsType<MediaStagePostSection>(page.PostDock);
            MediaStageBar bar = dock.StageBar;
            Assert.False(dock.IsExpanded);
            // Exercise the video fitting decorator with a known poster and aspect. The native run exercises playback.
            bool video = media == "video";
            if (!video)
            {
                ContextGestures.Settle(window);
                Rect before = Bounds(bar, panel);
                string firstPost = Assert.IsType<MediaLibraryTileRow>(page.PanelRow).Entry.PostId!;
                panel.Frame.Focusable = true;
                Assert.True(panel.Frame.Focus(NavigationMethod.Pointer));
                foreach (int index in new[] { 1 - selected, selected })
                {
                    window.MouseMove(panel.Frame.TranslatePoint(new Rect(panel.Frame.Bounds.Size).Center, window)!.Value);
                    long idle = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
                    panel.ObserveIdle(idle);
                    panel.ObserveIdle(idle + Stopwatch.Frequency);
                    Assert.False(bar.IsHitTestVisible);
                    bool forwards = index > page.Grid.SelectedIndex;
                    window.KeyPress(forwards ? Key.Right : Key.Left, RawInputModifiers.None,
                        forwards ? PhysicalKey.ArrowRight : PhysicalKey.ArrowLeft, null);
                    await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == index && page.PanelTask.IsCompleted
                        && !panel.IsShowingStalePicture && dock.HasPost, "the next Media picture and its post");
                    ContextGestures.Settle(window);
                    Assert.True(panel.IsKeyboardFocusWithin);
                    Assert.False(dock.IsExpanded);
                    Assert.Equal(index == selected, page.PanelRow!.Entry.PostId == firstPost);
                    Rect current = Bounds(bar, panel);
                    Assert.Equal(before.X, current.X, 0.5);
                    Assert.Equal(before.Width, current.Width, 0.5);
                    Assert.Equal(before.Y, current.Y, 0.5);
                }
            }

            foreach ((string edge, MediaPanelSide side, MediaSidebarPlacement placement) in new[]
            {
                ("rechts", MediaPanelSide.Right, MediaSidebarPlacement.Right),
                ("unten", MediaPanelSide.Right, MediaSidebarPlacement.Bottom),
                ("links", MediaPanelSide.Left, MediaSidebarPlacement.Left),
                ("oben", MediaPanelSide.Right, MediaSidebarPlacement.Top),
                ("wieder rechts", MediaPanelSide.Right, MediaSidebarPlacement.Right)
            })
            {
                page.ApplyLayout(page.PageLayout with { PanelSide = side }, save: false);
                page.RestorePanelDock(placement, panelSize);
                bool bottom = placement is MediaSidebarPlacement.Bottom or MediaSidebarPlacement.Top;
                await BooruTestSupport.WaitAsync(() => dock.HasPost && page.PanelTask.IsCompleted, $"the Media post at {edge}");
                foreach (bool? preference in new bool?[] { null, false, true })
                {
                    page.RestorePanelSections(new()
                    {
                        InfoVisible = true, AutoExpand = false,
                        OpenSection = preference == true ? MediaInfoSectionKind.Post : MediaInfoSectionKind.None
                    });
                    if (preference == true)
                        await BooruTestSupport.WaitAsync(() => dock.Replies.Opening is not null, $"the expanded post at {edge}");
                    ContextGestures.Settle(window);
                    Assert.Same(panel, page.Panel);
                    Assert.Same(dock, page.PostDock);
                    Assert.True(bottom == panel.IsBottomDock, $"{edge}: panel reports horizontal dock {panel.IsBottomDock}");
                    Assert.True((edge == "unten") == page.IsPanelAtBottom, $"{edge}: page reports bottom dock {page.IsPanelAtBottom}");
                    Assert.True(dock.HasPost);
                    bool expanded = preference ?? false;
                    Assert.True(expanded == dock.IsExpanded, $"{edge}: post expanded {dock.IsExpanded}, expected {expanded}");
                    if (video)
                    {
                        panel.SetVideoFrameAspect((double)pictureWidth / pictureHeight);
                        window.UpdateLayout();
                    }
                    if (!bottom)
                    {
                        Assert.Equal(panelSize, panel.Bounds.Width, 0);
                        Assert.Equal(side == MediaPanelSide.Left ? 0 : 2, Grid.GetColumn(panel));
                    }
                    else Assert.Equal(panelSize, panel.Bounds.Height + panel.Margin.Top + panel.Margin.Bottom, 0);

                    string state = $"{edge}-{panelSize}-{media}-{(expanded ? "offen" : "zu")}";
                    AssertBarContract(bar, state);
                    Assert.Null(bar[MediaStageSlot.Post]);
                    Assert.True(dock.Disclosure.IsEffectivelyVisible && dock.Disclosure.IsAttachedToVisualTree());
                    Assert.Equal(DockStageMetrics.TabHeight, dock.Disclosure.Bounds.Height);
                    Assert.DoesNotContain(bar.Occurrences, bar.VisibleControls());
                    Assert.Contains(bar.More, bar.VisibleControls());
                    Assert.Equal($"{selected + 1} / 2", bar.Position.Text);
                    Rect header = Bounds(panel.HeaderRow, panel);
                    Rect card = Bounds(panel.Card, panel);
                    Rect barRect = Bounds(bar, panel);
                    Control pictureSlot = panel.Frame.GetVisualParent() as ReaderMediaSidebar.VideoFrame ?? panel.Frame;
                    Rect field = Bounds(pictureSlot, panel);
                    Rect picture = Bounds(video ? panel.Frame : panel.Picture, panel);
                    Assert.Equal(0, header.Top, 0.5);
                    Assert.Equal(new Rect(panel.Bounds.Size), card);
                    Assert.Equal(card.Bottom, barRect.Bottom, 0.5);
                    Assert.Equal(card.Width, barRect.Width, 0.5);
                    Assert.Equal(DockStageMetrics.CompactBandHeight, barRect.Height);
                    Rect tab = Bounds(dock.Disclosure, panel);
                    Assert.Equal(tab.Bottom, barRect.Top, 0.5);
                    MediaStageLayout stage = Assert.IsType<MediaStageLayout>(dock.Child);
                    if (expanded)
                    {
                        Assert.True(stage.Sections.HasOpenDrawer);
                        Assert.True(Bounds(stage.Sections, panel).Top < tab.Top);
                    }
                    else
                    {
                        Assert.Equal(DockStageMetrics.TabHeight, stage.Sections.Bounds.Height);
                        Assert.False(stage.Sections.HasOpenDrawer);
                    }
                    Assert.True(picture.Width > 0 && picture.Height > 0 && field.Inflate(0.5).Contains(picture),
                        $"{state}: picture {picture} must be inside its field {field}");
                    double fitted = Math.Min(field.Width / pictureWidth, field.Height / pictureHeight);
                    if (!video)
                    {
                        fitted = Math.Min(1, fitted);
                        // A wider dock requests a larger picture without removing the current decode.
                        await BooruTestSupport.WaitAsync(() =>
                        {
                            window.UpdateLayout();
                            picture = Bounds(panel.Picture, panel);
                            return Math.Abs(picture.Width - pictureWidth * fitted) <= 2;
                        }, $"the picture fit at {state}");
                    }
                    Assert.InRange(picture.Width, pictureWidth * fitted - 2, pictureWidth * fitted + 2);
                    Assert.InRange(picture.Height, pictureHeight * fitted - 2, pictureHeight * fitted + 2);
                    Assert.InRange(picture.Center.X, field.Center.X - 1.5, field.Center.X + 1.5);
                    Assert.InRange(picture.Center.Y, field.Center.Y - 1.5, field.Center.Y + 1.5);
                    Assert.DoesNotContain(panel.Card.GetVisualDescendants().OfType<Border>(), border => border.IsEffectivelyVisible
                        && border.TemplatedParent == null && border.BorderThickness != default);
                    Assert.True(expanded == (dock.Replies.IsEffectivelyVisible && dock.Replies.IsAttachedToVisualTree()),
                        $"{state}: replies visible {dock.Replies.IsEffectivelyVisible}, attached {dock.Replies.IsAttachedToVisualTree()}");
                    if (!video && preference.HasValue) Capture(window, $"media-{state}");
                }
                if (bottom)
                {
                    page.ConfigurePanelInfo(ReaderMediaPreferences.Default);
                    ContextGestures.Settle(window);
                    var layout = Assert.IsType<MediaStageLayout>(dock.Child);
                    Assert.True(layout.Sections.Horizontal);
                    Assert.True(dock.IsExpanded);
                    Assert.True(Bounds(panel.Card, panel).Right < Bounds(layout.Sections, panel).Left);
                    Assert.Equal(panel.Bounds.Width, bar.Bounds.Width, 0.5);
                    page.ConfigurePanelInfo(drawerPreferences);
                    ContextGestures.Settle(window);
                    Assert.False(layout.Sections.Horizontal);
                }
            }
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    /// <summary>
    /// The reader and the Tagging workspace share transport actions and the frameless picture.
    /// </summary>
    [Theory]
    [InlineData("reader", 320, 900, 600)]
    [InlineData("reader", 500, 600, 900)]
    [InlineData("tagging", 320, 600, 900)]
    [InlineData("tagging", 500, 900, 600)]
    public void ReaderAndTaggingStagesKeepTheSharedBarAndFramelessPicture(string kind, int width, int sourceWidth, int sourceHeight) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using Avalonia.Media.Imaging.RenderTargetBitmap bitmap = new(new PixelSize(sourceWidth, sourceHeight));
            bool tagging = kind == "tagging";
            ReaderMediaSidebar stage = tagging
                ? new ReaderMediaSidebar(keyboardActions: true, bottomColorLabel: true, keepInlineEditor: true)
                : new ReaderMediaSidebar();
            MediaStageBar bar = stage.AttachStageBar(tagging ? "TaggingStageBar" : "ReaderMediaStageBar", _ => true, rate: !tagging, sections: !tagging);
            Assert.Same(bar, stage.StageBar);
            stage.Describe("No. 7", "image.png", "", canOpen: true, mediumKey: "image");
            stage.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, mediumKey: "image");
            bar.SetPosition(2, 3, "2 / 3");
            // No filmstrip under the stage: ‹ › step instead.
            Assert.False(stage.ShowStrip(3, 1, 10, index => index + ".png", samePost: false));
            Assert.False(stage.StripVisible);
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(width, 600));

            AssertBarContract(bar, $"{kind} {width}");
            Assert.Same(stage.Open, bar.Gallery);
            if (!tagging) Assert.Equal("maximize-2", IconButtons.KeyOf(stage.Open));
            Assert.NotNull(bar.More);
            Assert.NotNull(bar.Favorite);
            if (tagging)
            {
                Assert.Null(bar.RateAndTag);
                Assert.NotNull(bar[MediaStageSlot.Rating]);
            }
            else
            {
                Assert.NotNull(bar.RateAndTag);
                Assert.NotNull(bar[MediaStageSlot.Rating]);
            }
            Assert.Null(bar[MediaStageSlot.Post]);
            Assert.Equal(default, stage.BorderThickness);
            Assert.Equal(default, stage.Padding);

            Rect card = Bounds(stage.Card, stage);
            Rect barRect = Bounds(bar, stage);
            Rect field = Bounds(stage.Frame, stage);
            Rect picture = Bounds(stage.Picture, stage);
            Rect header = Bounds(stage.HeaderRow, stage);
            if (tagging)
            {
                Assert.True(card.Height > 0 && card.Bottom <= barRect.Top + 0.5);
                Assert.InRange(barRect.Top - card.Bottom, -0.5, 0.5);
                Assert.True(header.Bottom <= card.Top + 0.5);
                Assert.True(card.Top <= DockStageMetrics.HeaderHeight + 1);
            }
            else
            {
                Assert.Equal(new Rect(stage.Bounds.Size), card);
                Assert.Equal(0, header.Top, 0.5);
                Assert.Equal(card.Bottom, barRect.Bottom, 0.5);
                Assert.Equal(DockStageMetrics.CompactBandHeight, barRect.Height);
                Assert.True(stage.HeaderRow.IsVisualAncestorOf(stage.InfoToggle));
            }
            Assert.True(field.Inflate(0.5).Contains(picture), $"{kind}: picture {picture} is cut by the field {field}");
            Assert.True(Math.Abs(picture.Center.X - field.Center.X) < 1.5 && Math.Abs(picture.Center.Y - field.Center.Y) < 1.5,
                $"{kind}: the picture {picture} is not centred in {field}");
            Assert.False(stage.HeaderRow.IsVisualAncestorOf(stage.Picture));
            Assert.True(stage.InfoToggle.IsEffectivelyVisible && card.Inflate(0.5).Contains(Bounds(stage.InfoToggle, stage)),
                $"{kind}: ⓘ is not at the picture corner");
            AssertNoFrameAround(stage.Card, picture, stage, kind);
            Assert.DoesNotContain(stage.GetVisualDescendants().OfType<Control>(), control => control.IsEffectivelyVisible
                && control.Name is "ReaderMediaSidebarBottomActions" or "ReaderMediaSidebarStripRow");
        });

    [Theory]
    [InlineData(320)]
    [InlineData(500)]
    public void TheBooruSideDockUsesTheSharedStepperBelowItsPicture(int width) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using MeowChan.Desktop.Booru.BooruMediaSidebar sidebar = new() { IsVisible = true };
            MediaStageBar bar = sidebar.Navigation;
            bar.SetPosition(3, 40, "3 / 40");
            ReaderMediaSidebarLayoutTests.Layout(sidebar, new Size(width, 700));
            AssertBarContract(bar, $"Booru {width}");
            Assert.Null(bar.RateAndTag);
            Assert.Null(bar.Gallery);
            Assert.Null(bar.Favorite);
            Assert.Null(bar[MediaStageSlot.Rating]);
            Rect preview = Bounds(sidebar.PreviewFrameForTests, sidebar);
            Rect barRect = Bounds(bar, sidebar);
            Rect actions = Bounds(sidebar.Actions, sidebar);
            Assert.False(sidebar.HeaderRow.IsVisualAncestorOf(bar));
            Assert.True(preview.Height > 0 && preview.Bottom <= barRect.Top + 0.5, $"preview {preview} overlaps the bar {barRect}");
            Assert.Equal(barRect.Top, actions.Top, 0);
            Assert.True(actions.Bottom <= Bounds(sidebar.Info, sidebar).Top + 0.5);
        });

    /// <summary>r93: the dialog stages (favourites, file search, manual import) carry the same bar instead of their own footer.</summary>
    [Theory]
    [InlineData("FavoritesStage", true)]
    [InlineData("FilenameSearchStage", false)]
    public void DialogStagesUseTheSharedBar(string name, bool openPicture) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            InspectorMediaGrid results = new();
            using DialogMediaStage stage = new(name, results, new ThumbnailDecodeGate(1), new(), "archive", openPicture: openPicture);
            if (openPicture) stage.EnableDecisions();
            stage.IsVisible = true;
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(420, 360));
            MediaStageBar bar = Assert.Single(stage.Children.OfType<MediaStageBar>());
            AssertBarContract(bar, name);
            Assert.NotNull(bar.More);
            Assert.Null(bar.Gallery);
            Assert.Equal(openPicture, bar.Favorite != null);
            Assert.Equal(openPicture, bar[MediaStageSlot.Rating] != null);
            // The old footer (stepper + ✕) is gone: the stage holds the picture and the bar only, closing is in "…" (and Esc).
            Assert.Equal(2, stage.Children.Count);
            Assert.DoesNotContain(bar.Children, child => child is PanelCloseButton);
            var picture = Assert.IsType<ReaderMediaSidebar>(stage.Children[0]);
            Assert.True(Bounds(picture, stage).Bottom <= Bounds(bar, stage).Top + 0.5);
        });

    // "No frame": no visible bordered element that encloses the picture (small badges and pills inside it are no frame).
    internal static void AssertNoFrameAround(Visual card, Rect picture, Visual root, string where)
    {
        foreach (Border border in card.GetVisualDescendants().OfType<Border>())
        {
            if (!border.IsEffectivelyVisible || border.TemplatedParent != null || border.BorderThickness == default) continue;
            Rect rect = Bounds(border, root);
            Assert.False(rect.Width >= picture.Width * 0.9 && rect.Height >= picture.Height * 0.9,
                $"{where}: {border.Name ?? border.GetType().Name} {rect} frames the picture {picture}");
        }
    }

    internal static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("MEOW_R87_CAPTURE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        window.UpdateLayout();
        using Avalonia.Media.Imaging.WriteableBitmap frame = Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(window.CaptureRenderedFrame());
        frame.Save(Path.Combine(directory, name + ".png"));
    }

    private static Rect Bounds(Visual visual, Visual root) =>
        visual.TranslatePoint(default, root) is { } origin ? new Rect(origin, visual.Bounds.Size) : default;

    private static byte[] PngBytes(int width, int height)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.SlateGray);
        using SKPaint paint = new() { Color = SKColors.LightGray };
        surface.Canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) / 4f, paint);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
